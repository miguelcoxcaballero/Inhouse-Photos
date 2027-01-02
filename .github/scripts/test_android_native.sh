#!/usr/bin/env bash
# Run the same Android unit tests even when the runner shares a Maven Central
# download quota. A build or test failure must still fail the job.
set -euo pipefail
cache=$(mktemp -d "$RUNNER_TEMP/robolectric.XXXXXXXX")
# Validate bytes before exposing them to a JVM. A bad digest is a hard
# failure even if another mirror happens to have different bytes.
download_verified() {
  local path=$1 name=$2 hash=$3 dest=$4 remote
  for remote in maven-central.storage-download.googleapis.com repo.maven.apache.org; do
    if curl --proto '=https' --proto-redir '=https' -fsSL --connect-timeout 10 --max-time 180 \
      "https://$remote/maven2/$path/$name" -o "$cache/$name"; then
      printf '%s  %s\n' "$hash" "$cache/$name" | sha256sum --check || return 1
      mv "$cache/$name" "$dest/$name" || return 1
      return 0
    fi
  done
  return 1
}

# Robolectric resolves Android itself, outside Gradle's repositories.
# Pin both the test SDK (28) and the resource loader SDK (35) for 4.14.1.
download_sdk() {
  download_verified "org/robolectric/android-all-instrumented/$1" \
    "android-all-instrumented-$1.jar" "$2" "$INHOUSE_TEST_SDK"
}
if [[ "$*" == *com.inhousesoftware.photos.MediaEditorPhotoExportTest* ]]; then
  export INHOUSE_TEST_SDK="$cache/sdk"
  mkdir "$INHOUSE_TEST_SDK"
  download_sdk 9-robolectric-4913185-2-i7 dbb1c88987b54cef3132695a1b4d2f4851ba06286a6fa7d15772f98fd1f0cdf7
  download_sdk 15-robolectric-12650502-i7 33c2d7cc4186d4605269d5d411fa1818972c5b30a9f70bfbbd3d430b076af52f
  cat > "$cache/sdk.gradle" <<'GRADLE'
gradle.beforeProject { project ->
  if (project.path == ':app') {
    project.tasks.withType(org.gradle.api.tasks.testing.Test).configureEach {
      systemProperty 'robolectric.dependency.dir', System.getenv('INHOUSE_TEST_SDK')
    }
  }
}
GRADLE
  set -- "$@" --init-script "$cache/sdk.gradle"
fi

if ./gradlew "$@" 2>&1 | tee "$cache/gradle.log"; then
  exit 0
else
  code=$?
fi

version=1.0.16
module=org/robolectric/nativeruntime-dist-compat/$version
stem=nativeruntime-dist-compat-$version
if grep -Eq '([0-9]+ tests? completed, [1-9][0-9]* failed|There were failing tests)' "$cache/gradle.log" ||
    ! grep -F "Could not GET 'https://repo.maven.apache.org/maven2/$module/$stem.jar'. Received status code 429 " "$cache/gradle.log" >/dev/null; then
  exit "$code"
fi
echo 'Maven Central rate limited the Robolectric runtime. Checking its pinned mirror.'
export INHOUSE_TEST_MAVEN="$cache/repo"
mkdir -p "$INHOUSE_TEST_MAVEN/$module"
download_runtime() {
  download_verified "$module" "$stem.$1" "$2" "$INHOUSE_TEST_MAVEN/$module"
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
