#!/usr/bin/env python3
"""Exercise archive completeness and safety without Docker or production data."""
import argparse
import gzip
import hashlib
import importlib.util
import io
import json
import pathlib
import tarfile
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("runtime_builder", pathlib.Path(__file__).with_name("build-server-runtime.py"))
runtime = importlib.util.module_from_spec(spec)
spec.loader.exec_module(runtime)


class RuntimeBuildTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.root = pathlib.Path(self.temporary.name)
        self.dist = self.root / "server/dist"
        for filename in ["main.js", "app.module.js", "schema/index.js",
                         "schema/migrations/" + runtime.UPLOAD_MIGRATION + ".js",
                         "schema/tables/asset-upload-processing.table.js",
                         "schema/tables/asset-upload-receipt.table.js"]:
            target = self.dist / filename
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_text("// " + filename + "\n")
        self.gallery = self.root / "web/build"
        for filename in ["index.html", "index.html.gz", "index.html.br", "service-worker.js",
                         "inhouse-photos-mark.svg", "manifest.json", "_app/immutable/entry/app.01.js"]:
            target = self.gallery / filename
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_text("fixture " + filename)
        (self.root / "server/bin").mkdir(parents=True)
        (self.root / "server/bin/start.sh").write_text("#!/bin/sh\nexec node dist/main.js\n")
        (self.root / "server/package.json").write_text(json.dumps({
            "name": "immich", "version": "3.1.96", "dependencies": {"retained": "1.0.0"},
        }))

    def tearDown(self):
        self.temporary.cleanup()

    def test_only_public_security_document_allowed_in_well_known(self):
        directory = self.gallery / ".well-known"
        directory.mkdir()
        for suffix in ("", ".br", ".gz"):
            (directory / ("security.txt" + suffix)).write_bytes(b"security")
        files = runtime.gallery_files(self.gallery)
        self.assertEqual(3, sum("/.well-known/" in key for key in files))
        for name in ("other.txt", ".env.txt", "security.txt.js"):
            target = directory / name
            target.write_bytes(b"not app content")
            with self.assertRaisesRegex(ValueError, "Unsafe gallery path"):
                runtime.gallery_files(self.gallery)
            target.unlink()

    def test_rejects_unsafe_gallery_builds(self):
        outside = self.root / "sensitive.txt"
        outside.write_text("not a build input")
        link = self.gallery / "example.txt"
        link.symlink_to(outside)
        with self.assertRaisesRegex(ValueError, "symbolic links"):
            runtime.gallery_files(self.gallery)
        link.unlink()
        for name in [".env", ".secret.txt", "key.pem", "unknown.js.gz", "unknown.js.map"]:
            target = self.gallery / name
            target.write_text("not an asset")
            with self.assertRaises(ValueError):
                runtime.gallery_files(self.gallery)
            target.unlink()
        (self.gallery / "index.html.gz").unlink()
        with self.assertRaisesRegex(ValueError, "Missing gallery file"):
            runtime.gallery_files(self.gallery)

    def test_docker_manifest_encoding_is_stable(self):
        config = b"{}"
        layer = "sha256:" + "1" * 64
        value = runtime.docker_manifest_id(config, layer, 2048)
        self.assertNotEqual(value, "sha256:" + hashlib.sha256(config).hexdigest())
        self.assertNotEqual(value, runtime.docker_manifest_id(config, layer, 4096))
        self.assertNotEqual(value, runtime.docker_manifest_id(b"other", layer, 2048))

    def test_missing_migration_is_rejected(self):
        (self.dist / "schema/migrations" / (runtime.UPLOAD_MIGRATION + ".js")).unlink()
        with self.assertRaisesRegex(ValueError, "Missing compiled.*migrations"):
            runtime.compiled_files(self.dist)

    def test_stale_artifacts_and_symlinks_are_rejected(self):
        stale = self.dist / "media.baseline.cjs"
        stale.write_text("test fixture")
        with self.assertRaisesRegex(ValueError, "Unexpected compiled artifact"):
            runtime.compiled_files(self.dist)
        stale.unlink()
        stale.symlink_to(self.dist / "main.js")
        with self.assertRaisesRegex(ValueError, "symbolic links"):
            runtime.compiled_files(self.dist)

    def test_changed_dependency_input_is_rejected(self):
        paths = ["package.json", "pnpm-lock.yaml", "pnpm-workspace.yaml", "server/package.json",
                 "packages/plugin-sdk/package.json", "packages/sdk/package.json"]
        for filename in paths:
            target = self.root / filename
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(b"verified dependency input")
        (self.root / "pnpm-lock.yaml").write_bytes(b"changed dependency input")
        with patch.object(runtime.subprocess, "check_output", return_value=b"verified dependency input"):
            with self.assertRaisesRegex(ValueError, "Runtime dependencies differ.*pnpm-lock.yaml"):
                runtime.verify_dependency_inputs(self.root, "a" * 40)

    def test_only_server_package_version_may_change(self):
        baseline = {"name": "immich", "version": "3.1.0", "dependencies": {"retained": "1.0.0"},
                    "devDependencies": {"compiler": "1.0.0"}, "scripts": {"start": "node dist/main.js"}}
        current = dict(baseline, version="3.1.96")
        self.assertTrue(runtime.same_dependency_input("server/package.json", json.dumps(baseline), json.dumps(current)))
        for field in ["dependencies", "devDependencies", "scripts"]:
            changed = dict(current, **{field: {"changed": "unverified"}})
            self.assertFalse(runtime.same_dependency_input("server/package.json", json.dumps(baseline), json.dumps(changed)))
        self.assertFalse(runtime.same_dependency_input("server/package.json", json.dumps(baseline), json.dumps(dict(current, version="unverified"))))
        self.assertFalse(runtime.same_dependency_input("package.json", json.dumps(baseline), json.dumps(current)))

    def test_runtime_api_version_must_match_release(self):
        args = argparse.Namespace(dist=self.dist, source_commit="a" * 40, version="3.1.97")
        with patch.object(runtime, "verify_dependency_inputs"):
            with self.assertRaisesRegex(ValueError, "server API package version"):
                runtime.build(args)

    def test_archive_replaces_complete_application_and_hashes_final_schema(self):
        old = {
            runtime.WEB_PREFIX + "_app/old.js": b"old client",
            runtime.WEB_PREFIX + "index.html": b"old app",
            runtime.PREFIX + "schema/index.js": b"old schema",
            runtime.PREFIX + "obsolete-service.js": b"obsolete compiled application",
            "usr/src/app/server/node_modules/retained/dependency.js": b"verified published dependency",
            "usr/src/app/server/bin/start.sh": b"old startup",
            runtime.PACKAGE_PATH: json.dumps({"name": "immich", "version": "3.1.0", "dependencies": {"retained": "1.0.0"}}).encode(),
        }
        layer = io.BytesIO()
        with tarfile.open(fileobj=layer, mode="w") as archive:
            for filename, content in old.items():
                runtime.add_bytes(archive, filename, content)
        config = {"config": {"Env": ["UNCHANGED=yes"]}, "rootfs": {}, "history": []}
        config_bytes = json.dumps(config).encode()
        config_id = hashlib.sha256(config_bytes).hexdigest()
        image_index = "b" * 64
        base = self.root / "published-base.tar.gz"
        with tarfile.open(base, "w:gz") as archive:
            runtime.add_bytes(archive, config_id, config_bytes)
            runtime.add_bytes(archive, "layer.gz", gzip.compress(layer.getvalue()))
            runtime.add_bytes(archive, "manifest.json", json.dumps([{"Config": config_id, "Layers": ["layer.gz"]}]).encode())
            runtime.add_bytes(archive, "index.json", json.dumps({"manifests": [{"digest": "sha256:" + image_index}]}).encode())
        baseline_schema = hashlib.sha256()
        baseline_schema.update((runtime.PREFIX + "schema/index.js").encode() + b"\0" + b"old schema")
        sample_schema = hashlib.sha256()
        for path, source in sorted(runtime.compiled_files(self.dist).items()):
            if path.startswith(runtime.PREFIX + "schema/"):
                sample_schema.update(path.encode() + b"\0" + source.read_bytes())
        output = self.root / "release"
        args = argparse.Namespace(base_archive=base, dist=self.dist, output_directory=output,
                                  source_commit="a" * 40, version="3.1.96",
                                  image="inhouse-photos-server:v3.1.96")
        with patch.object(runtime, "BASE_SHA", runtime.digest(base)), \
                patch.object(runtime, "BASE_INDEX", image_index), \
                patch.object(runtime, "BASE_SCHEMA_SHA", baseline_schema.hexdigest()), \
                patch.object(runtime, "UNIFIED_SCHEMA_SHA", sample_schema.hexdigest()), \
                patch.object(runtime, "verify_dependency_inputs"):
            with patch("builtins.print"):
                runtime.build(args)
        manifest = json.loads((output / "server-runtime-update.json").read_text())
        with tarfile.open(output / manifest["archiveFile"], "r:gz") as archive:
            layer_bytes = archive.extractfile("layer.tar").read()
        with tarfile.open(fileobj=io.BytesIO(layer_bytes), mode="r:") as archive:
            files = {entry.name: archive.extractfile(entry).read() for entry in archive if entry.isfile()}
        self.assertNotIn(runtime.PREFIX + "obsolete-service.js", files)
        self.assertNotIn(runtime.WEB_PREFIX + "_app/old.js", files)
        for name, source in runtime.gallery_files(self.gallery).items():
            self.assertEqual(files[name], source.read_bytes())
        self.assertEqual(manifest["gallerySha256"], runtime.gallery_digest(runtime.gallery_files(self.gallery)))
        self.assertNotEqual(manifest["imageConfigId"], manifest["imageId"])
        self.assertIn("sha256:" + runtime.UNIFIED_3197_IMAGE, manifest["compatibleServerImageIds"])
        self.assertIn("sha256:" + runtime.UNIFIED_3197_MANIFEST, manifest["compatibleServerImageIds"])
        self.assertEqual(files["usr/src/app/server/node_modules/retained/dependency.js"], b"verified published dependency")
        self.assertEqual(json.loads(files[runtime.PACKAGE_PATH])["version"], "3.1.96")
        self.assertEqual(files[runtime.PACKAGE_PATH], (self.root / "server/package.json").read_bytes())
        for filename, source in runtime.compiled_files(self.dist).items():
            self.assertEqual(files[filename], source.read_bytes())
        final_schema = hashlib.sha256()
        for filename in sorted(files):
            if filename.startswith(runtime.PREFIX + "schema/"):
                final_schema.update(filename.encode() + b"\0" + files[filename])
        self.assertEqual(manifest["databaseSchemaSha256"], final_schema.hexdigest())
        self.assertEqual(manifest["databaseMigrations"], "additive-upload-outbox")
        self.assertEqual(manifest["addedDatabaseMigrations"], [runtime.UPLOAD_MIGRATION])
        self.assertIn("sha256:" + runtime.STORAGE_SAVER_IMAGE, manifest["compatibleServerImageIds"])
        self.assertIn("sha256:" + runtime.DURABLE_UPLOAD_IMAGE, manifest["compatibleServerImageIds"])
        self.assertIn("sha256:" + runtime.UNIFIED_3196_IMAGE, manifest["compatibleServerImageIds"])


if __name__ == "__main__":
    unittest.main()
