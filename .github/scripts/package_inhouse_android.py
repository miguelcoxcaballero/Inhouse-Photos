"""Verify the permanent Android identity before staging updater artifacts."""

from __future__ import annotations

import argparse
import hashlib
import json
import re
import shutil
import subprocess
import tempfile
import zipfile
from pathlib import Path


PACKAGE = "com.inhousesoftware.photos"
CERTIFICATE = "121395b18aaeb64ed2b5753eae1d8ac4ad3d2616d459bfcb0e217e679a1b0766"
JNI_SYMBOLS = {
    "Java_com_inhousesoftware_photos_NativeBuffer_allocate",
    "Java_com_inhousesoftware_photos_NativeBuffer_free",
    "Java_com_inhousesoftware_photos_NativeBuffer_realloc",
    "Java_com_inhousesoftware_photos_NativeBuffer_wrap",
    "Java_com_inhousesoftware_photos_NativeBuffer_copy",
    "Java_com_inhousesoftware_photos_NativeBuffer_createGlobalRef",
    "Java_com_inhousesoftware_photos_NativeImage_rotate",
    "Java_com_inhousesoftware_photos_NativeImage_convert1010102",
}


# Choose the native contract from the reviewed sources. The APK cannot
# opt out of checks by adding or renaming a library.
BUFFER = "libnative_buffer.so"
CORE = "libnative_core_ffi.so"
NATIVE_APIS = {
    BUFFER: frozenset(JNI_SYMBOLS),
    CORE: frozenset(JNI_SYMBOLS | {
        "Java_com_inhousesoftware_photos_NativeImage_decode",
        "Java_com_inhousesoftware_photos_NativeImage_cancel",
        "Java_com_inhousesoftware_photos_images_ThumbHash_decode",
    }),
}


def native_library(root: Path, entries: list[str]) -> str:
    pubspec = (root / "mobile/pubspec.yaml").read_text()
    rust = bool(re.search(r"^  native_core:", pubspec, re.MULTILINE))
    crate = (root / "native/crates/native_core_ffi/Cargo.toml").is_file()
    plugin = (root / "native/native_core/pubspec.yaml").is_file()
    if crate != rust or plugin != rust:
        raise ValueError("Inconsistent native_core sources in the selected Immich core")
    expected = CORE if rust else BUFFER
    native = [n for n in entries if n.startswith("lib/") and n.endswith(".so")]
    if any(not n.startswith("lib/arm64-v8a/") for n in native):
        raise ValueError("APK must be the ARM64 split build")
    found = [n for n in native if n.rsplit("/", 1)[-1] in NATIVE_APIS]
    if found != [f"lib/arm64-v8a/{expected}"]:
        raise ValueError(f"Expected a single ARM64 Photos runtime named {expected}")
    return expected


def run(*arguments: str) -> str:
    return subprocess.check_output(arguments, text=True, stderr=subprocess.STDOUT)


def version_from_pubspec(path: Path) -> tuple[str, int]:
    match = re.search(r"^version:\s*(\d+\.\d+\.\d+)\+(\d+)\s*$", path.read_text(), re.MULTILINE)
    if not match:
        raise ValueError("pubspec.yaml must specify a semantic version and base build number")
    return match.group(1), int(match.group(2))


def validate_target(version: str, base_build: int, current_version: str, current_build: int, manifest: dict) -> None:
    if not re.fullmatch(r"\d+\.\d+\.\d+", version):
        raise ValueError("Target version must be a semantic version")
    if current_version != manifest["version"] or current_build + 2000 != manifest["versionCode"]:
        raise ValueError("Source pubspec and the currently published Android manifest must match")
    if tuple(map(int, version.split("."))) <= tuple(map(int, current_version.split("."))):
        raise ValueError("Android publication must advance the updater semantic version")
    if base_build <= current_build:
        raise ValueError("Android publication must advance the updater ARM64 version code")


def updated_pubspec(contents: str, version: str, base_build: int) -> str:
    updated, replacements = re.subn(
        r"^version:[ \t]*\d+\.\d+\.\d+\+\d+[ \t]*$",
        f"version: {version}+{base_build}",
        contents,
        count=1,
        flags=re.MULTILINE,
    )
    if replacements != 1:
        raise ValueError("pubspec.yaml must contain one version line to update atomically")
    return updated


def release_feature(tag: str, version: str) -> str:
    match = re.fullmatch(re.escape(f"v{version}") + r"-(durable-upload|server-update|unified|sync-recovery|backup-menu|a)", tag)
    if not match:
        raise ValueError("Release tag must match the target Android version and a supported release feature")
    return match.group(1)


def feature_description(feature: str) -> str:
    if feature == "a":
        return "Canales A/B y recordatorio opcional.\n\n"
    if feature == "backup-menu":
        return (
            "Nuevo menú de copia de seguridad: la nube muestra las fotos subiendo, la barra separa "
            "lo respaldado de lo pendiente y activar o desactivar la copia se anima con suavidad.\n\n"
        )
    if feature == "sync-recovery":
        return "La copia reintenta interrupciones de conexión y procesa bibliotecas grandes en lotes limitados.\n\n"
    if feature == "unified":
        return (
            "Actualiza Inhouse Photos desde Ajustes > Gestión del servidor. La aplicación "
            "y el programa de Windows comparten una versión y una única acción de actualización.\n\n"
        )
    if feature == "server-update":
        return (
            "En Ajustes > Gestión del servidor puedes consultar y solicitar la actualización "
            "del motor del servidor. En esa misma pantalla, actualiza primero el gestor Windows "
            "si se solicita y después pulsa Actualizar servidor.\n\n"
        )
    return (
        "La copia de seguridad continúa después de guardar cada archivo en el servidor; "
        "la optimización se completa allí por separado.\n\n"
    )


def validate_shared_version(feature: str, version: str, server_version: str) -> None:
    if feature == "unified" and server_version != version:
        raise ValueError("Unified Android and server package versions must match")


def verify_identity(badging: str, certificates: str, symbols: str, version: str, version_code: int,
                    *, library: str = BUFFER) -> None:
    if signer_digest(certificates) != CERTIFICATE:
        raise ValueError("APK must use the permanent Inhouse signing certificate")
    verify_runtime(badging, symbols, version, version_code, library)


def signer_digest(certificates: str) -> str:
    signers = re.findall(r"Signer #\d+ certificate SHA-256 digest: ([0-9a-fA-F:]+)", certificates)
    if len(signers) != 1:
        raise ValueError("Expected one signer with the permanent certificate for publication")
    return signers[0].replace(":", "").lower()


def verify_runtime(badging: str, symbols: str, version: str, version_code: int, library: str) -> None:
    package = re.search(r"^package: name='([^']+)' versionCode='(\d+)' versionName='([^']+)'", badging, re.MULTILINE)
    if not package or package.groups() != (PACKAGE, str(version_code), version):
        raise ValueError("APK package/version does not match the target release version")
    if re.findall(r"^native-code:\s*(.*?)\s*$", badging, re.MULTILINE) != ["'arm64-v8a'"]:
        raise ValueError("APK must be the ARM64 split build")
    present_symbols = set(re.findall(r"\bJava_com_inhousesoftware_photos_\w+\b", symbols))
    if library not in NATIVE_APIS:
        raise ValueError("Unrecognised native runtime")
    missing = NATIVE_APIS[library] - present_symbols
    if missing:
        raise ValueError(f"APK is missing required JNI symbols: {', '.join(sorted(missing))}")


def write_checksums(root: Path, verified_apk: str) -> None:
    """Keep the repository receipt in sync with both downloadable files."""
    rows = []
    for name in ("Inhouse-Photos.apk", "Inhouse-Photos-Android.zip"):
        checksum = hashlib.sha256()
        with (root / name).open("rb") as stream:
            for chunk in iter(lambda: stream.read(1024 * 1024), b""):
                checksum.update(chunk)
        actual = checksum.hexdigest()
        if name.endswith(".apk") and actual != verified_apk:
            raise ValueError("The staged APK differs from the verified APK")
        rows.append(f"{actual}  {name}\n")
    (root / "SHA256SUMS.txt").write_bytes("".join(rows).encode("ascii"))


def native_symbols(root: Path, apk: Path, nm: str) -> tuple[str, str]:
    with zipfile.ZipFile(apk) as archive, tempfile.TemporaryDirectory(prefix="inhouse-android-verify-") as temporary:
        if archive.testzip() is not None:
            raise ValueError("APK ZIP integrity check failed")
        library = native_library(root, archive.namelist())
        native = Path(temporary) / library
        native.write_bytes(archive.read(f"lib/arm64-v8a/{library}"))
        symbols = run(nm, "-D", "--defined-only", str(native))
    return library, symbols


def stage(args: argparse.Namespace) -> dict:
    root = args.root.resolve()
    apk = args.apk.resolve()
    pubspec = root / "mobile/pubspec.yaml"
    current_version, current_build = version_from_pubspec(pubspec)
    version, base_build = args.version, args.base_build
    version_code = base_build + 2000
    old_manifest = json.loads((root / "android-update.json").read_text())
    validate_target(version, base_build, current_version, current_build, old_manifest)
    feature = release_feature(args.tag, version)
    server_version = json.loads((root / "server/package.json").read_text())["version"]
    validate_shared_version(feature, version, server_version)

    library, symbols = native_symbols(root, apk, args.nm)
    verify_identity(
        run(str(args.build_tools / "aapt"), "dump", "badging", str(apk)),
        run(str(args.build_tools / "apksigner"), "verify", "--print-certs", str(apk)),
        symbols,
        version,
        version_code,
        library=library,
    )
    digest = hashlib.sha256(apk.read_bytes()).hexdigest()
    manifest = {
        "version": version,
        "versionCode": version_code,
        "required": True,
        "apkUrl": f"https://github.com/miguelcoxcaballero/Inhouse-Photos/releases/download/{args.tag}/Inhouse-Photos.apk",
        "sizeBytes": apk.stat().st_size,
        "sha256": digest,
    }
    destination = root / "Inhouse-Photos.apk"
    shutil.copyfile(apk, destination)
    bundle = root / "Inhouse-Photos-Android.zip"
    with zipfile.ZipFile(bundle, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        archive.write(destination, "Inhouse-Photos.apk")
        archive.writestr(
            "LEEME.txt",
            f"Inhouse Photos {version} (Android ARM64, versionCode {version_code})\n\n"
            "Instala Inhouse-Photos.apk sobre la aplicación existente.\n"
            + feature_description(feature)
            + f"SHA-256 APK: {digest}\nCertificado SHA-256: {CERTIFICATE}\n",
        )
    with zipfile.ZipFile(bundle) as archive:
        if archive.testzip() is not None or hashlib.sha256(archive.read("Inhouse-Photos.apk")).hexdigest() != digest:
            raise ValueError("The ZIP does not contain the verified APK")
    write_checksums(root, digest)
    pubspec.write_text(updated_pubspec(pubspec.read_text(), version, base_build))
    (root / "android-update.json").write_text(json.dumps(manifest, indent=2) + "\n")
    report = {
        "sourceCommit": args.source_commit,
        "version": version,
        "versionCode": version_code,
        "serverPackageVersion": server_version,
        "package": PACKAGE,
        "certificateSha256": CERTIFICATE,
        "apkSha256": digest,
        "apkSizeBytes": apk.stat().st_size,
        "jniSymbols": sorted(NATIVE_APIS[library]),
    }
    args.report.write_text(json.dumps(report, indent=2) + "\n")
    return report


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--apk", type=Path, required=True)
    parser.add_argument("--build-tools", type=Path, required=True)
    parser.add_argument("--nm", default="nm")
    parser.add_argument("--tag", required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--base-build", type=int, required=True)
    parser.add_argument("--source-commit", required=True)
    parser.add_argument("--report", type=Path, required=True)
    report = stage(parser.parse_args())
    print(f"Verified signed Android {report['version']} ({report['versionCode']}), {len(report['jniSymbols'])} JNI symbols present")


if __name__ == "__main__":
    main()
