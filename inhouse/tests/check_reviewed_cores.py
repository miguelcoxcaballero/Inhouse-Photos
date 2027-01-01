"""Rehearse each supported core upgrade and a source-only return to HEAD.

Both directions use temporary indexes. No database or installed client is opened.
"""
import argparse
import json
from pathlib import Path
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))
from inhouse.photos import (  # noqa: E402
    Git, INHOUSE, Problem, TAG, application, check_workspace, checkout_plugin,
    compare, digest, propose, read_lock, version_lock,
)


def advance(repo, source, core, package, plugin, directory):
    selected = package.for_release(core)
    tree, _ = selected.assemble(repo, core["commit"])
    count = propose(repo, core, selected, plugin, tree, source, directory)
    patch = (directory / "upgrade.patch").read_bytes()
    receipt = json.loads((directory / "upgrade.json").read_bytes())
    wanted = version_lock(core, selected, plugin, tree)
    if (receipt["patchSha256"] != digest(patch) or receipt["components"] != wanted
            or receipt["from"] != source or count != len(receipt["paths"])):
        raise Problem("The rehearsal does not match the selected components")
    with repo.index(source) as env:
        repo.run("apply", "--cached", "--whitespace=nowarn", "-", data=patch, env=env)
        result = repo.text("write-tree", env=env)
        if result != receipt["to"]:
            raise Problem("The core patch yields an unexpected tree")
    changed = repo.run("diff", "--no-renames", "--name-only", "-z", source, result).stdout
    for raw in changed.split(b"\0"):
        if raw and raw != b"inhouse/versions.json" and not application(raw.decode()):
            raise Problem("A core update changed a delivery file")
    commit = repo.text("commit-tree", result, "-p", source, "-m", "Rehearse core " + core["version"])
    if json.loads(repo.run("show", commit + ":inhouse/versions.json").stdout) != wanted:
        raise Problem("The core patch failed to pin its target")
    paths = compare(repo, tree, commit)
    print(f"Immich {core['version']} with Inhouse {selected.version} verified on {paths} paths and {count} edits")
    return commit


def check(repo, current, lock, work):
    plugin = repo.release(INHOUSE, TAG + lock["plugin"]["version"], lock["plugin"]["commit"])
    package = checkout_plugin(repo, plugin, work / "plugin")
    if package.version != lock["plugin"]["version"]:
        raise Problem("Plugin version mismatch")
    cores = {package.base["commit"]: package.base["version"]}
    cores.update({key: version for key, (version, _) in package.adapters.items()})
    pinned = lock["core"]
    if pinned["commit"] in cores and cores[pinned["commit"]] != pinned["version"]:
        raise Problem("The pinned core has a different release number")
    tree, _ = package.for_release(pinned).assemble(repo, pinned["commit"])
    if tree != lock["tree"]:
        raise Problem("Unexpected starting tree")
    compare(repo, tree, current)
    for commit, version in sorted(cores.items()):
        if commit == pinned["commit"]:
            continue
        target = {"version": version, "commit": commit}
        changed = advance(repo, current, target, package, plugin, work / version / "advance")
        restored = advance(repo, changed, pinned, package, plugin, work / version / "return")
        if repo.text("rev-parse", restored + "^{tree}") != repo.text("rev-parse", current + "^{tree}"):
            raise Problem("Returning to the pinned sources changed the product")
        print(f"Exact round trip from {pinned['version']} to {version} and back")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--offline", action="store_true", help="Require all components locally")
    repo = Git(ROOT, parser.parse_args().offline)
    check_workspace(repo)
    with tempfile.TemporaryDirectory(prefix="inhouse-cores-") as folder:
        check(repo, repo.commit("HEAD"), read_lock(ROOT / "inhouse/versions.json"), Path(folder))
