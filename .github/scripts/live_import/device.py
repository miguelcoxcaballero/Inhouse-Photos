"""Verify backups from an isolated Android album in the signed release in the new empty CI emulator."""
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


def add_photo(directory, index, album):
    import hashlib
    name = f"Demo-{index}.jpg"
    # The fresh emulator has only these fixtures. Use a distinct JPEG from
    # every source so that the server cannot match the existing originals.
    target = directory / name
    subprocess.run(["ffmpeg","-nostdin","-loglevel","error","-i",str(directory / f"{index}.jpg"),
                    "-vf","scale=400:400","-frames:v","1","-q:v","3","-threads","1",str(target)],check=True)
    path = "/sdcard/Pictures/"+album
    shell("mkdir","-p",path)
    adb("push",str(target),path+"/"+name)
    shell("am","broadcast","-a","android.intent.action.MEDIA_SCANNER_SCAN_FILE",
          "-d","file://"+path+"/"+name)
    for _ in range(24):
        media=shell("content","query","--uri","content://media/external/images/media",
                    "--projection","_display_name:bucket_display_name")
        if any(name in line and album in line for line in media.splitlines()):
            record("Indexed "+name+" in "+album)
            return name,hashlib.sha256(target.read_bytes()).digest()
        time.sleep(.5)
    raise RuntimeError("Android did not index a test image")


def check_uploads(port, password, expected, rows):
    import hashlib
    from http.client import HTTPConnection
    names, files=rows()
    assert names == sorted(expected) and len(files)==len(expected)
    def request(method,path,headers,data=None):
        from contextlib import closing
        with closing(HTTPConnection("127.0.0.1",int(port),timeout=15)) as http:
            http.request(method, path, headers=headers, body=data)
            response=http.getresponse()
            assert response.status in (200,201),response.status
            return response.read()
    auth=json.loads(request("POST","/api/auth/login",{"Content-Type":"application/json"},
                 json.dumps({"email":"test-photo@inhouse.invalid","password":password})))["accessToken"]
    for name,file_id in files:
        assert re.fullmatch(r"[a-f0-9-]{36}",file_id)
        blob=request("GET","/api/assets/"+file_id+"/original",{"Authorization":"Bearer "+auth})
        assert hashlib.sha256(blob).digest()==expected[name]
    record("Verified original bytes on the PC for "+str(len(files))+" chosen photos, no other album or duplicates")


def labels_for(tag):
    time.sleep(1.0)
    for _ in range(3):
        nodes=dump()
        if nodes and not dismiss(nodes):
            describe(nodes)
            picture(tag)
            return nodes
        time.sleep(.8)
    picture(tag)
    return []


def observe(condition, tag, timeout=32):
    deadline=time.monotonic()+timeout
    while time.monotonic()<deadline:
        nodes=dump()
        if not nodes or dismiss(nodes):
            time.sleep(.4)
            continue
        found=next((node for node in nodes if condition(node)),None)
        if found:
            describe(nodes)
            picture(tag)
            return found
        time.sleep(.35)
    labels_for(tag+"-failure")
    raise AssertionError("Expected "+tag)


def network_status(tag):
    status=shell("dumpsys","connectivity")
    default=re.search(r"Active default network: (\d+)",status)
    all_networks=[l for l in status.splitlines() if "Transports:" in l and "Capabilities:" in l and "NetworkAgentInfo" in l]
    net=[l for l in all_networks if default and re.search(r"\b"+default[1]+r"\b",l)]
    line=net[0] if net else ""
    record(tag+" default network="+str(bool(default))+" WIFI="+str("WIFI" in line)+" cellular="+str("CELLULAR" in line)+" unmetered="+str("NOT_METERED" in line)+" count="+str(len(all_networks)))
    return "NOT_METERED" in line


def diagnostics():
    log=shell("logcat","-d","-t","4500")
    record("Backup events "+str({key:log.lower().count(key.lower()) for key in
            ("Preparing backup","hashing","hashmedia","WIFI","MediaStore","MEDIA_LOCATION","permission denial","unauthorized","403","upload","WorkManager","No route","skipping upload","isUnmetered","SocketException","HandshakeException","E/flutter","IllegalStateException","FATAL EXCEPTION")}))
    record("Error types "+repr(sorted(set(re.findall(r"[a-zA-Z0-9]+(?:Exception|Error)(?=:|\s)",log)))[:16]))
    package=shell("dumpsys","package",APP)
    granted=sorted(set(re.findall(r"android.permission.(READ_MEDIA_[A-Z_]+|ACCESS_MEDIA_LOCATION|POST_NOTIFICATIONS): granted=true",package)))
    record("Visual, location and notification grants "+str(granted))
    return network_status("Backup")


def exercise(port, password, directory, rows):
    assert os.getenv('GITHUB_ACTIONS') == 'true' and os.getenv('ANDROID_SERIAL') == 'emulator-5554'
    assert os.getenv('GITHUB_REF') == 'refs/heads/qa/photos-backup-wifi'
    assert shell('getprop', 'ro.kernel.qemu') == '1' and re.fullmatch(r'\d+', port)
    network_status("Initial")
    shell("svc","wifi","enable")
    shell("svc","data","disable")
    # Only use the default network inside the newly created virtual device.
    try:
        shell("cmd","wifi","start-scan")
        time.sleep(3)
        seen = "AndroidWifi" in shell("cmd","wifi","list-scan-results")
        record("Virtual AndroidWifi in scan="+str(seen))
        if seen:
            shell("cmd","wifi","connect-network","AndroidWifi","open")
    except subprocess.SubprocessError:
        record("AndroidWifi manual connection unavailable")
    for _ in range(6):
        time.sleep(2)
        wifi=shell("cmd","wifi","status")
        if "AndroidWifi" in wifi:break
    record("AndroidWifi connected="+str("AndroidWifi" in wifi))
    if not network_status("WiFi only"):
        shell("svc","data","enable")
        time.sleep(3)
        network_status("Emulated cellular reopened")
    expected=dict(add_photo(directory,index,"Verano") for index in (0,1))
    add_photo(directory,2,"Personal")
    assert rows()==([],[])
    # Grant only visual media access on this empty virtual Android. No grant
    # for contacts, location, notifications, camera, audio or battery exemption.
    for permission in ("READ_MEDIA_IMAGES","READ_MEDIA_VIDEO"):
        shell("pm","grant",APP,"android.permission."+permission)
    adb('reverse', 'tcp:2283', 'tcp:' + port)
    try:
        version = json.loads((ROOT/'android-update.json').read_text())['version']
        assert version=='3.1.116'
        package=shell("dumpsys","package",APP)
        assert "versionName="+version in package and "versionCode=7174 " in package
        record("Signed Android 3.1.116 with the Takeout gallery and two local albums")
        start("before")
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
        shell("am","force-stop",APP)
        shell("cmd","locale","set-app-locales",APP,"--user","0","--locales","es-ES")
        start("locale")
        seek(lambda n: "fotos" in label(n) or "seleccionar todo" in label(n), "Spanish gallery")
        time.sleep(2)
        buttons=labels_for("backup-before")
        assert rows()==([],[]),"No upload expected until a selection is made"
        cloud=next((n for n in buttons if "copia desactivada" in label(n) or "esperando para subir" in label(n)),None)
        if cloud: tap(cloud)
        else: shell("input","tap","862","215")
        shell("logcat","-c")
        albums=observe(lambda n: label(n).startswith("álbumes"),"backup-albums")
        tap(albums)
        selected=observe(lambda n:"verano" in label(n),"backup-choose")
        tap(selected)
        labels_for("backup-selected")
        shell("input","keyevent","4")
        state=observe(lambda n:"desactivada" in label(n) or "activada" in label(n),"backup-switch")
        if "desactivada" in label(state):
            tap(state)
            record("Enabled backups for the selected album")
        labels_for("backup-first")
        def wait_for_photos(number):
            for _ in range(55):
                names,files=rows()
                assert all(n in expected for n in names),"Unexpected album on the server"
                if len(names)>=number:return
                if _ in (4,20):
                    labels_for("backup-wait-"+str(number))
                    unmetered=diagnostics()
                    if _==4 and number==2 and not unmetered:
                        nodes=labels_for("settings-before")
                        settings=next((x for x in nodes if "opciones de copia" in label(x)),None)
                        if settings:
                            tap(settings)
                            for page in range(4):
                                nodes=labels_for("settings-"+str(page))
                                mobile=next((x for x in nodes if "datos móviles" in label(x) and "fotos" in label(x)),None)
                                if mobile:
                                    def center(item):
                                        x1,y1,x2,y2=map(int,re.findall(r"\d+",item["bounds"]))
                                        return ((x1+x2)//2,(y1+y2)//2)
                                    mx,my=center(mobile)
                                    switches=[item for item in nodes if item.get("checkable")=="true"
                                            and abs(center(item)[1]-my)<145]
                                    if switches:
                                        switch=min(switches,key=lambda n:abs(center(n)[1]-my))
                                        if switch.get("checked")=="false":
                                            tap(switch)
                                    else:
                                        shell("input","tap","954",str(my))
                                    labels_for("settings-photo-enabled")
                                    record("Selected the photo-only mobile data switch on the virtual device")
                                    break
                                shell("input","swipe","500","1732","500","658","580")
                            shell("input","keyevent","4")
                            time.sleep(3)
                if _==22:
                    record("Retrying after restart")
                    start("retry")
                    time.sleep(5)
                    labels_for("retry-status")
                time.sleep(1)
            labels_for("backup-timeout")
            diagnostics()
            raise AssertionError("Timed out after "+str(len(names))+" files")
        wait_for_photos(2)
        time.sleep(4)
        check_uploads(port,password,expected,rows)
        labels_for("backup-done")
        shell("am","force-stop",APP)
        new,sha=add_photo(directory,3,"Verano")
        expected[new]=sha
        add_photo(directory,4,"Personal")
        start("restart")
        wait_for_photos(3)
        time.sleep(5)
        check_uploads(port,password,expected,rows)
        labels_for("backup-restarted")
        record("Automatic next launch uploaded the new selected file only")
        assert "Process: "+APP+"," not in shell("logcat","-b","crash","-d")
        shell("am","force-stop",APP)
    finally:
        adb("reverse","--remove","tcp:2283")
