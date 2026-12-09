"""Benchmark end-to-end acceptance and transformation using fresh databases."""
import argparse
import json
import platform
import sqlite3
import tempfile
import time
from pathlib import Path

from test_workflows import Instance, ehr, wait_for


def run(count):
    with tempfile.TemporaryDirectory() as directory:
        app = Instance(Path(directory))
        try:
            app.start()
            app.login()
            source = app.source("benchmark-ehr")
            started = time.perf_counter()
            for index in range(count):
                app.push(source, ehr(f"BENCH-{index}", f"benchmark-{index}", birth=""))
            wait_for(lambda: (report := app.client.get("/reports/operations").json())["pending"] == 0, timeout=900)
            duration = time.perf_counter() - started
            report = app.client.get("/reports/operations").json()
            with sqlite3.connect(app.folder / "test.db") as database:
                resources = database.execute('SELECT COUNT(*) FROM Resources').fetchone()[0]
            assert resources == report["transformed"]
            return dict(sent=count, duration_seconds=duration, messages_per_second=count / duration,
                        p50_ms=report["p50"], p95_ms=report["p95"], p99_ms=report["p99"],
                        failures=report["failed"], patient_resources=resources,
                        duplicate_side_effects=max(0, resources - count))
        finally:
            app.clean()


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("counts", nargs="+", type=int, choices=[100, 1000, 10000, 100000])
    parser.add_argument("--out", type=Path)
    args = parser.parse_args()
    cpu = platform.processor()
    if Path("/proc/cpuinfo").exists():
        cpu = next(line.split(":")[1].strip() for line in Path("/proc/cpuinfo").read_text().splitlines()
                   if line.startswith("model name"))
    results = dict(environment=platform.platform(), cpu=cpu, database="SQLite WAL on local storage",
                   workload="Sequential REST ADT A04, one tenant and source, no candidate comparisons or external delivery",
                   workloads=[run(count) for count in args.counts])
    content = json.dumps(results, indent=2) + "\n"
    if args.out:
        args.out.write_text(content, encoding="utf-8")
    print(content)
