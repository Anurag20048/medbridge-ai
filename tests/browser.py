"""Run the browser acceptance scenario against disposable services."""
import os
import shutil
import subprocess
import tempfile
from pathlib import Path

import httpx

from test_workflows import ROOT, Instance, ehr, port, wait_for


with tempfile.TemporaryDirectory() as directory:
    app = Instance(Path(directory))
    frontend_port = port()
    base_url = f"http://127.0.0.1:{frontend_port}"
    api_target = f"http://127.0.0.1:{app.api_port}"
    try:
        import sys
        app.spawn([sys.executable, "-m", "uvicorn", "app:app", "--port", str(app.ai_port)], ROOT / "ai-service")
        wait_for(lambda: httpx.get(f"http://127.0.0.1:{app.ai_port}/health", trust_env=False).is_success)
        app.start()
        app.login()
        source = app.source("initial-demo-ehr")
        warmup = app.push(source, ehr("DEMO-SCREEN", "demo-registration"))
        app.state(warmup["id"], "Transformed")
        frontend = ROOT / "frontend"
        app.spawn(["node", "node_modules/vite/bin/vite.js", "--port", str(frontend_port)], frontend,
                  {**os.environ, "MEDBRIDGE_API_TARGET": api_target})
        wait_for(lambda: httpx.get(base_url, trust_env=False).is_success)
        npm = shutil.which("npx")
        subprocess.run([npm, "playwright", "test"], cwd=frontend, check=True, env={**os.environ,
                       "MEDBRIDGE_TEST_PASSWORD": app.secret, "MEDBRIDGE_BROWSER_URL": base_url})
    finally:
        app.clean()
