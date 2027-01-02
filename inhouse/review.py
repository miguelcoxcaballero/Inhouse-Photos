"""Preview one released component against the other pinned component."""
import argparse
import json
import sys
import tempfile
from pathlib import Path

from inhouse.photos import (
    Git, INHOUSE, Problem, TAG, UPSTREAM, application, check_workspace, checked_version,
    checkout_plugin, compare, destination, digest, encode, oid, propose, write,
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


def verified_commit(repo, source, directory, wanted, count, message):
    """Check a freshly generated plan in a private index before making it available."""
    patch = (directory / "upgrade.patch").read_bytes()
    receipt = json.loads((directory / "upgrade.json").read_bytes())
    if (receipt["patchSha256"] != digest(patch) or receipt["components"] != wanted
            or receipt["from"] != source or count != len(receipt["paths"])):
        raise Problem("La propuesta no coincide con los componentes elegidos.")
    with repo.index(source) as env:
        repo.run("apply", "--cached", "--whitespace=nowarn", "-", data=patch, env=env)
        result = repo.text("write-tree", env=env)
        if result != receipt["to"]:
            raise Problem("El árbol resultante no coincide con la propuesta.")
    paths = repo.run("diff", "--no-renames", "--name-only", "-z", source, result).stdout
    changed = sorted(name.decode() for name in paths.split(b"\0") if name)
    if changed != receipt["paths"] or any(
        name != "inhouse/versions.json" and not application(name) for name in changed
    ):
        raise Problem("La propuesta cambia archivos ajenos a la actualización.")
    commit = repo.text("commit-tree", result, "-p", source, "-m", message)
    if json.loads(repo.run("show", commit + ":inhouse/versions.json").stdout) != wanted:
        raise Problem("El archivo de versiones cambió al aplicar la propuesta.")
    checked = compare(repo, oid(wanted["tree"]), commit)
    return commit, checked


def prepare_branch(repo, component, requested):
    """Create one local branch without checking it out or moving any existing ref."""
    with tempfile.TemporaryDirectory(prefix="inhouse-update-") as temp:
        output = Path(temp) / "revision"
        report = review(repo, component, requested, output)
        if report["status"] != "proposed":
            return report
        source = report["from"]
        version = report[report["component"]]["version"]
        branch = f"actualizar/{component.lower()}-{version}"
        directory = output / "propuesta"
        proposal = json.loads((directory / "upgrade.json").read_bytes())
        wanted = {"format": 1, "core": report["core"], "plugin": report["plugin"],
                  "tree": oid(proposal["components"]["tree"])}
        commit, _ = verified_commit(repo, source, directory, wanted, report["changed"],
                                    f"Update {component} to {version}")
        # A concurrent checkout or a second call must not displace any branch.
        if repo.commit("HEAD") != source:
            raise Problem("La revisión de partida ha cambiado. Vuelve a intentarlo.")
        check_workspace(repo)
        if repo.run("diff", "--quiet", source, "--", "inhouse/versions.json", allowed=(0, 1)).returncode:
            raise Problem("Guarda primero tus cambios en inhouse/versions.json.")
        ref = "refs/heads/" + branch
        if repo.run("show-ref", "--verify", "--quiet", ref, allowed=(0, 1)).returncode == 0:
            previous = repo.commit(ref)
            if (repo.text("show", "-s", "--format=%P", previous) != source
                    or repo.text("rev-parse", previous + "^{tree}") != proposal["to"]):
                raise Problem(f"Ya existe una rama distinta llamada {branch}. Se ha conservado.")
            commit = previous
        else:
            repo.run("update-ref", "--no-deref", "--create-reflog", ref, commit, "0" * 40)
        report.update(branch=branch, commit=commit)
        return report


def summary(report):
    message = (f"### Immich {report['core']['version']} · Inhouse {report['plugin']['version']}\n\n")
    if "mergeBase" in report:
        message += f"Combinación de cambios desde Immich {report['mergeBase']['version']}.\n\n"
    if report["status"] == "current":
        return message + "Esta versión ya está instalada. La reconstrucción coincide."
    def count(n):
        return "1 archivo" if n == 1 else f"{n} archivos"

    if "branch" in report:
        return message + (f"Rama local preparada con {count(report['changed'])}. Tu carpeta sigue igual.\n\n"
                          f"Para abrirla, ejecuta `git switch {report['branch']}`.")
    if report["status"] == "conflicts":
        return message + (f"Hay que revisar **{count(len(report['conflicts']))}** antes de actualizar. "
                          "Consulta `revision.json`. Se ha omitido el parche.")
    return message + (f"El parche de **{count(report['changed'])}** se aplicó en un índice temporal. "
                      "Revisa `propuesta/upgrade.json` y `propuesta/upgrade.patch` antes de compilar.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("component", choices=CHOICES)
    parser.add_argument("version")
    parser.add_argument("output", type=Path, nargs="?", help="Carpeta nueva para la propuesta")
    parser.add_argument("--branch", action="store_true", help="Prepara una rama local en lugar de guardar un parche")
    parser.add_argument("--offline", action="store_true")
    args = parser.parse_args()
    if args.branch == (args.output is not None):
        parser.error("Indica una carpeta de salida o usa --branch.")
    try:
        repo = Git(Path(__file__).resolve().parents[1], args.offline)
        if args.branch:
            report = prepare_branch(repo, args.component, args.version)
            if report["conflicts"]:
                print(f"No se creó la rama. Revisa {len(report['conflicts'])} archivos.", file=sys.stderr)
                for path in report["conflicts"]:
                    print(path, file=sys.stderr)
                return 2
        else:
            report = review(repo, args.component, args.version, args.output)
        print(summary(report))
        return 2 if report["conflicts"] else 0
    except (Problem, KeyError, ValueError, TypeError, OSError) as exc:
        print(f"Inhouse: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
