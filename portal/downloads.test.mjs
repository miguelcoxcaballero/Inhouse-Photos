import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import test from 'node:test';
import vm from 'node:vm';

const code = await readFile(new URL('downloads.js', import.meta.url), 'utf8');
const base = 'https://github.com/miguelcoxcaballero/Inhouse-Photos/releases/download/';
const digest = 'a'.repeat(64);
function browser(version = '3.1.96', scriptPath = '/descargas/downloads.js') {
  const links = {}, scripts = [];
  for (const platform of ['windows', 'android']) {
    links['[data-download="' + platform + '"]'] = [{href: 'unchanged', dataset: {version}}];
    links['[data-download-checksum="' + platform + '"]'] = [{href: 'unchanged'}];
    links['[data-download-version="' + platform + '"]'] = [{textContent: 'unchanged'}];
  }
  const window = {location: {origin: 'https://photos.example.com'}};
  const document = {
    currentScript: {src: window.location.origin + scriptPath},
    querySelectorAll: selector => links[selector] || [],
    createElement: () => ({}),
    head: {appendChild: element => scripts.push(element)},
  };
  vm.runInNewContext(code, {window, document, URL, Date});
  return {window, links, scripts, apply: window.InhousePhotosDownloads.applyLatest};
}
function catalogue(version = '3.1.97') {
  return {
    windows: {Version: version, InstallerUrl: base + 'server-v' + version + '/Inhouse-Photos-Server-Setup.exe', Sha256: digest},
    android: {version, apkUrl: base + 'v' + version + '-unified/Inhouse-Photos.apk', sha256: digest},
  };
}
function fullCatalogue(version = '3.1.98') {
  const data = catalogue(version);
  data.windows.FullInstallerUrl = base + 'server-v' + version + '/Inhouse-Photos-Server-Full-Setup.exe';
  data.windows.FullInstallerSha256 = 'b'.repeat(64);
  return data;
}

test('verified manifests update both downloads, versions and checksum links', () => {
  const page = browser(), data = catalogue();
  page.apply(data);
  assert.equal(page.links['[data-download="windows"]'][0].href, data.windows.InstallerUrl);
  assert.equal(page.links['[data-download="android"]'][0].href, data.android.apkUrl);
  assert.equal(page.links['[data-download="windows"]'][0].dataset.sha256, digest);
  assert.equal(page.links['[data-download-version="windows"]'][0].textContent, 'Windows 10 y 11 · Versión 3.1.97');
  assert.equal(page.links['[data-download-checksum="windows"]'][0].href, base + 'server-v3.1.97/SHA256SUMS.txt');
});

test('cached metadata cannot downgrade the static page or a newer response', () => {
  const page = browser();
  page.apply(catalogue('1.2.16'));
  assert.equal(page.links['[data-download="windows"]'][0].href, 'unchanged');
  page.apply(catalogue('3.1.98'));
  page.apply(catalogue('3.1.97'));
  assert.equal(page.links['[data-download="windows"]'][0].dataset.version, '3.1.98');
});

test('a verified full installer is preferred while the compact update stays in the manifest', () => {
  const page = browser(), data = fullCatalogue();
  page.apply(data);
  assert.equal(page.links['[data-download="windows"]'][0].href, data.windows.FullInstallerUrl);
  assert.equal(page.links['[data-download="windows"]'][0].dataset.sha256, data.windows.FullInstallerSha256);
  assert.equal(page.links['[data-download-version="windows"]'][0].textContent, 'Windows 10 y 11 · Versión 3.1.98 · Instalación completa');
  assert.equal(page.links['[data-download-checksum="windows"]'][0].href, base + 'server-v3.1.98/SHA256SUMS.txt');
  assert.equal(data.windows.InstallerUrl, base + 'server-v3.1.98/Inhouse-Photos-Server-Setup.exe');
});

test('same-version catalogues can add a full installer but cannot undo it', () => {
  const page = browser(), data = fullCatalogue();
  page.apply(catalogue('3.1.98'));
  page.apply(data);
  page.apply(catalogue('3.1.98'));
  assert.equal(page.links['[data-download="windows"]'][0].href, data.windows.FullInstallerUrl);
  assert.equal(page.links['[data-download="windows"]'][0].dataset.sha256, data.windows.FullInstallerSha256);
});

test('a full installer in static HTML is not downgraded by a legacy same-version catalogue', () => {
  const page = browser('3.1.98'), data = fullCatalogue();
  // Re-run initialization as a real server-rendered fallback, before the first catalogue.
  page.links['[data-download="windows"]'][0].href = data.windows.FullInstallerUrl;
  const secondWindow = {location: {origin: 'https://photos.example.com'}};
  const document = {
    currentScript: {src: secondWindow.location.origin + '/descargas/downloads.js'},
    querySelectorAll: selector => page.links[selector] || [],
    createElement: () => ({}), head: {appendChild: () => {}},
  };
  vm.runInNewContext(code, {window: secondWindow, document, URL, Date});
  secondWindow.InhousePhotosDownloads.applyLatest(catalogue('3.1.98'));
  assert.equal(page.links['[data-download="windows"]'][0].href, data.windows.FullInstallerUrl);
});

test('partial, invalid or cross-version full installer metadata fails closed', () => {
  for (const change of [
    data => { delete data.windows.FullInstallerSha256; },
    data => { delete data.windows.FullInstallerUrl; },
    data => { data.windows.FullInstallerUrl = ''; },
    data => { data.windows.FullInstallerSha256 = ''; },
    data => { data.windows.FullInstallerUrl = null; },
    data => { data.windows.FullInstallerSha256 = null; },
    data => { data.windows.FullInstallerUrl = 'javascript:alert(1)'; },
    data => { data.windows.FullInstallerUrl += '?redirect=https://example.com'; },
    data => { data.windows.FullInstallerUrl = data.windows.FullInstallerUrl.replace('github.com/', 'github.com.evil.example/'); },
    data => { data.windows.FullInstallerUrl = data.windows.FullInstallerUrl.replace('v3.1.98/', 'v3.1.97/'); },
    data => { data.windows.FullInstallerUrl = data.windows.InstallerUrl; },
    data => { data.windows.FullInstallerSha256 = 'x'.repeat(64); },
    data => { data.windows.FullInstallerSha256 += '\n'; },
  ]) {
    const page = browser(), data = fullCatalogue();
    change(data); page.apply(data);
    assert.equal(page.links['[data-download="windows"]'][0].href, 'unchanged');
  }
  const page = browser(), legacy = catalogue();
  legacy.windows.FullInstallerUrl = null;
  legacy.windows.FullInstallerSha256 = null;
  page.apply(legacy);
  assert.equal(page.links['[data-download="windows"]'][0].href, legacy.windows.InstallerUrl);
});

test('arbitrary URLs, cross-version releases and invalid checksums cannot change a download', () => {
  for (const change of [
    data => { data.windows.InstallerUrl = 'javascript:alert(1)'; },
    data => { data.windows.InstallerUrl += '?redirect=https://example.com'; },
    data => { data.windows.InstallerUrl = data.windows.InstallerUrl.replace('github.com/', 'github.com.evil.example/'); },
    data => { data.windows.InstallerUrl = data.windows.InstallerUrl.replace('v3.1.97/', 'v1.2.16/'); },
    data => { data.windows.Sha256 = 'x'.repeat(64); },
    data => { data.windows.Version = '999999999999999999999.1.1'; },
  ]) {
    const page = browser(), data = catalogue();
    change(data); page.apply(data);
    assert.equal(page.links['[data-download="windows"]'][0].href, 'unchanged');
  }
  const page = browser(), data = catalogue();
  data.android.apkUrl = data.android.apkUrl.replace('v3.1.97-', 'v3.1.80-');
  page.apply(data);
  assert.equal(page.links['[data-download="android"]'][0].href, 'unchanged');
});

test('catalogue loading stays same-origin and uses a fresh URL without fetch permission', () => {
  for (const path of ['/descargas/downloads.js', '/descargas/servidor/../downloads.js']) {
    const page = browser('3.1.96', path);
    assert.equal(page.scripts.length, 1);
    const url = new URL(page.scripts[0].src);
    assert.equal(url.origin, 'https://photos.example.com');
    assert.equal(url.pathname, '/descargas/download-catalogue.js');
    assert.match(url.searchParams.get('v'), /^\d+$/);
    assert.equal(page.scripts[0].async, true);
  }
});

test('Android links to the signed release manifest that actually ships with the APK', () => {
  const page = browser();
  page.apply(catalogue());
  assert.equal(page.links['[data-download-checksum="android"]'][0].href, base + 'v3.1.97-unified/android-update.json');
});

test('static installer links work without scripts and match the verified catalogue', async () => {
  const html = await readFile(new URL('index.html', import.meta.url), 'utf8');
  const script = await readFile(new URL('download-catalogue.js', import.meta.url), 'utf8');
  const page = browser('0.0.0');
  vm.runInNewContext(script, {window:page.window});
  for (const platform of ['windows', 'android']) {
    for (const key of ['data-download', 'data-download-checksum']) {
      const selector = '[' + key + '="' + platform + '"]';
      const matches = [...html.matchAll(new RegExp('<a [^>]*' + key + '="' + platform + '"[^>]*href="([^"]+)"', 'g'))];
      assert.equal(matches.length, 1);
      assert.equal(matches[0][1], page.links[selector][0].href);
    }
  }
  const sheet = await readFile(new URL('recuerdos.webp', import.meta.url));
  assert.equal(sheet.subarray(8, 12).toString(), 'WEBP');
  assert.ok(sheet.length <= 393216);
});
test('pairing opens the chosen HTTPS server only via the app and has no network calls', async () => {
  const js = await readFile(new URL('vincular.js',import.meta.url),'utf8');
  const html = await readFile(new URL('vincular.html', import.meta.url),'utf8');
  assert.match(html,/connect-src 'none'/);
  assert.match(html,/name="referrer" content="no-referrer"/);
  assert.match(html,/id="open-app"[^>]+hidden/);
  assert.doesNotMatch(html,/releases\/latest/);
  const run = hash => {
    const ids = {'open-app':{hidden:true}, title:{}, intro:{}};
    vm.runInNewContext(js, { URL, URLSearchParams, window:{location:{hash}}, document:{getElementById:id=>ids[id]} });
    return ids;
  };
  const origin = encodeURIComponent('https://pc.example.test');
  const invite = 'Q'.repeat(43);
  const good = run('#origin='+origin+'&invite='+invite);
  assert.equal(good['open-app'].hidden,false);
  assert.equal(good['open-app'].href,'inhousephotos://vincular?origin='+origin+'&invite='+invite);
  for (const bad of ['', '#invite='+invite, '#origin='+origin+'&invite=short', '#origin='+origin+'&invite='+invite+'&extra=2',
    '#origin='+encodeURIComponent('http://pc.example.test')+'&invite='+invite,
    '#origin='+encodeURIComponent('https://pc.example.test/path')+'&invite='+invite]) {
    const ids=run(bad);
    assert.equal(ids['open-app'].hidden,true);
    assert.equal(ids['open-app'].href,undefined);
    assert.match(ids.title.textContent,/QR/);
  }
});
