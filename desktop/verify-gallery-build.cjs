'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { brotliDecompressSync, gunzipSync } = require('node:zlib');

// The server reads the web directory once at boot. Only accept a complete
// production build with consistent identity, Brotli and GZIP representations.
const root = path.resolve(__dirname, '../web/build');
const files = fs.readdirSync(root, { recursive: true });
const html = fs.readFileSync(path.join(root, 'index.html'), 'utf8');
assert.match(html, /inhouse-photos-mark\.svg/);
for (const name of ['start', 'app']) {
  const entry = html.match(new RegExp('_app/immutable/entry/' + name + String.raw`\.[\w-]+\.js`))?.[0];
  assert.ok(entry && fs.existsSync(path.join(root, entry)), 'Missing gallery bundle: ' + name);
}
let verified = 0;
for (const file of files) {
  if (!/\.(?:html|css|js|json|svg|txt)$/.test(file)) { continue; }
  const input = path.join(root, file);
  const bytes = fs.readFileSync(input);
  assert.ok(bytes.length, 'Empty gallery resource: ' + file);
  for (const [suffix, unpack] of [['.gz', gunzipSync], ['.br', brotliDecompressSync]]) {
    const compressed = fs.readFileSync(input + suffix);
    assert.ok(unpack(compressed, { maxOutputLength: bytes.length }).equals(bytes), 'Inconsistent resource: ' + file + suffix);
  }
  verified++;
}
assert.ok(verified > 10, 'Unexpectedly small gallery');
console.log('Verified all three HTTP representations for ' + verified + ' gallery resources.');
