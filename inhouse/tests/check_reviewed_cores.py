"""Rehearse each supported core upgrade and a source-only return to HEAD.

Both directions use temporary indexes. No database or installed client is opened.
"""
import argparse
from pathlib import Path
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))
from inhouse.photos import (  # noqa: E402
    Git, INHOUSE, Problem, TAG, check_workspace, checkout_plugin,
    compare, propose, read_lock, version_lock,
)
from inhouse.review import verified_commit  # noqa: E402


def advance(repo, source, core, package, plugin, directory):
    selected = package.for_release(core)
    tree, _ = selected.assemble(repo, core["commit"])
    count = propose(repo, core, selected, plugin, tree, source, directory)
    wanted = version_lock(core, selected, plugin, tree)
    commit, paths = verified_commit(repo, source, directory, wanted, count, "Rehearse core " + core["version"])
    print(f"Immich {core['version']} with Inhouse {selected.version} verified on {paths} paths and {count} edits")
    return commit


def check(repo, current, lock, work, snapshot=None):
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
    if snapshot is not None:
        # Only the exact commits in the pinned extension can reach a build job.
        # A nearby release that merges without conflicts is still unreviewed.
        selected = [sha for sha, version in cores.items() if version == snapshot]
        if len(selected) != 1:
            raise Problem("Select a reviewed Immich version from the pinned plugin")
        target = {"version": snapshot, "commit": selected[0]}
        if target == pinned:
            return current
        return advance(repo, current, target, package, plugin, work / "snapshot")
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
    parser.add_argument("--snapshot", metavar="VERSION",
                        help="Return a temporary verified commit, without creating or changing any branch")
    args = parser.parse_args()
    repo = Git(ROOT, args.offline)
    check_workspace(repo)
    with tempfile.TemporaryDirectory(prefix="inhouse-cores-") as folder:
        current = repo.commit("HEAD")
        # A snapshot must never pick up a locally substituted plugin lock.
        lock = ROOT / "inhouse/versions.json"
        if args.snapshot is not None and lock.read_bytes().replace(b"\r\n", b"\n") != repo.run(
            "show", current + ":inhouse/versions.json",
        ).stdout.replace(b"\r\n", b"\n"):
            raise Problem("Commit inhouse/versions.json before requesting a snapshot")
        result = check(repo, current, read_lock(lock), Path(folder), args.snapshot)
        if result is not None:
            print(result)
