"""Check that instrumented work reaches an OTLP HTTP receiver."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from threading import Thread

from test_workflows import Instance, ehr, wait_for


def test_otlp_exports_request_and_worker_metrics(tmp_path, monkeypatch):
    monkeypatch.delenv("MEDBRIDGE_TEST_POSTGRES", raising=False)
    received = []

    class Collector(BaseHTTPRequestHandler):
        def do_POST(self):
            received.append((self.path, self.rfile.read(int(self.headers["Content-Length"]))))
            self.send_response(200)
            self.send_header("Content-Type", "application/x-protobuf")
            self.send_header("Content-Length", "0")
            self.end_headers()

    receiver = ThreadingHTTPServer(("127.0.0.1", 0), Collector)
    worker = Thread(target=receiver.serve_forever, daemon=True)
    worker.start()
    app = Instance(tmp_path)
    app.env.update(
        OTEL_EXPORTER_OTLP_ENDPOINT=f"http://127.0.0.1:{receiver.server_port}",
        OTEL_EXPORTER_OTLP_PROTOCOL="http/protobuf",
        OTEL_METRIC_EXPORT_INTERVAL="700",
        OTEL_BSP_SCHEDULE_DELAY="700",
        OTEL_TRACES_SAMPLER="always_on",
    )
    try:
        app.start()
        app.login()
        origin = app.source("metrics-ehr")
        message = app.push(origin, ehr("OTLP-CHECK"))
        app.state(message["id"], "Transformed")
        wait_for(lambda: any(path == "/v1/metrics" and b"medbridge.message.outcomes" in data
                             for path, data in received))
        wait_for(lambda: any(path == "/v1/traces" and b"medbridge-api" in data
                             for path, data in received))
    finally:
        app.clean()
        receiver.shutdown()
        worker.join()
        receiver.server_close()
