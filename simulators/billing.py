"""Create a synthetic payer, Coverage and Claim through the FHIR API."""
import argparse
from datetime import date
import getpass
from uuid import uuid4

import httpx


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("patient_id")
    parser.add_argument("--username", default="admin")
    parser.add_argument("--url", default="http://127.0.0.1:5080")
    arguments = parser.parse_args()
    with httpx.Client(base_url=arguments.url + "/api/v1", timeout=10,
                      headers={"X-MedBridge": "1"}, trust_env=False) as client:
        client.post("/auth/login", json={"name": arguments.username, "password": getpass.getpass()}).raise_for_status()
        print(submit_claim(client, arguments.patient_id))


def submit_claim(client: httpx.Client, patient_id: str) -> str:
    client.get(f"/fhir/Patient/{patient_id}").raise_for_status()
    def create(kind, **fields):
        result = client.post(f"/fhir/{kind}", json={"resourceType": kind, **fields},
                             headers={"Content-Type": "application/fhir+json"})
        result.raise_for_status()
        return {"reference": kind + "/" + result.json()["id"]}

    patient = {"reference": "Patient/" + patient_id}
    payer = create("Organization", name="Synthetic Payer")
    provider = create("Organization", name="Synthetic Provider")
    coverage = create("Coverage", status="active", beneficiary=patient, payor=[payer])
    claim = create("Claim", status="active", type={"coding": [{"code": "professional",
                  "system": "http://terminology.hl7.org/CodeSystem/claim-type"}]},
                  use="claim", patient=patient, provider=provider, created=date.today().isoformat(),
                  priority={"coding": [{"code": "normal",
                  "system": "http://terminology.hl7.org/CodeSystem/processpriority"}]},
                  identifier=[{"system": "urn:medbridge:billing", "value": uuid4().hex}],
                  insurer=payer, insurance=[{"sequence": 1, "focal": True, "coverage": coverage}])
    return claim["reference"]


if __name__ == "__main__":
    main()
