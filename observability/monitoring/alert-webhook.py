"""Receive Grafana alert notifications on the monitoring stack's private network."""

from datetime import datetime, timezone
from http.server import BaseHTTPRequestHandler, HTTPServer
import json


class AlertWebhook(BaseHTTPRequestHandler):
    def setup(self):
        self.request.settimeout(5)
        super().setup()

    def do_GET(self):
        self.reply(204 if self.path == "/health" else 404)

    def do_POST(self):
        if self.path != "/grafana/alerts":
            self.reply(404)
            return
        if self.headers.get_content_type() != "application/json":
            self.reply(415)
            return
        try:
            length = int(self.headers.get("Content-Length", "0"))
            if not 0 < length <= 65536:
                self.reply(413)
                return
            payload = json.loads(self.rfile.read(length))
            alerts = payload["alerts"]
            if not isinstance(alerts, list) or not alerts:
                raise ValueError("Missing alerts")
            received_at = datetime.now(timezone.utc).isoformat()
            receipts = []
            for alert in alerts:
                name = alert["labels"]["alertname"]
                status = alert["status"]
                fingerprint = alert["fingerprint"]
                if status not in ("firing", "resolved") or not all(
                    isinstance(field, str) and field for field in (name, fingerprint)
                ):
                    raise ValueError("Invalid alert")
                receipts.append({"alertname": name, "status": status, "fingerprint": fingerprint,
                                 "received_at": received_at})
        except (KeyError, TypeError, ValueError):
            self.reply(400)
            return
        for receipt in receipts:
            print(json.dumps(receipt), flush=True)
        self.reply(204)

    def reply(self, status):
        self.send_response(status)
        self.end_headers()

    def log_message(self, format, *args):
        pass


if __name__ == "__main__":
    HTTPServer(("0.0.0.0", 8080), AlertWebhook).serve_forever()
