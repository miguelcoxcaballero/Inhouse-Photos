"""Add the two static download mirrors to an already verified publication index.

Run from the build checkout, against prepare_*_publication's detached worktree.
Use the target's templates and *both* staged receipts. Never execute scripts
from the newer checkout or copy its pages over a developer's working tree.
"""

import argparse
import json
from pathlib import Path

from inhouse.photos import Git, Problem, portal_stamps

ROOTS = ("portal/", "downloads/public-site/")
PAGES = {
    "index.html": ("windows", "android"),
    "servidor/index.html": ("windows",),
    "vincular.html": ("android",),
    "download-catalogue.js": (),
}
RECEIPTS = ("windows-server-update.json", "android-update.json")


def stage(repo):
    if repo.run("symbolic-ref", "-q", "HEAD", allowed=(0, 1)).returncode == 0:
        raise Problem("Use the detached publication worktree")
    index = repo.files(repo.text("write-tree"))
    expected = {root + name for root in ROOTS for name in PAGES}
    for path in (*RECEIPTS, *sorted(expected)):
        if path not in index or index[path].mode != "100644":
            raise Problem(f"Missing regular release file: {path}")
    for name in PAGES:
        if index[ROOTS[0] + name] != index[ROOTS[1] + name]:
            raise Problem(f"Download templates disagree: {name}")

    rendered = portal_stamps(repo, index, index, render=True)
    if set(rendered) != expected:
        raise Problem("The staged manifests do not identify verified download locations")
    blobs = repo.blobs([entry.oid for entry in rendered.values()] + [index[name].oid for name in RECEIPTS])
    windows, android = (json.loads(blobs[index[name].oid]) for name in RECEIPTS)
    urls = {"windows": windows.get("FullInstallerUrl", windows["InstallerUrl"]), "android": android["apkUrl"]}
    for name, targets in PAGES.items():
        page = blobs[rendered[ROOTS[0] + name].oid].decode()
        for target in targets:
            if f'data-download="{target}"' not in page or f'href="{urls[target]}"' not in page:
                raise Problem(f"Missing {target} download in {name}")
    edits = {name: entry for name, entry in rendered.items() if entry != index[name]}
    # One index transaction. The following git commit intentionally has no -a.
    repo.update(repo.env, edits)
    return sorted(edits)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("worktree", type=Path)
    changes = stage(Git(parser.parse_args().worktree, offline=True))
    print(f"Checked both public download mirrors and staged {len(changes)} files")
