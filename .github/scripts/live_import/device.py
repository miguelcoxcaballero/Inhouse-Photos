"""Verify nine Google Takeout fixtures in the signed release in the new empty CI emulator."""
from io import BytesIO
import json
import os
from pathlib import Path
import re
import subprocess
import time
import xml.etree.ElementTree as ET

from PIL import Image

APP = 'com.inhousesoftware.photos'
OUT = Path(os.environ['RUNNER_TEMP']) / 'gallery'
ROOT = Path(__file__).resolve().parents[3]
ADB = ['adb', '-s', 'emulator-5554']


def record(text):
    print('LIBRARY', text, flush=True)
    with (OUT/'summary.txt').open('a', encoding='utf-8') as log:
        print(text, file=log)


def adb(*args, timeout=24):
    return subprocess.check_output([*ADB, *args], timeout=timeout)


def shell(*args, **opts):
    return adb('shell', *args, **opts).decode(errors='replace').strip()


def dump():
    try:
        shell('uiautomator', 'dump', '/sdcard/fixture.xml', timeout=8)
        data = adb('exec-out', 'cat', '/sdcard/fixture.xml')
        return [item.attrib for item in ET.fromstring(data).iter('node')]
    except (subprocess.SubprocessError, ET.ParseError):
        return []


def label(item):
    return (item.get('text', '') + ' ' + item.get('content-desc', '')).strip().lower().replace('’', "'")


def tap(item):
    x1, y1, x2, y2 = map(int, re.findall(r'\d+', item['bounds']))
    shell('input', 'tap', str((x1+x2)//2), str((y1+y2)//2))
    time.sleep(.55)


def enter(value):
    assert re.fullmatch(r'[A-Za-z0-9@.:/-]+', value)
    sent = subprocess.run([*ADB, 'shell'], input=('input text ' + value + '\n').encode(),
                          capture_output=True, timeout=20)
    if sent.returncode:
        raise RuntimeError("Could not enter the synthetic form")
    time.sleep(.5)
    shell('input', 'keyevent', '66')
    time.sleep(1.3)


def edit(item):
    return item.get('class') == 'android.widget.EditText' or item.get('password') == 'true'


def describe(nodes):
    # Do not echo any form content or account identifiers.
    hints = [label(item)[:60] for item in nodes if label(item) and not edit(item)
             and not re.search('[0-9a-f]{6}|@|https?://', label(item))]
    record('UI ' + repr(hints[:14]) + ' fields=' + str(sum(map(edit, nodes))))


def dismiss(nodes):
    if any("pixel launcher isn't responding" in label(n) for n in nodes):
        record('Dismissing the emulator launcher warning')
        tap(next(n for n in nodes if label(n) == 'wait'))
        return True
    for item in nodes:
        if item.get('resource-id', '').endswith('/permission_deny_button') or label(item) in (
                "don't allow", "not now", "later", "skip", "no thanks", "maybe later", "dismiss", "más tarde", "ahora no", "no permitir", "omitir"):
            record('Declining optional prompt')
            tap(item)
            return True
    return False


def seek(test, name, timeout=40, minimum=1):
    end = time.monotonic() + timeout
    while time.monotonic() < end:
        nodes = dump()
        if dismiss(nodes):
            continue
        candidates = [item for item in nodes if test(item)]
        if len(candidates) >= minimum:
            record('Found ' + name)
            return candidates
        describe(nodes)
        time.sleep(.5)
    if name in ('manual sign-in', 'endpoint', 'email'):
        (OUT/'onboarding.png').write_bytes(adb('exec-out', 'screencap', '-p'))
    raise RuntimeError('Could not find ' + name)


def focus_endpoint():
    # Wait until Flutter's transition and the emulator keyboard have settled.
    # A launcher warning can dismiss the keyboard after the first tap.
    endpoint = 'http://127.0.0.1:2283'
    for attempt in range(4):
        field = seek(edit, 'endpoint', timeout=18)[0]
        if endpoint in label(field):
            tap(seek(lambda n: label(n) == 'next', 'next', timeout=12)[0])
            return
        tap(field)
        nodes = dump()
        if dismiss(nodes) or not any(edit(n) and n.get('focused') == 'true' for n in nodes):
            continue
        enter(endpoint)
        time.sleep(1)
        nodes = dump()
        if len([n for n in nodes if edit(n)]) >= 2:
            return
        if not nodes or dismiss(nodes):
            continue
        # The form can be loading or already have advanced by now.
        if not any(label(n) == 'next' for n in nodes):
            return
    raise RuntimeError('Could not focus the endpoint field')


def start(tag):
    started = time.monotonic()
    result = shell('am', 'start', '-S', '-W', '-n', APP + '/' + APP + '.MainActivity', timeout=50)
    status = re.search(r'Status: (\w+)', result)
    total = re.search(r'TotalTime: (\d+)', result)
    record(f'{tag} am start status={status[1] if status else "unknown"} total={total[1] if total else "n/a"}ms')
    if 'Status: ok' not in result and tag != 'before':
        raise RuntimeError('Cold launch failed')
    return started


def picture(name):
    png=adb("exec-out","screencap","-p")
    (OUT/(name+".png")).write_bytes(png)
    screen=Image.open(BytesIO(png)).convert("RGB")
    assert screen.size==(1080,2280)
    return screen


def proof(screen, source, x, width, lo, hi):
    # Compare an interior lattice against the actual JPEG at the expected
    # scale. Search only for its top edge; the emulator is fixed to 4 columns.
    def sample(image, scale, i, j):
        return image.getpixel((round((i+.5)*scale/8),round((j+.5)*scale/8)))
    template=[(round((i+.5)*width/8),round((j+.5)*width/8),sample(source,418,i,j))
              for i in range(1,7) for j in range(1,7)]
    pixels=screen.load()
    def distance(y):
        error=0
        for dx,dy,(r,g,b) in template:
            cr,cg,cb=pixels[x+dx,y+dy]
            error+=abs(r-cr)+abs(g-cg)+abs(b-cb)
        return error/(3*len(template))
    candidate=min((round(distance(y),1),y) for y in range(lo,hi,2))
    if width!=270: return candidate
    # The four columns divide 1080 pixels, but their gutters and pixel
    # rounding depend on the emulator's density. Resolve the 2–6 px gap
    # using the same sample lattice and the original error threshold.
    center=candidate[1]
    x0=x
    for size in (264,266,268,270):
        template=[(round((i+.5)*size/8),round((j+.5)*size/8),sample(source,418,i,j))
                  for i in range(1,7) for j in range(1,7)]
        for x in range(x0, x0+271-size):
            candidate=min(candidate, min((round(distance(y),1),y) for y in
                range(max(lo,center-5),min(hi,center+8))))
    return candidate


def grid(name, files):
    last=None
    for _ in range(4):
        screen=picture(name)
        rows=[]
        for i,source in enumerate(files):
            near=(i//4)*270+170
            rows.append(proof(screen,source,270*(i%4),270,near,1780))
        last=rows
        if max(x[0] for x in rows)<29:
            break
        time.sleep(2)
    record(f"{name} sample distance and vertical coordinates {last}")
    assert max(x[0] for x in last)<29, "Unrecognized image in the 4-column gallery"
    for indices in [(0,1,2,3),(4,5,6,7)]:
        offsets=[last[i][1] for i in indices]
        assert max(offsets)-min(offsets)<10, "Order or calendar day mismatch"
    assert last[8][1]-last[4][1]>285 and last[4][1]-last[0][1]>285
    record(f"{name} nine images in 3 date groups verified from pixels")
    return last[0][1]


def exercise(port, password, directory):
    assert os.getenv('GITHUB_ACTIONS') == 'true' and os.getenv('ANDROID_SERIAL') == 'emulator-5554'
    assert os.getenv('GITHUB_REF') == 'refs/heads/qa/photos-spanish-library'
    assert shell('getprop', 'ro.kernel.qemu') == '1' and re.fullmatch(r'\d+', port)
    files=[Image.open(directory/(str(i)+".jpg")).convert('RGB') for i in range(9)]
    assert all(f.size==(418,418) for f in files)
    adb('reverse', 'tcp:2283', 'tcp:' + port)
    try:
        version = json.loads((ROOT/'android-update.json').read_text())['version']
        assert version=='3.1.116'
        assert 'versionName=3.1.115' in shell('dumpsys','package',APP)
        previous=shell('cmd','package','list','packages','-U',APP)
        assert APP+' uid:' in previous
        record('Initial public signed APK 3.1.115 with the Takeout gallery')
        start('before')
        tap(seek(lambda item: 'password' in label(item) and not edit(item), 'manual sign-in')[0])
        focus_endpoint()
        tap(seek(edit, 'email', minimum=2)[0])
        enter('test-photo@inhouse.invalid')
        fields = seek(edit, 'password', minimum=2)
        assert fields[1].get('password') == 'true' or 'password' in label(fields[1])
        tap(fields[1])
        enter(password)
        seek(lambda n:"logged in as prueba local" in label(n),"local gallery")
        seek(lambda n:"select all" in label(n),"gallery date labels")
        time.sleep(3)
        picture("gallery-first")
        shell("am","force-stop",APP)
        assert b'Success' in adb('install','-r',str(ROOT/'Inhouse-Photos.apk'),timeout=120)
        assert shell('cmd','package','list','packages','-U',APP)==previous
        package=shell('dumpsys','package',APP)
        assert 'versionName='+version in package and 'versionCode=7174 ' in package
        record('Public signed ARM64 APK '+version+' retained the UID and upgraded in place')
        shell("cmd","locale","set-app-locales",APP,"--user","0","--locales","es-ES")
        record("Spanish requested for the test application only")
        start("locale")
        def language(nodes):
            return any("fotos" in label(n) or "seleccionar todo" in label(n) for n in nodes)
        done=False
        for _ in range(10):
            nodes=dump()
            if dismiss(nodes):
                continue
            if language(nodes):
                done=True
                break
            time.sleep(.5)
        record("Spanish gallery controls found="+str(done))
        time.sleep(3)
        top=grid("gallery-es",files)
        assert done, "Spanish controls were not localized"
        def favorite(tag, screen, top):
            # For this known demo portrait the lower-left pixels are dark.
            # The only white blob is its overlaid 16 dp favourite heart.
            occupied=sum(1 for y in range(top+197,top+262) for x in range(275,361)
                         if min(screen.getpixel((x,y)))>=245)
            record(f"favorite {tag} white marking pixels={occupied}")
            return occupied > 300
        assert favorite("before",picture("favorite-before"),top)
        shell('input','tap','405',str(top+135))
        for _ in range(14):
            screen=picture("portrait-es")
            err,offset=proof(screen,files[1],0,1080,80,1130)
            if err<23:
                break
            time.sleep(.4)
        record(f"selected portrait pixel distance={err} y={offset}")
        assert err<23,"Selected photo mismatch"
        shell('input','keyevent','4')
        time.sleep(2)
        first=grid("back-es",files)
        initial=favorite("return",picture("favorite-return"),first)
        time.sleep(8)
        later=favorite("settled",picture("favorite-settled"),first)
        record("favorite assignment after returning immediately="+str(initial)+" settled="+str(later))
        assert initial and later, "Favorite disappeared on returning to the gallery"
        # Open a different asset and return without touching the heart.
        shell("input","tap","135",str(first+135))
        for _ in range(14):
            screen=picture("other-es")
            err,offset=proof(screen,files[0],0,1080,80,1130)
            if err<23:
                break
            time.sleep(.5)
        assert err<23
        shell("input","keyevent","4")
        time.sleep(3)
        first=grid("after-other-es",files)
        assert favorite("after other photo",picture("favorite-after"),first)
        assert shell('pidof', APP) and ('Process: ' + APP + ',') not in shell('logcat', '-b', 'crash', '-d')
        shell("am","force-stop",APP)
    finally:
        adb("reverse","--remove","tcp:2283")
    start("offline")
    time.sleep(6)
    again=grid("offline-es",files)
    assert favorite("offline",picture("favorite-offline"),again)
    record("Verified the same nine Takeout images on the disconnected phone")
