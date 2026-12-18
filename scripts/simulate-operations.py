"""Run a reproducible proposal workflow against a disposable local stack."""

import argparse
import json
import math
import os
from pathlib import Path
import random
import shutil
import subprocess
import time
from urllib.error import HTTPError
from urllib.request import ProxyHandler, Request, build_opener
from uuid import NAMESPACE_URL, uuid4, uuid5


ROOT = Path(__file__).resolve().parents[1]
ROLES = ("operator", "reviewer", "auditor")
DECISIONS = ("Approved", "Rejected")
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
SNAPSHOT = """
SELECT json_build_object(
    'proposals', (SELECT coalesce(json_agg(p), '[]') FROM cotaflow.proposals p),
    'audit', (SELECT coalesce(json_agg(a), '[]') FROM cotaflow.proposal_audit a),
    'outbox', (SELECT coalesce(json_agg(o), '[]') FROM cotaflow.proposal_outbox o),
    'queue', (SELECT coalesce(json_agg(q), '[]') FROM cotaflow.proposal_event_queue q),
    'inbox', (SELECT coalesce(json_agg(i), '[]') FROM cotaflow.proposal_event_inbox i),
    'projections', (SELECT coalesce(json_agg(p), '[]') FROM cotaflow.proposal_event_projection p)
);
"""


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def population(seed, count):
    rng = random.Random(seed)
    decisions = [DECISIONS[index % 2] for index in range(count)]
    rng.shuffle(decisions)
    return {
        f"SIM-{seed:08X}-{index:04d}": {
            "group": rng.choice(("GRP-DEMO", "GRP-PERSIST", "GRP-TEST")),
            "decision": decision,
        }
        for index, decision in enumerate(decisions, 1)
    }


class Laboratory:
    def __init__(self, port):
        self.project = f"cotaflow-sim-{uuid4().hex[:12]}"
        self.url = f"http://127.0.0.1:{port}"
        self.http = build_opener(ProxyHandler({}))
        self.samples = {}
        self.env = os.environ | {
            "COTAFLOW_API_PORT": str(port),
            "COTAFLOW_DB_PASSWORD": uuid4().hex,
            "COTAFLOW_API_IMAGE": "cotaflow-simulation-api:local",
            "COTAFLOW_CATALOG_IMAGE": "cotaflow-simulation-catalog:local",
            "COTAFLOW_ATTACHMENTS_ENABLED": "false",
            "COTAFLOW_OUTBOX_ENABLED": "true",
            "COTAFLOW_OUTBOX_TRANSPORT": "postgres",
        }
        self.passwords = {role: uuid4().hex for role in ROLES}

    def compose(self, *args, capture=False):
        result = subprocess.run(
            ["docker", "compose", "-p", self.project, "-f", "compose.yaml", *args],
            cwd=ROOT, env=self.env, text=True, check=True,
            stdout=subprocess.PIPE if capture else None,
        )
        return result.stdout.strip() if capture else None

    def sql(self, sql):
        return self.compose(
            "exec", "-T", "postgres", "psql", "-XAt", "-v", "ON_ERROR_STOP=1",
            "-U", "cotaflow", "-d", "cotaflow_dev", "-c", sql, capture=True,
        )

    def credentials(self):
        local = ROOT / ".tools" / "dotnet" / "dotnet.exe"
        dotnet = str(local) if local.is_file() else shutil.which("dotnet")
        require(dotnet, "SDK .NET não encontrado.")
        tool = ROOT / "tools" / "CotaFlow.SecurityTools"
        subprocess.run([dotnet, "build", str(tool), "-c", "Release", "--nologo"], check=True)
        dll = tool / "bin" / "Release" / "net10.0" / "CotaFlow.SecurityTools.dll"
        self.env["Auth__SigningKeyBase64"] = subprocess.check_output(
            [dotnet, str(dll), "generate-key"], text=True,
        ).strip()
        for role, password in self.passwords.items():
            self.env[f"Auth__{role.title()}PasswordHash"] = subprocess.check_output(
                [dotnet, str(dll), "hash-password-stdin"], input=password + "\n", text=True,
            ).strip()

    def request(self, step, path, *, token=None, body=None, key=None, expected=200):
        headers = {"Accept": "application/json"}
        if token:
            headers["Authorization"] = f"Bearer {token}"
        if key:
            headers["Idempotency-Key"] = str(key)
        if body is not None:
            headers["Content-Type"] = "application/json"
        request = Request(
            self.url + path, headers=headers,
            data=None if body is None else json.dumps(body).encode(),
            method="POST" if key or body is not None else "GET",
        )
        start = time.monotonic()
        try:
            with self.http.open(request, timeout=12) as response:
                status, payload = response.status, response.read()
        except HTTPError as error:
            with error:
                status, payload = error.code, error.read()
        self.samples.setdefault(step, []).append((time.monotonic() - start) * 1000)
        require(status == expected, f"{step}: esperado HTTP {expected}, recebido {status}.")
        return json.loads(payload) if payload else None

    def wait_for_count(self, condition, expected, description, timeout=60):
        deadline = time.monotonic() + timeout
        while True:
            count = int(self.sql(f"SELECT count(*) FROM {condition}"))
            if count == expected:
                return
            require(count < expected and time.monotonic() < deadline,
                    f"{description}: esperado {expected}, observado {count}.")
            time.sleep(0.5)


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


def reconcile(db, cases):
    errors = []
    expected_size = {
        "proposals": len(cases), "projections": len(cases),
        **{name: len(cases) * 3 for name in ("audit", "outbox", "queue", "inbox")},
    }
    for name, size in expected_size.items():
        if len(db[name]) != size:
            errors.append(f"{name}: esperado {size}, observado {len(db[name])}")
    proposals = {row["applicant_code"]: row for row in db["proposals"]}
    by_version = {
        name: {(row["proposal_id"], row["proposal_version"]): row for row in db[name]}
        for name in ("audit", "outbox")
    }
    queue = {row["event_id"]: row for row in db["queue"]}
    inbox = {row["event_id"] for row in db["inbox"]}
    projections = {row["proposal_id"]: row for row in db["projections"]}
    for code, case in cases.items():
        proposal = proposals.get(code, {})
        proposal_id = case["id"]
        if (proposal.get("id"), proposal.get("status"), proposal.get("version"), proposal.get("group_code")) != (
            proposal_id, case["decision"], 3, case["group"],
        ):
            errors.append(f"{code}: estado final da proposta")
        for version, (action, status, role) in enumerate(
            [("Created", "Draft", "Operator"), ("Submitted", "Submitted", "Operator"),
             (case["decision"], case["decision"], "Reviewer")], 1,
        ):
            audit = by_version["audit"].get((proposal_id, version), {})
            event = by_version["outbox"].get((proposal_id, version), {})
            event_id = event.get("event_id")
            delivery = queue.get(event_id, {})
            event_type = "proposal." + action.lower()
            if (audit.get("action"), audit.get("to_status"), audit.get("actor_role")) != (action, status, role):
                errors.append(f"{code} v{version}: auditoria")
            if event.get("event_type") != event_type or not event.get("published_at") or event.get("dead_at"):
                errors.append(f"{code} v{version}: outbox")
            if (delivery.get("proposal_id"), delivery.get("proposal_version"), delivery.get("event_type")) != (
                proposal_id, version, event_type,
            ) or not delivery.get("consumed_at") or delivery.get("dead_at") or event_id not in inbox:
                errors.append(f"{code} v{version}: fila ou inbox")
            if version == 3:
                projection = projections.get(proposal_id, {})
                if (projection.get("proposal_version"), projection.get("event_id"), projection.get("event_type")) != (
                    3, event_id, event_type,
                ):
                    errors.append(f"{code}: projeção final")
    return errors


def measurements(samples):
    def percentile(values, rank):
        return round(values[math.ceil(len(values) * rank) - 1], 2)

    return {
        name: {"count": len(values), "p50": percentile(sorted(values), 0.50),
               "p95": percentile(sorted(values), 0.95)}
        for name, values in samples.items()
    }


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
