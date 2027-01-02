"""Exercise the release composer against tiny real Git trees without a network."""
import contextlib
import io
import json
import os
import tempfile
import unittest
from unittest.mock import patch
from pathlib import Path

from inhouse.tests.check_reviewed_cores import check as reviewed_cores
from inhouse.review import prepare_branch, review, summary
from inhouse.photos import (
    Git, MISSING, Package, Problem, check_workspace, checkout_plugin, cli, compare, delivery,
    destination, digest, export, ios_version_merge, mobile_version_merge, propose, safe, stamp_only, translation_value, write,
)


class Composer(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.home = Path(self.temporary.name)
        self.root = self.home / "root with spaces"
        self.root.mkdir()
        self.repo = Git(self.root, True)
        self.repo.run("init", "-q", "-b", "main")
        self.repo.run("config", "core.autocrlf", "false")
        self.repo.run("config", "commit.gpgSign", "false")
        self.plugin = self.home / "extension"
        self.base = self.commit({
            "LICENSE": b"AGPL\n", "mobile/ui.dart": b"Immich\n", "mobile/obsolete": b"old\n",
            "mobile/pubspec.yaml": b"name: app\nversion: 3.1.0+10\n",
            "web/icon.png": b"\0PNG1", "server/name": b"Immich\n", "i18n/es.json": b'{"hello":"Immich"}\n',
            ".github/workflows/build.yml": b"upstream\n", "README.md": b"Upstream\n",
        })
        self.head = self.commit({
            "mobile/ui.dart": b"Inhouse\n", "mobile/obsolete": None,
            "mobile/pubspec.yaml": b"name: app\nversion: 3.1.111+5169\n",
            "desktop/Window.cs": b"new\n", "web/icon.png": b"\0PNG2", "web/photo album": b"fixture",
            "i18n/es.json": b'{"hello":"Inhouse Photos","own":"palabra"}\n',
            "android-update.json": b'{"version":"3.1.111"}\n',
            "updates/B.json": b'{"latest":"3.1.104"}\n', "Inhouse-Photos.apk": b"fake binary",
            ".github/workflows/build.yml": b"delivery\n", "README.md": b"Product\n",
        })

    def commit(self, changes):
        for name, data in changes.items():
            if data is not None:
                write(self.root / name, data)
            else:
                (self.root / name).unlink()
        self.repo.run("add", "-f", "--", ".")
        self.repo.run("commit", "-qm", "Fixture")
        return self.repo.commit("HEAD")

    def package(self):
        export(self.repo, self.base, "3.1.0", self.head, "1.0.0", self.plugin)
        return Package(self.plugin)

    def incoming(self, changes):
        self.repo.run("switch", "-q", "--detach", self.base)
        return self.commit(changes)

    def preview_host(self):
        package = self.package()
        code = Git(self.plugin, True)
        code.run("init", "-q", "-b", "inhouse-plugin")
        code.run("add", "-f", "--", ".")
        code.run("commit", "--no-gpg-sign", "-qm", "Initial extension")
        self.repo.run("fetch", "-q", self.plugin.as_posix(), "inhouse-plugin:refs/tags/inhouse-plugin-v1.0.0")
        lock = {
            "format": 1, "tree": package.manifest["tree"],
            "core": {"version": "3.1.0", "commit": self.base},
            "plugin": {"version": "1.0.0", "commit": code.commit("HEAD")},
        }
        self.commit({"inhouse/versions.json": json.dumps(lock).encode()})
        return lock

    def port(self):
        upstream = self.incoming({"mobile/ui.dart": b"Immich Next\n", "server/new": b"feature\n"})
        self.repo.run("tag", "v3.2.4", upstream)
        self.repo.run("switch", "-q", "--detach", self.head)
        tested = self.commit({
            "mobile/ui.dart": b"New APIs with Inhouse design\n", "server/new": b"feature\n",
            "mobile/pubspec.yaml": b"name: app\nversion: 3.1.111+5169\nnew: reviewed\n",
            "desktop/Second.cs": b"adapter-only source\n",
        })
        return upstream, tested

    def dual(self):
        upstream, tested = self.port()
        export(self.repo, self.base, "3.1.0", self.head, "1.1.0", self.plugin, adapters=[("3.2.4", tested)])
        return Package(self.plugin), upstream, tested

    def test_same_extension_assembles_both_reviewed_hosts_with_shared_sources(self):
        package, upstream, tested = self.dual()
        for host, reference in ((self.base, self.head), (upstream, tested)):
            tree, conflicts = package.assemble(self.repo, host)
            self.assertEqual(conflicts, [])
            self.assertGreater(compare(self.repo, tree, reference), 0)
            self.assertNotIn("android-update.json", self.repo.files(tree))
            self.assertNotIn("Inhouse-Photos.apk", self.repo.files(tree))
            self.assertNotIn("updates/B.json", self.repo.files(tree))
        port = package.for_core(upstream)
        self.assertEqual(port.version, "1.1.0")
        self.assertEqual(port.base["commit"], upstream)
        self.assertEqual(port.base["version"], "3.2.4")
        self.assertEqual(port.fallbacks(self.repo), package.fallbacks(self.repo))
        # Windows may spell the temporary directory using its short or long name.
        self.assertTrue(port.path("files/desktop/Window.cs").samefile(self.plugin / "files/desktop/Window.cs"))
        self.assertFalse((self.plugin / "adapters/3.2.4/files/desktop/Window.cs").exists())
        self.assertEqual(port.path("files/desktop/Second.cs").read_bytes(), b"adapter-only source\n")

    def test_three_reviewed_cores_keep_distinct_edits_and_share_the_preparation_script(self):
        second, reviewed2 = self.port()
        third = self.incoming({"mobile/ui.dart": b"Immich 3.3\n", "server/third": b"3.3\n"})
        self.repo.run("tag", "v3.3.6", third)
        self.repo.run("switch", "-q", "--detach", self.head)
        reviewed3 = self.commit({
            "mobile/ui.dart": b"Inhouse 3.3\n", "server/third": b"3.3\n",
            "desktop/Second.cs": b"migrated\n",
        })
        export(self.repo, self.base, "3.1.0", self.head, "1.2.0", self.plugin,
               adapters=[("3.3.6", reviewed3), ("3.2.4", reviewed2)])
        package = Package(self.plugin)
        for version, revision, reference in (
            ("3.1.0", self.base, self.head), ("3.2.4", second, reviewed2), ("3.3.6", third, reviewed3)
        ):
            with self.subTest(version=version):
                selected = package.for_release({"version": version, "commit": revision})
                self.assertEqual(selected.base["commit"], revision)
                tree, conflicts = selected.assemble(self.repo, revision)
                self.assertFalse(conflicts)
                self.assertGreater(compare(self.repo, tree, reference), 0)
                shared = self.plugin / "files/desktop/Window.cs"
                self.assertTrue(shared.samefile(selected.path("files/desktop/Window.cs")))
        self.assertEqual(package.for_core(third).path("files/desktop/Second.cs").read_bytes(), b"migrated\n")
        self.assertEqual(package.for_core(second).path("files/desktop/Second.cs").read_bytes(),
                         b"adapter-only source\n")
        self.assertEqual((self.plugin / "prepare-mobile.sh").read_bytes(),
                         (self.plugin / "prepare-mobile-3.2.4.sh").read_bytes())
        self.repo.run("switch", "-q", "--detach", third)
        other = self.commit({"server/extra": b"3.x\n"})
        for version, expected in (("3.2.3", second), ("3.3.1", third), ("3.4.0", third)):
            self.assertEqual(package.for_release({"version": version, "commit": other}).base["commit"], expected)

    def test_selects_nearest_reviewed_family_and_keeps_unseen_upstream_changes(self):
        package, upstream, _ = self.dual()
        self.repo.run("switch", "-q", "--detach", upstream)
        next_host = self.commit({"server/extra": b"unreviewed change\n"})
        for version in ("3.2.1", "3.2.10", "3.3.0", "4.0.0"):
            selected = package.for_release({"version": version, "commit": next_host})
            self.assertEqual(selected.base["commit"], upstream)
            tree, conflicts = selected.assemble(self.repo, next_host)
            self.assertEqual(conflicts, [])
            self.assertIn("desktop/Second.cs", self.repo.files(tree))
            self.assertEqual(self.repo.text("show", tree + ":server/extra"), "unreviewed change")
        for version in ("3.0.9", "3.1.1", "3.1.10"):
            self.assertIs(package.for_release({"version": version, "commit": next_host}), package)

    def test_nearest_base_still_rejects_conflicts_and_modified_package_files(self):
        package, upstream, _ = self.dual()
        self.repo.run("switch", "-q", "--detach", upstream)
        different = self.commit({"mobile/ui.dart": b"another change\n"})
        release = {"version": "3.2.4", "commit": different}
        candidate = package.for_release(release)
        with self.assertRaisesRegex(Problem, "needs review"):
            candidate.assemble(self.repo, different)
        _, conflicts = candidate.assemble(self.repo, different, True)
        self.assertEqual(conflicts, ["mobile/ui.dart"])
        write(self.plugin / "adapters/3.2.4/files/desktop/Second.cs", b"unverified")
        with self.assertRaisesRegex(Problem, "differs from"):
            package.for_release(release).assemble(self.repo, different, True)

    def test_ios_version_only_change_keeps_the_flutter_stamp(self):
        def info(version):
            return b"<plist><dict><key>CFBundleShortVersionString</key>\n  <string>" + version + b"</string></dict></plist>"
        base = info(b"3.2.4")
        target = info(b"3.2.3")
        plugin = info(b"$(FLUTTER_BUILD_NAME)")
        self.assertEqual(ios_version_merge(base, plugin, target), plugin)
        for invalid in [target + target, target.replace(b"<dict>", b"<dict><key>Permission</key><true/>"),
                        target.replace(b"  ", b"   "), info(b"bad"), b""]:
            self.assertIsNone(ios_version_merge(base, plugin, invalid))
        self.assertIsNone(ios_version_merge(base, info(b"3.1.112"), target))

    def test_review_uses_the_same_base_as_the_installed_command(self):
        package, upstream, _ = self.dual()
        extension = Git(self.plugin, True)
        extension.run("init", "-q", "-b", "inhouse-plugin")
        extension.run("add", "-f", "--", ".")
        extension.run("commit", "--no-gpg-sign", "-qm", "Independent extension")
        self.repo.run("fetch", "-q", self.plugin.as_posix(), "inhouse-plugin:refs/tags/inhouse-plugin-v1.1.0")
        self.repo.run("switch", "-q", "--detach", upstream)
        other = self.commit({"server/review": b"new\n"})
        self.repo.run("tag", "v3.2.3", other)
        self.repo.run("switch", "-q", "--detach", self.head)
        self.commit({"inhouse/versions.json": json.dumps({
            "format": 1, "tree": package.manifest["tree"],
            "core": {"version": "3.1.0", "commit": self.base},
            "plugin": {"version": "1.1.0", "commit": extension.commit("HEAD")},
        }).encode()})
        directory = self.home / "nearest"
        result = review(self.repo, "Immich", "3.2.3", directory)
        self.assertEqual(result["status"], "proposed")
        self.assertEqual(result["mergeBase"], {"version": "3.2.4", "commit": upstream})
        self.assertIn("3.2.4", summary(result))
        receipt = json.loads((directory / "propuesta/upgrade.json").read_bytes())
        self.assertIn("server/review", receipt["paths"])
        self.assertIn("desktop/Second.cs", receipt["paths"])
        with patch("inhouse.photos.HERE", self.plugin), contextlib.redirect_stdout(io.StringIO()):
            target = self.home / "assembled"
            self.assertEqual(cli(["assemble", str(target), "--cache", str(self.root),
                                  "--offline", "--core", "3.2.3"]), 0)
            self.assertEqual((target / "server/review").read_bytes(), b"new\n")
            self.assertEqual((target / "desktop/Second.cs").read_bytes(), b"adapter-only source\n")

    def test_mobile_snapshots_accept_only_exact_reviewed_cores_and_preserve_host(self):
        package, upstream, tested = self.dual()
        extension = Git(self.plugin, True)
        extension.run("init", "-q", "-b", "inhouse-plugin")
        extension.run("add", "-f", "--", ".")
        extension.run("commit", "-qm", "Reviewed adapter")
        self.repo.run("fetch", "-q", self.plugin.as_posix(), "inhouse-plugin:refs/tags/inhouse-plugin-v1.1.0")
        self.repo.run("switch", "-q", "--detach", self.head)
        lock = {"format": 1, "tree": package.manifest["tree"],
                "core": {"version": "3.1.0", "commit": self.base},
                "plugin": {"version": "1.1.0", "commit": extension.commit("HEAD")}}
        current = self.commit({"inhouse/versions.json": json.dumps(lock).encode()})
        # A tag can move locally. A build must still use the pinned commit.
        self.repo.run("tag", "-f", "v3.2.4", self.base)
        self.repo.run("tag", "v3.2.3", upstream)
        refs = self.repo.text("show-ref")
        self.assertEqual(reviewed_cores(self.repo, current, lock, self.home / "base", "3.1.0"), current)
        target = reviewed_cores(self.repo, current, lock, self.home / "updated", "3.2.4")
        self.assertGreater(compare(self.repo, self.repo.text("rev-parse", tested + "^{tree}"), target), 0)
        result = json.loads(self.repo.run("show", target + ":inhouse/versions.json").stdout)
        self.assertEqual(result["core"], {"version": "3.2.4", "commit": upstream})
        self.assertEqual(result["plugin"], lock["plugin"])
        with self.assertRaisesRegex(Problem, "reviewed"):
            reviewed_cores(self.repo, current, lock, self.home / "unreviewed", "3.2.3")
        self.assertEqual(self.repo.text("show-ref"), refs)
        self.assertEqual(self.repo.commit("HEAD"), current)
        self.assertEqual(self.repo.text("status", "--porcelain"), "")
        self.assertEqual(self.repo.text("diff", "--name-only", current, target, "--", ".github", "updates",
                                       "Inhouse-Photos.apk", "android-update.json"), "")

    def test_adapter_is_exact_and_unreviewed_tag_still_requires_merge_review(self):
        package, _, _ = self.dual()
        next_host = self.incoming({"mobile/ui.dart": b"new incompatible host\n"})
        self.assertIs(package.for_core(next_host), package)
        with self.assertRaisesRegex(Problem, "needs review"):
            package.assemble(self.repo, next_host)
        _, blocked = package.assemble(self.repo, next_host, True)
        self.assertEqual(blocked, ["mobile/ui.dart"])

    def test_tampered_port_does_not_change_default_and_cannot_be_applied(self):
        package, upstream, _ = self.dual()
        port = self.plugin / "adapters/3.2.4/plugin.json"
        port.write_bytes(port.read_bytes() + b" ")
        with self.assertRaisesRegex(Problem, "differs"):
            package.assemble(self.repo, upstream)
        self.assertEqual(package.assemble(self.repo, self.base)[1], [])

    def test_adapter_and_default_validate_the_same_shared_file(self):
        package, upstream, _ = self.dual()
        write(self.plugin / "files/desktop/Window.cs", b"altered")
        for host in (self.base, upstream):
            with self.assertRaisesRegex(Problem, "differs"):
                package.assemble(self.repo, host)

    def test_adapter_refuses_inconsistent_receipts_without_partial_output(self):
        self.port()
        changed = self.commit({"android-update.json": b'{"version":"9.9.9"}'})
        with self.assertRaisesRegex(Problem, "same release receipts"):
            export(self.repo, self.base, "3.1.0", self.head, "1.1.0", self.plugin, adapters=[("3.2.4", changed)])
        self.assertFalse(self.plugin.exists())

    def test_adapter_rejects_duplicate_or_unsafe_base(self):
        _, tested = self.port()
        for versions in (["../other"], ["3.1.0"], ["3.2.4", "3.2.4"]):
            with self.assertRaises(Problem):
                export(self.repo, self.base, "3.1.0", self.head, "1.1.0", self.plugin,
                       adapters=[(version, tested) for version in versions])
            self.assertFalse(self.plugin.exists())

    def test_new_mobile_dependencies_cannot_revert_an_already_published_version(self):
        package, upstream, tested = self.dual()
        self.repo.run("switch", "-q", "main")
        receipt = self.commit({"mobile/pubspec.yaml": b"name: app\nversion: 3.1.113+5171\nold: stable\n"})
        tree, _ = package.assemble(self.repo, upstream)
        with self.assertRaisesRegex(Problem, "mobile/pubspec.yaml"):
            compare(self.repo, tree, receipt)
        delivered = delivery(self.repo, tree, receipt)
        expected = b"name: app\nversion: 3.1.113+5171\nnew: reviewed\n"
        self.assertEqual(self.repo.run("show", delivered + ":mobile/pubspec.yaml").stdout, expected)
        applied = self.repo.text("commit-tree", delivered, "-m", "preserve signed app version")
        self.assertGreater(compare(self.repo, tree, applied), 0)

    def test_ambiguous_mobile_version_stops_upgrade_without_creating_a_patch(self):
        package, upstream, tested = self.dual()
        self.repo.run("switch", "-q", "main")
        self.commit({"mobile/pubspec.yaml": b"name: app\nversion: 3.1.113+5171\nversion: 3.1.99+5100\n"})
        tree, _ = package.assemble(self.repo, upstream)
        output = self.home / "ambiguous"
        with self.assertRaisesRegex(Problem, "release stamp"):
            propose(self.repo, {"version": "3.2.4", "commit": upstream}, package, tested, tree, "HEAD", output)
        self.assertFalse(output.exists())

    def test_proposal_switches_only_the_host_and_preserves_delivery(self):
        package, upstream, tested = self.dual()
        self.repo.run("switch", "-q", "main")
        plan = self.home / "plan"
        tree, _ = package.assemble(self.repo, upstream)
        old = self.repo.commit("HEAD")
        propose(self.repo, {"version": "3.2.4", "commit": upstream}, package, tested, tree, "HEAD", plan)
        data = json.loads((plan / "upgrade.json").read_text())
        self.assertEqual(data["components"]["plugin"]["version"], "1.1.0")
        self.assertEqual(data["components"]["core"]["commit"], upstream)
        self.assertIn("mobile/ui.dart", data["paths"])
        self.assertFalse(set(data["paths"]).intersection({
            ".github/workflows/build.yml", "android-update.json", "Inhouse-Photos.apk", "updates/B.json",
        }))
        self.assertEqual(old, self.repo.commit("HEAD"))
        self.assertEqual(self.repo.text("status", "--porcelain"), "")

    def prepare_core(self):
        lock = self.preview_host()
        original = self.repo.commit("HEAD")
        new = self.incoming({"server/extra": b"next\n", "updates/B.json": b"must stay outside\n"})
        self.repo.run("tag", "v3.2.0", new)
        self.repo.run("switch", "-q", "main")
        return original, new, lock

    def test_prepare_branch_is_local_and_repeatable(self):
        original, upstream, lock = self.prepare_core()
        index = self.repo.text("write-tree")
        first = prepare_branch(self.repo, "Immich", "v3.2.0")
        second = prepare_branch(self.repo, "Immich", "3.2.0")
        self.assertEqual(first["branch"], "actualizar/immich-3.2.0")
        self.assertIn("git switch actualizar/immich-3.2.0", summary(first))
        self.assertEqual(first["commit"], second["commit"])
        self.assertEqual(self.repo.commit(first["branch"]), first["commit"])
        self.assertEqual(self.repo.commit(first["branch"] + "^"), original)
        result = json.loads(self.repo.run("show", first["branch"] + ":inhouse/versions.json").stdout)
        self.assertEqual(result["plugin"], lock["plugin"])
        self.assertEqual(result["core"]["commit"], upstream)
        self.assertEqual(self.repo.text("diff", "--name-only", original, first["commit"]).splitlines(),
                         ["inhouse/versions.json", "server/extra"])
        self.assertEqual(self.repo.commit("HEAD"), original)
        self.assertEqual(self.repo.text("branch", "--show-current"), "main")
        self.assertEqual(self.repo.text("status", "--porcelain"), "")
        self.assertEqual(self.repo.text("write-tree"), index)

    def test_preparing_a_branch_never_moves_an_existing_branch_or_uses_an_uncommitted_pin(self):
        original, _, _ = self.prepare_core()
        self.repo.run("branch", "actualizar/immich-3.2.0", original)
        with self.assertRaisesRegex(Problem, "rama distinta"):
            prepare_branch(self.repo, "Immich", "3.2.0")
        self.assertEqual(self.repo.commit("actualizar/immich-3.2.0"), original)
        write(self.root / "inhouse/versions.json", b"work in progress\n")
        with self.assertRaisesRegex(Problem, "versions.json"):
            prepare_branch(self.repo, "Immich", "3.2.0")
        self.assertEqual((self.root / "inhouse/versions.json").read_bytes(), b"work in progress\n")
        self.assertEqual(self.repo.commit("HEAD"), original)

    def test_preparing_conflicting_or_installed_versions_does_not_create_branches(self):
        self.preview_host()
        new = self.incoming({"mobile/ui.dart": b"Different upstream change\n"})
        self.repo.run("tag", "v3.2.1", new)
        self.repo.run("switch", "-q", "main")
        refs = self.repo.text("show-ref", "--heads")
        self.assertEqual(prepare_branch(self.repo, "Immich", "3.2.1")["status"], "conflicts")
        self.assertEqual(prepare_branch(self.repo, "Inhouse", "1.0.0")["status"], "current")
        self.assertEqual(self.repo.text("show-ref", "--heads"), refs)

    def test_changes_to_the_rehearsed_patch_prevent_branch_creation(self):
        self.prepare_core()
        def damage(repo, component, requested, output):
            report = review(repo, component, requested, output)
            write(output / "propuesta/upgrade.patch", b"truncated")
            return report
        refs = self.repo.text("show-ref", "--heads")
        with patch("inhouse.review.review", side_effect=damage), self.assertRaisesRegex(Problem, "propuesta"):
            prepare_branch(self.repo, "Immich", "3.2.0")
        self.assertEqual(self.repo.text("show-ref", "--heads"), refs)

    def test_review_only_advances_one_core_and_keeps_delivery_and_index(self):
        lock = self.preview_host()
        original = self.repo.commit("HEAD")
        new = self.incoming({"server/extra": b"upstream\n"})
        self.repo.run("tag", "v3.2.0", new)
        self.repo.run("switch", "-q", "main")
        folder = self.home / "report"
        result = review(self.repo, "Immich", "v3.2.0", folder)
        self.assertEqual(result["status"], "proposed")
        self.assertEqual(result["core"]["commit"], new)
        self.assertEqual(result["plugin"], lock["plugin"])
        proposal = json.loads((folder / "propuesta/upgrade.json").read_bytes())
        self.assertEqual(proposal["paths"], ["inhouse/versions.json", "server/extra"])
        self.assertEqual(self.repo.commit("HEAD"), original)
        self.assertEqual(self.repo.text("status", "--porcelain"), "")

    def test_review_plugin_release_uses_numbers_and_never_runs_received_code(self):
        lock = self.preview_host()
        original = self.repo.commit("HEAD")
        changed = self.commit({"desktop/Window.cs": b"newer extension\n"})
        self.repo.run("switch", "-q", "--detach", original)
        path = self.home / "new extension"
        export(self.repo, self.base, "3.1.0", changed, "1.0.10", path)
        code = Git(path, True)
        code.run("init", "-q", "-b", "inhouse-plugin")
        write(path / "photos.py", b"raise RuntimeError('must never run')\n")
        code.run("add", "-f", "--", ".")
        code.run("commit", "--no-gpg-sign", "-qm", "Update")
        self.repo.run("fetch", "-q", path.as_posix(), "inhouse-plugin:refs/tags/inhouse-plugin-v1.0.10")
        output = self.home / "plugin update"
        report = review(self.repo, "Inhouse", " 1.0.10 ", output)
        self.assertEqual(report["core"], lock["core"])
        self.assertEqual(report["plugin"]["commit"], code.commit("HEAD"))
        self.assertEqual(report, json.loads((output / "revision.json").read_bytes()))
        self.assertIn("upgrade.patch", summary(report))
        self.assertEqual(self.repo.commit("HEAD"), original)
        self.assertEqual((self.root / "desktop/Window.cs").read_bytes(), b"new\n")
        branch = prepare_branch(self.repo, "Inhouse", "1.0.10")
        self.assertEqual(branch["branch"], "actualizar/inhouse-1.0.10")
        self.assertEqual(branch["core"], lock["core"])
        self.assertEqual(self.repo.text("show", branch["commit"] + ":desktop/Window.cs"), "newer extension")
        self.assertEqual(self.repo.commit("HEAD"), original)
        self.repo.run("tag", "inhouse-plugin-v1.0.11", code.commit("HEAD"))
        with self.assertRaisesRegex(Problem, "etiqueta"):
            review(self.repo, "Inhouse", "1.0.11", self.home / "bad")

    def test_review_keeps_conflicts_out_of_deployable_output(self):
        self.preview_host()
        new = self.incoming({"mobile/ui.dart": b"Different upstream change\n"})
        self.repo.run("tag", "v3.2.1", new)
        self.repo.run("switch", "-q", "main")
        folder = self.home / "incompatible"
        report = review(self.repo, "Immich", "3.2.1", folder)
        self.assertEqual(report["status"], "conflicts")
        self.assertEqual(report["conflicts"], ["mobile/ui.dart"])
        self.assertIn("revisar", summary(report))
        self.assertEqual(list(folder.iterdir()), [folder / "revision.json"])
        self.assertEqual(self.repo.text("status", "--porcelain"), "")

    def test_review_handles_current_version_and_rejects_bad_inputs(self):
        self.preview_host()
        report = review(self.repo, "Inhouse", "1.0.0", self.home / "current")
        self.assertEqual(report["status"], "current")
        self.assertIn("instalada", summary(report))
        for value in ["", "3.1.0/../main", "--help", "3.1.0\\n", "3.0.1", "3.2.0$(id)"]:
            with self.subTest(value=value), self.assertRaises(Problem):
                review(self.repo, "Immich", value, self.home / "bad")
        with self.assertRaises(Problem):
            review(self.repo, "otro", "1.0.0", self.home / "bad")
        self.assertFalse((self.home / "bad").exists())
        write(self.root / "desktop/Window.cs", b"local")
        with self.assertRaisesRegex(Problem, "Uncommitted"):
            review(self.repo, "Inhouse", "1.0.0", self.home / "bad")

    def test_roundtrip_including_artwork_removal_and_release_boundaries(self):
        package = self.package()
        tree, conflicts = package.assemble(self.repo, self.base)
        self.assertEqual(conflicts, [])
        self.assertEqual(compare(self.repo, tree, self.head), 8)
        self.assertFalse((self.plugin / "files/Inhouse-Photos.apk").exists())
        self.assertFalse((self.plugin / "files/updates/B.json").exists())
        self.assertFalse((self.plugin / "files/.github/workflows/build.yml").exists())
        self.assertEqual((self.plugin / "files/web/icon.png").read_bytes(), b"\0PNG2")
        self.assertEqual(package.manifest["remove"], ["mobile/obsolete"])
        self.assertEqual(package.manifest["patches"][0]["path"], "patches/mobile.patch")
        product = delivery(self.repo, tree, self.head)
        output = self.home / "assembled"
        with destination(output) as out:
            self.repo.materialize(product, out)
        self.assertFalse((output / "Inhouse-Photos.apk").exists())
        for key in self.repo.files(self.head):
            if key != "Inhouse-Photos.apk":
                self.assertEqual((output / key).read_bytes(), (self.root / key).read_bytes(), key)
        self.assertEqual(self.repo.text("status", "--porcelain"), "")
        self.assertEqual(self.repo.commit("HEAD"), self.head)

    def test_tampering_overlay_patch_or_receipt_stops_before_use(self):
        package = self.package()
        for name in ["files/desktop/Window.cs", "patches/mobile.patch", "catalogue/android-update.json"]:
            with self.subTest(name=name):
                file = self.plugin / name
                data = file.read_bytes()
                file.write_bytes(data + b"\n")
                with self.assertRaisesRegex(Problem, "differs"):
                    package.assemble(self.repo, self.base)
                    package.fallbacks(self.repo)
                file.write_bytes(data)
        package.manifest["tree"] = "a" * 40
        with self.assertRaisesRegex(Problem, "Reassembled"):
            package.rebuild(self.repo, self.base)

    def test_plugin_branch_is_independent_and_does_not_execute_received_code(self):
        package = self.package()
        plug = Git(self.plugin, True)
        plug.run("init", "-q", "-b", "inhouse-plugin")
        write(self.plugin / "photos.py", b"raise RuntimeError('must never run')\n")
        plug.run("add", "-f", "--", ".")
        plug.run("commit", "--no-gpg-sign", "-qm", "Extension")
        self.repo.run("fetch", "-q", self.plugin.as_posix(), "inhouse-plugin:refs/inhouse/test")
        copy = checkout_plugin(self.repo, "refs/inhouse/test", self.home / "copy")
        self.assertEqual(copy.rebuild(self.repo, self.base), package.manifest["tree"])
        with self.assertRaises(Problem):
            checkout_plugin(self.repo, self.base, self.home / "wrong")
        with self.assertRaisesRegex(Problem, "Missing"):
            self.repo.release("https://example.invalid", "v3.5.0")

    def test_cli_export_pin_verify_assemble_propose_and_standalone(self):
        local = self.root / "inhouse"
        local.mkdir()
        lock = local / "versions.json"
        common = ["--lock", str(lock), "--offline"]
        base = ["--core", "3.1.0", "--core-ref", self.base]
        with patch("inhouse.photos.HERE", local), contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(cli(["export", str(self.plugin), "--version", "1.0.0", *base, *common]), 0)
            code = Git(self.plugin, True)
            code.run("init", "-q", "-b", "inhouse-plugin")
            code.run("add", "-f", "--", ".")
            code.run("commit", "--no-gpg-sign", "-qm", "Extension")
            self.repo.run("fetch", "-q", self.plugin.as_posix(), "inhouse-plugin:refs/inhouse/test")
            self.assertEqual(cli(["pin", "--plugin-ref", "refs/inhouse/test", *base, *common]), 0)
            self.commit({})  # The lock belongs to the product, not the simulated next upstream commit.
            self.assertEqual(cli(["verify", *common]), 0)
            self.assertEqual(cli(["assemble", str(self.home / "product"), *common]), 0)
            self.assertEqual(cli(["assemble", str(self.home / "upstream"), "--core-only", *common]), 0)
            self.assertEqual((self.home / "upstream/mobile/ui.dart").read_bytes(), b"Immich\n")
            self.assertEqual((self.home / "product/mobile/ui.dart").read_bytes(), b"Inhouse\n")
            newer = self.incoming({"server/new": b"independent upstream code\n"})
            self.repo.run("switch", "-q", "main")
            self.assertEqual(cli(["propose", str(self.home / "trial"), "--core-ref", newer,
                                  "--core", "3.2.0", *common]), 0)
            self.assertTrue((self.home / "trial/upgrade.patch").is_file())
        with patch("inhouse.photos.HERE", self.plugin), contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(cli(["assemble", str(self.home / "own"), "--cache", str(self.root), "--offline"]), 0)
            self.assertEqual((self.home / "own/mobile/ui.dart").read_bytes(), b"Inhouse\n")
            self.assertEqual((self.home / "own/android-update.json").read_bytes(),
                             (self.root / "android-update.json").read_bytes())

    def test_proposal_is_rehearsed_and_keeps_signed_artifacts_and_channel_b(self):
        package = self.package()
        newer = self.incoming({"server/new": b"upstream code\n", "mobile/extra.png": b"\0New\n"})
        tree, _ = package.assemble(self.repo, newer)
        self.repo.run("switch", "-q", "main")
        output = self.home / "upgrade"
        core = {"commit": newer, "version": "3.2.0"}
        count = propose(self.repo, core, package, self.head, tree, "HEAD", output)
        self.assertEqual(count, 3)
        self.assertEqual(self.repo.text("status", "--porcelain"), "")
        patch = (output / "upgrade.patch").read_bytes()
        receipt = json.loads((output / "upgrade.json").read_bytes())
        self.assertEqual(digest(patch), receipt["patchSha256"])
        self.assertEqual(receipt["paths"], ["inhouse/versions.json", "mobile/extra.png", "server/new"])
        self.assertEqual(receipt["components"]["core"], core)
        self.repo.run("apply", "--index", "-", data=patch)
        self.assertEqual(self.repo.text("write-tree"), receipt["to"])
        self.assertEqual((self.root / "Inhouse-Photos.apk").read_bytes(), b"fake binary")
        self.assertEqual((self.root / "updates/B.json").read_bytes(), b'{"latest":"3.1.104"}\n')

    def test_uncommitted_files_cannot_be_certified_for_release(self):
        write(self.root / "README.md", b"Changes to docs")
        check_workspace(self.repo)
        write(self.root / "mobile/new.dart", b"work in progress")
        with self.assertRaisesRegex(Problem, "mobile/new.dart"):
            check_workspace(self.repo)
        self.repo.run("add", "--", "mobile/new.dart")
        with self.assertRaisesRegex(Problem, "mobile/new.dart"):
            check_workspace(self.repo)

    def test_upgrade_separate_core_and_keep_custom_translations_and_build_number(self):
        package = self.package()
        newer = self.incoming({
            "server/new": b"upstream code\n", "i18n/es.json": b'{"hello":"Immich storage","place":"Casa"}\n',
            "mobile/pubspec.yaml": b"name: app\nversion: 3.2.0+11\n",
        })
        result, conflicts = package.assemble(self.repo, newer)
        self.assertEqual(conflicts, [])
        self.assertEqual(self.repo.text("show", result + ":server/new"), "upstream code")
        self.assertEqual(self.repo.text("show", result + ":mobile/ui.dart"), "Inhouse")
        self.assertIn("3.1.111+5169", self.repo.text("show", result + ":mobile/pubspec.yaml"))
        translations = json.loads(self.repo.text("show", result + ":i18n/es.json"))
        self.assertEqual(translations, {"hello": "Inhouse Photos storage", "place": "Casa", "own": "palabra"})
        with self.assertRaisesRegex(Problem, "server/new"):
            compare(self.repo, result, self.head)

    def test_conflict_requires_explicit_non_deployable_review(self):
        package = self.package()
        newer = self.incoming({"mobile/ui.dart": b"changed upstream\n"})
        with self.assertRaisesRegex(Problem, "mobile/ui.dart"):
            package.assemble(self.repo, newer)
        tree, paths = package.assemble(self.repo, newer, allow_conflicts=True)
        self.assertEqual(paths, ["mobile/ui.dart"])
        self.assertIn("<<<<<<<", self.repo.text("show", tree + ":mobile/ui.dart"))
        self.assertEqual(self.repo.text("status", "--porcelain"), "")

    def test_release_stamp_cannot_hide_source_changes(self):
        package = self.package()
        tree = package.rebuild(self.repo, self.base)
        name = "mobile/pubspec.yaml"
        stamp = self.commit({name: b"name: app\nversion: 3.1.112+5170\n"})
        self.assertTrue(stamp_only(self.repo, self.repo.files(self.head)[name], self.repo.files(stamp)[name]))
        compare(self.repo, tree, stamp)
        current = delivery(self.repo, tree, stamp)
        self.assertEqual(self.repo.files(current)[name], self.repo.files(stamp)[name])
        changed = self.commit({name: b"name: different\nversion: 3.1.113+5171\n"})
        with self.assertRaisesRegex(Problem, "pubspec"):
            compare(self.repo, tree, changed)
        self.assertIsNone(mobile_version_merge(self.repo, b"no version\n", b"", b""))

    def test_web_receipts_change_only_static_download_fields(self):
        installer = "https://github.com/miguelcoxcaballero/Inhouse-Photos/releases/download/"
        def receipts(version):
            windows = {"Version": version,
                       "InstallerUrl": installer + "server-v" + version + "/Inhouse-Photos-Server-Setup.exe",
                       "Sha256": "b" * 64, "FullInstallerUrl": installer + "server-v" + version + "/Inhouse-Photos-Server-Full-Setup.exe",
                       "FullInstallerSha256": "a" * 64}
            android = {"version": version, "apkUrl": installer + "v" + version + "-a/Inhouse-Photos.apk",
                       "sha256": "d" * 64}
            catalogue = json.dumps({"windows": windows, "android": android}, separators=(",", ":"))
            html = (f'<a data-download="windows" data-version="{version}" href="{windows["FullInstallerUrl"]}">PC</a>'
                    f'<small data-download-version="android">Android 8 o posterior · ARM64 · Versión {version}</small>'
                    f'<a data-download-checksum="android" href="{installer}v{version}-a/android-update.json">Verificar</a>')
            pairing = f'<a data-download="android" data-version="{version}" href="{android["apkUrl"]}">APK</a>'.encode()
            return {"portal/index.html": html.encode(), "windows-server-update.json": json.dumps(windows).encode(),
                    "portal/vincular.html": pairing, "downloads/public-site/vincular.html": pairing,
                    "android-update.json": json.dumps(android).encode(),
                    "portal/download-catalogue.js": f"window.InhousePhotosDownloads.applyLatest({catalogue});\n".encode()}
        old = self.commit(receipts("3.1.105"))
        fresh = self.commit(receipts("3.1.111"))
        compare(self.repo, old, fresh)
        self.assertEqual(self.repo.files(delivery(self.repo, old, fresh)), self.repo.files(fresh))
        # The new plugin changes layout and adds a download action. Keep its
        # templates and use the older host's receipts for BOTH HTML and JS.
        extension = receipts("3.1.111")
        extension["portal/index.html"] += b"<main>New layout</main>"
        extension["portal/servidor/index.html"] = extension["portal/vincular.html"]
        revised = self.commit(extension)
        replacement = delivery(self.repo, revised, old)
        compare(self.repo, revised, self.repo.text("commit-tree", replacement, "-m", "trial"))
        for path, content in extension.items():
            self.assertEqual(self.repo.run("show", replacement + ":" + path).stdout,
                             content.replace(b"3.1.111", b"3.1.105"))
        # Invalid origins cannot be substituted, even when rendering a new page.
        invalid = self.commit({"windows-server-update.json":
                               receipts("3.1.105")["windows-server-update.json"].replace(b"github.com", b"example.org")})
        safe = self.repo.files(delivery(self.repo, revised, invalid))
        for path in ("portal/download-catalogue.js", "portal/index.html", "portal/servidor/index.html"):
            self.assertEqual(safe[path], self.repo.files(revised)[path])
        self.commit({**receipts("3.1.111"), "portal/servidor/index.html": None})
        bad = self.commit({"portal/index.html": receipts("3.1.111")["portal/index.html"] + b"<i>Another template</i>"})
        with self.assertRaisesRegex(Problem, "index.html"):
            compare(self.repo, old, bad)
        other = self.commit({"portal/index.html": receipts("3.1.111")["portal/index.html"],
                             "portal/vincular.html": receipts("3.1.111")["portal/vincular.html"] + b"<script></script>"})
        with self.assertRaisesRegex(Problem, "vincular.html"):
            compare(self.repo, old, other)
        mismatch = self.commit({"portal/index.html": receipts("3.1.111")["portal/index.html"],
                                "windows-server-update.json": receipts("3.1.112")["windows-server-update.json"]})
        with self.assertRaisesRegex(Problem, "download-catalogue"):
            compare(self.repo, old, mismatch)

    def test_clean_export_is_deterministic_and_never_overwrites(self):
        package = self.package()
        pristine = self.home / "second"
        second = export(self.repo, self.base, "3.1.0", self.head, "1.0.0", pristine)
        self.assertEqual(package.manifest, second)
        for file in self.plugin.rglob("*"):
            if file.is_file():
                self.assertEqual(file.read_bytes(), (pristine / file.relative_to(self.plugin)).read_bytes())
        with self.assertRaisesRegex(Problem, "unchanged"):
            self.package()
        with self.assertRaises(Problem):
            with destination(self.home / "unfinished") as folder:
                write(folder / "test", b"x")
                raise Problem("interrupted")
        self.assertFalse((self.home / "unfinished").exists())

    def test_reject_malformed_manifest_and_link(self):
        package = self.package()
        package.manifest["remove"].append(".github/workflows/a.yml")
        with self.assertRaisesRegex(Problem, "Invalid removal"):
            package.rebuild(self.repo, self.base)
        for name in ("", "../secret", ".Git/config", "files/C:/data", "x\\y", "dir./x", "/root", "x\nz"):
            with self.subTest(name=name), self.assertRaises(Problem):
                safe(name)
        if os.name == "posix":
            (self.plugin / "leak").symlink_to(self.root, target_is_directory=True)
            with self.assertRaisesRegex(Problem, "unsafe"):
                package.read("leak/LICENSE")

    def test_metadata_merge_never_silently_discards_a_manual_translation(self):
        self.assertEqual(translation_value({"a":{"name":"Immich"}}, {"a":{"name":"Inhouse Photos"}},
                                           {"a":{"name":"Use Immich","key":"ok"}}),
                         {"a":{"name":"Use Inhouse Photos","key":"ok"}})
        self.assertIs(translation_value("Immich", "Inhouse Photos", MISSING), MISSING)
        with self.assertRaises(Problem):
            translation_value("title", "Título", "Cabecera")


if __name__ == "__main__":
    unittest.main()
