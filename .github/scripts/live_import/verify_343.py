"""Migrate a stopped, disposable 3.1.113, 3.2.4 or 3.3.6 library into a reviewed 3.4.3 build.

Use a separate empty Compose project for the snapshot. Never run the earlier
image on a migrated database. All accounts, databases and volumes are synthetic.
"""
import http.client
import json
from pathlib import Path
import secrets
import subprocess
import sys
import tempfile

import check
from verify_upgrade import Library, require


BEFORE = sys.argv[1]
require(BEFORE in ("3.1.113", "3.2.4", "3.3.6"), "Unrecognised migration source")
COUNT = {"3.1.113": 89, "3.2.4": 97, "3.3.6": 102}[BEFORE]
AFTER = "3.4.3"
CURRENT = "inhouse-photos-server:v" + BEFORE
REVIEW = "inhouse-photos-server:v" + AFTER


def sql(library, query):
    return library.compose("exec", "-T", "database", "psql", "-X", "-U", "postgres", "-d", "immich",
                           "-v", "ON_ERROR_STOP=1", "-A", "-t", "-c", query)


def stage_job(library):
    # The test project only contains our two synthetic assets. The delayed
    # job ensures no handler consumes it before the post-upgrade assertion.
    library.compose("stop", "--timeout", "25", "server")
    sql(library, """INSERT INTO asset_upload_processing ("assetId", "jobName", "availableAt")
        SELECT id, 'AssetExtractMetadata', now() + interval '1 day' FROM asset ORDER BY id LIMIT 1
        ON CONFLICT ("assetId") DO UPDATE SET "jobName" = 'AssetExtractMetadata',
        "availableAt" = now() + interval '1 day'""")
    return sql(library, """SELECT "assetId", "jobName", "availableAt" FROM asset_upload_processing
        WHERE "availableAt" > now() + interval '23 hours'""")


def ledger(library, count, pending, receipts):
    names = sql(library, 'SELECT name FROM kysely_migrations ORDER BY timestamp, name').splitlines()
    print("Observed", len(names), "migrations, last =", names[-1], flush=True)
    require(len(names) == count and names[100 if BEFORE == "3.3.6" else COUNT - 1] == "1790985600000-DurableUploadProcessing",
            "The original upload history must remain intact")
    require("AssetExtractMetadata" in pending, "Missing test job")
    current = sql(library, """SELECT "assetId", "jobName", "availableAt" FROM asset_upload_processing
        WHERE "availableAt" > now() + interval '23 hours'""")
    require(current == pending, "The pending job changed")
    require(int(sql(library, "SELECT count(*) FROM asset_upload_receipt")) == receipts, "Receipt count changed")
    print("OK durable receipts and delayed work are intact", flush=True)


def upgraded(library):
    try:
        library.start(AFTER)
    finally:
        lines = library.compose("logs", "--no-color", "--no-log-prefix", "server")
        for line in lines.splitlines():
            if "Verified the previous ordering of the Inhouse upload migration" in line:
                print("OK recognised the legacy Inhouse migration order")
            if "corrupted migrations:" in line:
                print(line.split("corrupted migrations:", 1)[1][:250])
            if "Migrations failed:" in line or "Schema drift" in line:
                import re
                print("Server diagnostic", re.sub(r"[^a-zA-Z0-9 _.-]", "", line[-220:]))
        if "Schema drift detected" in lines:
            raise RuntimeError("Unexpected drift after migration")


def clone_stopped(library, snapshot, original):
    library.compose("down", "--timeout", "25")
    require(original == library.volumes(), "Missing original volumes")
    require(not snapshot.volumes(), "Expected an unused snapshot project")
    snapshot.env["DB_PASSWORD"] = library.env["DB_PASSWORD"]
    snapshot.config.write_text(json.dumps(check.services(CURRENT)))
    snapshot.compose("create", "--pull", "never")
    for instance in (library, snapshot):
        require(instance.volumes() == [instance.project + s for s in ("_database", "_library")],
                "Unexpected storage in this test project")
    for name in ("database", "library"):
        source, target = [instance.project + "_" + name for instance in (library, snapshot)]
        subprocess.run(["docker", "run", "--rm", "--network", "none", "--entrypoint", "/bin/sh",
                        "--mount", "type=volume,source=" + source + ",target=/original,readonly",
                        "--mount", "type=volume,source=" + target + ",target=/snapshot",
                        CURRENT, "-ec", "test -z \"$(ls -A /snapshot)\"; cp -a /original/. /snapshot/"],
                       check=True, timeout=180)
    print("OK cold snapshot of both isolated test volumes", flush=True)


def pair(library, user):
    target = "auth/pairing/"
    invite = {"invite": library.api(target + "start", {})["invite"]}
    admin = library.authorization
    library.authorization = None
    claim = library.api(target + "claim", {**invite, "deviceName": "Prueba de actualización"})
    phone = {**invite, "claimToken": claim["claimToken"]}
    code = claim["code"]
    require(len(code) == 6 and code.isdigit(), "Expected a six-digit comparison")
    require(library.api(target + "phone-confirm", {**phone, "code": code})["status"] == "phone-confirmed",
            "Phone confirmation missing")
    library.authorization = admin
    pc = library.api(target + "status", invite)
    require(pc["code"] == code, "Both devices must display the same code")
    require(library.api(target + "pc-confirm", {**invite, "code": code})["status"] == "ready",
            "Expected both devices to confirm")
    library.authorization = None
    session = library.api(target + "redeem", phone)["accessToken"]
    require(session and session != admin, "The phone needs its own session")
    library.authorization = session
    require(library.api("users/me")["id"] == user, "Phone paired with wrong library")
    library.authorization = admin
    print("OK matching codes and a separate paired phone session", flush=True)
    return session


def gallery(library):
    client = http.client.HTTPConnection("127.0.0.1", library.port, timeout=15)
    try:
        for path, marker in [("/photos", b"inhouse-photos-mark.svg"), ("/inhouse-photos-mark.svg", b"<svg")]:
            client.request("GET", path)
            reply = client.getresponse()
            require(reply.status == 200 and marker in reply.read(), "Gallery failed at " + path)
    finally:
        client.close()
    print("OK Inhouse gallery and logo served by the reviewed engine", flush=True)


def prepare(folder):
    folder.mkdir()
    instance = Library(folder)
    require(not instance.volumes(), "Expected an isolated installation")
    return instance


def main():
    with tempfile.TemporaryDirectory(prefix="inhouse-immich-") as path:
        root = Path(path)
        if BEFORE == "3.1.113":
            require(check.runtime(root) == CURRENT, "Use the pinned Windows engine")
        for image in (CURRENT, REVIEW):
            subprocess.run(["docker", "image", "inspect", image], stdout=subprocess.DEVNULL, check=True)
        library = prepare(root / "test")
        snapshot = prepare(root / "snapshot")
        library.config.write_text(json.dumps(check.services(CURRENT)))
        command = ["docker", "compose", "--project-name", library.project, "--file", str(library.config)]
        check.pull_dependencies(command, library.config.parent, library.env)
        try:
            library.start(BEFORE)
            original = library.volumes()
            require(len(original) == 2, "Two test volumes required")
            credentials = {"email": "test@inhouse.invalid", "password": secrets.token_hex(28)}
            library.api("auth/admin-sign-up", {**credentials, "name": "Pruebas"})
            library.authorization = library.api("auth/login", credentials)["accessToken"]
            first_session = library.authorization
            user = library.api("users/me")["id"]
            items = [library.add(i)["id"] for i in range(2)]
            album = library.api("albums", {"albumName": "Días felices", "assetIds": items,
                                           "description": "Fotos del sábado"})["id"]
            library.verify(user, album, items)
            session = pair(library, user)
            pending = stage_job(library)
            ledger(library, COUNT, pending, 2)
            clone_stopped(library, snapshot, original)
            upgraded(library)
            ledger(library, 105, pending, 2)
            require(library.volumes() == original, "Do not replace either library volume")
            library.verify(user, album, items)
            require(library.api("albums/" + album)["description"] == "Fotos del sábado", "Description lost")
            library.authorization = session
            require(library.api("users/me")["id"] == user, "Paired phone lost its session")
            library.authorization = None
            library.authorization = library.api("auth/login", credentials)["accessToken"]
            gallery(library)
            pair(library, user)
            extra = library.add(2)
            require(extra["status"] == "created", "Cannot add a new photo")
            current = [*items, extra["id"]]
            library.verify(user, album, current)
            library.switch(AFTER, original)
            ledger(library, 105, pending, 3)
            library.verify(user, album, current)
            snapshot.start(BEFORE)
            ledger(snapshot, COUNT, pending, 2)
            snapshot.authorization = first_session
            snapshot.verify(user, album, items)
            library.verify(user, album, current)
            print("OK recovered the previous server separately. The migrated copy retains the new item.", flush=True)
        finally:
            for instance in (snapshot, library):
                if instance.config.exists():
                    instance.compose("down", "--volumes", "--timeout", "25")
                    require(not instance.volumes(), "Unreleased test storage")
        print("OK both test projects removed")


if __name__ == "__main__":
    main()
