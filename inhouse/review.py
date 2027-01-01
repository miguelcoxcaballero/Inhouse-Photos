"""Preview one released component against the other pinned component."""
import argparse
import json
import sys
import tempfile
from pathlib import Path

from inhouse.photos import (
    Git, INHOUSE, Problem, TAG, UPSTREAM, check_workspace, checked_version, checkout_plugin,
    compare, destination, encode, oid, propose, write,
)

CHOICES = {"Immich": "core", "Inhouse": "plugin"}


def review(repo, component, requested, output):
    if component not in CHOICES:
        raise Problem("Elige Immich o Inhouse.")
    name = CHOICES[component]
    try:
        version = checked_version(requested.strip().removeprefix("v"))
    except Problem as exc:
        raise Problem("Escribe una versión publicada, por ejemplo 3.2.4.") from exc
    check_workspace(repo)
    source = repo.commit("HEAD")
    lock = json.loads(repo.run("show", source + ":inhouse/versions.json").stdout)
    if lock["format"] != 1:
        raise Problem("Formato de versiones desconocido.")
    for key in CHOICES.values():
        checked_version(lock[key]["version"])
        oid(lock[key]["commit"])
    old = lock[name]["version"]
    if tuple(map(int, version.split("."))) < tuple(map(int, old.split("."))):
        raise Problem(f"Elige una versión igual o posterior a {old}.")

    # Verify the host first. Do not mask local changes with a clean candidate.
    core, plugin = lock["core"], lock["plugin"]
    with tempfile.TemporaryDirectory(prefix="inhouse-review-") as temp:
        host = repo.release(UPSTREAM, "v" + core["version"], core["commit"])
        current = repo.release(INHOUSE, TAG + plugin["version"], plugin["commit"])
        install = checkout_plugin(repo, current, Path(temp) / "current")
        tree, _ = install.for_release(core).assemble(repo, host)
        if tree != lock["tree"] or install.version != plugin["version"]:
            raise Problem("La composición instalada no coincide con las versiones fijadas.")
        compare(repo, tree, source)

        conflicts = []
        if version != old:
            if name == "core":
                core = {"version": version, "commit": repo.release(UPSTREAM, "v" + version)}
            else:
                release = repo.release(INHOUSE, TAG + version)
                plugin = {"version": version, "commit": release}
                # Read only data from the new component, never its Python code.
                install = checkout_plugin(repo, release, Path(temp) / "candidate")
                if install.version != version:
                    raise Problem("La etiqueta y la versión del complemento no coinciden.")
            install = install.for_release(core)
            tree, conflicts = install.assemble(repo, core["commit"], allow_conflicts=True)

        report = {"from": source, "component": name, "before": old, "core": core,
                  "plugin": plugin, "conflicts": sorted(conflicts)}
        if version != old and install.base["commit"] != core["commit"]:
            report["mergeBase"] = {key: install.base[key] for key in ("version", "commit")}
        with destination(output) as folder:
            if version == old:
                report["status"] = "current"
            elif conflicts:
                report["status"] = "conflicts"
            else:
                report["changed"] = propose(repo, core, install, plugin["commit"], tree,
                                            source, folder / "propuesta")
                report["status"] = "proposed"
            write(folder / "revision.json", encode(report))
    return report


def summary(report):
    message = (f"### Immich {report['core']['version']} · Inhouse {report['plugin']['version']}\n\n")
    if "mergeBase" in report:
        message += f"Combinación de cambios desde Immich {report['mergeBase']['version']}.\n\n"
    if report["status"] == "current":
        return message + "Esta versión ya está instalada. La reconstrucción coincide."
    def count(n):
        return "1 archivo" if n == 1 else f"{n} archivos"

    if report["status"] == "conflicts":
        return message + (f"Hay que revisar **{count(len(report['conflicts']))}** antes de actualizar. "
                          "Consulta `revision.json`. Se ha omitido el parche.")
    return message + (f"El parche de **{count(report['changed'])}** se aplicó en un índice temporal. "
                      "Revisa `propuesta/upgrade.json` y `propuesta/upgrade.patch` antes de compilar.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("component", choices=CHOICES)
    parser.add_argument("version")
    parser.add_argument("output", type=Path)
    parser.add_argument("--offline", action="store_true")
    args = parser.parse_args()
    try:
        repo = Git(Path(__file__).resolve().parents[1], args.offline)
        report = review(repo, args.component, args.version, args.output)
        print(summary(report))
        return 2 if report["conflicts"] else 0
    except (Problem, KeyError, ValueError, TypeError, OSError) as exc:
        print(f"Inhouse: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
