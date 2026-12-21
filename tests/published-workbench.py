"""Run a copied release outside the checkout with isolated data and loopback only."""
import json
from http.cookiejar import CookieJar
from urllib.request import build_opener, HTTPCookieProcessor

import os
from pathlib import Path
import re
import shutil
import socket
import subprocess
import sys
import tempfile
import time
from urllib.error import HTTPError, URLError
from urllib.request import Request


client = build_opener(HTTPCookieProcessor(CookieJar()))

def call(path, data=None, method=None, expected=200):
    request = Request(origin + path, method=method, headers={"Content-Type": "application/json"},
                      data=None if data is None else json.dumps(data).encode())
    try:
        response = client.open(request, timeout=15)
    except HTTPError as error:
        response = error
    with response:
        assert response.status == expected, (path, response.status, expected)
        body = response.read()
        if body and response.headers.get_content_type() == "application/json":
            return json.loads(body)
        return body


def rpc(method):
    return call("/api/testpilot/mcp", {"jsonrpc": "2.0", "id": 1, "method": method})


with tempfile.TemporaryDirectory(prefix="testpilot-publish-") as temp:
    root = Path(temp).resolve()
    source = Path(sys.argv[1]).resolve()
    assert (source / "TestPilot.Api.dll").is_file()
    assert not (source / "data").exists(), "Use a clean publish directory"
    app = shutil.copytree(source, root / "TestPilot")
    assert (app / "tools/TestPilot.Export/TestPilot.Export.dll").is_file()
    assert (app / "wwwroot/.vite/manifest.json").is_file()
    for filename in ("Dockerfile", ".dockerignore", "compose.yaml", ".env.example",
                     "Install-TestPilotService.ps1", "Install-TestPilotService.cmd", "Check-TestPilotService.ps1",
                     "Use-TestPilotLocalData.cmd", "Check-TestPilotService.cmd", "Microsoft.Extensions.Hosting.WindowsServices.dll"):
        assert (app / filename).is_file(), filename
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        port = listener.getsockname()[1]
    origin = f"http://127.0.0.1:{port}"
    env = {k: v for k, v in os.environ.items() if not k.lower().startswith(("database__", "connectionstrings__"))}
    env.update(TESTPILOT_DATA_DIR=str(root / "state"), TESTPILOT_ACCESS_PASSWORD="test-only-password",
               DOTNET_ENVIRONMENT="Production", PublishedUrl="")
    launch = ["dotnet", "TestPilot.Api.dll"]
    if os.name == "nt":
        runtime = json.loads((app / "TestPilot.Api.runtimeconfig.json").read_text("utf-8-sig"))
        if runtime["runtimeOptions"].get("includedFrameworks"):
            launch = [str(app / "TestPilot.Api.exe")]
        def preflight(folder, program_data, expected=0):
            check = subprocess.run(["cmd.exe", "/d", "/c", "Install-TestPilotService.cmd", "-WhatIf"],
                                   cwd=folder, env=dict(env, PROGRAMDATA=str(program_data)),
                                   capture_output=True, timeout=30)
            assert check.returncode == expected, (folder, check.stdout, check.stderr)
            if not expected:
                assert Path(launch[-1]).name.encode() in check.stdout, check.stdout
                assert check.stdout.count(b"Writable directory:") == 2
                for subfolder in ("data", "logs"):
                    assert ("Writable directory: " + str(folder / subfolder)).encode("mbcs") in check.stdout, check.stdout
            return check.stdout

        # Simulate both separate and shared layouts without modifying machine-wide ProgramData.
        preflight(app, root / "ProgramData")
        preflight(app, root)
        assert not (app / "data").exists() and not (app / "logs").exists()
        base = root / "ProgramData"
        for folder in (base, base / "TestPilot/data", base / "TestPilot/logs/app"):
            folder.mkdir(parents=True, exist_ok=True)
            for file in ("Install-TestPilotService.cmd", "Install-TestPilotService.ps1"):
                shutil.copyfile(app / file, folder / file)
            reason = b"dedicated folder" if folder == base else b"inside writable folder"
            assert reason in preflight(folder, base, 1)
    command = launch + ["--ListenAddress", "127.0.0.1", "--Port", str(port),
               "--Database:Provider", "Sqlite", "--Database:ConnectionString=", "--Database:AutoCreateTables", "true"]
    local_env = {k: v for k, v in env.items() if k.upper() not in {"TESTPILOT_DATA_DIR", "APIVERIFY_DATA_DIR"}}
    subprocess.run(command + ["--init-database"], cwd=app, env=local_env, check=True)
    assert (app / "data/apiverify.db").is_file()
    (app / "data").rename(root / "default-data")
    subprocess.run(command + ["--init-database"], cwd=app, env=env, check=True)
    host = subprocess.Popen(command, cwd=app, env=env)
    try:
        for _ in range(120):
            try:
                page = call("/").decode()
                break
            except URLError:
                if host.poll() is not None:
                    raise RuntimeError("Published API exited during startup")
                time.sleep(.1)
        else:
            raise TimeoutError("Published API did not start")
        assert "/js/login.js" in page
        call("/api/testpilot/workspace", expected=401)
        call("/access/login", {"username": "admin", "password": env["TESTPILOT_ACCESS_PASSWORD"]})
        page = call("/").decode()
        assert "/js/app.js" in page
        for html in (page, call("/login.html").decode()):
            for asset in re.findall(r'(?:src|href)="(/[^"]+)"', html):
                assert call(asset)
        workspace = call("/api/testpilot/workspace")
        assert workspace["projectId"] == call("/api/apiverify/workspace")["projectId"]
        assert workspace["environments"] and workspace["apis"] == []
        assert call("/api/testpilot/projects", {"name": " "}, expected=400)["error"]
        assert call("/api/testpilot/projects/" + workspace["projectId"], method="DELETE", expected=409)["error"]
        call("/api/testpilot/mcp/config", {"enabled": True, "baseUrl": origin}, "PUT")
        assert rpc("initialize")["result"]["serverInfo"]["name"] == "testpilot"
        assert len(rpc("tools/list")["result"]["tools"]) == 9
        assert (root / "state/data/apiverify.db").is_file()
        call("/api/testpilot/mcp", {"jsonrpc": "2.0", "method": "notifications/initialized"}, expected=202)
        assert not (app / "data").exists()
        print("PASS: standalone release, SQLite, Vue assets, compatibility routes, errors and MCP.")
    finally:
        host.terminate()
        host.wait(timeout=10)
