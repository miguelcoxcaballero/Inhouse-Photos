"""Exercise only the two public signed packages in the new empty CI emulator."""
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
                "don't allow", "not now", "later", "skip", "no thanks", "maybe later", "dismiss"):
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
    shell('logcat','-c')
    started = time.monotonic()
    result = shell('am', 'start', '-S', '-W', '-n', APP + '/com.inhousesoftware.photos.MainActivity', timeout=50)
    status = re.search(r'Status: (\w+)', result)
    total = re.search(r'TotalTime: (\d+)', result)
    record(f'{tag} am start status={status[1] if status else "unknown"} total={total[1] if total else "n/a"}ms')
    if 'Status: ok' not in result and tag != 'before':
        raise RuntimeError('Cold launch failed')
    return started


def capture():
    png = adb('exec-out', 'screencap', '-p')
    img = Image.open(BytesIO(png)).convert('RGB')
    w, h = img.size
    points = [img.getpixel((x, y)) for y in range(h*15//100, h*82//100, 12) for x in range(10, w-10, 12)]
    groups = [sum(r < 100 and min(g, b) > 158 for r, g, b in points),
              sum(g < 100 and min(r, b) > 158 for r, g, b in points),
              sum(g > 158 and max(r, b) < 100 for r, g, b in points)]
    return png, round(100*min(groups)/len(points), 3)


def gallery(tag, started, login=False):
    # The vivid green, cyan and magenta FFmpeg bars must all be visible.
    # Check the pixels, rather than assuming the UI is populated at am start.
    best = 0
    deadline = time.monotonic() + (65 if login else 36)
    checks = 0
    signed_in = False
    while time.monotonic() < deadline:
        png, score = capture()
        checks += 1
        elapsed = round((time.monotonic()-started)*1000)
        best = max(score, best)
        if not login and checks == 1:
            (OUT/(tag + '-first.png')).write_bytes(png)
        if score > 1.0 and (not login or signed_in):
            (OUT/(tag + '.png')).write_bytes(png)
            record(f'{tag} test pattern visible by {elapsed}ms min RGB coverage {score}% samples={checks}')
            time.sleep(5.5)
            events = re.findall(r'IH_CLOCK ([0-9]{13}) ([a-z]+)',shell('logcat','-d','-v','brief','-s','flutter:I','IHActivity:I'))
            if events:
                first=min(int(t) for t,_ in events)
                times = {}
                for t,key in events:
                    if key not in times:
                        times[key]=int(t)-first
                record('STAGES '+tag+' '+' '.join(key+'='+str(t) for key,t in times.items()))
                if tag.startswith('run'):
                    assert all(k in times for k in ('activity','preset','startpreset','load','sharp','shown','query','buckets','publish')), 'Missing cold launch event'
                    assert not ('prepare' in times or 'warm' in times)
                    assert ('async' in times) == ('second' in tag)
                    assert ('delayed' in times) == ('second' in tag)
                    assert times['checked'] >= times['ready'] >= times['resumed']
                    if 'second' in tag: assert times['ready']-times['resumed']>=3790
                    assert sum(k=='checked' for t,k in events)==1
            assert shell('pidof', APP) and ('Process: ' + APP + ',') not in shell('logcat', '-b', 'crash', '-d')
            return True
        if (login and checks % 2 == 0) or checks % 10 == 0:
            nodes = dump()
            if not dismiss(nodes):
                if login and any("logged in as prueba local" in label(n) for n in nodes):
                    signed_in = True
                    if any('select all' in label(n) for n in nodes):
                        (OUT/'authenticated.png').write_bytes(png)
                describe(nodes)
        time.sleep(.32)
    if not login:
        (OUT/(tag + '-last.png')).write_bytes(png)
    record(f'{tag} test pattern not detected, best coverage={best}%')
    return False


def exercise(port, password):
    assert os.getenv('GITHUB_ACTIONS') == 'true' and os.getenv('ANDROID_SERIAL') == 'emulator-5554'
    assert shell('getprop', 'ro.kernel.qemu') == '1' and re.fullmatch(r'\d+', port)
    adb('reverse', 'tcp:2283', 'tcp:' + port)
    try:
        start('before')
        tap(seek(lambda item: 'password' in label(item) and not edit(item), 'manual sign-in')[0])
        focus_endpoint()
        tap(seek(edit, 'email', minimum=2)[0])
        enter('test-photo@inhouse.invalid')
        fields = seek(edit, 'password', minimum=2)
        assert fields[1].get('password') == 'true' or 'password' in label(fields[1])
        tap(fields[1])
        enter(password)
        assert gallery('before', time.monotonic(), login=True), 'Could not view the initial library'
        time.sleep(8)
        shell('am', 'force-stop', APP)
        import hashlib
        uid = shell('pm', 'list', 'packages', '-U', APP)
        assert 'uid:' in uid
        # Interleave blocks to reduce the impact of a changing runner load.
        for block, variant in enumerate(('first','second','second','first','first','second')):
            file = Path(os.environ['RUNNER_TEMP']) / (variant+'.apk')
            if block:
                assert b'Success' in adb('install','-r',str(file),timeout=120)
                assert uid == shell('pm','list','packages','-U',APP)
            installed = shell('pm','path',APP).strip().split('package:',1)[1]
            assert installed.startswith('/data/app/') and installed.endswith('/base.apk')
            assert shell('sha256sum',installed).split()[0] == hashlib.sha256(file.read_bytes()).hexdigest()
            for i in range(4):
                shell('am','force-stop',APP)
                tag=('switch' if not i else 'run')+str(block)+variant+str(i)
                assert gallery(tag,start(tag)), 'No thumbnails after process restart'
            shell('am','force-stop',APP)
    finally:
        adb('reverse', '--remove', 'tcp:2283')
    record('PC disconnected')
    assert gallery('offline', start('offline')), 'No thumbnails while offline'
    adb('reverse', 'tcp:2283', 'tcp:' + port)
    try:
        assert gallery('reconnected', start('reconnected')), 'No cached gallery after reconnect'
        from dense import test_pinch
        try:
            test_pinch(shell, capture, record, OUT)
        finally:
            lines = shell('logcat', '-d', '-s', 'flutter:I')
            for line in re.findall(r'GRIDTRACE [a-z]+ [ 0-9-]+', lines)[-95:]:
                record(line)
        assert shell('pidof', APP) and ('Process: ' + APP + ',') not in shell('logcat', '-b', 'crash', '-d')
    finally:
        adb('reverse', '--remove', 'tcp:2283')
