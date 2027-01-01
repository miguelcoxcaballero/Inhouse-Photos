#!/usr/bin/env bash
# Run in a new 3.2.4 or 3.3.6 assembly with the matching Flutter SDK and JDK 21.
set -euo pipefail

test -f mobile/pubspec.yaml
test -f open-api/bin/generate-dart-sdk.sh
sdk=$(sed -nE 's/^  flutter: (3\.47\.[12])$/\1/p' mobile/pubspec.yaml)
case "$sdk" in
  3.47.1|3.47.2) ;;
  *) echo "Unsupported Flutter constraint in mobile/pubspec.yaml" >&2; exit 1 ;;
esac
flutter --version | grep -F "Flutter $sdk "
work=$(mktemp -d)
trap 'rm -f -- "$work/openapi.jar"; rmdir -- "$work"' EXIT
jar="$work/openapi.jar"
url="https://repo.maven.apache.org/maven2/org/openapitools/openapi-generator-cli/7.25.0/openapi-generator-cli-7.25.0.jar"
curl --fail --silent --show-error --retry 3 --proto '=https' "$url" -o "$jar"
echo "41ce4f6b07f196676439d710759fa1ced7a08066d06ff1bf314681470289efae  $jar" | sha256sum --check -
export jar
function openapi-generator-cli() { java -jar "$jar" "$@"; }
export -f openapi-generator-cli
(cd open-api && bash bin/generate-dart-sdk.sh)

cd mobile
flutter pub get --enforce-lockfile
for source in pigeon/*.dart; do
  dart run pigeon --input "$source"
done
dart run easy_localization:generate -S ../i18n
dart run bin/generate_keys.dart
dart format lib/platform lib/generated/codegen_loader.g.dart lib/generated/translations.g.dart
dart run drift_dev make-migrations
dart run drift_dev schema generate --data-classes --companions drift_schemas/main/ test/drift/main/generated/
dart run build_runner build
dart format lib/routing/router.gr.dart
