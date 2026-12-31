"""Upgrade a disposable Photos library and test rollback on the same schema.

Run manually with Python 3.10+ and Docker Compose v2. Load both pinned release
images and the pinned database/cache images first. No remote downloads, host
library paths, account details or server address are accepted.
"""
import hashlib
import http.client
import json
import os
from pathlib import Path
import re
import secrets
import subprocess
import tempfile

from check import DESKTOP, ROOT, services


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def pinned_versions():
    source = (DESKTOP / "RuntimeUpdates.cs").read_text(encoding="utf-8-sig")
    pins = dict(re.findall(r'const string (\w+)="([^"]+)"', source))
    base = "inhouse-photos-server:v" + pins["GalleryBaseVersion"]
    for image, expected in (
        (base, {pins["GalleryBaseImage"], pins["GalleryBaseConfig"]}),
        (pins["LatestImage"], {pins["LatestImageId"], pins["LatestConfigImageId"]}),
    ):
        actual = subprocess.check_output(
            ["docker", "image", "inspect", "--format", "{{.Id}}", image], text=True
        ).strip()
        require(actual in expected, "Load the exact verified image for " + image)
    return pins["GalleryBaseVersion"], pins["LatestVersion"]


class Library:
    fixtures = (
        (DESKTOP / "Recuerdos.jpg", "Costa.jpg", "image/jpeg"),
        (ROOT / "portal/recuerdos.webp", "Fin de año.webp", "image/webp"),
        (ROOT / "mobile/assets/inhouse-photos-splash-android12.png", "Nueva.png", "image/png"),
    )
    stamp = "2020-02-29T09:13:11.000Z"
    authorization = None

    def __init__(self, directory):
        self.project = "photos-upgrade-" + secrets.token_hex(12)
        self.config = Path(directory) / "services.json"
        self.env = {k: v for k, v in os.environ.items() if not k.startswith("COMPOSE_") and k != "GH_TOKEN"}
        self.env["DB_PASSWORD"] = secrets.token_hex(32)

    def compose(self, *args):
        return subprocess.check_output(
            ["docker", "compose", "--project-name", self.project, "--file", str(self.config), *args],
            cwd=self.config.parent, env=self.env, text=True, timeout=420,
        ).strip()

    def volumes(self):
        return sorted(subprocess.check_output(
            ["docker", "volume", "ls", "--filter", "label=com.docker.compose.project=" + self.project,
             "--format", "{{.Name}}"], text=True,
        ).splitlines())

    def start(self, version):
        self.config.write_text(json.dumps(services("inhouse-photos-server:v" + version)), encoding="utf-8")
        self.compose("up", "--pull", "never", "-d", "--wait", "--wait-timeout", "300")
        address = self.compose("port", "server", "2283")
        require(re.fullmatch(r"127\.0\.0\.1:[0-9]+", address), "Expected a loopback-only test library")
        self.port = int(address.split(":")[1])
        observed = self.api("server/version")
        require(".".join(str(observed[key]) for key in ("major", "minor", "patch")) == version,
                "Unexpected version in the running server")
        print("OK started", version, flush=True)

    def switch(self, version, volumes):
        self.compose("down", "--timeout", "25")
        require(self.volumes() == volumes, "A library volume disappeared")
        self.start(version)
        require(self.volumes() == volumes, "The updated service replaced a library volume")

    def api(self, path, body=None, content_type=None, raw=False):
        headers = {}
        if self.authorization:
            headers["Authorization"] = "Bearer " + self.authorization
        if body is not None:
            if not content_type:
                body = json.dumps(body).encode()
            headers["Content-Type"] = content_type or "application/json"
        conn = http.client.HTTPConnection("127.0.0.1", self.port, timeout=60)
        try:
            conn.request("GET" if body is None else "POST", "/api/" + path, body, headers)
            reply = conn.getresponse()
            require(200 <= reply.status < 300, f"Unexpected HTTP {reply.status} at {path}")
            data = reply.read()
            return data if raw else json.loads(data)
        finally:
            conn.close()

    def add(self, i):
        path, name, mime = self.fixtures[i]
        boundary = secrets.token_hex(23)
        parts = []
        fields = {"deviceAssetId": "test-" + str(i), "deviceId": "upgrade-test",
                  "fileCreatedAt": self.stamp, "fileModifiedAt": self.stamp,
                  "isFavorite": "true", "storageSaver": "false"}
        for field, value in fields.items():
            parts.append(f'--{boundary}\r\nContent-Disposition: form-data; name="{field}"\r\n\r\n{value}\r\n'.encode())
        parts.extend([
            (f'--{boundary}\r\nContent-Disposition: form-data; name="assetData"; filename="{name}"\r\n'
             f'Content-Type: {mime}\r\n\r\n').encode(),
            path.read_bytes(), f"\r\n--{boundary}--\r\n".encode(),
        ])
        return self.api("assets", b"".join(parts), "multipart/form-data; boundary=" + boundary)

    def verify(self, user, album, photos):
        require(self.api("users/me")["id"] == user, "The existing session did not survive")
        received = self.api("albums/" + album)
        require(received["albumName"] == "Días felices" and received["assetCount"] == 2,
                "Album title or item count changed")
        require(not received["shared"] and not received["hasSharedLink"], "The private album became public")
        require(len(self.api("albums")) == 1, "An extra album was created")
        for i, key in enumerate(photos):
            memberships = [item["id"] for item in self.api("albums?assetId=" + key)]
            require(memberships == ([album] if i < 2 else []), "Unexpected album membership")
            asset = self.api("assets/" + key)
            path, name, _ = self.fixtures[i]
            require(asset["originalFileName"] == name and asset["isFavorite"], "Name or favourite changed")
            require(asset["fileCreatedAt"] == self.stamp, "Capture timestamp changed")
            data = self.api("assets/" + key + "/original", raw=True)
            require(hashlib.sha256(data).digest() == hashlib.sha256(path.read_bytes()).digest(), "Original changed")
            duplicate = self.add(i)
            require(duplicate["id"] == key and duplicate["status"] == "duplicate", "Duplicate not detected")
        print("OK session, private album, dates, favourites and exact original bytes for", len(photos), "items", flush=True)


def main():
    before, after = pinned_versions()
    with tempfile.TemporaryDirectory(prefix="inhouse-upgrade-") as tmp:
        library = Library(tmp)
        require(not library.volumes(), "A project with this name already exists")
        try:
            library.start(before)
            volumes = library.volumes()
            require(len(volumes) == 2, "Expected an isolated database and library")
            credentials = {"email": "test@inhouse.invalid", "password": secrets.token_hex(28)}
            library.api("auth/admin-sign-up", {**credentials, "name": "Pruebas"})
            library.authorization = library.api("auth/login", credentials)["accessToken"]
            user = library.api("users/me")["id"]
            photos = [library.add(i)["id"] for i in range(2)]
            album = library.api("albums", {"albumName": "Días felices", "assetIds": photos})["id"]
            library.verify(user, album, photos)
            library.switch(after, volumes)
            library.verify(user, album, photos)
            library.authorization = None
            library.authorization = library.api("auth/login", credentials)["accessToken"]
            fresh = library.add(2)
            require(fresh["status"] == "created", "Cannot write to the upgraded library")
            photos.append(fresh["id"])
            library.verify(user, album, photos)
            # This release pair explicitly shares its schema. Never attempt a
            # downgrade when testing future releases with a changed schema.
            if (before, after) == ("3.1.97", "3.1.113"):
                library.switch(before, volumes)
                library.verify(user, album, photos)
                print("OK rollback retained the post-upgrade photo", flush=True)
        finally:
            if library.config.exists():
                library.compose("down", "--volumes", "--timeout", "20")
            require(not library.volumes(), "Test volumes were not released")
        print("OK temporary project removed")


if __name__ == "__main__":
    main()
