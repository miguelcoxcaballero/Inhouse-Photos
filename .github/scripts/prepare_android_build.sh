#!/usr/bin/env bash
# Called from the project root for both a release build and the emulator.
set -euo pipefail

sdk=$(sed -nE 's/^  flutter: ([^[:space:]]+)[[:space:]]*$/\1/p' mobile/pubspec.yaml)
case "$sdk" in
  3.44.8) revision=058e0af2c2b57e369d905a03ac9748b0ebf543c6 ;;
  3.47.1) revision=6655482ec06e547f90abf8ae7590466f4415978d ;;
  3.47.2) revision=d3b14c876900e553bc736ca19295fc09e3853e8e ;;
  *) echo "Unsupported Flutter version in mobile/pubspec.yaml" >&2; exit 1 ;;
esac

case "${1:-}" in
  version)
    printf '%s %s\n' "$sdk" "$revision"
    ;;
  install)
    : "${RUNNER_TEMP:?}" "${GITHUB_PATH:?}"
    target="$RUNNER_TEMP/flutter"
    git clone --quiet --depth 1 --branch "$sdk" https://github.com/flutter/flutter.git "$target"
    if [[ $(git -C "$target" rev-parse HEAD) != "$revision" ]]; then
      echo "Flutter checkout does not match the reviewed SDK commit" >&2
      exit 1
    fi
    echo "$target/bin" >> "$GITHUB_PATH"
    "$target/bin/flutter" --version
    ;;
  generate)
    # The 3.1 core tracks its clients. The later cores generate the API
    # bindings, migrations and platform code in a clean checkout.
    if [[ "$sdk" == 3.44.8 ]]; then
      cd mobile
      flutter --version | grep -F "Flutter $sdk "
      flutter pub get --enforce-lockfile
      dart run build_runner build --delete-conflicting-outputs
      dart run easy_localization:generate -S ../i18n
      dart run bin/generate_keys.dart
    else
      bash inhouse/prepare-mobile.sh
    fi
    ;;
  *) echo "Usage: $0 version|install|generate" >&2; exit 2 ;;
esac
