"""Use the real loopback page, browser storage and CSP with a synthetic Google boundary.

No account, external provider, access token or installed Photos instance is needed.
The compiled .NET fixture already supplies its own in-memory HTTP provider.
"""

import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from urllib.parse import parse_qs, urlencode, urlsplit

from playwright.sync_api import sync_playwright


def exercise(start, mode):
    assert mode in ("drive", "success", "cancel")
    launch = urlsplit(start)
    assert launch.scheme == "http" and launch.hostname == "127.0.0.1" and launch.port
    origin = f"http://127.0.0.1:{launch.port}"
    browser = shutil.which("google-chrome") or shutil.which("chromium")
    if not browser:
        raise RuntimeError("Install Chrome or Chromium to run this check")

    calls = []
    errors = []
    scope = "drive.readonly" if mode == "drive" else "photospicker.mediaitems.readonly"

    def handle(route):
        request = route.request
        url = urlsplit(request.url)
        if request.url.startswith(origin + "/"):
            if url.path in ("/cancel", "/exchange"):
                assert request.method == "POST" and request.headers.get("origin") == origin
                calls.append(url.path)
            if url.path == "/" and url.query:
                calls.append("callback")
            route.continue_()
            return
        if url.netloc == "accounts.google.com" and url.path == "/o/oauth2/v2/auth" and url.scheme == "https":
            calls.append("consent")
            query = parse_qs(url.query)
            assert query["response_type"] == ["code"] and query["code_challenge_method"] == ["S256"]
            assert query["redirect_uri"] == [origin + "/"]
            assert query["scope"] == ["https://www.googleapis.com/auth/" + scope]
            assert query["include_granted_scopes"] == ["false"]
            answer = {"error": "access_denied"} if mode == "cancel" else {"code": "demo"}
            dest = origin + "/?" + urlencode({**answer, "state": query["state"][0]})
            # A separate document tests cross-origin navigation, then returns to the same tab.
            route.fulfill(status=200, content_type="text/html",
                          body="<script>location.replace(" + json.dumps(dest) + ")</script>")
            return
        if request.url == "https://photos.google.com/picker/demo" and mode == "success":
            calls.append("picker")
            route.fulfill(status=200, content_type="text/html", body="<h1>Demo picker</h1>")
            return
        if url.path != "/favicon.ico":
            errors.append("Unexpected navigation")
        route.abort()

    with sync_playwright() as driver:
        instance = driver.chromium.launch(executable_path=browser, args=[
            "--disable-background-networking",
            "--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1",
        ])
        tab = instance.new_page(service_workers="block")
        tab.set_default_timeout(9500)
        tab.on("pageerror", lambda _: errors.append("JavaScript exception"))
        tab.route("**/*", handle)
        # The cancellation message is rendered before the local POST. Keep the
        # tab open until the desktop has actually acknowledged either result.
        endpoint = "/cancel" if mode == "cancel" else "/exchange"
        with tab.expect_response(origin + endpoint) as receipt:
            tab.goto(start, wait_until="commit")
        assert receipt.value.status == 200 and receipt.value.request.method == "POST"
        label = {"drive": "Ya puedes volver a la aplicación de Fotos.", "success": "Demo picker",
                 "cancel": "No se ha completado la conexión."}[mode]
        tab.get_by_text(label, exact=mode != "cancel").wait_for()
        expected = ["consent", "callback", endpoint]
        if mode == "success":
            expected.append("picker")
        else:
            assert not urlsplit(tab.url).query
            assert not tab.evaluate("Object.keys(localStorage)")
            keys = tab.evaluate("Object.keys(sessionStorage)")
            assert keys == ([] if mode == "cancel" else ["inhouse-photos-picker:signed-out"])
            if mode == "drive":
                assert tab.evaluate("sessionStorage.getItem('inhouse-photos-picker:signed-out')") == "1"
        assert calls == expected and not errors, (calls, errors)
        instance.close()
    print("Local Chromium Google fixture passed:", mode, flush=True)


def run(project):
    with tempfile.TemporaryDirectory(prefix="inhouse-browser-") as temporary:
        build = Path(temporary)
        subprocess.run(["dotnet", "build", str(project), "--output", str(build)], check=True)
        # Redirect just this temporary build's harness to Chromium. Keep the
        # repository fixture (including its independent Node tests) unchanged.
        adapter = build / "browser.cjs"
        if not adapter.is_file():
            raise RuntimeError("PhotoImports browser fixture was not produced")
        adapter.write_text(
            "const {spawnSync}=require('node:child_process');\n"
            "const result=spawnSync(process.env.FIXTURE_PYTHON,"
            "[process.env.FIXTURE_FILE, ...process.argv.slice(2)], {stdio:'inherit', timeout:18000});\n"
            "if(result.error) console.error('Browser fixture process:', result.error.code);\n"
            "if(result.signal) console.error('Browser fixture signal:', result.signal);\n"
            "process.exitCode=result.status ?? 1;\n"
        )
        env = dict(os.environ, FIXTURE_PYTHON=sys.executable, FIXTURE_FILE=str(Path(__file__).resolve()))
        subprocess.run(["dotnet", str(build / "PhotoImports.dll")], env=env, check=True, timeout=180)


if __name__ == "__main__":
    if len(sys.argv) == 3:
        exercise(*sys.argv[1:])
    else:
        run(Path(sys.argv[1] if len(sys.argv) > 1 else "desktop/tests/PhotoImports").resolve())
