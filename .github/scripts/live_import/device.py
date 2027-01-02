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
    assert last[4][1]-last[0][1]>285
    record(f"{name} eight images in two groups verified from pixels")
    return last[4][1]


def decoder_details():
    log=shell("logcat","-d","-t","4500")
    metrics=shell("dumpsys","media.codec")
    codecs=sorted(set(re.findall(r"(?:c2|OMX)[.][a-zA-Z0-9._-]{3,48}(?:dec|decoder)[a-zA-Z0-9._-]*",log+"\n"+metrics,re.I)))
    record("Decoder names "+repr(codecs[:10]))
    return log


def color(p):
    return next((name for name,rgb in (("red",(228,48,50)),("green",(26,190,75)),("blue",(35,85,220)))
                 if max(abs(x-y) for x,y in zip(p,rgb))<32),None)


def stock_player(directory):
    shell("logcat","-c")
    subprocess.run(["bash", str(Path(__file__).with_name("video_probe.sh")),str(directory/"8.mp4")],
                   check=True,timeout=100)
    seen=set()
    start=time.monotonic()
    try:
        while time.monotonic()-start<27:
            screen=picture("reference")
            pixels=[color(screen.getpixel((x,y))) for x in range(150,950,50) for y in range(940,1381,55)]
            for name in ("red","green","blue"):
                if pixels.count(name)>.85*len(pixels) and name not in seen:
                    seen.add(name)
                    screen.save(OUT/("reference-"+name+".png"))
                    record(f"Reference VideoView rendered {name} in {time.monotonic()-start:.1f}s")
            if len(seen)==3:break
            time.sleep(.25)
        record("Reference VideoView count "+str(len(seen)))
        decoder_details()
    finally:
        shell("am","force-stop","test.inhouse.videoprobe")
        shell("input","keyevent","3")
        time.sleep(2)


def exercise(port, password, directory):
    assert os.getenv('GITHUB_ACTIONS') == 'true' and os.getenv('ANDROID_SERIAL') == 'emulator-5554'
    assert os.getenv('GITHUB_REF') == 'refs/heads/qa/photos-takeout-video-os15-cpu'
    assert shell('getprop', 'ro.kernel.qemu') == '1' and re.fullmatch(r'\d+', port)
    samples=subprocess.check_output(["ffmpeg","-v","error","-nostdin","-i",str(directory/"playback.mp4"),
                                     "-vf","fps=1/6,scale=1:1","-pix_fmt","rgb24","-f","rawvideo","-"],timeout=30)
    colours=[color(samples[i:i+3]) for i in range(0,len(samples),3)]
    assert colours==["red","green","blue","red"],"Server playback mismatch"
    record("Server playback decoded all four intervals")
    stock_player(directory)
    files=[Image.open(directory/(str(i)+".jpg")).convert('RGB') for i in range(8)]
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
        seek(lambda n:"select all" in label(n),"gallery date labels")
        time.sleep(3)
        picture("gallery-first")
        shell("am","force-stop",APP)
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
        assert done, "Spanish controls were not localized"
        def video_tile(tag):
            second=grid(tag,files)
            for _ in range(12):
                screen=picture(tag)
                # The MP4 belongs to a day of its own, in the first column.
                rows=[y for y in range(second+320,2044,4)
                      if all(color(screen.getpixel((x,y))) for x in range(50,223,20))]
                if len(rows)>37:
                    assert max(rows)-min(rows)<277
                    center=(min(rows)+max(rows))//2
                    record(f"{tag} video thumbnail in the first column at {center}")
                    return center
                time.sleep(.5)
            raise AssertionError("Takeout video thumbnail missing")
        def playback():
            started=time.monotonic()
            seen=[]
            samples=0
            prompted=False
            snapshots=set()
            while time.monotonic()-started<40:
                screen=picture("video-current")
                samples+=1
                elapsed=time.monotonic()-started
                pixels=[color(screen.getpixel((x,y))) for x in range(150,950,50) for y in range(940,1381,55)]
                for name in ("red","green","blue"):
                    if pixels.count(name)>.85*len(pixels) and name not in seen:
                        seen.append(name)
                        screen.save(OUT/("video-"+name+".png"))
                        record(f"MP4 {name} visible in {int(1000*elapsed)}ms, {samples} samples")
                if len(seen)==3:break
                step=int(elapsed//5)
                if step not in snapshots:
                    snapshots.add(step)
                    screen.save(OUT/(f"stage-{step}.png"))
                    record(f"Playback {elapsed:.1f}s, sample colours {[screen.getpixel((228,y)) for y in (660,1030,1450,1890)]}")
                if elapsed>10 and len(seen)<=1 and not prompted:
                    prompted=True
                    shell("input","tap","265","1242")
                    time.sleep(.65)
                    picture("controls")
                time.sleep(.18)
            log=decoder_details()
            if len(seen)!=3:
                record("Decoder events "+str({key:log.lower().count(key.lower()) for key in
                    ("MediaCodec","avc.decoder","ExoPlayer","CodecException","MediaPlayer","ACodec","Playback error","SurfaceView","BufferQueue","Frame available","RenderingBuffer","AndroidRuntime","E/flutter","IllegalStateException","SwiftShader","Skipped","FATAL EXCEPTION")}))
                record("Player error types "+repr(sorted(set(re.findall(r"[a-zA-Z0-9]+(?:Exception|Error)(?=:|\\s)",log)))[:16]))
                metrics=shell("dumpsys","media.metrics")
                record("Frames "+str(re.findall(r"(?:frames|frame-count|framesRendered|framesDropped|framesdropped|frames-output|frames-encoded|frames-total|frames-rendered)=[0-9]+",metrics,re.I)[:15]))
                record("App running="+str(bool(shell("pidof",APP))))
            assert len(seen)==3,"Only a static poster or incomplete video playback"
            record("Three distinct MP4 frames confirmed in the signed app")
        y=video_tile("gallery-video")
        shell("logcat","-c")
        shell("input","tap","133",str(y))
        playback()
        shell("input","keyevent","4")
        time.sleep(3)
        video_tile("gallery-return")
        assert shell("pidof",APP) and "Process: "+APP+"," not in shell("logcat","-b","crash","-d")
        shell("am","force-stop",APP)
    finally:
        adb("reverse","--remove","tcp:2283")
    start("offline")
    time.sleep(6)
    video_tile("offline-video")
    record("Video thumbnail still present after disconnecting and restarting")
