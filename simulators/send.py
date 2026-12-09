"""Send a bounded workload through the implemented HTTP interface."""
import argparse
import getpass

import httpx
from generate import appointment, ehr, laboratory


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("kind", choices=["ehr", "laboratory", "appointment"])
    parser.add_argument("source")
    parser.add_argument("--username", default="admin")
    parser.add_argument("--url", default="http://127.0.0.1:5080")
    parser.add_argument("--count", type=int, default=1, choices=[1, 100, 1000, 10000, 100000])
    parser.add_argument("--external", default="DEMO-001")
    parser.add_argument("--authority", default="demo-ehr")
    options = parser.parse_args()
    with httpx.Client(base_url=options.url + "/api/v1", headers={"X-MedBridge": "1"}, timeout=30, trust_env=False) as client:
        client.post("/auth/login", json={"name": options.username, "password": getpass.getpass()}).raise_for_status()
        for index in range(options.count):
            external = options.external if options.count == 1 or options.kind != "ehr" else f"{options.external}-{index}"
            factory = {"ehr": ehr, "laboratory": laboratory, "appointment": appointment}[options.kind]
            raw = factory(external) if options.kind == "ehr" else factory(external, options.authority)
            response = client.post("/hl7", json={"source": options.source, "raw": raw})
            response.raise_for_status()
        print(f"Durably accepted {options.count} synthetic messages.")


if __name__ == "__main__":
    main()
