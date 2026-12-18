"""Measure concurrent HTTP workflows while PostgreSQL outbox and local S3 are active."""

import argparse
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
from hashlib import sha256
import json
import platform
from threading import Barrier, Event
import time
from uuid import NAMESPACE_URL, uuid5

from operations_lab import ROOT, SNAPSHOT, Laboratory, measurements, population, reconcile, require


PROPOSALS = "/api/v1/proposals"
BUCKET = "cotaflow-mixed-load"
ATTACHMENTS = """
SELECT json_build_object(
    'metadata', (SELECT coalesce(json_agg(a), '[]') FROM cotaflow.proposal_attachments a),
    'audit', (SELECT coalesce(json_agg(a), '[]') FROM cotaflow.proposal_attachment_audit a)
);
"""
DELIVERY_TIMES = """
SELECT coalesce(json_agg(json_build_object(
    'publish', 1000 * extract(epoch FROM (o.published_at - o.occurred_at)),
    'consume', 1000 * extract(epoch FROM (q.consumed_at - o.occurred_at)),
    'before_final_download', q.consumed_at < (SELECT max(occurred_at)
        FROM cotaflow.proposal_attachment_audit WHERE action = 'Downloaded')
)), '[]')
FROM cotaflow.proposal_outbox o JOIN cotaflow.proposal_event_queue q USING (event_id);
"""


def pdf(code, payload_kib):
    stream = f"% {code}\n".encode() + b" " * (payload_kib * 1024)
    objects = [
        b"<< /Type /Catalog /Pages 2 0 R >>",
        b"<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 72 72] /Resources << >> /Contents 4 0 R >>",
        f"<< /Length {len(stream)} >>\nstream\n".encode() + stream + b"\nendstream",
    ]
    document = bytearray(b"%PDF-1.4\n")
    offsets = []
    for index, item in enumerate(objects, 1):
        offsets.append(len(document))
        document.extend(f"{index} 0 obj\n".encode() + item + b"\nendobj\n")
    pointer = len(document)
    document.extend(f"xref\n0 {len(objects) + 1}\n0000000000 65535 f \n".encode())
    for offset in offsets:
        document.extend(f"{offset:010d} 00000 n \n".encode())
    document.extend(f"trailer\n<< /Size {len(objects) + 1} /Root 1 0 R >>\nstartxref\n{pointer}\n%%EOF\n".encode())
    return bytes(document)


def workflow(request, tokens, code, case, payload_kib):
    operator, reviewer, auditor = (tokens[role] for role in ("operator", "reviewer", "auditor"))

    def key(step):
        return uuid5(NAMESPACE_URL, f"mixed/{code}/{step}")

    created = request("criar", PROPOSALS, token=operator, key=key("create"),
                      body={"groupCode": case["group"], "applicantCode": code}, expected=201)
    case["id"] = created["id"]
    path = f"{PROPOSALS}/{case['id']}"
    attachments = path + "/attachments"
    filename = code + ".pdf"
    payload = pdf(code, payload_kib)
    attachment = request("enviar_anexo", attachments + "?fileName=" + filename, token=operator,
                         key=key("upload"), body=payload, expected=201)
    require((attachment["fileName"], attachment["sizeBytes"]) == (filename, len(payload)),
            f"{code}: resposta de upload inconsistente.")
    case.update(attachment_id=attachment["id"], attachment_bytes=len(payload),
                attachment_sha256=sha256(payload).hexdigest())
    request("submeter", path + "/submit", token=operator, key=key("submit"))
    approved = case["decision"] == "Approved"
    action = "approve" if approved else "reject"
    result = request("decidir", path + "/" + action, token=reviewer, key=key(action),
                     body=None if approved else {"reason": "Decisão sintética de carga"})
    require(result["status"] == case["decision"], f"{code}: decisão incorreta.")
    stored = request("baixar_anexo", f"{attachments}/{attachment['id']}/content", token=reviewer, raw=True)
    require(stored == payload, f"{code}: bytes do download divergentes.")
    detail = request("detalhar", path, token=auditor)
    require((detail["id"], detail["status"], detail["version"]) == (case["id"], case["decision"], 3),
            f"{code}: detalhe incorreto.")
    history = request("auditar_proposta", path + "/audit", token=auditor)
    require([item["action"] for item in history] == ["Created", "Submitted", case["decision"]],
            f"{code}: trilha de proposta incorreta.")


def mixed_traffic(lab, args, cases, tokens):
    tasks = list(cases.items())
    gate = Barrier(args.writers + args.readers + 1)
    done = Event()

    def writer(lane):
        gate.wait()
        for code, case in tasks[lane::args.writers]:
            if done.is_set():
                return
            workflow(lab.request, tokens, code, case, args.payload_kib)

    def reader(lane):
        statuses = ("", "&status=Draft", "&status=Submitted", "&status=Approved", "&status=Rejected")
        gate.wait()
        index = lane
        while not done.is_set():
            result = lab.request("listar", PROPOSALS + "?page=1&size=20" + statuses[index % len(statuses)],
                                 token=tokens["auditor"])
            require((result["page"], result["size"]) == (1, 20) and 0 <= len(result["items"]) <= 20,
                    "Página inválida.")
            index += 1

    with ThreadPoolExecutor(max_workers=args.writers + args.readers) as pool:
        writes = [pool.submit(writer, lane) for lane in range(args.writers)]
        reads = [pool.submit(reader, lane) for lane in range(args.readers)]
        start = time.perf_counter()
        gate.wait()
        try:
            for work in writes:
                work.result()
        finally:
            done.set()
        for work in reads:
            work.result()
    return time.perf_counter() - start


def verify_attachments(db, objects, cases):
    errors = []
    metadata = {row["id"]: row for row in db["metadata"]}
    audit = {}
    for event in db["audit"]:
        audit.setdefault(event["attachment_id"], []).append((event["action"], event["actor_role"]))
    inventory = {obj["Key"]: obj["Size"] for obj in objects}
    if (len(metadata), len(db["audit"]), len(inventory)) != (len(cases), len(cases) * 2, len(cases)):
        errors.append("Contagens de metadados, auditoria ou objetos divergentes.")
    for code, case in cases.items():
        attachment_id = case["attachment_id"]
        row = metadata.get(attachment_id, {})
        key = f"proposals/{case['id'].replace('-', '')}/{attachment_id.replace('-', '')}.pdf"
        if (row.get("proposal_id"), row.get("file_name"), row.get("size_bytes"), row.get("sha256")) != (
            case["id"], code + ".pdf", case["attachment_bytes"], "\\x" + case["attachment_sha256"],
        ) or not row.get("completed_at"):
            errors.append(f"{code}: metadados ou checksum divergentes.")
        if sorted(audit.get(attachment_id, [])) != [("Downloaded", "Reviewer"), ("Uploaded", "Operator")]:
            errors.append(f"{code}: auditoria do anexo divergente.")
        if inventory.get(key) != case["attachment_bytes"]:
            errors.append(f"{code}: objeto ausente ou com tamanho divergente.")
    return errors


def s3(lab, *args):
    return lab.compose("exec", "-T", "localstack", "awslocal",
                       "--endpoint-url=http://127.0.0.1:4566", "s3api", *args, capture=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--seed", type=int, default=2026)
    parser.add_argument("--proposals", type=int, default=120)
    parser.add_argument("--writers", type=int, default=8)
    parser.add_argument("--readers", type=int, default=8)
    parser.add_argument("--payload-kib", type=int, default=64)
    parser.add_argument("--port", type=int, default=16481)
    args = parser.parse_args()
    if not (0 <= args.seed < 2**32 and 2 <= args.proposals <= 500
            and 1 <= args.writers <= min(32, args.proposals) and 1 <= args.readers <= 32
            and 1 <= args.payload_kib <= 1024 and 1024 <= args.port <= 65535):
        parser.error("Parâmetros fora dos limites do laboratório.")

    lab = Laboratory(args.port, name="mixed", overlay="scripts/compose.mixed-load.yaml")
    lab.env.update(COTAFLOW_ATTACHMENTS_ENABLED="true", COTAFLOW_ATTACHMENTS_BUCKET=BUCKET,
                   COTAFLOW_ATTACHMENTS_REGION="us-east-1",
                   COTAFLOW_ATTACHMENTS_SERVICE_URL="http://localstack:4566/")
    cases = population(args.seed, args.proposals)
    report = {"parameters": vars(args), "started_utc": datetime.now(timezone.utc).isoformat(),
              "host": platform.platform(), "localstack": "4.14.0", "passed": False}
    output = ROOT / ".local" / f"{lab.project}.json"
    output.parent.mkdir(exist_ok=True)
    lab.credentials()
    started = False
    try:
        lab.compose("up", "--detach", "--wait", "--wait-timeout", "120", "localstack")
        s3(lab, "create-bucket", "--bucket", BUCKET, "--acl", "private")
        lab.compose("up", "--build", "--detach", "--wait", "--wait-timeout", "150", "api")
        health = lab.request("saude", "/health")
        require(health["storage"] == "postgres", "PostgreSQL obrigatório.")
        report.update(api=health["version"], postgres=lab.sql("SHOW server_version"))
        tokens = {
            role: lab.request("login", "/api/v1/auth/login",
                              body={"username": role, "password": password})["accessToken"]
            for role, password in lab.passwords.items()
        }
        lab.request("aquecimento", PROPOSALS, token=tokens["auditor"])
        lab.samples.clear()
        lab.statuses.clear()
        started = True
        seconds = mixed_traffic(lab, args, cases, tokens)
        require(lab.samples.get("listar"), "O cenário precisa registrar consultas concorrentes.")
        report["http_seconds"] = round(seconds, 3)
        report["requests_per_second"] = round(sum(lab.statuses.values()) / seconds, 2)

        start = time.perf_counter()
        expected = len(cases) * 3
        report["events_consumed_at_first_post_load_check"] = int(lab.sql(
            "SELECT count(*) FROM cotaflow.proposal_event_queue WHERE consumed_at IS NOT NULL"
        ))
        lab.wait_for_count("cotaflow.proposal_event_queue WHERE consumed_at IS NOT NULL",
                           expected, "Consumo da outbox")
        report["post_load_drain_ms"] = round((time.perf_counter() - start) * 1000, 2)
        delivery = json.loads(lab.sql(DELIVERY_TIMES))
        db = json.loads(lab.sql(SNAPSHOT))
        attachments = json.loads(lab.sql(ATTACHMENTS))
        objects = json.loads(s3(lab, "list-objects-v2", "--bucket", BUCKET)).get("Contents", [])
        report["outbox_ms"] = measurements({
            stage: [row[stage] for row in delivery] for stage in ("publish", "consume")
        })
        report["events_consumed_before_final_download"] = sum(row["before_final_download"] for row in delivery)
        report["counts"] = {name: len(rows) for name, rows in db.items()} | {
            "attachments": len(attachments["metadata"]), "attachment_audit": len(attachments["audit"]),
            "s3_objects": len(objects),
        }
        report["attachment_bytes"] = sum(case["attachment_bytes"] for case in cases.values())
        report["discrepancies"] = reconcile(db, cases) + verify_attachments(attachments, objects, cases)
        require(not report["discrepancies"], "A reconciliação encontrou divergências.")
        report["passed"] = True
    except Exception as error:
        report["error"] = str(error)
        raise
    finally:
        if started:
            report["http_statuses"] = lab.statuses
            report["http_latency_ms"] = measurements(lab.samples)
        try:
            lab.compose("down", "--volumes")
        finally:
            output.write_text(json.dumps(report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
            print(f"Relatório: {output}", flush=True)


if __name__ == "__main__":
    main()
