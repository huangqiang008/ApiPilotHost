"""Isolated HTTP/Coverlet smoke test. No database, background jobs or external traffic."""
import hashlib, json, os, shutil, socket, subprocess, tempfile, time, urllib.request
from pathlib import Path

root = Path(__file__).resolve().parents[1]
project = root / "tests/CoverageSample"
tool = root / "test-output/collector" / ("coverlet.exe" if os.name == "nt" else "coverlet")
out = Path(tempfile.mkdtemp(prefix="coverage-", dir=root / "test-output"))
original = out / "original"
def command(*args):
    return subprocess.check_output(args, text=True, encoding="utf8").strip()

def manifest():
    return {str(p): hashlib.sha256(p.read_bytes()).hexdigest()
            for p in [*project.glob("*.cs*"), *original.rglob("*")] if p.is_file()}

def save(path, data):
    path.write_text(json.dumps(data, indent=2, ensure_ascii=False), encoding="utf8")

def listener(port=0):
    s = socket.socket()
    s.bind(("127.0.0.1", port))
    s.listen()
    return s

def parse(file):
    methods = json.loads(file.read_text(encoding="utf-8-sig"))["CoverageSample.dll"][str(project / "Program.cs")]["Catalog"]
    def branch(name):
        data, = [m for k, m in methods.items() if "::"+name+"(" in k]
        points = data["Branches"]
        assert len(points) == 2 and len({(b["Offset"],b["Path"]) for b in points}) == 2
        assert all(b["Line"] > 0 for b in points)
        return sorted(b["Hits"] for b in points)
    assert branch("Uncalled") == [0,0]
    return branch("Query")

def run(name, inputs, port=0):
    work = out / name
    shutil.copytree(original, work)
    if name == "symbols":
        (work / "CoverageSample.pdb").unlink()
    assert (work / "CoverageSample.pdb").exists(), "missing PDB"
    with listener(port) as bound:
        port = bound.getsockname()[1]
    url = "http://127.0.0.1:"+str(port)
    def http(path, data=None):
        with urllib.request.urlopen(url+path, data=data, timeout=2) as r:
            return r.read()
    args = ["dotnet","CoverageSample.dll"]
    if name != "control":
        args = [tool, "CoverageSample.dll", "--include-test-assembly", "--include", "[CoverageSample]*",
                "--target","dotnet","--targetargs","CoverageSample.dll","-f","json","-o","raw.json"]
    start = time.perf_counter()
    with (work/"run.log").open("wb") as log:
        proc = subprocess.Popen(args,cwd=work,stdout=log,stderr=log,env={**os.environ,"ASPNETCORE_URLS":url})
        try:
            while True:
                assert proc.poll() is None and time.perf_counter()-start < 25, work
                try:
                    pid = int(json.loads(http("/ready")))
                    break
                except OSError:
                    time.sleep(.05)
            requests = time.perf_counter()
            actual = [json.loads(http("/query?library="+str(i)))["result"] for i in inputs]
            elapsed = (time.perf_counter()-requests)*1000
            assert actual == ["standard" if i==1 else "custom" for i in inputs]
            save(work/"responses.json",actual)
            if name == "forced":
                if os.name == "nt":
                    subprocess.run(["taskkill","/PID",str(proc.pid),"/T","/F"],check=True,stdout=log)
                else:
                    import signal
                    os.kill(pid,signal.SIGKILL)
            else:
                http("/stop",b"")
            code = proc.wait(15)
            assert not code and name != "forced", "forced/abnormal exit: "+str(code)
        finally:
            if proc.poll() is None:
                if os.name == "nt":
                    subprocess.run(["taskkill","/PID",str(proc.pid),"/T","/F"],stdout=log)
                else:
                    proc.kill()
                proc.wait()
            with socket.socket() as check:
                assert check.connect_ex(("127.0.0.1",port)) != 0
    return dict(port=port, results=actual, requestMs=elapsed, totalMs=(time.perf_counter()-start)*1000,
                hits=parse(work/"raw.json") if name != "control" else None)

print(out, flush=True)
command("dotnet","build",project,"-c","Debug","-o",original)
before = manifest()
save(out/"before.json",before)
summary = dict(sdk=command("dotnet","--version"), tool=command(tool,"--version"),
               build="Debug portable PDB", shutdown="POST /stop -> StopApplication")
for name,values in [("first",[1,1]),("second",[1,2]),("control",[1,2])]:
    summary[name] = run(name,values)
assert summary["first"]["hits"] == [0,2] and summary["second"]["hits"] == [1,1]
assert summary["control"]["results"] == summary["second"]["results"]
(out/"broken.json").write_text("{")
with listener() as taken:
    for name in ["occupied","symbols","forced","broken"]:
        try:
            if name == "broken":
                parse(out/"broken.json")
            else:
                run(name,[1],taken.getsockname()[1] if name=="occupied" else 0)
        except (AssertionError,OSError,json.JSONDecodeError) as e:
            assert {"occupied": isinstance(e,OSError), "symbols": "missing PDB" in str(e),
                    "forced":"forced/abnormal exit" in str(e), "broken":isinstance(e,json.JSONDecodeError)}[name]
            summary[name] = dict(status="incomplete",error=str(e))
        else:
            raise AssertionError(name)
with listener() as selected:
    url = "http://127.0.0.1:"+str(selected.getsockname()[1])
profile = out / "profile.json"
save(profile,dict(projectId="local",environmentId="sample",baseUrl=url,directory=str(original),
    entry="CoverageSample.dll",modules=["CoverageSample.dll"],tool=str(tool),sourceRoot=str(project),
    sourceRevision=before[str(project/"Program.cs")],dataBaseline="no-database",readyPath="/ready",stopPath="/stop",
    isolatedDatabase=True,isolatedStorage=True,backgroundJobsDisabled=True,externalServicesIsolated=True))
subprocess.run(["dotnet","run","--project",root/"tests/AiContract","--no-restore","--","--coverage-batch",profile],check=True)
def covered(n):
    result = json.loads((out/f"batch-{n}.json").read_text(encoding="utf8"))
    return result["batch"]["coverage"]["build"]["fingerprint"], {
        b["id"]:b["hits"] for line in result["details"]["lines"] for b in line["branches"]}
first,a = covered(1)
second,b = covered(2)
assert first == second and set(a) == set(b)
summary["comparison"] = dict(added=[k for k in b if b[k] and not a[k]], lost=[k for k in a if a[k] and not b[k]],
                             missing=[k for k in b if not b[k] and not a[k]])
assert len(summary["comparison"]["added"]) == 1
save(out/"after.json",manifest())
assert manifest() == before
summary["unchanged"] = True
save(out/"summary.json",summary)
print(summary)
