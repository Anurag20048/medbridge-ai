"""Live acceptance tests. Each run owns separate services and a temporary database."""
import os
import secrets
import socket
import sqlite3
import subprocess
import sys
import time
from pathlib import Path

import httpx
import pytest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "simulators"))
from generate import appointment, ehr, laboratory


def port():
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        return listener.getsockname()[1]


def wait_for(function, timeout=25):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        try:
            result = function()
            if result:
                return result
        except (httpx.TransportError, OSError):
            pass
        time.sleep(0.12)
    raise AssertionError("Timed out waiting for expected service or message state")


class Instance:
    def __init__(self, tmp_path):
        self.folder = tmp_path
        self.secret = secrets.token_urlsafe(24)
        self.api_port, self.ai_port, self.mllp_port = port(), port(), port()
        self.env = {**os.environ, "ConnectionStrings__Store": f"Data Source={tmp_path / 'test.db'};Default Timeout=10",
                    "MEDBRIDGE_ADMIN_PASSWORD": self.secret, "MatcherUrl": f"http://127.0.0.1:{self.ai_port}/",
                    "ASPNETCORE_URLS": f"http://127.0.0.1:{self.api_port}",
                    "Logging__LogLevel__Default": "Warning"}
        postgres = os.environ.get("MEDBRIDGE_TEST_POSTGRES")
        if postgres:
            self.env.update(DatabaseProvider="PostgreSQL", ConnectionStrings__Store=postgres)
        self.dotnet = os.environ.get("MEDBRIDGE_DOTNET", "dotnet")
        self.dll = ROOT / "backend/MedBridge.Api/bin/Debug/net10.0/MedBridge.Api.dll"
        self.active = []
        self.client = self.account()

    def account(self):
        return httpx.Client(base_url=f"http://127.0.0.1:{self.api_port}/api/v1", headers={"X-MedBridge": "1"}, trust_env=False)

    def spawn(self, args, cwd, env=None):
        with (self.folder / "services.log").open("a") as log:
            process = subprocess.Popen(args, cwd=cwd, env=env, stdout=log, stderr=log)
        self.active.append(process)
        return process

    def start(self, mllp_source=None):
        env = dict(self.env)
        if mllp_source:
            env.update(MLLP_SOURCE=mllp_source, MLLP_PORT=str(self.mllp_port))
        self.backend = self.spawn([self.dotnet, str(self.dll)], self.folder, env)
        wait_for(lambda: httpx.get(f"http://127.0.0.1:{self.api_port}/health/ready", trust_env=False).is_success)

    def stop_backend(self):
        self.backend.kill()
        self.backend.wait(timeout=10)

    def bootstrap_tenant(self):
        subprocess.run([self.dotnet, str(self.dll), "--add-tenant"], cwd=self.folder, check=True,
                       env={**self.env, "MEDBRIDGE_ADMIN_NAME": "other-admin", "MEDBRIDGE_ORG": "other-tenant"})

    def login(self, account=None, username="admin"):
        account = account or self.client
        assert account.post("/auth/login", json={"name": username, "password": self.secret}).status_code == 200
        return account

    def source(self, name, kind="EHR", user=None):
        response = (user or self.client).post("/integrations", json={"name": name, "kind": kind})
        assert response.status_code == 201, response.text
        return response.json()["id"]

    def push(self, source, raw, client=None, code=202):
        response = (client or self.client).post("/hl7", json={"source": source, "raw": raw})
        assert response.status_code == code, response.text
        return response.json()

    def state(self, message_id, state):
        def fetch():
            response = self.client.get("/messages/" + message_id)
            if response.is_success and response.json()["message"]["state"] == state:
                return response.json()
        return wait_for(fetch)

    def clean(self):
        self.client.close()
        for process in reversed(self.active):
            if process.poll() is None:
                process.terminate()
                try:
                    process.wait(timeout=8)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait()


@pytest.fixture(scope="module")
def instance(tmp_path_factory):
    workspace = tmp_path_factory.mktemp("medbridge")
    app = Instance(workspace)
    ai = ROOT / "ai-service"
    try:
        app.spawn([sys.executable, "-m", "uvicorn", "app:app", "--port", str(app.ai_port)], ai)
        wait_for(lambda: httpx.get(f"http://127.0.0.1:{app.ai_port}/health", trust_env=False).is_success)
        app.start()
        app.login()
        yield app
    finally:
        app.clean()


def test_registration_mpi_and_lab(instance):
    app = instance
    for username, role in [("engineer", "Engineer"), ("reviewer", "Analyst"), ("operator", "Operations")]:
        assert app.client.post("/users", json={"name": username, "password": app.secret, "role": role}).status_code == 201
    with app.account() as account, app.account() as reviewer, app.account() as operator:
        app.login(account, "engineer")
        app.login(reviewer, "reviewer")
        app.login(operator, "operator")
        assert account.get("/users").status_code == 403
        assert account.get("/quality/patients").status_code == 403
        assert operator.get("/mpi").status_code == 403
        origin = app.source("synthetic-ehr", user=account)
        second = app.source("secondary-ehr", user=account)
        lab = app.source("synthetic-lab", "Laboratory", account)
        booking = app.source("synthetic-booking", "Appointment", account)
        raw = ehr("PT-001", "registration-1")
        first = app.push(origin, raw, account)
        assert "MSA|AA|registration-1" in first["ack"]
        app.state(first["id"], "Transformed")
        assert app.push(origin, raw, account, 200)["duplicate"]
        app.push(origin, ehr("PT-002", "registration-1"), account, 409)
        app.state(app.push(second, ehr("SECOND-001", given="Zorah"), account)["id"], "Transformed")
        page = reviewer.get("/reconciliation").json()
        assert len(page) == 1 and page[0]["score"] >= 0.65
        case = page[0]["id"]
        assert reviewer.post(f"/reconciliation/{case}/approve", json={}).status_code == 204
        assert reviewer.post(f"/reconciliation/{case}/unmerge", json={}).status_code == 204
        assert all(row["linkedTo"] is None for row in reviewer.get("/mpi").json())
        assert reviewer.get("/quality/patients").json()["completeness"] == 1.0
        outcome = app.push(lab, laboratory("PT-001", "synthetic-ehr"), account)
        app.state(outcome["id"], "Transformed")
        app.state(app.push(booking, appointment("PT-001", "synthetic-ehr"), account)["id"], "Transformed")
        resources = account.get("/fhir").json()
        assert len(resources) == 5
        patient = next(row for row in reviewer.get("/mpi").json() if row["external"] == "PT-001")
        observation = next(row for row in resources if row["type"] == "Observation")
        detail = account.get(f"/fhir/Observation/{observation['id']}").json()
        assert detail["subject"]["reference"] == "Patient/" + patient["id"]
        assert detail["valueQuantity"]["value"] == 94
        assert account.post(f"/messages/{outcome['id']}/replay", json={}).status_code == 202
        assert any(row["state"] == "Replayed" for row in app.state(outcome["id"], "Transformed")["attempts"])
        assert account.get("/fhir").json() == resources
        assert operator.get("/reports/operations").json()["transformed"] == 4


def test_error_paths_and_reports(instance):
    app = instance
    origin = app.source("error-ehr")
    note = app.push(origin, "not an HL7 segment", code=422)
    assert "MSA|AE|" in note["ack"]
    app.state(note["id"], "Dead-lettered")
    lab = app.source("error-lab", "Laboratory")
    failure = app.push(lab, laboratory("MISSING", "error-ehr"))
    detail = app.state(failure["id"], "Dead-lettered")
    assert [row["state"] for row in detail["attempts"]].count("Retry scheduled") == 3
    assert app.client.post(f"/messages/{note['id']}/replay", json={}).status_code == 409
    report = app.client.get("/reports/operations").json()
    csv = app.client.get("/reports/operations.csv").text
    assert len(csv.splitlines()) == report["total"] + 1
    assert app.client.get("/audit/integrity").json()["valid"]


def test_mllp_restart_and_organization_isolation(instance):
    app = instance
    origin = app.source("mllp-ehr")
    app.stop_backend()
    app.bootstrap_tenant()
    app.start(origin)
    app.login()
    with socket.create_connection(("127.0.0.1", app.mllp_port), timeout=10) as connection:
        connection.sendall(b"\x0b" + ehr("MLLP01", "mllp-demo").encode() + b"\x1c\r")
        response = b""
        while not response.endswith(b"\x1c\r"):
            chunk = connection.recv(1024)
            assert chunk
            response += chunk
        assert b"MSA|AA|mllp-demo" in response
    message = app.client.get("/messages?search=mllp-demo").json()["rows"][0]
    app.stop_backend()
    app.start()
    app.login()
    app.state(message["id"], "Transformed")
    with app.account() as other:
        app.login(other, "other-admin")
        assert other.get("/messages/" + message["id"]).status_code == 404
        assert other.get("/fhir").json() == []
        assert any("denied" in entry["action"] for entry in other.get("/audit").json())
    assert httpx.post(f"http://127.0.0.1:{app.api_port}/api/v1/auth/login", json={}, trust_env=False).status_code == 403


@pytest.mark.skipif(bool(os.environ.get("MEDBRIDGE_TEST_POSTGRES")), reason="Covers the SQLite on-disk retry state.")
def test_roll_back_inflight_work(instance):
    app = instance
    lab = app.source("restart-lab", "Laboratory")
    job = app.push(lab, laboratory("RESTART", "restart-ehr"))
    app.state(job["id"], "Retry scheduled")
    app.stop_backend()
    with sqlite3.connect(app.folder / "test.db") as database:
        row = database.execute("SELECT State FROM Messages WHERE Id = ?", (job["id"],)).fetchone()
        assert row == ("Retry scheduled",)
    app.start()
    app.login()
    assert app.state(job["id"], "Dead-lettered")["message"]["tries"] == 4


def test_destination_retry_and_outbox_idempotency(instance):
    from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
    from threading import Thread

    app = instance
    admitted = {}
    destination_port = port()

    class Destination(BaseHTTPRequestHandler):
        def do_POST(self):
            key = self.headers["Idempotency-Key"]
            admitted.setdefault(key, self.rfile.read(int(self.headers["Content-Length"])))
            self.send_response(200)
            self.end_headers()

    app.stop_backend()
    app.env.update(DeliveryUrl=f"http://127.0.0.1:{destination_port}/deliver", DeliveryOrg="synthetic-demo")
    app.start()
    app.login()
    try:
        source = app.source("delivery-ehr")
        message = app.push(source, ehr("OUTBOUND-001"))["id"]
        def has_state(state, minimum_tries=0):
            data = app.client.get("/messages/" + message).json().get("delivery") or {}
            return data.get("state") == state and data.get("tries", 0) >= minimum_tries

        wait_for(lambda: has_state("Pending", 1))
        receiver = ThreadingHTTPServer(("127.0.0.1", destination_port), Destination)
        thread = Thread(target=receiver.serve_forever, daemon=True)
        thread.start()
        try:
            wait_for(lambda: has_state("Delivered", 2))
            assert list(admitted) == [message]
            assert b'"resourceType":"Patient"' in admitted[message]
            assert app.client.post(f"/messages/{message}/replay", json={}).status_code == 202
            assert app.state(message, "Transformed")["delivery"]["state"] == "Delivered"
            assert len(admitted) == 1
        finally:
            receiver.shutdown()
            receiver.server_close()
            thread.join()
    finally:
        app.env.pop("DeliveryUrl")
        app.env.pop("DeliveryOrg")


def test_fhir_search_version_and_delete(instance):
    app = instance
    headers = {"X-MedBridge": "1", "Content-Type": "application/fhir+json"}
    bad = app.client.post("/fhir/Patient", headers=headers, json={"resourceType": "Patient", "birthDate": "bad"})
    assert bad.status_code == 400 and bad.json()["resourceType"] == "OperationOutcome"
    patient = {"resourceType": "Patient", "identifier": [{"system": "urn:medbridge:test", "value": "FHIR-001"}],
               "name": [{"family": "Demo"}]}
    created = app.client.post("/fhir/Patient", headers=headers, json=patient)
    assert created.status_code == 201, created.text
    path = "/fhir/Patient/" + created.json()["id"]
    assert app.client.get("/fhir/Patient", params={"identifier": "urn:medbridge:test|FHIR-001"}).json()["total"] == 1
    patient.update(id=created.json()["id"], active=True)
    assert app.client.put(path, headers=headers, json=patient).status_code == 412
    updated = app.client.put(path, headers={**headers, "If-Match": created.headers["ETag"]}, json=patient)
    assert updated.status_code == 200, updated.text
    assert app.client.get(path + "/_history/1").json()["meta"]["versionId"] == "1"
    assert app.client.delete(path, headers={**headers, "If-Match": updated.headers["ETag"]}).status_code == 204
    assert app.client.get(path).status_code == 410
    assert len(app.client.get(path + "/_history").json()["entry"]) == 3
    assert app.client.get("/fhir/metadata").json()["fhirVersion"] == "4.0.1"


@pytest.mark.skipif(bool(os.environ.get("MEDBRIDGE_TEST_POSTGRES")), reason="Covers SQLite snapshot and restore.")
def test_verified_snapshot_and_restore(instance, tmp_path):
    sys.path.insert(0, str(ROOT / "scripts"))
    from backup import copy_database
    source = instance.source("backup-ehr")
    instance.state(instance.push(source, ehr("BACKUP"))["id"], "Transformed")
    snapshot = tmp_path / "snapshot.db"
    restored = tmp_path / "restored.db"
    copy_database(instance.folder / "test.db", snapshot)
    copy_database(snapshot, restored)
    with sqlite3.connect(restored) as database:
        assert database.execute("PRAGMA integrity_check").fetchone() == ("ok",)
        assert database.execute("SELECT COUNT(*) FROM Accounts").fetchone()[0] >= 1
        assert database.execute("SELECT COUNT(*) FROM Messages").fetchone()[0] >= 1


def test_billing_simulator(instance):
    from billing import submit_claim
    source = instance.source("billing-ehr")
    instance.state(instance.push(source, ehr("BILLING"))["id"], "Transformed")
    patient = next(row["id"] for row in instance.client.get("/mpi?search=BILLING").json()
                   if row["external"] == "BILLING")
    reference = submit_claim(instance.client, patient)
    claim = instance.client.get("/fhir/" + reference)
    assert claim.status_code == 200
    assert claim.json()["patient"]["reference"] == "Patient/" + patient
    coverage = instance.client.get("/fhir/" + claim.json()["insurance"][0]["coverage"]["reference"])
    assert coverage.json()["beneficiary"]["reference"] == "Patient/" + patient


def test_atomic_fhir_transaction_and_local_reference_rewrite(instance):
    from uuid import uuid4

    app = instance
    patient_alias = "urn:uuid:" + str(uuid4())
    observation = {
        "resource": {
            "resourceType": "Observation",
            "status": "final",
            "code": {"text": "Synthetic measurement"},
            "subject": {"reference": patient_alias},
        },
        "request": {"method": "POST", "url": "Observation"},
    }
    patient = {
        "fullUrl": patient_alias,
        "resource": {"resourceType": "Patient", "identifier": [{"value": "BUNDLE-TEST-001"}]},
        "request": {"method": "POST", "url": "Patient"},
    }
    bundle = {"resourceType": "Bundle", "type": "transaction", "entry": [patient, observation]}
    headers = {"X-MedBridge": "1", "Content-Type": "application/fhir+json"}
    observation["resource"]["subject"]["reference"] = "Patient/missing"
    failed = app.client.post("/fhir", json=bundle, headers=headers)
    assert failed.status_code == 400, failed.text
    assert app.client.get("/fhir/Patient?identifier=BUNDLE-TEST-001").json()["total"] == 0
    observation["resource"]["subject"]["reference"] = patient_alias
    success = app.client.post("/fhir", json=bundle, headers=headers)
    assert success.status_code == 200, success.text
    results = success.json()
    assert results["type"] == "transaction-response"
    patient_link, observation_link = [entry["response"]["location"].split("/_history/")[0] for entry in results["entry"]]
    assert app.client.get("/fhir/" + observation_link).json()["subject"]["reference"] == patient_link
