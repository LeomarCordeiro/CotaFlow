import json
import math
import os
from pathlib import Path
import random
import shutil
import subprocess
from threading import Lock, local
import time
from urllib.error import HTTPError
from urllib.request import ProxyHandler, Request, build_opener
from uuid import uuid4


ROOT = Path(__file__).resolve().parents[1]
ROLES = ("operator", "reviewer", "auditor")
DECISIONS = ("Approved", "Rejected")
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
    def __init__(self, port, *, name="sim", overlay=None):
        self.project = f"cotaflow-{name}-{uuid4().hex[:12]}"
        self.url = f"http://127.0.0.1:{port}"
        self.clients = local()
        self.lock = Lock()
        self.samples = {}
        self.statuses = {}
        self.files = ["-f", "compose.yaml"]
        if overlay:
            self.files.extend(["-f", overlay])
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
            ["docker", "compose", "-p", self.project, *self.files, *args],
            cwd=ROOT, env=self.env, text=True, check=True,
            stdout=subprocess.PIPE if capture else None,
        )
        return result.stdout.strip() if capture else None

    def sql(self, sql, *, database="cotaflow_dev"):
        return self.compose(
            "exec", "-T", "postgres", "psql", "-XAt", "-v", "ON_ERROR_STOP=1",
            "-U", "cotaflow", "-d", database, "-c", sql, capture=True,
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

    def request(self, step, path, *, token=None, body=None, key=None, expected=200, raw=False):
        headers = {"Accept": "application/json"}
        if token:
            headers["Authorization"] = f"Bearer {token}"
        if key:
            headers["Idempotency-Key"] = str(key)
        if isinstance(body, bytes):
            headers["Content-Type"] = "application/pdf"
        elif body is not None:
            headers["Content-Type"] = "application/json"
            body = json.dumps(body).encode()
        request = Request(
            self.url + path, headers=headers,
            data=body,
            method="POST" if key or body is not None else "GET",
        )
        start = time.perf_counter()
        status = "transport_error"
        try:
            if not hasattr(self.clients, "http"):
                self.clients.http = build_opener(ProxyHandler({}))
            with self.clients.http.open(request, timeout=12) as response:
                status, payload = response.status, response.read()
        except HTTPError as error:
            with error:
                status, payload = error.code, error.read()
        finally:
            elapsed = (time.perf_counter() - start) * 1000
            with self.lock:
                self.samples.setdefault(step, []).append(elapsed)
                key = str(status)
                self.statuses[key] = self.statuses.get(key, 0) + 1
        require(status == expected, f"{step}: esperado HTTP {expected}, recebido {status}.")
        if raw:
            return payload
        return json.loads(payload) if payload else None

    def wait_for_count(self, condition, expected, description, timeout=60, *, database="cotaflow_dev"):
        deadline = time.monotonic() + timeout
        while True:
            count = int(self.sql(f"SELECT count(*) FROM {condition}", database=database))
            if count == expected:
                return
            require(count < expected and time.monotonic() < deadline,
                    f"{description}: esperado {expected}, observado {count}.")
            time.sleep(0.5)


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

    summary = {}
    for name, values in samples.items():
        ordered = sorted(values)
        if ordered:
            summary[name] = {"count": len(ordered), "p50": percentile(ordered, 0.50),
                             "p95": percentile(ordered, 0.95), "p99": percentile(ordered, 0.99)}
    return summary
