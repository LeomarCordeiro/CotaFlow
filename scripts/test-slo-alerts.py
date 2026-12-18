"""Exercise Grafana alert transitions and webhook delivery in a disposable Compose project."""

from base64 import b64encode
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
import json
from threading import Event
import time
from urllib.parse import urlencode
from urllib.request import ProxyHandler, Request, build_opener
from uuid import uuid4

from operations_lab import Laboratory, ROOT, require


BASE = "/api/v1/proposals"
RULES = {
    "CotaFlow · Latência HTTP": ("cotaflow:sli_http_slow:ratio2m", 0.05),
    "CotaFlow · Erros HTTP 5xx": ("cotaflow:sli_http_error:ratio2m", 0.05),
    "CotaFlow · Acúmulo da outbox": ("cotaflow:sli_outbox_oldest:seconds", 60),
}
HOLD_OUTBOX = """
CREATE FUNCTION cotaflow.hold_for_alert_test() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    NEW.available_at := statement_timestamp() + interval '10 minutes';
    RETURN NEW;
END;
$$;
CREATE TRIGGER hold_for_alert_test BEFORE INSERT ON cotaflow.proposal_outbox
FOR EACH ROW EXECUTE FUNCTION cotaflow.hold_for_alert_test();
"""
RELEASE_OUTBOX = """
DROP TRIGGER hold_for_alert_test ON cotaflow.proposal_outbox;
DROP FUNCTION cotaflow.hold_for_alert_test();
UPDATE cotaflow.proposal_outbox SET available_at = statement_timestamp()
WHERE published_at IS NULL AND dead_at IS NULL;
"""


def read_json(url, headers=None):
    opener = build_opener(ProxyHandler({}))
    with opener.open(Request(url, headers=headers or {}), timeout=5) as response:
        return json.load(response)


def observe(grafana, prometheus):
    result = {}
    for group in grafana()["data"]["groups"]:
        for rule in group["rules"]:
            name = rule["name"]
            if name in RULES:
                metric, _ = RULES[name]
                query = urlencode({"query": metric})
                series = prometheus(query)["data"]["result"]
                result[name] = {"state": rule["state"], "health": rule["health"],
                                "value": float(series[0]["value"][1]) if series else None}
    return result


def wait_for_alerts(observe_now, firing, timeout=170):
    deadline = time.monotonic() + timeout
    expected = "firing" if firing else "inactive"
    result = {}
    while time.monotonic() < deadline:
        try:
            result = observe_now()
        except OSError:
            time.sleep(3)
            continue
        if result.keys() == RULES.keys() and all(
            item["state"] == expected and item["health"] == "ok" and item["value"] is not None
            and (item["value"] > RULES[name][1] if firing else 0 <= item["value"] <= RULES[name][1])
            for name, item in result.items()
        ):
            print(f"Grafana {expected}: {result}", flush=True)
            return result
        time.sleep(3)
    raise RuntimeError(f"Grafana não atingiu o estado {expected}. Última observação: {result}")


def wait_for_notifications(lab, status, *, fired=None):
    deadline = time.monotonic() + 45
    receipts = {}
    while time.monotonic() < deadline:
        logs = lab.compose("logs", "--no-color", "--no-log-prefix", "alert-webhook", capture=True)
        for line in logs.splitlines():
            receipt = json.loads(line)
            name = receipt["alertname"]
            if name not in RULES or receipt["status"] != status:
                continue
            if fired is not None and (receipt["fingerprint"] != fired[name]["fingerprint"] or
                                      receipt["received_at"] <= fired[name]["received_at"]):
                continue
            receipts.setdefault(name, receipt)
        if receipts.keys() == RULES.keys():
            print(f"Webhook {status}: {', '.join(receipts)}", flush=True)
            return receipts
        time.sleep(2)
    missing = sorted(RULES.keys() - receipts.keys())
    raise RuntimeError(f"Notificações {status} ausentes no webhook: {missing}")


def exercise(lab, observe_now, report):
    token = lab.request("login", "/api/v1/auth/login",
                        body={"username": "operator", "password": lab.passwords["operator"]})["accessToken"]

    def send_traffic(stop, *, fault):
        while not stop.is_set():
            if fault:
                lab.request("timeout", BASE, body={"groupCode": "GRP-SLOW", "applicantCode": "SLO-SLOW"},
                            token=token, key=uuid4(), expected=504)
            else:
                lab.request("listagem", BASE, token=token)
            stop.wait(0.5)

    def verify_phase(firing):
        stop = Event()
        with ThreadPoolExecutor(max_workers=1) as worker:
            traffic = worker.submit(send_traffic, stop, fault=firing)
            try:
                return wait_for_alerts(observe_now, firing)
            finally:
                stop.set()
                traffic.result()

    report["baseline"] = verify_phase(False)
    lab.sql(HOLD_OUTBOX)
    proposal = lab.request("criar", BASE, body={"groupCode": "GRP-DEMO", "applicantCode": "SLO-BACKLOG"},
                           token=token, key=uuid4(), expected=201)
    lab.wait_for_count("cotaflow.proposal_outbox WHERE published_at IS NULL", 1, "Evento represado")
    report["firing"] = verify_phase(True)
    report["webhook"] = {"firing": wait_for_notifications(lab, "firing")}
    lab.sql(RELEASE_OUTBOX)
    lab.wait_for_count("cotaflow.proposal_event_inbox", 1, "Consumo após liberar a outbox")
    report["recovered"] = verify_phase(False)
    report["webhook"]["resolved"] = wait_for_notifications(lab, "resolved", fired=report["webhook"]["firing"])
    require(lab.request("detalhe", f"{BASE}/{proposal['id']}", token=token)["status"] == "Draft",
            "A proposta de laboratório precisa permanecer disponível.")


def main():
    lab = Laboratory(16483, name="slo", overlay="scripts/compose.slo-test.yaml")
    password = uuid4().hex
    lab.env.update(COTAFLOW_GRAFANA_PASSWORD=password, COTAFLOW_MONITOR_GRAFANA_PORT="16300",
                   COTAFLOW_MONITOR_PROMETHEUS_PORT="16909", COTAFLOW_MONITOR_OTLP_GRPC_PORT="16317",
                   COTAFLOW_MONITOR_OTLP_HTTP_PORT="16318", COTAFLOW_API_IMAGE="cotaflow-slo-api:local",
                   COTAFLOW_CATALOG_IMAGE="cotaflow-slo-catalog:local")
    auth = {"Authorization": "Basic " + b64encode(f"cotaflow:{password}".encode()).decode()}

    def observe_now():
        return observe(
            lambda: read_json("http://127.0.0.1:16300/api/prometheus/grafana/api/v1/rules", auth),
            lambda query: read_json("http://127.0.0.1:16909/api/v1/query?" + query),
        )

    output = ROOT / ".local" / f"{lab.project}.json"
    output.parent.mkdir(exist_ok=True)
    report = {"passed": False, "started_utc": datetime.now(timezone.utc).isoformat()}
    lab.credentials()
    try:
        lab.compose("up", "--build", "--detach", "--wait", "--wait-timeout", "180")
        exercise(lab, observe_now, report)
        report["passed"] = True
    except Exception as error:
        report["error"] = str(error)
        raise
    finally:
        try:
            lab.compose("down", "--volumes")
        finally:
            report["http_statuses"] = lab.statuses
            output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
            print(f"Relatório: {output}", flush=True)


if __name__ == "__main__":
    main()
