"""Restore a PostgreSQL logical backup and validate an isolated API cutover."""

import argparse
from datetime import datetime, timezone
from hashlib import sha256
import json
import time
from uuid import UUID, uuid4

from operations_lab import ROOT, SNAPSHOT, Laboratory, population, reconcile, require


TARGET = "cotaflow_recovered"
BASE = "/api/v1/proposals"
EXTRA_STATE = """
SELECT json_build_object(
    'migrations', (SELECT json_agg(m ORDER BY version) FROM cotaflow.schema_migrations m),
    'idempotency', (SELECT json_agg(r) FROM cotaflow.idempotency_records r),
    'cache_revision', (SELECT json_agg(r) FROM cotaflow.proposal_cache_revision r)
);
"""


def snapshot(lab, database):
    rows = json.loads(lab.sql(SNAPSHOT, database=database)) | json.loads(lab.sql(EXTRA_STATE, database=database))
    return {name: sorted(values or [], key=lambda row: json.dumps(row, sort_keys=True))
            for name, values in rows.items()}


def login(lab):
    return {
        role: lab.request("login", "/api/v1/auth/login",
                          body={"username": role, "password": password})["accessToken"]
        for role, password in lab.passwords.items()
    }


def create(lab, operator, code, group, key):
    return lab.request("criar", BASE, body={"groupCode": group, "applicantCode": code},
                       token=operator, key=key, expected=201)


def prepare_cases(lab, tokens, cases):
    for code, case in cases.items():
        key = uuid4()
        proposal = create(lab, tokens["operator"], code, case["group"], key)
        case.update(id=proposal["id"], key=key)
        path = f"{BASE}/{case['id']}"
        lab.request("submeter", path + "/submit", token=tokens["operator"], key=uuid4())
        approved = case["decision"] == "Approved"
        action = "approve" if approved else "reject"
        lab.request("decidir", f"{path}/{action}", token=tokens["reviewer"], key=uuid4(),
                    body=None if approved else {"reason": "Exercício de restauração"})
    lab.wait_for_count("cotaflow.proposal_event_inbox", len(cases) * 3, "Consumo antes do backup")


def backup(lab, archive):
    start = time.perf_counter()
    lab.compose("exec", "-T", "postgres", "pg_dump", "-Fc", "-U", "cotaflow", "-d", "cotaflow_dev",
                "-f", "/tmp/cotaflow-backup.dump")
    lab.compose("cp", "postgres:/tmp/cotaflow-backup.dump", str(archive.relative_to(ROOT)))
    return round((time.perf_counter() - start) * 1000, 2)


def restore(lab, archive):
    start = time.perf_counter()
    lab.compose("exec", "-T", "postgres", "createdb", "-U", "cotaflow", TARGET)
    lab.compose("cp", str(archive.relative_to(ROOT)), "postgres:/tmp/cotaflow-restore.dump")
    lab.compose("exec", "-T", "postgres", "pg_restore", "-U", "cotaflow", "-d", TARGET,
                "--exit-on-error", "--single-transaction", "/tmp/cotaflow-restore.dump")
    return round((time.perf_counter() - start) * 1000, 2)


def verify_restored_api(lab, tokens, cases, marker):
    for code, case in cases.items():
        path = f"{BASE}/{case['id']}"
        detail = lab.request("detalhar", path, token=tokens["auditor"])
        history = lab.request("auditar", path + "/audit", token=tokens["auditor"])
        require((detail["status"], detail["version"]) == (case["decision"], 3)
                and [item["action"] for item in history] == ["Created", "Submitted", case["decision"]],
                f"{code}: estado ou histórico restaurado incorreto.")
        replay = create(lab, tokens["operator"], code, case["group"], case["key"])
        require(replay["id"] == case["id"], f"{code}: resposta idempotente divergente.")
    lab.request("marcador_ausente", f"{BASE}/{marker}", token=tokens["auditor"], expected=404)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--proposals", type=int, default=6)
    parser.add_argument("--port", type=int, default=16482)
    args = parser.parse_args()
    if not (2 <= args.proposals <= 100 and 1024 <= args.port <= 65535):
        parser.error("Use 2 a 100 propostas e porta entre 1024 e 65535.")

    lab = Laboratory(args.port, name="recovery", overlay="scripts/compose.recovery.yaml")
    lab.env["COTAFLOW_RECOVERY_DATABASE"] = "cotaflow_dev"
    cases = population(2026, args.proposals)
    archive = ROOT / ".local" / f"{lab.project}.dump"
    output = archive.with_suffix(".json")
    output.parent.mkdir(exist_ok=True)
    report = {"passed": False, "proposals": len(cases), "started_utc": datetime.now(timezone.utc).isoformat()}
    lab.credentials()
    try:
        lab.compose("up", "--build", "--detach", "--wait", "--wait-timeout", "150")
        tokens = login(lab)
        prepare_cases(lab, tokens, cases)
        lab.wait_for_count("cotaflow.proposal_event_queue WHERE consumed_at IS NOT NULL",
                           len(cases) * 3, "Fila drenada antes do backup")
        source = snapshot(lab, "cotaflow_dev")
        require(not reconcile(source, cases), "Inconsistência antes do backup.")

        cutoff = time.perf_counter()
        report["backup_ms"] = backup(lab, archive)
        report["backup_sha256"] = sha256(archive.read_bytes()).hexdigest()
        report["backup_bytes"] = archive.stat().st_size

        marker = UUID(create(lab, tokens["operator"], "POST-BACKUP", "GRP-DEMO", uuid4())["id"])
        outage = time.perf_counter()
        report["gap_after_snapshot_ms"] = round((outage - cutoff) * 1000, 2)
        lab.compose("stop", "api")
        lab.wait_for_count(f"cotaflow.proposals WHERE id = '{marker}'", 1, "Marcador no banco original")
        report["restore_ms"] = restore(lab, archive)
        recovered = snapshot(lab, TARGET)
        mismatches = [name for name, rows in source.items() if recovered[name] != rows]
        report["discrepancies"] = mismatches + reconcile(recovered, cases)
        require(not report["discrepancies"], "A restauração apresentou divergências.")
        report["restored_counts"] = {name: len(rows) for name, rows in recovered.items()}

        lab.env["COTAFLOW_RECOVERY_DATABASE"] = TARGET
        lab.compose("up", "--detach", "--no-deps", "--no-build", "--force-recreate",
                    "--wait", "--wait-timeout", "90", "api")
        tokens = login(lab)
        verify_restored_api(lab, tokens, cases, marker)
        require(snapshot(lab, TARGET) == recovered, "As repetições idempotentes alteraram o banco recuperado.")
        report["validated_cutover_ms"] = round((time.perf_counter() - outage) * 1000, 2)
        report["post_backup_proposals_not_restored"] = 1
        after = UUID(create(lab, tokens["operator"], "AFTER-RESTORE", "GRP-DEMO", uuid4())["id"])
        lab.wait_for_count("cotaflow.proposal_event_inbox WHERE event_id IN "
                           f"(SELECT event_id FROM cotaflow.proposal_outbox WHERE proposal_id = '{after}')",
                           1, "Worker após o corte", database=TARGET)
        require(snapshot(lab, TARGET)["migrations"] == source["migrations"],
                "O corte alterou as migrações restauradas.")
        report["worker_after_cutover"] = True
        report["passed"] = True
    except Exception as error:
        report["error"] = str(error)
        raise
    finally:
        try:
            lab.compose("down", "--volumes")
        finally:
            output.write_text(json.dumps(report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
            print(f"Relatório: {output}", flush=True)


if __name__ == "__main__":
    main()
