#!/usr/bin/env python3
"""Assemble Immich and the independently versioned Inhouse build extension.

Uses a disposable Git index. No checkout, merge or reset runs against a developer's
working tree. Python >= 3.10 and Git >= 2.43 for three-way core upgrades.
"""
from __future__ import annotations

import argparse
import contextlib
import hashlib
import json
import os
import re
import subprocess
import sys
import tempfile
from collections import Counter
from pathlib import Path
from typing import NamedTuple

HERE = Path(__file__).resolve().parent
DEFAULT_LOCK = HERE / "versions.json"
UPSTREAM = "https://github.com/immich-app/immich.git"
INHOUSE = "https://github.com/miguelcoxcaballero/Inhouse-Photos.git"
TAG = "inhouse-plugin-v"
HEX = re.compile(r"[0-9a-f]{40}")
VERSION = re.compile(r"(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)")
RELEASE_LINE = rb"^version: [0-9]+\.[0-9]+\.[0-9]+\+[0-9]+$"
ARTIFACTS = {"Inhouse-Photos.apk", "Inhouse-Photos-Android.zip", "SHA256SUMS.txt"}
# These are a release's receipts and developer infrastructure, not application
# code. No source directory (including Windows, the portal or vendor) is omitted.
EXTERNAL = {
    "updates", ".github", "inhouse", "docs", "README.md", "CONTRIBUTING.md",
    "android-update.json", "ios-update.json", "windows-server-update.json", "altstore-source.json",
} | ARTIFACTS
SNAPSHOTS = ("android-update.json", "windows-server-update.json", "ios-update.json", "altstore-source.json")
COMPONENTS = {
    "mobile": "mobile", "server": "server", "i18n": "translations", "desktop": "windows",
    "portal": "portal", "downloads": "portal", "web": "web", "vendor": "services",
    "docker": "deployment", "packages": "packages",
}


class Problem(Exception):
    pass


class Entry(NamedTuple):
    mode: str
    oid: str


def application(name):
    return name.split("/", 1)[0] not in EXTERNAL and not name.startswith("RELEASE_NOTES_")


def safe(name):
    if not isinstance(name, str) or not name or len(name) > 4096 or any(ord(c) < 32 for c in name):
        raise Problem("Invalid path in extension")
    if "\\" in name or ":" in name or name.startswith("/") or any(
        part.lower() in {"", ".", "..", ".git"} or part.endswith((" ", ".")) for part in name.split("/")
    ):
        raise Problem(f"Unsafe extension path: {name!r}")
    return name


def digest(data):
    return hashlib.sha256(data).hexdigest()


def encode(document):
    return (json.dumps(document, ensure_ascii=False, indent=2, sort_keys=True) + "\n").encode()


def write(file, data):
    file.parent.mkdir(parents=True, exist_ok=True)
    file.write_bytes(data)


def checked_version(value):
    if not isinstance(value, str) or not VERSION.fullmatch(value):
        raise Problem("Expected a numbered release, e.g. 3.1.0")
    return value


def oid(value):
    if not isinstance(value, str) or not HEX.fullmatch(value):
        raise Problem("Expected the full commit or tree ID")
    return value


@contextlib.contextmanager
def destination(path):
    target = Path(path).absolute()
    if target.exists() or target.is_symlink():
        raise Problem(f"Choose a new output directory. Kept {target} unchanged.")
    target.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=target.parent, prefix=".inhouse-") as staging:
        work = Path(staging) / "build"
        work.mkdir()
        yield work
        if target.exists() or target.is_symlink():
            raise Problem(f"Destination appeared during build: {target}")
        work.rename(target)


class Git:
    def __init__(self, root, offline=False):
        self.root = Path(root).resolve()
        self.offline = offline
        self.env = os.environ.copy()
        for key in ("GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_PREFIX", "GIT_COMMON_DIR"):
            self.env.pop(key, None)
        self.env.update(GIT_NO_REPLACE_OBJECTS="1", GIT_LITERAL_PATHSPECS="1", LC_ALL="C")
        self.env.update(GIT_AUTHOR_NAME="Inhouse build", GIT_AUTHOR_EMAIL="build@inhouse.invalid",
                        GIT_COMMITTER_NAME="Inhouse build", GIT_COMMITTER_EMAIL="build@inhouse.invalid")

    def run(self, *args, data=None, allowed=(0,), env=None):
        options = ("-c", "core.autocrlf=false", "-c", "core.quotePath=true", "-c", "core.fsmonitor=false")
        if args[0] == "status":
            # Check a developer's actual checkout using its native EOL convention.
            options = ("-c", "core.fsmonitor=false")
        result = subprocess.run(["git", *options, "-C", str(self.root), *args], env=env or self.env,
                                input=data, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        if result.returncode not in allowed:
            raise Problem(result.stderr.decode(errors="replace").strip() or f"git {args[0]} failed")
        return result

    def text(self, *args, **kwargs):
        return self.run(*args, **kwargs).stdout.decode().strip()

    def commit(self, ref):
        return oid(self.text("rev-parse", "--verify", "--end-of-options", ref + "^{commit}"))

    def release(self, url, tag, expected=None):
        # Fetch into a private ref. Never move main, the active branch or a user's tag.
        if expected:
            oid(expected)
            if self.run("cat-file", "-e", expected + "^{commit}", allowed=(0, 1, 128)).returncode == 0:
                return self.commit(expected)
        ref = "refs/inhouse/releases/" + tag
        for local in (ref, "refs/tags/" + tag):
            result = self.run("rev-parse", "--verify", "--quiet", local + "^{commit}", allowed=(0, 1))
            if result.returncode == 0 and (not expected or self.commit(local) == expected):
                return self.commit(local)
        if self.offline:
            raise Problem(f"Missing {tag} locally. Fetch the locked release once before using --offline.")
        self.run("fetch", "--no-tags", "--depth=1", "--no-write-fetch-head", url, "refs/tags/" + tag + ":" + ref)
        actual = self.commit(ref)
        if expected and actual != expected:
            raise Problem(f"The published tag {tag} does not match the pinned commit")
        return actual

    def files(self, tree):
        result = {}
        for row in self.run("ls-tree", "-rz", "--full-tree", oid(tree)).stdout.split(b"\0"):
            if not row:
                continue
            head, path = row.split(b"\t", 1)
            mode, _, sha = head.decode().split()
            result[path.decode()] = Entry(mode, sha)
        return result

    def blobs(self, ids):
        ordered = sorted(set(ids))
        if not ordered:
            return {}
        raw = self.run("cat-file", "--batch", data=("\n".join(map(oid, ordered)) + "\n").encode()).stdout
        blobs = {}
        offset = 0
        for expected in ordered:
            end = raw.index(b"\n", offset)
            name, kind, size = raw[offset:end].decode().split()
            if kind != "blob" or name != expected:
                raise Problem("Missing source blob")
            offset = end + 1
            blobs[name] = raw[offset:offset + int(size)]
            offset += int(size) + 1
        return blobs

    @contextlib.contextmanager
    def index(self, tree):
        with tempfile.TemporaryDirectory(prefix="inhouse-index-") as folder:
            env = dict(self.env, GIT_INDEX_FILE=str(Path(folder) / "index"))
            self.run("read-tree", oid(tree), env=env)
            yield env

    def update(self, env, changes):
        if not changes:
            return
        records = []
        for name, item in sorted(changes.items()):
            mode, sha = item if item else ("0", "0" * 40)
            records.append(f"{mode} {oid(sha)}\t{safe(name)}\0")
        self.run("update-index", "-z", "--index-info", data="".join(records).encode(), env=env)

    def projected(self, old, changes):
        with self.index(old) as env:
            self.update(env, changes)
            return oid(self.text("write-tree", env=env))

    def materialize(self, tree, folder):
        with self.index(tree) as env:
            # The output is a new directory. Do not perform an in-place checkout.
            self.run("checkout-index", "--all", "--prefix=" + folder.resolve().as_posix() + "/", env=env)


def differences(left, right, include=application):
    return {key: right.get(key) for key in sorted(set(left) | set(right))
            if include(key) and left.get(key) != right.get(key)}


def record(path, data):
    return {"path": safe(path), "sha256": digest(data)}


def export(repo, base, base_version, source, version, destination_path, *, adapters=()):
    checked_version(version)
    checked_version(base_version)
    base, source = repo.commit(base), repo.commit(source)
    original, current = repo.files(base), repo.files(source)
    changes = differences(original, current)
    if not changes:
        raise Problem("There are no application changes to export")
    ids = {item.oid for item in changes.values() if item}
    ids.update(original[p].oid for p, item in changes.items() if item and p in original)
    ids.update(current[n].oid for n in (*SNAPSHOTS, "LICENSE") if n in current)
    data = repo.blobs(ids)
    removals, raw, patches, groups = [], [], [], {}
    totals = Counter()
    expected = repo.projected(base, changes)
    with destination(destination_path) as out:
        for path, entry in changes.items():
            safe(path)
            component = COMPONENTS.get(path.split("/", 1)[0], "integration")
            totals[component] += 1
            if not entry:
                removals.append(path)
                continue
            if entry.mode not in ("100644", "100755"):
                raise Problem(f"Unsupported file type in overlay: {path}")
            contents = data[entry.oid]
            if path not in original or b"\x00" in contents or b"\x00" in data[original[path].oid]:
                raw.append({**record(path, contents), "mode": entry.mode})
                write(out / "files" / path, contents)
            else:
                groups.setdefault(component, []).append(path)
        for component, names in sorted(groups.items()):
            # Text edits are grouped by subsystem. Keep additions and artwork as
            # normal files so designers and developers can work on them directly.
            blocks = []
            for offset in range(0, len(names), 64):
                blocks.append(repo.run("diff", "--text", "--no-color", "--no-renames", "--full-index",
                                       "--no-ext-diff", "--no-textconv", "--src-prefix=a/", "--dst-prefix=b/",
                                       "--diff-algorithm=myers", "--unified=3", base, source, "--",
                                       *names[offset:offset+64]).stdout)
            content = b"".join(blocks)
            path = "patches/" + component + ".patch"
            write(out / path, content)
            patches.append({**record(path, content), "count": len(names)})
        catalogue = []
        for path in SNAPSHOTS:
            if path in current:
                content = data[current[path].oid]
                write(out / "catalogue" / path, content)
                catalogue.append(record(path, content))
        document = {
            "format": 1, "name": "inhouse-photos", "version": version,
            "base": {"version": base_version, "commit": base, "tree": repo.text("rev-parse", base+"^{tree}")},
            "source": source, "tree": expected, "components": dict(totals),
            "files": raw, "patches": patches, "remove": removals, "catalogue": catalogue,
        }
        # A reviewed port is a separate delta from a second pristine upstream
        # commit. Share unchanged artwork, sources and patches by verified path.
        seen = {base}
        for target, target_source in sorted(adapters):
            target = checked_version(target)
            if target == base_version or target in document.get("adapters", {}):
                raise Problem("Each Immich version must be listed only once")
            target_base = repo.release(UPSTREAM, "v" + target)
            if target_base in seen:
                raise Problem("An Immich base cannot have two adapters")
            seen.add(target_base)
            name = "adapters/" + target + "/plugin.json"
            with tempfile.TemporaryDirectory(prefix="inhouse-port-") as temp:
                draft = Path(temp) / "port"
                port = export(repo, target_base, target, target_source, version, draft)
                if port["catalogue"] != catalogue:
                    raise Problem("Adapters must use the same release receipts as the primary build")
                folder = out / "adapters" / target
                shared = []
                for group in ("files", "patches", "catalogue"):
                    for path in sorted((draft / group).rglob("*")):
                        if not path.is_file():
                            continue
                        location = path.relative_to(draft).as_posix()
                        shared_bytes = path.read_bytes()
                        default = out / location
                        if default.is_file() and default.read_bytes() == shared_bytes:
                            shared.append(location)
                        else:
                            write(folder / location, shared_bytes)
                port["shared"] = shared
                raw = encode(port)
                write(out / name, raw)
                document.setdefault("adapters", {})[target] = {
                    "commit": target_base, "sha256": digest(raw),
                }

        write(out / "plugin.json", encode(document))
        write(out / "photos.py", Path(__file__).read_bytes())
        write(out / ".gitattributes", b"* -text\n*.patch diff\n")
        if "LICENSE" in current:
            write(out / "LICENSE", data[current["LICENSE"].oid])
        readme = HERE / "PLUGIN.md"
        if readme.exists():
            write(out / "README.md", readme.read_bytes())
        # Ship the reproducible platform code generation entry point with
        # reviewed releases. It is run separately, never during composition.
        preparation = HERE / "prepare-mobile.sh"
        if document.get("adapters") and preparation.is_file():
            write(out / preparation.name, preparation.read_bytes())
            if "3.2.4" in document["adapters"]:
                # Retain the standalone entry point used by 1.1.0 hosts.
                write(out / "prepare-mobile-3.2.4.sh", preparation.read_bytes())
        package = Package(out)
        if package.rebuild(repo, base) != expected:
            raise Problem("Round-trip verification failed")
        for adapter in document.get("adapters", {}).values():
            target = adapter["commit"]
            package.for_core(target).rebuild(repo, target)
    return document


class Package:
    def __init__(self, root, *, _port=None):
        self.root = Path(root).resolve()
        self.prefix = ""
        self.shared = set()
        if _port is None:
            self.manifest = json.loads(self.read("plugin.json"))
        else:
            version, checksum = _port
            self.prefix = "adapters/" + checked_version(version) + "/"
            self.manifest = json.loads(self.read("plugin.json", checksum))
            if "adapters" in self.manifest or self.manifest["base"]["version"] != version:
                raise Problem("Unexpected adapter base")
            for name in self.manifest["shared"]:
                if not safe(name).startswith(("files/", "patches/", "catalogue/")) or name in self.shared:
                    raise Problem("Invalid shared file")
                self.shared.add(name)
        if self.manifest.get("format") != 1 or self.manifest.get("name") != "inhouse-photos":
            raise Problem("Unknown plugin format")
        self.version = checked_version(self.manifest["version"])
        self.base = self.manifest["base"]
        checked_version(self.base["version"])
        oid(self.base["commit"])
        oid(self.base["tree"])
        oid(self.manifest["tree"])

        self.adapters = {}
        for version, info in self.manifest.get("adapters", {}).items():
            commit = oid(info["commit"])
            if commit in self.adapters or self.base["commit"] == commit or self.base["version"] == version:
                raise Problem("Duplicate adapter")
            checksum = info["sha256"]
            if not isinstance(checksum, str) or not re.fullmatch(r"[a-f0-9]{64}", checksum):
                raise Problem("Invalid adapter digest")
            self.adapters[commit] = (checked_version(version), checksum)

    def for_core(self, commit):
        """Use a port only on the exact reviewed upstream revision."""
        if commit not in self.adapters:
            return self
        adapter = Package(self.root, _port=self.adapters[commit])
        if adapter.base["commit"] != commit or adapter.version != self.version:
            raise Problem("Adapter does not match the selected components")
        if adapter.manifest["catalogue"] != self.manifest["catalogue"]:
            raise Problem("Adapter changes the release receipts")
        return adapter

    def for_release(self, core):
        """Select a merge base. Only an exact commit ever skips the three-way merge."""
        target = oid(core["commit"])
        if target == self.base["commit"] or target in self.adapters or not self.adapters:
            return self.for_core(target)

        def numbers(version):
            return tuple(map(int, checked_version(version).split(".")))

        wanted = numbers(core["version"])
        candidates = {numbers(self.base["version"]): self.base["commit"]}
        for commit, (version, _) in self.adapters.items():
            candidates[numbers(version)] = commit
        family = [v for v in candidates if v[:2] == wanted[:2]]
        if family:
            best = min(family, key=lambda version: (abs(version[2] - wanted[2]), version))
        else:
            previous = [v for v in candidates if v < wanted]
            if not previous:
                return self
            best = max(previous)
        return self.for_core(candidates[best])

    def path(self, name):
        name = safe(name)
        path = self.root / (name if name in self.shared else self.prefix + name)
        if path.is_symlink() or not path.resolve().is_relative_to(self.root) or not path.is_file():
            raise Problem(f"Missing or unsafe package file: {name}")
        return path

    def read(self, name, checksum=None):
        data = self.path(name).read_bytes()
        if checksum is not None and digest(data) != checksum:
            raise Problem(f"Content differs from the plugin manifest: {name}")
        return data

    def rebuild(self, repo, core):
        base = self.base
        if core != base["commit"] or repo.text("rev-parse", oid(core)+"^{tree}") != base["tree"]:
            raise Problem("The source core does not match the plugin's authoring base")
        changes, paths, locations = {}, [], []
        for name in self.manifest["remove"]:
            if not application(safe(name)) or name in changes:
                raise Problem("Invalid removal")
            changes[name] = None
        for item in self.manifest["files"]:
            name = safe(item["path"])
            if not application(name) or name in changes or item["mode"] not in ("100644", "100755"):
                raise Problem("Invalid overlay file")
            self.read("files/" + name, item["sha256"])
            path = self.path("files/" + name)
            if "\n" in str(path):
                raise Problem("Unsupported newline in file path")
            locations.append(path.as_posix())
            paths.append(name)
            changes[name] = None
        if locations:
            ids = repo.text("hash-object", "--no-filters", "-w", "--stdin-paths",
                            data=("\n".join(locations) + "\n").encode()).splitlines()
            if len(ids) != len(paths):
                raise Problem("Incomplete plugin object list")
            for path, item, blob in zip(paths, self.manifest["files"], ids):
                changes[path] = Entry(item["mode"], oid(blob))
        with repo.index(core) as env:
            for patch in self.manifest["patches"]:
                content = self.read(patch["path"], patch["sha256"])
                repo.run("apply", "--cached", "--whitespace=nowarn", "-p1", "-", data=content, env=env)
            repo.update(env, changes)
            tree = oid(repo.text("write-tree", env=env))
        if tree != self.manifest["tree"]:
            raise Problem("Reassembled extension tree does not match its original source")
        if differences(repo.files(core), repo.files(tree), lambda key: not application(key)):
            raise Problem("The plugin must not modify delivery infrastructure or release receipts")
        self.fallbacks(repo)
        return tree

    def assemble(self, repo, selected, allow_conflicts=False):
        adapter = self.for_core(selected)
        if adapter is not self:
            return adapter.assemble(repo, selected, allow_conflicts)
        base = repo.release(UPSTREAM, "v" + self.base["version"], self.base["commit"])
        tree = self.rebuild(repo, base)
        if selected == base:
            return tree, []
        # Reconstruct the plugin against its exact authoring base first. Git can
        # then retain new upstream edits to files also modified by Inhouse.
        overlay = repo.text("commit-tree", tree, "-p", base, "-m", "Inhouse build extension " + self.version)
        merge = repo.run("merge-tree", "--write-tree", "--name-only", "--no-messages", "--merge-base=" + base,
                         oid(selected), oid(overlay), allowed=(0,1))
        lines = merge.stdout.decode().strip().splitlines()
        if not lines:
            raise Problem("This Git version cannot perform the three-way extension merge")
        conflicts = [name for name in lines[1:] if name]
        if merge.returncode and not conflicts:
            raise Problem("Could not safely identify conflicts in the new core")
        result, conflicts = resolve_metadata(repo, base, tree, selected, oid(lines[0]), conflicts)
        if conflicts and not allow_conflicts:
            raise Problem(f"Core upgrade needs review ({len(conflicts)} paths). No output created.\n" + "\n".join(conflicts))
        return result, conflicts

    def fallbacks(self, repo):
        changes = {}
        for item in self.manifest["catalogue"]:
            name = safe(item["path"])
            if name not in SNAPSHOTS or name in changes:
                raise Problem("Unexpected catalogue path")
            data = self.read("catalogue/" + name, item["sha256"])
            changes[name] = Entry("100644", repo.text("hash-object", "-w", "--stdin", data=data))
        return changes


MISSING = object()


def translation_value(base, ours, theirs):
    """Merge independent JSON keys, including nested translation namespaces."""
    if ours == base or ours == theirs:
        return theirs
    if theirs == base:
        return ours
    if all(isinstance(item, dict) for item in (base, ours, theirs)):
        result = {}
        for key in dict.fromkeys([*theirs, *ours, *base]):
            value = translation_value(base.get(key, MISSING), ours.get(key, MISSING), theirs.get(key, MISSING))
            if value is not MISSING:
                result[key] = value
        return result
    # Only replay an exact, mechanical change in the product's display name.
    # A translation edited on both sides still needs human review.
    if isinstance(base, str) and base.replace("Immich", "Inhouse Photos") == ours:
        if theirs is MISSING:
            return MISSING
        if isinstance(theirs, str):
            return theirs.replace("Immich", "Inhouse Photos")
    raise Problem("Both sides changed the same translation")


def mobile_version_merge(repo, base, plugin, incoming):
    # App versions are allocated by the Inhouse publication workflow. Remove
    # ONLY this competing upstream release stamp and merge the rest normally.
    pattern = RELEASE_LINE
    old = re.findall(pattern, base, re.M)
    if len(old) != 1 or len(re.findall(pattern, plugin, re.M)) != 1:
        return None
    incoming, count = re.subn(pattern, old[0], incoming, flags=re.M)
    if count != 1:
        return None
    with tempfile.TemporaryDirectory(prefix="inhouse-version-") as temp:
        files = [Path(temp) / name for name in ("immich", "base", "plugin")]
        for path, data in zip(files, (incoming, base, plugin)):
            write(path, data)
        merged = repo.run("merge-file", "--stdout", *(str(f) for f in files), allowed=tuple(range(128)))
        return merged.stdout if not merged.returncode else None


def ios_version_merge(base, plugin, incoming):
    """Keep the Flutter stamp only if that is the entire upstream change."""
    key = b"<key>CFBundleShortVersionString</key>"
    if any(data.count(key) != 1 for data in (base, plugin, incoming)):
        return None
    prefix = key + rb"\s*<string>"
    release = prefix + rb"([0-9]+\.[0-9]+\.[0-9]+)</string>"
    if not re.search(prefix + rb"\$\(FLUTTER_BUILD_NAME\)</string>", plugin):
        return None
    before, after = re.search(release, base), re.search(release, incoming)
    if not before or not after:
        return None
    if incoming[:after.start(1)] + before.group(1) + incoming[after.end(1):] != base:
        return None
    return plugin


def resolve_metadata(repo, original, extension, incoming, merged, conflicts):
    candidates = [key for key in conflicts if key in ("mobile/pubspec.yaml", "mobile/ios/Runner/Info.plist")
                  or re.fullmatch(r"i18n/[a-zA-Z_-]+\.json", key)]
    if not candidates:
        return merged, conflicts
    trees = [repo.files(rev) for rev in (original, extension, incoming)]
    sources = repo.blobs(t[n].oid for n in candidates for t in trees if n in t and t[n].mode == "100644")
    edits = {}
    for name in candidates:
        if any(name not in t or t[name].mode != "100644" for t in trees):
            continue
        base, plugin, newer = (sources[t[name].oid] for t in trees)
        try:
            if name.endswith(".json"):
                value = translation_value(json.loads(base), json.loads(plugin), json.loads(newer))
                contents = (json.dumps(value, ensure_ascii=False, indent=2) + "\n").encode()
            elif name.endswith(".plist"):
                contents = ios_version_merge(base, plugin, newer)
            else:
                contents = mobile_version_merge(repo, base, plugin, newer)
        except (Problem, ValueError):
            continue
        if contents:
            edits[name] = Entry("100644", repo.text("hash-object", "-w", "--stdin", data=contents))
    return repo.projected(merged, edits), [key for key in conflicts if key not in edits]


def read_lock(path):
    value = json.loads(Path(path).read_text(encoding="utf-8"))
    if value.get("format") != 1:
        raise Problem("Unknown lock format")
    for kind in ("core", "plugin"):
        checked_version(value[kind]["version"])
        oid(value[kind]["commit"])
    oid(value["tree"])
    return value


def checkout_plugin(repo, ref, folder):
    # Only read regular Git blobs, without running code from the incoming plugin.
    files = repo.files(repo.commit(ref))
    if "plugin.json" not in files:
        raise Problem("This revision does not contain an independent Inhouse extension")
    contents = repo.blobs(entry.oid for entry in files.values() if entry.mode in ("100644", "100755"))
    for name, entry in files.items():
        if entry.mode not in ("100644", "100755"):
            raise Problem(f"Unexpected plugin file type: {name}")
        write(folder / safe(name), contents[entry.oid])
    return Package(folder)


def stamped_manifest(repo, template, host):
    """Only take the release number from the host, never its older dependencies."""
    if not template or not host or template.mode != "100644" or host.mode != template.mode:
        return None
    data = repo.blobs([template.oid, host.oid])
    if any(len(re.findall(rb"^version\s*:", raw, re.M)) != 1 for raw in data.values()):
        return None
    stamp = re.findall(RELEASE_LINE, data[host.oid], re.M)
    if len(stamp) != 1:
        return None
    product, count = re.subn(RELEASE_LINE, stamp[0], data[template.oid], flags=re.M)
    return product if count == 1 else None


def stamp_only(repo, previous, current):
    product = stamped_manifest(repo, previous, current)
    return product is not None and repo.text("hash-object", "--stdin", data=product) == current.oid


def portal_stamps(repo, previous, current, *, render=False):
    """Recognise only version, checksum and URL changes from the host's release receipts.

    Regenerate the exact public JS and HTML substitutions. A change to any
    template, extra script, host or download path still requires a new plugin.
    """
    receipts = ("windows-server-update.json", "android-update.json")
    if not all(name in current for name in receipts):
        return {}
    locations = ("portal/", "downloads/public-site/")
    names = [root + path for root in locations for path in ("index.html", "servidor/index.html", "vincular.html", "download-catalogue.js")]
    # On upgrade, render every incoming template, including newly added pages.
    # On verify, accept only exact byte-for-byte substitutions in the checkout.
    templates = [n for n in names if n in previous and previous[n].mode == "100644" and
                 (render or n in current and current[n].mode == "100644" and previous[n] != current[n])]
    if not templates:
        return {}
    data = repo.blobs([current[n].oid for n in receipts] + [previous[n].oid for n in templates])
    try:
        windows, android = (json.loads(data[current[n].oid]) for n in receipts)
        win, apk = checked_version(windows["Version"]), checked_version(android["version"])
        prefix = INHOUSE.removesuffix(".git") + "/releases/download/"
        compact = prefix + f"server-v{win}/Inhouse-Photos-Server-Setup.exe"
        complete = prefix + f"server-v{win}/Inhouse-Photos-Server-Full-Setup.exe"
        installer = windows.get("FullInstallerUrl", compact)
        full = "FullInstallerUrl" in windows or "FullInstallerSha256" in windows
        if windows["InstallerUrl"] != compact or full and installer != complete:
            return {}
        if not re.fullmatch(re.escape(prefix + "v" + apk) + r"(?:-[a-zA-Z0-9._-]+)?/Inhouse-Photos\.apk", android["apkUrl"]):
            return {}
        if not all(re.fullmatch("[0-9a-f]{64}", key) for key in (
                windows["Sha256"], android["sha256"], windows["FullInstallerSha256"] if full else windows["Sha256"])):
            return {}
        fields = ["Version", "InstallerUrl", "Sha256"] + (["FullInstallerUrl", "FullInstallerSha256"] if full else [])
        manifest = {"windows": {k: windows[k] for k in fields}, "android": {k: android[k] for k in ("version", "apkUrl", "sha256")}}
        js = "window.InhousePhotosDownloads.applyLatest(" + json.dumps(manifest, separators=(",", ":")) + ");\n"
    except (ValueError, TypeError, KeyError, AttributeError, Problem):
        return {}
    changes = {}
    for name in templates:
        if name.endswith(".js"):
            expected = js
        else:
            expected = data[previous[name].oid].decode()
            for platform, url, version, label, receipt in (
                ("windows", installer, win, f"Windows 10 y 11 · Versión {win}" + (" · Instalación completa" if full else ""), "SHA256SUMS.txt"),
                ("android", android["apkUrl"], apk, f"Android 8 o posterior · ARM64 · Versión {apk}", "android-update.json"),
            ):
                expected = re.sub(rf'(<a\b[^>]*\bdata-download="{platform}"[^>]*\bhref=")[^"]*"', rf'\g<1>{url}"', expected)
                expected = re.sub(rf'(<a\b[^>]*\bdata-download="{platform}")(?: data-version="[^"]*")?',
                                  rf'\g<1> data-version="{version}"', expected)
                checksum = url.rsplit("/", 1)[0] + "/" + receipt
                expected = re.sub(rf'(<a\b[^>]*\bdata-download-checksum="{platform}"[^>]*\bhref=")[^"]*"',
                                  rf'\g<1>{checksum}"', expected)
                expected = re.sub(rf'(<small\b[^>]*\bdata-download-version="{platform}"[^>]*>)[^<]*</small>',
                                  rf'\g<1>{label}</small>', expected)
        raw = expected.encode()
        if render:
            # Release staging must distinguish valid, already-current pages
            # from an invalid receipt (which returns no pages at all).
            changes[name] = (previous[name] if raw == data[previous[name].oid] else
                             Entry("100644", repo.text("hash-object", "-w", "--stdin", data=raw)))
        elif raw != data[previous[name].oid] and repo.text("hash-object", "--stdin", data=raw) == current[name].oid:
            changes[name] = current[name]
    return changes


def stamps(repo, previous, current, *, render=False):
    changes = portal_stamps(repo, previous, current, render=render)
    key = "mobile/pubspec.yaml"
    if render and key in current:
        # A core upgrade commonly changes Flutter dependencies. A version
        # from a source package must never overwrite a signed build number.
        product = stamped_manifest(repo, previous.get(key), current[key])
        if product is None:
            raise Problem("Cannot preserve the mobile release stamp")
        changes[key] = Entry("100644", repo.text("hash-object", "-w", "--stdin", data=product))
    elif stamp_only(repo, previous.get(key), current.get(key)):
        changes[key] = current[key]
    return changes


def compare(repo, tree, source):
    old = repo.files(tree)
    actual = repo.files(repo.commit(source))
    diff = differences(old, actual)
    for name in stamps(repo, old, actual):
        diff.pop(name, None)
    if diff:
        raise Problem(f"{len(diff)} application paths differ from the selected core + plugin:\n" + "\n".join(diff))
    return len([name for name in old if application(name)])


def delivery(repo, tree, source):
    # The signed APK and ZIP are output artifacts. CI, documentation and live
    # catalogues stay in the host repository, outside the extension version.
    projected = repo.files(tree)
    current = repo.files(repo.commit(source))
    metadata = differences(projected, current, lambda key: not application(key) and key not in ARTIFACTS)
    metadata.update(stamps(repo, projected, current, render=True))
    return repo.projected(tree, metadata)


def check_workspace(repo):
    """Do not let a verification against HEAD accidentally certify local edits."""
    raw = repo.run("status", "--porcelain=v1", "-z", "--no-renames", "--untracked-files=all").stdout
    dirty = [record[3:].decode() for record in raw.split(b"\0") if record and application(record[3:].decode())]
    if dirty:
        raise Problem("Uncommitted application changes. Commit them, or specify a historical --source commit.\n"
                      + "\n".join(dirty[:20]))


def version_lock(core, package, plugin_id, tree):
    return {"format": 1, "core": core, "plugin": {"version": package.version, "commit": oid(plugin_id)}, "tree": oid(tree)}


def propose(repo, core, package, plugin_id, tree, source, output):
    """Generate a reviewable update to a product without modifying the current branch or index."""
    revision = repo.commit(source)
    composed = repo.files(delivery(repo, tree, revision))
    current = repo.files(revision)
    edits = differences(current, composed)
    lock = encode(version_lock(core, package, plugin_id, tree))
    edits["inhouse/versions.json"] = Entry("100644", repo.text("hash-object", "-w", "--stdin", data=lock))
    final = repo.projected(revision, edits)
    if final == repo.text("rev-parse", revision + "^{tree}"):
        raise Problem("Both components and the product already match")
    patch = repo.run("diff", "--binary", "--full-index", "--no-ext-diff", "--no-textconv",
                     "--no-renames", "--no-color", "--src-prefix=a/", "--dst-prefix=b/",
                     revision, final).stdout
    with repo.index(revision) as env:
        repo.run("apply", "--cached", "--whitespace=nowarn", "-", data=patch, env=env)
        if repo.text("write-tree", env=env) != final:
            raise Problem("A trial application of the proposed upgrade did not match the expected result")
    with destination(output) as out:
        write(out / "upgrade.patch", patch)
        write(out / "upgrade.json", encode({"from": revision, "to": final, "patchSha256": digest(patch),
                                            "components": version_lock(core, package, plugin_id, tree),
                                            "paths": sorted(edits)}))
    return len(edits)


def plugin_commit(repo, args, lock):
    if args.plugin_ref:
        return repo.commit(args.plugin_ref)
    if args.plugin:
        return repo.release(INHOUSE, TAG + checked_version(args.plugin))
    if not lock:
        raise Problem("Select a plugin with --package, --plugin-ref or --plugin")
    plugin = lock["plugin"]
    return repo.release(INHOUSE, TAG + plugin["version"], plugin["commit"])


def selected_core(repo, args, lock, package=None):
    record = lock["core"] if lock else (package.base if package else None)
    if args.core:
        version = checked_version(args.core.removeprefix("v"))
        expected = record["commit"] if record and record["version"] == version else None
    elif record:
        version, expected = record["version"], record["commit"]
    else:
        raise Problem("Specify a core release with --core")
    commit = repo.commit(args.core_ref) if args.core_ref else repo.release(UPSTREAM, "v" + version, expected)
    return {"version": version, "commit": commit}


def show(label, core, package, tree):
    print(f"{label} · Immich {core['version']} + Inhouse {package.version}")
    print("  Immich   " + core["commit"])
    if package.base["commit"] != core["commit"]:
        print("  Merged from Immich " + package.base["version"] + " · " + package.base["commit"])
    print("  Plugin   " + str(sum(package.manifest["components"].values())) + " changed paths")
    print("  Tree     " + tree)


def execute(args):
    embedded = (HERE / "plugin.json").is_file()
    if embedded and args.command != "assemble":
        raise Problem("Use assemble from a standalone release, or run the other commands in the product repository")
    lock = read_lock(args.lock) if Path(args.lock).is_file() and not embedded else None
    with tempfile.TemporaryDirectory(prefix="inhouse-source-") as temp:
        cache = Path(temp)
        if embedded:
            root = args.cache or cache / "source"
            if not args.cache:
                subprocess.run(["git", "init", "-q", str(root)], check=True)
        else:
            root = HERE.parent
        repo = Git(root, args.offline)
        if args.command in ("export", "verify", "pin", "propose") and args.source == "HEAD":
            check_workspace(repo)
        if args.command == "export":
            core = selected_core(repo, args, lock)
            result = export(repo, core["commit"], core["version"], args.source, args.version, args.output,
                            adapters=args.adapter)
            print(f"Inhouse {args.version} verified from {result['source']}")
            print(f"Reassembled tree: {result['tree']}")
            return 0
        if args.command == "assemble" and args.core_only:
            core = selected_core(repo, args, lock, Package(HERE) if embedded else None)
            with destination(args.output) as out:
                repo.materialize(core["commit"], out)
            print(f"Clean upstream Immich {core['version']} at {args.output}")
            return 0
        plugin_id = None
        if args.package or (embedded and not (args.plugin_ref or args.plugin)):
            package = Package(args.package or HERE)
        else:
            plugin_id = plugin_commit(repo, args, lock)
            package = checkout_plugin(repo, plugin_id, cache / "plugin")
            if args.plugin and package.version != args.plugin:
                raise Problem("Extension version differs from its selected release")
            if lock and not (args.plugin or args.plugin_ref) and package.version != lock["plugin"]["version"]:
                raise Problem("Plugin and lock versions differ")
        core = selected_core(repo, args, lock, package)
        package = package.for_release(core)
        review = args.command == "assemble" and args.review
        tree, conflicts = package.assemble(repo, core["commit"], review)
        if lock and not any((args.plugin, args.plugin_ref, args.package, args.core, args.core_ref)) and lock["tree"] != tree:
            raise Problem("The assembled source differs from the locked result")
        if args.command == "propose":
            count = propose(repo, core, package, plugin_id, tree, args.source, args.output)
            show(f"Validated upgrade of {count} paths", core, package, tree)
            print(f"Review {args.output}/upgrade.json and {args.output}/upgrade.patch before applying")
            return 0
        if args.command in ("verify", "pin"):
            count = compare(repo, tree, args.source)
            show(f"Verified {count} application paths", core, package, tree)
            if args.command == "pin":
                if not plugin_id:
                    raise Problem("Pin the independent plugin commit with --plugin-ref or --plugin")
                result = version_lock(core, package, plugin_id, tree)
                path = Path(args.lock)
                if path.is_symlink():
                    raise Problem("The version lock must be a regular file")
                with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as handle:
                    handle.write(encode(result))
                os.replace(handle.name, path)
                print("Pinned both versions in " + str(path))
            return 0
        if args.command == "assemble":
            if embedded:
                # A source archive has no release checkout. Include the published
                # manifests present when this extension was exported.
                target = repo.projected(tree, package.fallbacks(repo))
            else:
                target = delivery(repo, tree, args.source)
            with destination(args.output) as out:
                repo.materialize(target, out)
                if conflicts:
                    write(out / "INHOUSE-CONFLICTS.json", encode({"core": core, "plugin": package.version, "paths": conflicts}))
            show("Review required" if conflicts else "Assembled", core, package, tree)
            if conflicts:
                print(f"{len(conflicts)} conflicts in {args.output}/INHOUSE-CONFLICTS.json. Do not deploy this review tree.", file=sys.stderr)
                return 2
            print(f"Ready in {args.output}")
            return 0
    raise Problem("Unknown command")


def cli(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)
    for name, text in [
        ("verify", "Compare application sources against the two pinned components"),
        ("assemble", "Create a new source directory, leaving the existing checkout intact"),
        ("export", "Publishable extension from a tested product commit"),
        ("propose", "Prepare and test a Git patch that upgrades the selected core or extension"),
        ("pin", "Change the two version selections after an exact source comparison"),
    ]:
        action = sub.add_parser(name, help=text)
        action.set_defaults(package=None)
        action.add_argument("--lock", type=Path, default=DEFAULT_LOCK)
        action.add_argument("--source", default="HEAD", help="Product Git revision, never uncommitted files")
        action.add_argument("--cache", type=Path, help="Standalone package only: read/write Git objects in a local clone")
        action.add_argument("--offline", action="store_true", help="Use only locally cached Git objects")
        action.add_argument("--core", help="Immich release, e.g. 3.1.0")
        action.add_argument("--core-ref", help="Existing local upstream commit, for testing a candidate")
        if name in ("assemble", "export", "propose"):
            action.add_argument("output", type=Path)
        if name == "export":
            action.add_argument("--version", required=True)
            action.add_argument("--adapter", nargs=2, action="append", default=[], metavar=("IMMICH", "SOURCE"),
                                help="Also include a tested source commit for this exact Immich tag (repeatable)")
        else:
            options = action.add_mutually_exclusive_group()
            options.add_argument("--plugin", help="Independent Inhouse release, e.g. 1.0.0")
            options.add_argument("--plugin-ref", help="Git commit of a local plugin checkout")
            if name not in ("pin", "propose"):
                options.add_argument("--package", type=Path, help="Unpacked extension directory")
            if name == "assemble":
                options.add_argument("--core-only", action="store_true", help="Output only pristine Immich")
                action.add_argument("--review", action="store_true", help="Keep an isolated non-deployable tree if a port conflicts")
    try:
        return execute(parser.parse_args(argv))
    except (Problem, KeyError, ValueError, TypeError, AttributeError, OSError, subprocess.CalledProcessError) as error:
        print(f"Inhouse: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(cli())
