#!/usr/bin/env bash
# Run the same Android unit tests even when the runner shares a Maven Central
# download quota. A build or test failure must still fail the job.
set -euo pipefail
cache=$(mktemp -d "$RUNNER_TEMP/robolectric.XXXXXXXX")
if ./gradlew "$@" 2>&1 | tee "$cache/gradle.log"; then
  exit 0
else
  code=$?
fi

version=1.0.16
module=org/robolectric/nativeruntime-dist-compat/$version
stem=nativeruntime-dist-compat-$version
if ! grep -F "Could not GET 'https://repo.maven.apache.org/maven2/$module/$stem.jar'. Received status code 429 " "$cache/gradle.log" >/dev/null; then
  exit "$code"
fi
echo 'Maven Central rate limited the Robolectric runtime. Checking its pinned mirror.'
export INHOUSE_TEST_MAVEN="$cache/repo"
mkdir -p "$INHOUSE_TEST_MAVEN/$module"
download_runtime() {
  local name=$stem.$1 hash=$2 remote
  for remote in maven-central.storage-download.googleapis.com repo.maven.apache.org; do
    if curl --proto '=https' --proto-redir '=https' -fsSL --connect-timeout 10 --max-time 120 \
      "https://$remote/maven2/$module/$name" -o "$cache/$name"; then
      printf '%s  %s\n' "$hash" "$cache/$name" | sha256sum --check || return 1
      mv "$cache/$name" "$INHOUSE_TEST_MAVEN/$module/$name"
      return 0
    fi
  done
  return 1
}
download_runtime pom 053dc5be36c03495d157186588b73952f4098cb9890f75cbd6ee26e36fd83d04
download_runtime jar 2f4e879b00eed634d0e43353ecff80db4d5ce24b3b213d1e6053cb21b0ced10f
cat > "$cache/exact.gradle" <<'GRADLE'
gradle.beforeProject { project ->
  if (project.path == ':app') {
    project.repositories.exclusiveContent {
      forRepository {
        project.repositories.maven {
          url = new File(System.getenv('INHOUSE_TEST_MAVEN')).toURI()
          metadataSources { mavenPom(); ignoreGradleMetadataRedirection() }
        }
      }
      filter { includeVersion('org.robolectric', 'nativeruntime-dist-compat', '1.0.16') }
    }
  }
}
GRADLE
./gradlew --init-script "$cache/exact.gradle" "$@"
