"""Use only the reconstructed site's local files and a disposable browser."""

from mimetypes import guess_type
from pathlib import Path
from shutil import which
import sys
from urllib.parse import urlsplit

from playwright.sync_api import expect, sync_playwright


def verify(browser, site, width, height):
    origin = "http://127.0.0.1:3000"
    site = site.resolve()
    page = browser.new_page(locale="es-ES", viewport={"width": width, "height": height},
                            reduced_motion="reduce", service_workers="block")
    page.set_default_timeout(4000)
    unexpected = []
    page.on("pageerror", lambda _: unexpected.append("browser error"))

    def local(route):
        url = urlsplit(route.request.url)
        path = (site / (url.path.lstrip("/") or "index.html")).resolve()
        if not route.request.url.startswith(origin + "/") or site not in path.parents or not path.is_file():
            unexpected.append("not a local file")
            route.abort()
            return
        route.fulfill(path=path, content_type=guess_type(str(path))[0] or "application/octet-stream")

    page.route("**/*", local)
    page.goto(origin)
    trigger = page.get_by_role("link", name="Ayuda", exact=True)
    trigger.press("Enter")
    help_panel = page.get_by_role("dialog", name="Ayuda")
    question = help_panel.locator("summary").filter(has_text="¿Cómo importo de Google Fotos?")
    question.press("Enter")
    guide = help_panel.get_by_role("link", name="Ver los pasos para conectar con Google")
    expect(guide).to_be_visible()
    expect(guide).to_have_attribute("href", "https://inhouse.miguelcoxcaballero.com/fotos/google/")
    page.keyboard.press("Tab")
    expect(guide).to_be_focused()
    page.keyboard.press("Shift+Tab")
    expect(question).to_be_focused()
    page.keyboard.press("Space")
    expect(guide).not_to_be_visible()
    expect(help_panel).to_be_visible()
    page.keyboard.press("Escape")
    expect(trigger).to_be_focused()
    trigger.click()
    question.click()
    expect(guide).to_be_visible()
    page.mouse.click(2, 2)
    expect(help_panel).not_to_be_visible()
    assert not unexpected, unexpected
    page.close()
    print(f"OK {width}px keyboard, pointer, help, focus and passive Google guide link")


if __name__ == "__main__":
    folder = Path(sys.argv[1])
    with sync_playwright() as driver:
        application = which("google-chrome") or which("chromium")
        if not application:
            raise RuntimeError("Chrome or Chromium is required")
        browser = driver.chromium.launch(executable_path=application, args=["--disable-background-networking"])
        for viewport in [(320, 620), (1366, 850)]:
            verify(browser, folder, *viewport)
        browser.close()
