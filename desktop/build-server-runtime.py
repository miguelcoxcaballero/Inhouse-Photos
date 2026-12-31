#!/usr/bin/env python3
"""Create a Docker-loadable runtime from the verified, published server.

The published filesystem and dependencies are preserved, while the complete
clean server and gallery builds replace the previous compiled application.
Dependency inputs must match the verified base source. Flattening avoids layer
snapshots on VFS Docker engines. No credentials, media, database, or host files
are added. Remove server/dist before building with the pinned pnpm lockfile.
"""
import argparse
import copy
import gzip
import hashlib
import io
import json
import pathlib
import re
import shutil
import subprocess
import tarfile
import tempfile

BASE_SHA = "3218c14df0af80c85c5b01d2631ae8341294393f50f9eae05b4505c34b735541"
BASE_INDEX = "283fb546c253d70c3e984062a2d2ebc08ce4547ef799e0ffba634222e4b5c16d"
BASE_SOURCE = "67b8d77eb710211b13dc7a7ef469054b98962657"
BASE_SCHEMA_SHA = "e4da4ec029df53f7657b2a81776bb48806c419ecfb509c95e5e84e128dbd4824"
STORAGE_SAVER_IMAGE = "0034cd9b0031574479c192ed8be48212f6e57012785d804beb171ed8a2d5a8ac"
DURABLE_UPLOAD_IMAGE = "dd8c68b182ef2cade7002e7625c43e60ee89e27ee42eec0fb4b6e392d34a8a75"
UNIFIED_3196_IMAGE = "0781b4081482853b34963f4e8faefc4c92d4a25da87f45dd3cf9f93ce645062c"
DURABLE_MANIFEST = "2d457c6ea49ae9ecd04c38b9636ffad0280f1148d73f237fc074f73fbda3e02e"
UNIFIED_3196_MANIFEST = "29f28e05d28b2c84554dd67ccc2ae99d114c22bdbaf7410998e2f2281c19314a"
UNIFIED_3197_IMAGE = "232e88db3013f55fa317c11d8776282ec38e9c5cf2f1ee593c8ae8d0c1351e1e"
UNIFIED_3197_MANIFEST = "0ec3b4b5226a68e34d1bde5030c7881f834ca5cf8cf68da1a8f8ae194217ee4f"
UNIFIED_SCHEMA_SHA = "ab48e687123b61185a4467ca2b70a3a66ebfdaa93f5a78b5d7ae9eed613c699f"
WEB_PREFIX = "build/www/"
UPLOAD_MIGRATION = "1790985600000-DurableUploadProcessing"
PREFIX = "usr/src/app/server/dist/"
PACKAGE_PATH = "usr/src/app/server/package.json"


def same_dependency_input(path, baseline, published):
    if path != "server/package.json":
        return baseline == published
    previous, current = json.loads(baseline), json.loads(published)
    if not isinstance(previous, dict) or not isinstance(current, dict):
        return False
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", str(current.get("version", ""))):
        return False
    previous.pop("version", None)
    current.pop("version", None)
    # Every other field remains pinned, including scripts, overrides and both
    # dependency sets. A product version bump cannot introduce new packages.
    return previous == current


def verify_dependency_inputs(root, source_commit):
    paths = ["package.json", "pnpm-lock.yaml", "pnpm-workspace.yaml",
             "server/package.json", "packages/plugin-sdk/package.json",
             "packages/sdk/package.json", "web/package.json"]
    for path in paths:
        baseline = subprocess.check_output(["git", "show", BASE_SOURCE + ":" + path], cwd=root)
        published = subprocess.check_output(["git", "show", source_commit + ":" + path], cwd=root)
        if not same_dependency_input(path, baseline, published) or (root / path).read_bytes() != published:
            raise ValueError("Runtime dependencies differ from the verified base: " + path)
    if subprocess.check_output(["git", "diff", "--name-only", BASE_SOURCE, source_commit,
                                "--", "packages/plugin-sdk", "packages/plugin-core"], cwd=root):
        raise ValueError("Bundled runtime plugins differ from the verified base")
    if subprocess.check_output(["git", "diff", "--name-only", source_commit,
                                "--", "server/src", "server/bin/start.sh", "web", "i18n", "packages/sdk"], cwd=root):
        raise ValueError("Application source differs from the declared source commit")
    if subprocess.check_output(["git", "ls-files", "--others", "--exclude-standard",
                                "server/src", "server/bin", "web", "i18n", "packages/sdk"], cwd=root):
        raise ValueError("Commit the complete application source before packaging")


def compiled_files(dist):
    files = {}
    for source in sorted(dist.rglob("*")):
        if source.is_symlink():
            raise ValueError("Compiled output cannot contain symbolic links")
        if not source.is_file():
            continue
        relative = source.relative_to(dist).as_posix()
        if relative.endswith(".tsbuildinfo"):
            continue
        if not relative.endswith((".js", ".js.map", ".d.ts")) or ".spec." in relative:
            raise ValueError("Unexpected compiled artifact; rebuild from a clean dist: " + relative)
        files[PREFIX + relative] = source
    for required in ["main.js", "app.module.js", "schema/index.js",
                     "schema/migrations/" + UPLOAD_MIGRATION + ".js",
                     "schema/tables/asset-upload-processing.table.js",
                     "schema/tables/asset-upload-receipt.table.js"]:
        if PREFIX + required not in files:
            raise ValueError("Missing compiled application module: " + required)
    return files


def gallery_files(directory):
    """An allowlisted static build, never a checkout, cache or data directory."""
    if directory.is_symlink() or not directory.is_dir():
        raise ValueError("Expected a clean static gallery build")
    files = {}
    suffixes = {".js", ".json", ".html", ".css", ".txt", ".png", ".svg", ".ico", ".webp",
                ".jpeg", ".jpg", ".avif", ".ttf", ".woff", ".woff2", ".wasm"}
    total = 0
    for source in sorted(directory.rglob("*")):
        if source.is_symlink():
            raise ValueError("Gallery cannot contain symbolic links")
        if source.is_dir():
            continue
        relative = source.relative_to(directory)
        # Immich ships this RFC 9116 document and its compressed variants.
        security_txt = relative.as_posix() in {
            ".well-known/security.txt", ".well-known/security.txt.br", ".well-known/security.txt.gz"
        }
        if (not source.is_file() or (not security_txt and any(part.startswith(".") for part in relative.parts))
                or any(c in relative.as_posix() for c in ("\\", "\n", "\r", ":"))):
            raise ValueError("Unsafe gallery path")
        plain = source.with_suffix("") if source.suffix in {".br", ".gz"} else source
        if not plain.is_file() or plain.suffix not in suffixes or source.stat().st_size == 0:
            raise ValueError("Unexpected or incomplete gallery file: " + str(relative))
        total += source.stat().st_size
        if total > 200 * 1024 * 1024:
            raise ValueError("Unexpected gallery size")
        files[WEB_PREFIX + relative.as_posix()] = source
    for filename in ("index.html", "index.html.br", "index.html.gz", "service-worker.js",
                     "inhouse-photos-mark.svg", "manifest.json"):
        if WEB_PREFIX + filename not in files:
            raise ValueError("Missing gallery file: " + filename)
    if not any(path.startswith(WEB_PREFIX + "_app/immutable/entry/app.") and path.endswith(".js") for path in files):
        raise ValueError("Missing gallery entry point")
    return files


def gallery_digest(files):
    result = hashlib.sha256()
    for path in sorted(files):
        result.update(path.encode("utf-8") + b"\0" + bytes.fromhex(digest(files[path])))
    return result.hexdigest()


def docker_manifest_id(config_data, layer_id, layer_size):
    """containerd imports a Docker archive with its canonical schema-2 manifest."""
    manifest = {
        "schemaVersion": 2,
        "mediaType": "application/vnd.docker.distribution.manifest.v2+json",
        "config": {"mediaType": "application/vnd.docker.container.image.v1+json",
                   "digest": "sha256:" + hashlib.sha256(config_data).hexdigest(), "size": len(config_data)},
        "layers": [{"mediaType": "application/vnd.docker.image.rootfs.diff.tar",
                    "digest": layer_id, "size": layer_size}],
    }
    return "sha256:" + hashlib.sha256(json.dumps(manifest, separators=(",", ":")).encode()).hexdigest()


def schema_digest(entries):
    schema = hashlib.sha256()
    for path in sorted(entries):
        if path.startswith(PREFIX + "schema/") or path in [PREFIX + "database.js", PREFIX + "repositories/database.repository.js"]:
            entry, body = entries[path]
            if entry.isfile():
                schema.update(path.encode() + b"\0")
                if isinstance(body, pathlib.Path):
                    schema.update(body.read_bytes())
                else:
                    layer, source = body
                    schema.update(layer.extractfile(source).read())
    return schema.hexdigest()


def digest(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1024 * 1024), b""):
            h.update(block)
    return h.hexdigest()


def name(value):
    normalized = str(pathlib.PurePosixPath(value.removeprefix("./")))
    if normalized.startswith("/") or ".." in pathlib.PurePosixPath(normalized).parts:
        raise ValueError("Unsafe archive path")
    return normalized


def add_bytes(out, path, data):
    entry = tarfile.TarInfo(path)
    entry.size, entry.mode = len(data), 0o644
    out.addfile(entry, io.BytesIO(data))


def build(args):
    if not re.fullmatch(r"[a-f0-9]{40}", args.source_commit):
        raise ValueError("Expected exact source commit")
    verify_dependency_inputs(args.dist.resolve().parents[1], args.source_commit)
    package = args.dist.parent / "package.json"
    if json.loads(package.read_bytes()).get("version") != args.version:
        raise ValueError("Runtime version does not match the server API package version")
    compiled = compiled_files(args.dist)
    gallery = gallery_files(args.dist.resolve().parents[1] / "web/build")
    gallery_sha = gallery_digest(gallery)
    compiled.update(gallery)
    if digest(args.base_archive) != BASE_SHA:
        raise ValueError("Published base archive checksum mismatch")
    args.output_directory.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=args.output_directory, prefix="runtime-build-") as tmp:
        tmp = pathlib.Path(tmp)
        # Save regular blobs only; never extract paths or follow archive links.
        with tarfile.open(args.base_archive, "r|gz") as archive:
            for entry in archive:
                path = name(entry.name)
                if entry.isfile():
                    target = tmp / path
                    target.parent.mkdir(parents=True, exist_ok=True)
                    with target.open("wb") as f:
                        shutil.copyfileobj(archive.extractfile(entry), f)
        manifest = json.loads((tmp / "manifest.json").read_text())[0]
        config_path = tmp / name(manifest["Config"])
        config = json.loads(config_path.read_text())
        index = json.loads((tmp / "index.json").read_text())
        if index["manifests"][0]["digest"] != "sha256:" + BASE_INDEX:
            raise ValueError("Published base image identity mismatch")
        entries = {}
        handles = []
        try:
            for number, layer_path in enumerate(manifest["Layers"]):
                # OCI layers are gzip-compressed. Inflate once: random file reads
                # from gzip would repeatedly decompress a multi-GB layer.
                raw_path = tmp / ("uncompressed-" + str(number) + ".tar")
                with gzip.open(tmp / name(layer_path), "rb") as source, raw_path.open("wb") as target:
                    shutil.copyfileobj(source, target)
                layer = tarfile.open(raw_path, "r:")
                handles.append(layer)
                pending = []
                # Whiteouts apply to the preceding layer, not current entries.
                for original in layer:
                    entry = copy.copy(original)
                    entry.name = name(entry.name)
                    if entry.name == ".":
                        continue
                    parts = pathlib.PurePosixPath(entry.name)
                    if parts.name.startswith(".wh."):
                        target = str(parts.parent / parts.name[4:])
                        if parts.name == ".wh..wh..opq":
                            target = str(parts.parent)
                            victims = [p for p in entries if p.startswith(target + "/")]
                        else:
                            victims = [p for p in entries if p == target or p.startswith(target + "/")]
                        for victim in victims:
                            del entries[victim]
                    else:
                        pending.append(entry)
                for entry in pending:
                    if not entry.isdir() and entry.name in entries and entries[entry.name][0].isdir():
                        for victim in [p for p in entries if p.startswith(entry.name + "/")]:
                            del entries[victim]
                    body = (layer, entry)
                    if entry.islnk():
                        target = name(entry.linkname)
                        if target not in entries:
                            raise ValueError("Unsupported forward hard link: " + target)
                        linked, body = entries[target]
                        entry.type, entry.size, entry.linkname = tarfile.REGTYPE, linked.size, ""
                    entries[entry.name] = (entry, body)
            if schema_digest(entries) != BASE_SCHEMA_SHA:
                raise ValueError("Published base schema checksum mismatch")
            # Replace the entire build, including application registration,
            # database declarations and migrations. Keep no obsolete modules.
            for path in [path for path in entries if path.startswith((PREFIX, WEB_PREFIX))]:
                del entries[path]
            for path, source in compiled.items():
                entry = tarfile.TarInfo(path)
                entry.size, entry.mode, entry.uid, entry.gid = source.stat().st_size, 0o644, 0, 0
                entries[path] = (entry, source)
            # ServerVersion reads this file at startup. Publish the verified
            # source package so the API, image label and product agree.
            package_entry = copy.copy(entries[PACKAGE_PATH][0])
            package_entry.size = package.stat().st_size
            entries[PACKAGE_PATH] = (package_entry, package)
            schema_sha = schema_digest(entries)
            if schema_sha != UNIFIED_SCHEMA_SHA:
                raise ValueError("Database schema differs from the verified 3.1.97 engine")
            startup = args.dist.parent / "bin/start.sh"
            path = "usr/src/app/server/bin/start.sh"
            entry = copy.copy(entries[path][0])
            entry.size = startup.stat().st_size
            entries[path] = (entry, startup)
            flat_path = tmp / "layer.tar"
            with tarfile.open(flat_path, "w", format=tarfile.PAX_FORMAT) as flat:
                for path in sorted(entries):
                    entry, body = entries[path]
                    if entry.isfile():
                        if isinstance(body, pathlib.Path):
                            with body.open("rb") as f:
                                flat.addfile(entry, f)
                        else:
                            layer, source = body
                            flat.addfile(entry, layer.extractfile(source))
                    else:
                        flat.addfile(entry)
        finally:
            for layer in handles:
                layer.close()
        config["rootfs"] = {"type": "layers", "diff_ids": ["sha256:" + digest(flat_path)]}
        config["history"] = [{"created_by": "Inhouse Photos verified durable upload runtime; published dependencies plus clean application build"}]
        env = config["config"]["Env"]
        env[:] = [item for item in env if not item.startswith(("UV_THREADPOOL_SIZE=", "IMMICH_SOURCE_COMMIT=", "IMMICH_SOURCE_URL=", "IMMICH_SOURCE_REF="))]
        env += ["UV_THREADPOOL_SIZE=16", "IMMICH_SOURCE_COMMIT=" + args.source_commit,
                "IMMICH_SOURCE_REF=server-runtime-v" + args.version,
                "IMMICH_SOURCE_URL=https://github.com/miguelcoxcaballero/Inhouse-Photos/commit/" + args.source_commit]
        labels = config["config"].setdefault("Labels", {})
        labels.update({"org.opencontainers.image.revision": args.source_commit,
                       "org.opencontainers.image.version": args.version,
                       "org.opencontainers.image.source": "https://github.com/miguelcoxcaballero/Inhouse-Photos",
                       "inhouse.runtime.base-image": "sha256:" + BASE_INDEX,
                       "inhouse.runtime.gallery-sha256": gallery_sha,
                       "inhouse.runtime.database-schema-sha256": schema_sha})
        config_data = json.dumps(config, separators=(",", ":")).encode()
        image_id = hashlib.sha256(config_data).hexdigest()
        manifest_id = docker_manifest_id(config_data, config["rootfs"]["diff_ids"][0], flat_path.stat().st_size)
        filename = "inhouse-server-" + args.version + ".tar.gz"
        output = args.output_directory / filename
        with output.open("wb") as f, gzip.GzipFile(fileobj=f, mode="wb", mtime=0, compresslevel=1) as gz:
            with tarfile.open(fileobj=gz, mode="w|") as out:
                add_bytes(out, image_id + ".json", config_data)
                entry = out.gettarinfo(flat_path, arcname="layer.tar")
                entry.uid, entry.gid, entry.uname, entry.gname, entry.mtime = 0, 0, "", "", 0
                with flat_path.open("rb") as source:
                    out.addfile(entry, source)
                add_bytes(out, "manifest.json", json.dumps([{"Config": image_id + ".json", "RepoTags": [args.image], "Layers": ["layer.tar"]}]).encode())
        release = {"format": 1, "version": args.version, "sourceCommit": args.source_commit,
                   "image": args.image, "imageId": manifest_id, "imageConfigId": "sha256:" + image_id,
                   "gallerySha256": gallery_sha, "galleryFiles": len(gallery),
                   "archiveFile": filename, "archiveSha256": digest(output), "platform": "linux/amd64",
                   "compatibleServerImageIds": ["sha256:" + BASE_INDEX, "sha256:" + config_path.name,
                                                "sha256:" + STORAGE_SAVER_IMAGE,
                                                "sha256:" + DURABLE_UPLOAD_IMAGE,
                                                "sha256:" + DURABLE_MANIFEST,
                                                "sha256:" + UNIFIED_3196_IMAGE,
                                                "sha256:" + UNIFIED_3196_MANIFEST,
                                                "sha256:" + UNIFIED_3197_IMAGE,
                                                "sha256:" + UNIFIED_3197_MANIFEST],
                   "databaseMigrations": "additive-upload-outbox", "databaseSchemaSha256": schema_sha,
                   "baselineDatabaseSchemaSha256": BASE_SCHEMA_SHA,
                   "addedDatabaseMigrations": [UPLOAD_MIGRATION]}
        (args.output_directory / "server-runtime-update.json").write_text(json.dumps(release, indent=2) + "\n")
        print(json.dumps(release, indent=2), flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("base_archive", type=pathlib.Path)
    parser.add_argument("dist", type=pathlib.Path)
    parser.add_argument("output_directory", type=pathlib.Path)
    parser.add_argument("--source-commit", required=True)
    parser.add_argument("--version", default="3.1.113")
    parser.add_argument("--image", default="inhouse-photos-server:v3.1.113")
    build(parser.parse_args())
