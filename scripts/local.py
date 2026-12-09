"""Run or stop the three local services using a per-launch stop marker."""
import argparse
import os
import secrets
import subprocess
import sys
import time
import urllib.request
import webbrowser
from contextlib import ExitStack
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SESSION = ROOT / ".local-run"
OPENER = urllib.request.build_opener(urllib.request.ProxyHandler({}))


def start():
    with SESSION.open("x", encoding="ascii") as marker:
        token = secrets.token_hex(16)
        marker.write(token)
    stop = ROOT / (".stop-" + token)
    services = []
    commands = [
        ("matcher", [sys.executable, "-m", "uvicorn", "app:app", "--port", "8010"], ROOT / "ai-service", "http://127.0.0.1:8010/health"),
        ("backend", ["dotnet", "bin/Debug/net10.0/MedBridge.Api.dll", "--urls", "http://127.0.0.1:5080"], ROOT / "backend/MedBridge.Api", "http://127.0.0.1:5080/health/ready"),
        ("frontend", ["node", "node_modules/vite/bin/vite.js", "--host", "127.0.0.1"], ROOT / "frontend", "http://127.0.0.1:5173/"),
    ]
    logs = ROOT / ".service-logs"
    logs.mkdir(exist_ok=True)
    try:
        with ExitStack() as files:
            for name, command, cwd, health in commands:
                output = files.enter_context((logs / f"{name}.log").open("w", encoding="utf-8"))
                process = subprocess.Popen(command, cwd=cwd, stdout=output, stderr=output,
                                           creationflags=subprocess.CREATE_NEW_PROCESS_GROUP if os.name == "nt" else 0)
                services.append(process)
                deadline = time.monotonic() + 25
                while time.monotonic() < deadline:
                    if process.poll() is not None:
                        raise RuntimeError(f"{name} exited. See {output.name}.")
                    try:
                        with OPENER.open(health, timeout=1) as response:
                            if response.status == 200:
                                break
                    except OSError:
                        time.sleep(0.25)
                else:
                    raise RuntimeError(f"{name} failed its health check. See {output.name}.")
                print(f"{name}: ready ({health})", flush=True)
            print("OpenAPI after sign-in: http://127.0.0.1:5173/openapi/v1.json", flush=True)
            print("Keep this window open. Use stop_windows.bat or Ctrl+C to shut down.", flush=True)
            webbrowser.open("http://127.0.0.1:5173/")
            while not stop.exists():
                if any(process.poll() is not None for process in services):
                    raise RuntimeError("A MedBridge process exited. Check .service-logs.")
                time.sleep(0.4)
    except KeyboardInterrupt:
        pass
    finally:
        import signal
        sent = signal.CTRL_BREAK_EVENT if os.name == "nt" else signal.SIGTERM
        for process in reversed(services):
            if process.poll() is None:
                try:
                    process.send_signal(sent)
                    process.wait(timeout=6)
                except (OSError, subprocess.TimeoutExpired):
                    process.kill()
                    process.wait()
        stop.unlink(missing_ok=True)
        SESSION.unlink(missing_ok=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("command", choices=["start", "stop"])
    if parser.parse_args().command == "start":
        start()
    elif SESSION.exists():
        token = SESSION.read_text(encoding="ascii").strip()
        if len(token) != 32 or any(character not in "0123456789abcdef" for character in token):
            raise SystemExit("The current run marker is invalid.")
        (ROOT / (".stop-" + token)).touch()
    else:
        print("MedBridge is stopped.")
