"""Run only against a new loopback-only library with the Windows manager's pinned runtime.

Docker creates a fresh, random Compose project for the test. There is no
parameter for connecting to an existing library and no Google credentials.
"""
import hashlib
import json
import os
import re
import secrets
import shutil
import subprocess
import tempfile
import time
import zipfile
from pathlib import Path


HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
DESKTOP = ROOT / "desktop"


def sha256(path):
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        while block := handle.read(1024 * 1024):
            digest.update(block)
    return digest.hexdigest()


def runtime(directory):
    text = (DESKTOP / "RuntimeUpdates.cs").read_text(encoding="utf-8-sig")
    pins = dict(re.findall(r'public const string (\w+)="([^"]+)"', text))
    image = pins["LatestImage"]
    expected = {pins["LatestImageId"], pins["LatestConfigImageId"]}
    query = ["docker", "image", "inspect", "--format", "{{.Id}}", image]
    installed = subprocess.run(query, capture_output=True, text=True)
    if installed.returncode:
        tag = pins["PackageUrl"].rstrip("/").rsplit("/", 1)[1]
        package = directory / pins["PackageFile"]
        subprocess.run(["gh", "release", "download", tag, "--repo", "miguelcoxcaballero/Inhouse-Photos",
                        "--pattern", package.name, "--dir", str(directory)], check=True)
        if sha256(package) != pins["PackageSha256"]:
            raise RuntimeError("Windows runtime checksum mismatch")
        archive = directory / pins["ArchiveFile"]
        with zipfile.ZipFile(package) as release, release.open(pins["ArchiveFile"]) as src, archive.open("xb") as target:
            shutil.copyfileobj(src, target, length=1024 * 1024)
        if sha256(archive) != pins["ArchiveSha256"]:
            raise RuntimeError("Server image checksum mismatch")
        subprocess.run(["docker", "load", "--input", str(archive)], check=True)
    if subprocess.check_output(query, text=True).strip() not in expected:
        raise RuntimeError("The installed image is not the pinned Inhouse runtime")
    print(f"Verified {image}", flush=True)
    return image


def services(image):
    source = (DESKTOP / "NewServer.cs").read_text(encoding="utf-8-sig")

    def pinned(name):
        result = re.search(r"image: (" + re.escape(name) + r"[^\s@]*@sha256:[0-9a-f]{64})\s", source)
        if not result:
            raise RuntimeError(f"Missing pinned image for {name}")
        return result[1]

    return {
        "services": {
            "database": {
                "image": pinned("ghcr.io/immich-app/postgres:"),
                "environment": {
                    "POSTGRES_USER": "postgres", "POSTGRES_DB": "immich",
                    "POSTGRES_PASSWORD": "${DB_PASSWORD}", "POSTGRES_INITDB_ARGS": "--data-checksums",
                },
                "shm_size": "128mb", "volumes": ["database:/var/lib/postgresql/data"],
                "healthcheck": {"test": ["CMD", "pg_isready", "-U", "postgres", "-d", "immich"],
                                "interval": "2s", "timeout": "3s", "retries": 60},
            },
            "redis": {"image": pinned("docker.io/valkey/valkey:")},
            "server": {
                "image": image, "platform": "linux/amd64", "pull_policy": "never",
                "environment": {"INHOUSE_STORAGE_SAVER_CONCURRENCY": "2", "TZ": "UTC", "DB_USERNAME": "postgres",
                                "DB_PASSWORD": "${DB_PASSWORD}", "DB_HOSTNAME": "database",
                                "DB_DATABASE_NAME": "immich", "REDIS_HOSTNAME": "redis"},
                "depends_on": {"database": {"condition": "service_healthy"}, "redis": {"condition": "service_started"}},
                "ports": ["127.0.0.1::2283"], "volumes": ["library:/data"],
                "healthcheck": {
                    "test": ["CMD", "node", "-e", "fetch('http://127.0.0.1:2283/api/server/ping')"
                             ".then(r=>process.exit(r.ok?0:1)).catch(()=>process.exit(1))"],
                    "interval": "4s", "timeout": "5s", "retries": 60,
                },
            },
        },
        "volumes": {"database": {}, "library": {}},
    }


def pull_dependencies(compose, directory, environment):
    # Public registries can briefly throttle a shared CI runner. Finish all
    # downloads before any database or library volume is created.
    for name in ("database", "redis"):
        for delay in (0, 4, 12, 30, 60):
            if delay:
                print(f"Retrying {name} download in {delay}s", flush=True)
                time.sleep(delay)
            result = subprocess.run([*compose, "pull", "--quiet", "--policy", "missing", name],
                                    cwd=directory, env=environment, timeout=180)
            if result.returncode == 0:
                break
        else:
            result.check_returncode()


def main():
    with tempfile.TemporaryDirectory(prefix="inhouse-import-") as folder:
        directory = Path(folder)
        image = runtime(directory)
        project = "inhouse-import-" + secrets.token_hex(12)
        spec = directory / "compose.json"
        spec.write_text(json.dumps(services(image)), encoding="utf-8")
        compose = ["docker", "compose", "--project-name", project, "--file", str(spec)]
        environment = {k: v for k, v in os.environ.items() if not k.startswith("COMPOSE_") and k != "GH_TOKEN"}
        environment["DB_PASSWORD"] = secrets.token_hex(32)
        pull_dependencies(compose, directory, environment)
        try:
            subprocess.run([*compose, "up", "--pull", "never", "-d", "--wait", "--wait-timeout", "300"],
                           cwd=directory, env=environment, check=True)
            host = subprocess.check_output([*compose, "port", "server", "2283"],
                                           cwd=directory, env=environment, text=True).strip()
            match = re.fullmatch(r"127\.0\.0\.1:([0-9]+)", host)
            if not match:
                raise RuntimeError("Expected a loopback-only ephemeral server")
            args = ["dotnet", "run", "--project", str(HERE / "Live.csproj"), "--", match[1],
                    str(DESKTOP / "Recuerdos.jpg"), str(ROOT / "portal" / "recuerdos.webp")]
            environment["INHOUSE_ISOLATED_IMPORT"] = "1"
            subprocess.run(args, cwd=ROOT, env=environment, timeout=300, check=True)
        finally:
            # Only the project just created above. No external volumes or mounts.
            subprocess.run([*compose, "down", "--volumes", "--timeout", "15"],
                           cwd=directory, env=environment, check=True)


if __name__ == "__main__":
    main()
