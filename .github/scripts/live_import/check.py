"""Run only against a new loopback-only library with the Windows manager's pinned runtime.

Docker creates a fresh, random Compose project for the test. There is no
parameter for connecting to an existing library and no Google credentials.
Pass --batch to also test a multi-page album and a video (requires FFmpeg).
"""
import argparse
import base64
import hashlib
import json
import os
import re
import secrets
import shutil
import subprocess
import tempfile
import time
import xml.etree.ElementTree as ET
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


def batch_files(directory):
    # Reuse the nine public photo tiles from this application's sample strip.
    media = directory / "fixtures"
    media.mkdir()
    for i, tile in enumerate((0, 1, 3, 8, 6, 7, 5, 4, 2)):
        x, y = 418*(tile%3), 418*(tile//3)
        subprocess.run(["ffmpeg","-hide_banner","-loglevel","error","-i",str(ROOT/"portal"/"recuerdos.webp"),
            "-vf",f"crop=418:418:{x}:{y}","-frames:v","1","-q:v","2","-threads","1",str(media/(str(i)+".jpg"))],
            cwd=media, check=True, timeout=30)
    return media


def verify_sidecars(compose, directory, environment, expected, count):
    # Read only this disposable project's test files. Never take a host path
    # or a server URL from a caller. Keep all XML and JSON out of the logs.
    read = """
        const fs = require('node:fs');
        const path = require('node:path');
        function visit(root) {
          for (const entry of fs.readdirSync(root, {withFileTypes: true})) {
            const name = path.join(root, entry.name);
            if (entry.isDirectory()) visit(name);
            if (entry.isFile() && name.toLowerCase().endsWith('.xmp')) {
              console.log(fs.readFileSync(name).toString('base64'));
            }
          }
        }
        visit('/data');
    """
    encoded = subprocess.check_output([*compose, "exec", "-T", "server", "node", "-e", read],
                                      cwd=directory, env=environment, timeout=60)
    hashes = []
    field = "{https://inhousesoftware.com/ns/photos/1.0/}TakeoutJsonBase64"
    for line in encoded.splitlines():
        root = ET.fromstring(base64.b64decode(line, validate=True))
        for element in root.iter():
            value = element.text if element.tag == field else element.get(field)
            if value:
                raw = base64.b64decode("".join(value.split()), validate=True)
                hashes.append(hashlib.sha256(raw).hexdigest().upper())
    digest = hashlib.sha256("".join(sorted(hashes)).encode("ascii")).hexdigest().upper()
    if len(hashes) != count or expected != [digest]:
        raise RuntimeError(f"Expected {count} exact Takeout JSON sidecars, found {len(hashes)} with matching set {expected == [digest]}")
    print(f"OK {count} complete Takeout JSON documents retained byte-for-byte in stored XMP", flush=True)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--batch", action="store_true", help="Exercise multiple album batches and video metadata")
    parser.add_argument("--device", action="store_true")
    options = parser.parse_args()
    batch = options.batch
    if options.device and (not batch or os.getenv("GITHUB_ACTIONS") != "true" or os.getenv("ANDROID_SERIAL") != "emulator-5554"):
        parser.error("Use only the CI batch emulator")

    with tempfile.TemporaryDirectory(prefix="inhouse-import-") as folder:
        directory = Path(folder)
        image = runtime(directory)
        project = "inhouse-import-" + secrets.token_hex(12)
        spec = directory / "compose.json"
        spec.write_text(json.dumps(services(image)), encoding="utf-8")
        compose = ["docker", "compose", "--project-name", project, "--file", str(spec)]
        environment = {k: v for k, v in os.environ.items() if not k.startswith("COMPOSE_") and k != "GH_TOKEN"}
        environment["DB_PASSWORD"] = secrets.token_hex(32)
        environment.pop("INHOUSE_BATCH_FIXTURES", None)
        environment.pop("INHOUSE_DEMO_PASSWORD", None)
        if options.device:
            environment["INHOUSE_DEMO_PASSWORD"] = secrets.token_hex(16)
        if batch:
            environment["INHOUSE_BATCH_FIXTURES"] = str(batch_files(directory))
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
            result = subprocess.run(args, cwd=ROOT, env=environment, timeout=720 if batch else 300,
                                    stdout=subprocess.PIPE, encoding="utf-8")
            print(result.stdout, flush=True)
            result.check_returncode()
            expected = re.findall(r"^TAKEOUT_DIGEST ([0-9A-F]{64})$", result.stdout, re.MULTILINE)
            verify_sidecars(compose, directory, environment, expected, 9)
            if options.device:
                assert os.getenv("GITHUB_REF")=="refs/heads/qa/photos-backup-device"
                assert environment["INHOUSE_ISOLATED_IMPORT"]=="1"
                from device import exercise
                query = "select count(*), count(thumbhash) from asset"
                for _ in range(90):
                    counts = subprocess.check_output([*compose, "exec", "-T", "database", "psql", "-U",
                        "postgres","-d", "immich", "-At", "-c",query], cwd=directory, env=environment, text=True)
                    if counts.strip()=="9|9":
                        break
                    time.sleep(.8)
                assert counts.strip()=="9|9"
                print("LIBRARY Assets|ThumbHashes",counts.strip(),flush=True)
                def rows():
                    # Only inspect the throw-away project above. Exclude the
                    # original nine demonstration items by their fixed names.
                    query = 'select "originalFileName",id from asset order by "originalFileName"'
                    output = subprocess.check_output([*compose, "exec", "-T", "database", "psql", "-U",
                        "postgres","-d", "immich", "-At", "-c",query], cwd=directory, env=environment, text=True)
                    files=[line.split("|") for line in output.splitlines() if line.startswith("Demo-")]
                    assert len(output.splitlines())==9+len(files)
                    return [name for name,ident in files],files
                exercise(match[1], environment["INHOUSE_DEMO_PASSWORD"],directory/"fixtures",rows)

        finally:
            # Only the project just created above. No external volumes or mounts.
            subprocess.run([*compose, "down", "--volumes", "--timeout", "15"],
                           cwd=directory, env=environment, check=True)


if __name__ == "__main__":
    main()
