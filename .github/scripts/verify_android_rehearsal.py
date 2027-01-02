"""Check a disposable ARM64 build. This command never stages or distributes files."""
import argparse
import json
from pathlib import Path
import re

import package_inhouse_android as release


def check_test_key(certificates: str) -> None:
    signer = release.signer_digest(certificates)
    if signer == release.CERTIFICATE or not re.fullmatch(r"[a-f0-9]{64}", signer):
        raise ValueError("The rehearsal needs a disposable Android certificate")


def verify(root: Path, tools: Path) -> None:
    version, base = release.version_from_pubspec(root / "mobile/pubspec.yaml")
    apk = root / "mobile/build/app/outputs/flutter-apk/app-arm64-v8a-release.apk"
    if (root / "mobile/android/key.jks").exists():
        raise ValueError("A distribution keystore must never be present")
    check_test_key(release.run(str(tools / "apksigner"), "verify", "--print-certs", str(apk)))
    library, symbols = release.native_symbols(root, apk, "nm")
    badging = release.run(str(tools / "aapt"), "dump", "badging", str(apk))
    release.verify_runtime(badging, symbols, version, base + 2000, library)
    lock = json.loads((root / "inhouse/versions.json").read_bytes())
    print("Immich", lock["core"]["version"], "with Inhouse", lock["plugin"]["version"])
    print(f"Verified test APK {version} ({base + 2000}), ARM64, {library}, "
          f"{len(release.NATIVE_APIS[library])} required JNI symbols. Nothing published.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--build-tools", type=Path, required=True)
    verify(Path(__file__).resolve().parents[2], parser.parse_args().build_tools)
