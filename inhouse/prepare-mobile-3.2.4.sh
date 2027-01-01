#!/usr/bin/env bash
# Generate the clients and schemas that Immich 3.2.4 no longer checks into Git.
# Invoke from the application root with Flutter 3.47.1 and JDK 21 on PATH.
set -euo pipefail

test -f mobile/pubspec.yaml
test -f open-api/bin/generate-dart-sdk.sh
grep -Eq '^  flutter: 3\.47\.1$' mobile/pubspec.yaml
flutter --version | grep -F 'Flutter 3.47.1 '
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
