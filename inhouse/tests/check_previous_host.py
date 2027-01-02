"""Compile earlier hosts against a real plugin-only upgrade in disposable indexes.

Run 'python inhouse/photos.py verify' first to cache the locked sources. The
fixtures are immutable public product commits. Never check them out over HEAD.
"""
import argparse
import json
from pathlib import Path
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))
from inhouse.photos import Git, INHOUSE, UPSTREAM, Problem, compare, digest, read_lock  # noqa: E402

HOSTS = {
    "1.0.5": "6982d2cc2272c0ad7915cbccaab4810fb017754d",
    "1.0.6": "10c4759710fb8a57ca283bb4e734d10f264f555e",
    "1.0.7": "39d4b1847c27ad0cc828e79fe2089e34340cb5f1",
    "1.0.8": "0dae6fef9a4b1a762c6174fdd6809620f1811ec6",
    "1.0.9": "388b79b216aa7d302239d448c3c5ed7058ba4636",
    "1.0.10": "3f0311df135d76e61997f52ed7854634a6d97756",
    "1.0.11": "c434c1f830d48a09cfa96f9ba4166918ce3fcc97",
    "1.0.12": "bd6312adc48de80389e613da6157b8d9c90c463b",
    "1.0.13": "68249f9007e8aa3080d90e509d73c415b74f6b76",
    "1.0.14": "85aca449d43dbcb8edec352871dc6e2d1cd0efff",
    "1.1.0": "b4b4668c1b7a9061aff2870d889ad2c341edd52c",
    "1.2.0": "4928a4656113fa473cdca3b741dab335fef08d24",
    "1.3.0": "b42283f24ae02d8a93ebdd939db3ea3255990871",
    "1.3.1": "3f787231ec98147cc5add5d52c509ebf51868d71",
    "1.3.2": "4430cd662e890505a66400b473af86061bdf718b",
}


def check(repo, version, revision, plugin, stage):
    host = json.loads(repo.run("show", revision + ":inhouse/versions.json").stdout)
    # A new main-branch core pin must never move an older host's core.
    core = host["core"]
    repo.release(UPSTREAM, "v" + core["version"], core["commit"])
    if host["plugin"]["version"] != version:
        raise Problem("This fixture must update only the extension")
    output = stage / "proposal"
    subprocess.run([sys.executable, "inhouse/photos.py", "propose", str(output), "--source", revision,
                    "--core", core["version"], "--core-ref", core["commit"], "--plugin-ref", plugin,
                    "--offline"], cwd=ROOT, check=True)
    plan = json.loads((output / "upgrade.json").read_bytes())
    patch = (output / "upgrade.patch").read_bytes()
    target = plan["components"]
    if (plan["from"] != revision or plan["patchSha256"] != digest(patch) or target["core"] != core
            or target["plugin"]["commit"] != plugin):
        raise Problem("Upgrade does not match the requested components")
    with repo.index(revision) as env:
        repo.run("apply", "--cached", "--whitespace=nowarn", "-", data=patch, env=env)
        result = repo.text("write-tree", env=env)
        if result != plan["to"]:
            raise Problem("The applied patch differs from the proposal")
        # Verify the actual result, including host version stamps. No branch is changed.
        commit = repo.text("commit-tree", result, "-m", "Temporary Inhouse upgrade trial")
        compare(repo, target["tree"], commit)
        repo.run("diff", "--exit-code", revision, result, "--", ".github", "updates",
                 "windows-server-update.json", "android-update.json")
        paths = repo.run("ls-files", "-z", "--", ".github/scripts/live_import", "desktop", "portal",
                         "downloads/public-site", "android-update.json", "windows-server-update.json", env=env).stdout
        repo.run("checkout-index", "-z", "--stdin", "--prefix=" + stage.as_posix() + "/", data=paths, env=env)
    # .github belongs to the host. The extension must compile against those original callers.
    subprocess.run(["dotnet", "build", "--configuration", "Release", ".github/scripts/live_import"], cwd=stage, check=True)
    subprocess.run(["node", "--test", "portal/downloads.test.mjs"], cwd=stage, check=True)
    print(f"{version} -> {target['plugin']['version']} verified on Immich {core['version']}", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--plugin-ref", help="Test a local candidate before publishing its tag")
    parser.add_argument("--offline", action="store_true", help="Require all historical commits locally")
    args = parser.parse_args()
    repo = Git(ROOT, args.offline)
    lock = read_lock(ROOT / "inhouse/versions.json")
    plugin = repo.commit(args.plugin_ref or lock["plugin"]["commit"])
    missing = [sha for sha in HOSTS.values()
               if repo.run("cat-file", "-e", sha + "^{commit}", allowed=(0, 1, 128)).returncode]
    if missing:
        if args.offline:
            raise Problem("Missing previous host revisions: " + ", ".join(missing))
        repo.run("fetch", "--no-tags", "--depth=1", "--no-write-fetch-head", INHOUSE, *missing)
    for version, revision in HOSTS.items():
        with tempfile.TemporaryDirectory(prefix="inhouse-host-") as stage:
            check(repo, version, revision, plugin, Path(stage).resolve())


if __name__ == "__main__":
    main()
