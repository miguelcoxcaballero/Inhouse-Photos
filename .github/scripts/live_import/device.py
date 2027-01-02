"""Exercise a private x86 test app in the new empty CI emulator."""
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
             and not re.search('[0-9a-f]{6}|@|https?://|[0-9]', label(item))]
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
        if name != 'phone confirmation': describe(nodes)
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
            time.sleep(2)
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
    import http.client
    import ssl

    assert os.getenv('GITHUB_ACTIONS')=='true' and os.getenv('ANDROID_SERIAL')=='emulator-5554'
    assert shell('getprop','ro.kernel.qemu') == '1' and re.fullmatch(r'\d+', port)
    # The server and this TLS endpoint are published on 127.0.0.1 only.
    ca=Path(os.environ['RUNNER_TEMP'])/'qa-pair/ca.crt'
    with ssl.create_default_context(cafile=str(ca)).wrap_socket(
            __import__('socket').create_connection(('127.0.0.1',443),timeout=10), server_hostname='10.0.2.2') as conn:
        assert conn.version() in ('TLSv1.3','TLSv1.2')
    record('TLS verified for the disposable emulator')
    def post(path, body, auth=None):
        c=http.client.HTTPConnection('127.0.0.1',int(port),timeout=10)
        try:
            headers={'Content-Type':'application/json','User-Agent':'Inhouse-Photos/3.1.119','x-immich-device-type':'PC'}
            if auth: headers['Authorization']='Bearer '+auth
            c.request('POST','/api/auth/'+path,json.dumps(body),headers)
            res=c.getresponse()
            if res.status not in (200,201):
                raise RuntimeError(f'{path} returned {res.status}')
            return json.loads(res.read())
        finally:
            c.close()
    auth=post('login',{'email':'test-photo@inhouse.invalid','password':password})['accessToken']
    def cmd(path, **body):
        return post('pairing/'+path,body,auth)
    def state():
        return cmd('status',invite=invite)
    def await_state(expected):
        for _ in range(24):
            value=state()
            if value['status']==expected:
                record('Inhouse server confirmed '+expected)
                return value
            time.sleep(.5)
        raise RuntimeError('Missing expected transition '+expected)

    start('onboard')
    seek(lambda n: 'scan qr' in label(n), 'pairing screen')
    invite=cmd('start')['invite']
    assert re.fullmatch(r'[A-Za-z0-9_-]{43}',invite)
    assert state()['status']=='pending'
    # Send the same link as the button on /vincular. Do not write a QR
    # image, launch a browser or expose the one-time value in process logs.
    link='inhousephotos://vincular?origin=https%3A%2F%2F10.0.2.2&invite='+invite
    launch="am start -W -a android.intent.action.VIEW -d '"+link+"' -p "+APP+"\n"
    delivery=subprocess.run([*ADB,'shell'],input=launch.encode(),capture_output=True,timeout=18)
    assert delivery.returncode==0 and b'Status: ok' in delivery.stdout
    record('Opened the private invitation with the Android app')
    proceed=seek(lambda n:label(n)=='continue', 'server approval')[0]
    assert any('10.0.2.2' in label(n) for n in dump())
    (OUT/'pair-server.png').write_bytes(capture()[0])
    tap(proceed)
    approve=seek(lambda n:'yes, connect' in label(n),'phone confirmation')[0]
    observed=await_state('claimed')
    code=observed['code']
    assert re.fullmatch('[0-9]{6}',code)
    if not any(re.sub(r'\s','',label(n))==code for n in dump()):
        raise RuntimeError('Phone did not show the verification digits received by the issuing PC')
    record('Six digits on the mobile display match the PC without sharing the password')
    tap(approve)
    await_state('phone-confirmed')
    time.sleep(2.5)
    assert state()['status']=='phone-confirmed', 'Requires PC approval'
    assert cmd('pc-confirm',invite=invite,code=code)['status']=='ready'
    record('PC confirmed only after the two displays agreed')
    await_state('redeemed')
    assert gallery('paired',time.monotonic(),login=True), 'Gallery did not load after confirmation'
    time.sleep(4)
    shell('am','force-stop',APP)
    assert gallery('paired-again',start('paired-again')), 'Expected stored session on restart'
    record('Restarted the app and viewed the same library without another invitation')
