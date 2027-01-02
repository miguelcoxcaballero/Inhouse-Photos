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


def capture_launch(tag, night, files):
    # This function only runs in the ephemeral test device, after signing in
    # to the isolated demo library and checking the desktop import.
    assert os.getenv("GITHUB_REF")=="refs/heads/qa/photos-launch-frames"
    assert os.getenv("ANDROID_SERIAL")=="emulator-5554" and shell("getprop","ro.kernel.qemu")=="1"
    assert tag in {"dark","light"} and night in {"yes","no"}
    shell("am","force-stop",APP)
    shell("input","keyevent","3")
    shell("cmd","uimode","night",night)
    time.sleep(2)
    assert ("yes" if night=="yes" else "no") in shell("cmd","uimode","night").lower()
    seen=False
    for attempt,size in enumerate(["720x1520","540x1140"]):
        remote="/sdcard/demo-"+tag+str(attempt)+".mp4"
        with subprocess.Popen([*ADB,"shell","screenrecord","--size",size,"--bit-rate","3300000","--time-limit","21",remote],
                 stdout=subprocess.DEVNULL,stderr=subprocess.PIPE) as writer:
            time.sleep(1.7)
            if writer.poll() is not None:
                record(tag+" encoder not available for "+size)
                continue
            start("launch-"+tag)
            time.sleep(3)
            assert shell("pidof",APP)
            before=picture("signed-"+tag)
            # Even a dark theme must contain distinct image details, not just
            # system icons and the navigation pill.
            colors=before.crop((10,410,1060,1790)).getextrema()
            record(tag+" startup dynamic range="+str(colors))
            assert all(high-low>105 for low,high in colors)
            try:
                status=writer.wait(timeout=29)
            except subprocess.TimeoutExpired:
                writer.kill()
                raise
            if status!=0:
                record(tag+" rejected recording "+size)
                continue
            contents=adb("exec-out","cat",remote,timeout=30)
            if len(contents)<20000 or b"ftyp" not in contents[:20]:
                continue
            assert len(contents)<10*1024*1024
            destination = OUT/("signed-"+tag+".mp4")
            destination.write_bytes(contents)
            metadata = subprocess.check_output(["ffprobe","-v","error","-select_streams","v:0","-show_entries",
                "stream=codec_name,width,height,nb_frames,duration","-of","json",str(destination)])
            info=json.loads(metadata)["streams"][0]
            assert int(info["nb_frames"])>2 and info["width"]>=540
            record("Recorded signed "+tag+" startup with "+str(info["nb_frames"])+" distinct output frames")
            seen=True
            break
    assert seen,"Android did not record the launch"
    assert ('Process: ' + APP + ',') not in shell('logcat','-b','crash','-d')


def exercise(port, password, directory):
    assert os.getenv('GITHUB_ACTIONS') == 'true' and os.getenv('ANDROID_SERIAL') == 'emulator-5554'
    assert os.getenv('GITHUB_REF') == 'refs/heads/qa/photos-launch-frames'
    assert shell('getprop', 'ro.kernel.qemu') == '1' and re.fullmatch(r'\d+', port)
    files=[Image.open(directory/(str(i)+".jpg")).convert('RGB') for i in range(9)]
    assert all(f.size==(418,418) for f in files)
    adb('reverse', 'tcp:2283', 'tcp:' + port)
    try:
        version = json.loads((ROOT/'android-update.json').read_text())['version']
        assert 'versionName='+version in shell('dumpsys','package',APP)
        record('Public signed ARM64 APK '+version+' with the Takeout gallery')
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
        time.sleep(6)
        shell("am","force-stop",APP)
        shell("cmd","locale","set-app-locales",APP,"--user","0","--locales","es-ES")
        capture_launch("light", "no", files)
        capture_launch("dark", "yes", files)
    finally:
        adb("reverse","--remove","tcp:2283")
