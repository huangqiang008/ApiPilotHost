"""Run the real SQL provider checks in disposable Windows instances, without reading appsettings."""
import argparse
import os
from pathlib import Path
import secrets
import socket
import subprocess
import tempfile
import time

ROOT = Path(__file__).resolve().parents[1]


def run(provider, installation, dll, legacy_mysql):
    with tempfile.TemporaryDirectory(prefix="tp-database-") as folder:
        work = Path(folder)
        data = work / "db"
        password = secrets.token_hex(24)
        env = dict(os.environ, TMP=folder, TEMP=folder, TESTPILOT_FIXTURE_PASSWORD=password)
        with socket.socket() as listener:
            listener.bind(("127.0.0.1", 0))
            port = str(listener.getsockname()[1])
        mysql = provider == "mysql"
        binary = installation.resolve() / "bin"
        secret = work / "bootstrap.txt"
        log = work / "server.log"
        flags = getattr(subprocess, "CREATE_NO_WINDOW", 0)

        def command(args, **options):
            return subprocess.run(args, cwd=work, env=env, creationflags=flags, timeout=90, **options)

        env.pop("TESTPILOT_FIXTURE_MYSQL_V5", None)
        if mysql:
            if legacy_mysql:
                legacy = work / "mysql-v5.sql"
                original = "b4bb7ce3b72593a7f1a5a1a6df2c764a12b26e69:docs/设计文档/09-附件存储表结构.sql"
                legacy.write_bytes(subprocess.check_output(["git", "show", original], cwd=ROOT))
                env["TESTPILOT_FIXTURE_MYSQL_V5"] = str(legacy)
            args = [binary / "mysqld.exe", "--no-defaults", f"--datadir={data}",
                    "--bind-address=127.0.0.1", f"--port={port}", "--mysqlx=OFF",
                    "--secure-file-priv=NULL", "--console"]
            command([*args, "--initialize-insecure"], check=True, stderr=subprocess.PIPE)
            secret.write_text(f"ALTER USER 'root'@'localhost' IDENTIFIED BY '{password}';\n", encoding="ascii")
            args.append(f"--init-file={secret}")
            env["MYSQL_PWD"] = password
            stop = [binary / "mysqladmin.exe", "--no-defaults", "-h127.0.0.1", "-P" + port, "-uroot", "shutdown"]
        else:
            secret.write_text(password + "\n", encoding="ascii")
            command([binary / "initdb.exe", "-D", data, "-U", "postgres", "--auth=scram-sha-256",
                     f"--pwfile={secret}", "--no-locale", "--encoding=UTF8"], check=True, stdout=subprocess.PIPE)
            args = [binary / "postgres.exe", "-D", data, "-h", "127.0.0.1", "-p", port]
            stop = [binary / "pg_ctl.exe", "-D", data, "-m", "fast", "-w", "stop"]

        with log.open("wb") as output:
            server = subprocess.Popen(args, cwd=work, env=env, creationflags=flags,
                                      stdout=output, stderr=subprocess.STDOUT)
            try:
                deadline = time.monotonic() + 45
                while time.monotonic() < deadline:
                    if server.poll() is not None:
                        raise RuntimeError(log.read_text(errors="replace")[-1000:])
                    try:
                        with socket.create_connection(("127.0.0.1", int(port)), timeout=0.2):
                            break
                    except OSError:
                        time.sleep(0.15)
                else:
                    raise TimeoutError(f"{provider} did not start")
                secret.unlink()
                result = subprocess.run(["dotnet", dll, "--database-upgrade", provider, port],
                                        cwd=ROOT, env=env, timeout=180, creationflags=flags,
                                        stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
                print(result.stdout.decode("utf-8", errors="replace").replace(password, "***"), flush=True)
                result.check_returncode()
            finally:
                if server.poll() is None:
                    try:
                        command(stop, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
                        server.wait(timeout=20)
                    finally:
                        if server.poll() is None:
                            server.kill()
                            server.wait()


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--mysql", type=Path, help="Extracted MySQL directory containing bin")
    parser.add_argument("--postgresql", type=Path, help="Extracted PostgreSQL directory containing bin")
    parser.add_argument("--legacy-mysql", action="store_true", help="Restore against the original v5 MySQL DDL in Git")
    parser.add_argument("--dll", required=True, type=Path, help="Built AiContract.dll")
    options = parser.parse_args()
    if not options.mysql and not options.postgresql:
        parser.error("Provide --mysql and/or --postgresql")
    for name in ("postgresql", "mysql"):
        if directory := getattr(options, name):
            run(name, directory, options.dll.resolve(strict=True), options.legacy_mysql)
