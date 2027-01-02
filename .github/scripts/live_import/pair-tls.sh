#!/usr/bin/env bash
# Private fixture in a disposable Actions job. Neither this CA nor the test APK
# enters a release, a Git commit or an artifact.
set -euo pipefail
test "$GITHUB_ACTIONS" = true
test "$GITHUB_REF" = refs/heads/qa/photos-test-pairing
test ! -e mobile/android/key.jks
umask 077
certs="$RUNNER_TEMP/qa-pair"
mkdir "$certs"
openssl req -new -x509 -nodes -days 1 -newkey rsa:2048 -subj '/CN=Photos QA' \
  -addext "basicConstraints=critical,CA:TRUE" -addext "keyUsage=critical,keyCertSign,cRLSign" \
  -keyout "$certs/root.key" -out "$certs/ca.crt" 2>/dev/null
openssl req -new -nodes -newkey rsa:2048 -subj '/CN=10.0.2.2' \
  -out "$certs/leaf.csr" -keyout "$certs/leaf.key" 2>/dev/null
printf '%s\n' 'subjectAltName=IP:10.0.2.2,IP:127.0.0.1' 'basicConstraints=critical,CA:FALSE' \
  'keyUsage=critical,digitalSignature,keyEncipherment' 'extendedKeyUsage=serverAuth' > "$certs/ext"
openssl x509 -req -in "$certs/leaf.csr" -CA "$certs/ca.crt" -CAkey "$certs/root.key" \
  -CAcreateserial -days 1 -extfile "$certs/ext" -out "$certs/leaf.crt"
openssl verify -verify_ip 10.0.2.2 -CAfile "$certs/ca.crt" "$certs/leaf.crt"
# Only this temporary build trusts the fixture. The rest of the emulator
# uses the standard Android trust configuration.
res=mobile/android/app/src/main/res
mkdir -p "$res/raw"
cp "$certs/ca.crt" "$res/raw/qa_ca.crt"
sed -i '/<trust-anchors>/a\            <certificates src="@raw/qa_ca" />' "$res/xml/network_security_config.xml"
grep -q '@raw/qa_ca' "$res/xml/network_security_config.xml"
python3 - "$certs/ca.crt" <<'PY'
from pathlib import Path
import base64, sys
f = Path('mobile/lib/main.dart')
s = f.read_text()
assert s.count('void main() {')==1
trust = "SecurityContext.defaultContext.setTrustedCertificatesBytes(qa.base64Decode('" + base64.b64encode(Path(sys.argv[1]).read_bytes()).decode('ascii') + "'));"
f.write_text("import 'dart:convert' as qa;\n"+s.replace('void main() {','void main() {\n  '+trust))
PY
