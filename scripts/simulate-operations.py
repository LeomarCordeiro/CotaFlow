"""Run a reproducible proposal workflow against a disposable local stack."""

import argparse
import json
import subprocess
import time
from uuid import NAMESPACE_URL, uuid5

from operations_lab import ROOT, SNAPSHOT, Laboratory, measurements, population, reconcile, require


FAIL_DELIVERY = """
CREATE FUNCTION cotaflow.simulation_fail_delivery() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'Controlled inbox failure' USING ERRCODE = '23514';
END;
$$;
CREATE TRIGGER simulation_fail_delivery BEFORE INSERT ON cotaflow.proposal_event_inbox
    FOR EACH ROW EXECUTE FUNCTION cotaflow.simulation_fail_delivery();
"""
RECOVER_DELIVERY = """
BEGIN;
DROP TRIGGER simulation_fail_delivery ON cotaflow.proposal_event_inbox;
DROP FUNCTION cotaflow.simulation_fail_delivery();
UPDATE cotaflow.proposal_event_queue
SET attempts = 0, available_at = statement_timestamp(), dead_at = NULL, last_error = NULL
WHERE dead_at IS NOT NULL AND last_error = '23514' AND consumed_at IS NULL;
COMMIT;
"""


def exercise(lab, cases):
    tokens = {
        role: lab.request("login", "/api/v1/auth/login",
                          body={"username": role, "password": password})["accessToken"]
        for role, password in lab.passwords.items()
    }
    proposals = "/api/v1/proposals"
    lab.request("sem_token", proposals, expected=401)
    for index, (code, case) in enumerate(cases.items()):
        body = {"groupCode": case["group"], "applicantCode": code}
        create_key = uuid5(NAMESPACE_URL, f"{code}/create")
        created = lab.request("criar", proposals, token=tokens["operator"],
                              body=body, key=create_key, expected=201)
        if index == 0:
            replay = lab.request("repetir_criacao", proposals, token=tokens["operator"],
                                 body=body, key=create_key, expected=201)
            require(replay["id"] == created["id"], "Replay retornou outra proposta.")
        proposal = f"{proposals}/{created['id']}"
        lab.request("submeter", proposal + "/submit", token=tokens["operator"],
                    key=uuid5(NAMESPACE_URL, f"{code}/submit"))
        approved = case["decision"] == "Approved"
        action = "approve" if approved else "reject"
        reason = None if approved else {"reason": "Cenário sintético de revisão"}
        if index == 0:
            lab.request("auditor_sem_permissao", proposal + "/" + action, token=tokens["auditor"],
                        key=uuid5(NAMESPACE_URL, f"{code}/forbidden"), body=reason, expected=403)
        result = lab.request("decidir", proposal + "/" + action, token=tokens["reviewer"],
                             key=uuid5(NAMESPACE_URL, f"{code}/{action}"), body=reason)
        history = lab.request("consultar_auditoria", proposal + "/audit", token=tokens["auditor"])
        require(result["status"] == case["decision"] and result["version"] == 3
                and [item["action"] for item in history] == ["Created", "Submitted", case["decision"]],
                f"{code}: decisão ou trilha HTTP inconsistente.")
        case["id"] = created["id"]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--seed", type=int, default=2026)
    parser.add_argument("--proposals", type=int, default=6)
    parser.add_argument("--port", type=int, default=16480)
    args = parser.parse_args()
    if not (0 <= args.seed < 2**32 and 2 <= args.proposals <= 100 and 1024 <= args.port <= 65535):
        parser.error("Use semente de 32 bits, 2 a 100 propostas e porta entre 1024 e 65535.")
    lab = Laboratory(args.port)
    cases = population(args.seed, args.proposals)
    report = {"seed": args.seed, "portfolio": cases, "passed": False}
    output = ROOT / ".local" / f"{lab.project}.json"
    output.parent.mkdir(exist_ok=True)
    lab.credentials()
    try:
        lab.compose("up", "--build", "--detach", "--wait", "--wait-timeout", "140")
        require(lab.request("saude", "/health")["storage"] == "postgres", "PostgreSQL obrigatório.")
        count = len(cases) * 3
        lab.sql(FAIL_DELIVERY)
        exercise(lab, cases)
        lab.wait_for_count("cotaflow.proposal_event_queue WHERE dead_at IS NOT NULL AND last_error = '23514'",
                           count, "Falhas terminais")
        require(lab.sql("SELECT count(*) FROM cotaflow.proposal_event_inbox") == "0",
                "A tentativa com falha deixou recibos na inbox.")
        report["terminal_failures"] = count
        start = time.monotonic()
        lab.sql(RECOVER_DELIVERY)
        lab.wait_for_count("cotaflow.proposal_event_inbox", count, "Consumo após reprocessamento")
        report["recovery_ms"] = round((time.monotonic() - start) * 1000, 2)
        db = json.loads(lab.sql(SNAPSHOT))
        report["counts"] = {name: len(rows) for name, rows in db.items()}
        report["discrepancies"] = reconcile(db, cases)
        require(not report["discrepancies"], "A reconciliação encontrou divergências.")
        report["passed"] = True
    except (RuntimeError, subprocess.CalledProcessError, OSError, ValueError) as error:
        report["error"] = str(error)
        raise
    finally:
        report["latency_ms"] = measurements(lab.samples)
        output.write_text(json.dumps(report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
        print(f"Relatório: {output}", flush=True)
        lab.compose("down", "--volumes")


if __name__ == "__main__":
    main()
