"""Pixel checks for this single test-only FFmpeg album, with a 1080px emulator."""
from io import BytesIO
import time
from PIL import Image


def find_grid(png):
    # On a populated 48-column row the full test card repeats every 22.5px.
    # Locate a group of 3+ rows. Neither the application bar, a placeholder
    # grid, nor a zoomed-out grid in a different layout has these properties.
    im = Image.open(BytesIO(png)).convert('RGB')
    assert im.size == (1080, 2280)
    pix = im.load()
    rows = []
    for y in range(246, 2000, 3):
        colors = [pix[x, y] for x in range(46, 976, 6)]
        if sum(max(p) - min(p) > 95 for p in colors) < len(colors)*.43:
            continue
        def distance(period):
            return sum(abs(a-c) + abs(b-d) + abs(e-f)
                       for i, (a, b, e) in enumerate(colors)
                       for c, d, f in (pix[46+i*6+period,y],)) / (3*len(colors))
        delta = distance(45)
        if delta < 42 and distance(11) > 2 * delta + 28 and distance(30) > delta + 16:
            rows.append(y)
    groups = []
    for y in rows:
        if not groups or y > groups[-1][-1] + 18:
            groups.append([])
        groups[-1].append(y)
    best = max(groups, key=len, default=[])
    if len(best) < 9 or best[-1]-best[0] < 34:
        return None
    return best[0], best[-1], len(best)


def viewer(png):
    # Each of the three colour bars on the full-screen card is wider than
    # 74 pixels. The test grid cannot meet this at any density we use.
    im = Image.open(BytesIO(png)).convert('RGB')
    pix = im.load()
    good = 0
    for y in range(762, 1518, 12):
        longest = [0,0,0,0]
        previous = 0
        count = 0
        for x in range(9,1077,4):
            r, g, b = pix[x, y]
            colour = (1 if r < 90 and min(g,b) > 168 else
                      2 if g < 90 and min(r,b) > 168 else
                      3 if g > 168 and max(r,b) < 90 else 0)
            count = count+4 if colour == previous else 4
            previous = colour
            longest[colour] = max(longest[colour], count)
        if min(longest[1:]) >= 76:
            good += 1
    return good


def resolved(png, top):
    # The 210 generated items plus a single browser download in this group.
    # Measure colour in every cell, including the still-loading third row.
    image = Image.open(BytesIO(png)).convert("RGB")
    pixels = image.load()
    return [any(max(pixels[x+dx,y+dy])-min(pixels[x+dx,y+dy])>74
                for dx in (-6,-2,2,6) for dy in (-6,0,4))
            for i in range(211)
            for x in (round((i%48+.5)*22.5),)
            for y in (round(top+(i//48+.5)*22.5),)]


def choose_pending(ready):
    # Stay away from the screen edges, the second trial and the retry cell.
    return min((i for i in range(53,211) if not ready[i]
               and 3 < i % 48 < 44 and abs(i-177)>4 and abs(i-119)>4),
               key=lambda i: abs(i-157))

def test_pinch(shell, capture, record, out, slow, counts):
    result = shell('am', 'instrument', '-w', 'org.example.photosfixture/.Pinch', timeout=40)
    assert 'gesture=pinch-complete' in result, 'Pinch did not complete'
    record('Pinch from 830 to 62 physical pixels using Android instrumentation')
    time.sleep(.6)
    for trial in range(2):
        tag = 'dense-' + str(1 + trial)
        started = time.monotonic()
        found = None
        while time.monotonic() - started < 24:
            png, _ = capture()
            found = find_grid(png)
            if found and (trial or counts()[0] > 0):
                break
            time.sleep(.35)
        (out/(tag + '.png')).write_bytes(png)
        assert found, 'No visible 48-column original test cards'
        start, end, count = found
        record(f'{tag} 48 columns, {count} sampled rows of FFmpeg cards from y={start} through {end}')
        ready = resolved(png,start)
        item = 177 if trial else choose_pending(ready)
        if not trial:
            waiting, unseen, delivered = counts()
            record(f'{tag} slowed thumbnails={waiting}, outstanding viewer requests={unseen}, preview deliveries={delivered}')
            assert waiting > 0 and not ready[item] and unseen == delivered == 0
        x, y = round((item%48+.5)*22.5), start+round((item//48+.5)*22.5)
        record(f'{tag} resolved={sum(ready)}/211, tapped cell {item}, resolved before tap={ready[item]}')
        started = time.monotonic()
        shell('input','tap',str(x),str(y))
        if not trial:
            # Exercise the viewer while the grid's small thumbnails are still
            # pending, then restore their delivery even on an offline network.
            until = started + 12.0
            mark=None
            while time.monotonic() < until:
                early, _ = capture()
                waiting, unseen, delivered = counts()
                age = round((time.monotonic()-started)*1000)
                hit = viewer(early)
                if mark != (unseen,delivered,hit>=5):
                    mark=(unseen,delivered,hit>=5)
                    record(f'{tag} while blocked at {age}ms blocked={waiting} early preview requests={unseen}, delivered={delivered}, rows={hit}')
                    (out/(tag+'-held.png')).write_bytes(early)
                if hit>=5 and delivered:
                    break
                time.sleep(.2)
            waiting, unseen, delivered = counts()
            record(f'{tag} preview requests for unseen images before resuming thumbnails={unseen}')
            slow.unlink()
            assert unseen and delivered and hit>=5, 'Viewer still depended on small thumbnails'
        score = 0
        while time.monotonic() - started < 27:
            png, _ = capture()
            score = viewer(png)
            if score >= 5 and (trial or counts()[2]>0):
                break
            time.sleep(.2)
        elapsed = round(1000*(time.monotonic()-started))
        (out/(tag + '-open.png')).write_bytes(png)
        assert score >= 5, f'Zoomed viewer stalled (pattern rows={score})'
        record(f'{tag} opened at {x},{y} by {elapsed}ms including ADB and PNG; {score} wide colour rows')
        if not trial:
            waiting, unseen, delivered = counts()
            assert unseen>0 and delivered>0, 'No full preview for a previously unseen photo'
            record(f'{tag} HTTP 200 preview for previously unseen image, total delivered={delivered}')
        time.sleep(.85)
        png, _ = capture()
        assert viewer(png) >= 5, 'Viewer lost decoded photograph'
        shell('input','keyevent','4')
        time.sleep(1.2)
    record('Returned twice from the full-screen viewer')

    started=time.monotonic()
    best=0
    while time.monotonic()-started<35:
        png,_=capture()
        group=find_grid(png)
        if group:
            present=sum(resolved(png,group[0]))
            if present>best:
                best=present
                (out/'dense-settled.png').write_bytes(png)
                record(f'dense-settled {best}/211 visible after returning in {round(1000*(time.monotonic()-started))}ms')
            if present==211:
                break
        time.sleep(.45)
    if best<211:
        shell('input','swipe','820','1680','820','1210','300')
        time.sleep(3)
        shell('input','swipe','820','1210','820','1840','300')
        time.sleep(12)
        png,_=capture()
        group=find_grid(png)
        (out/'dense-scroll.png').write_bytes(png)
        if group:
            record(f'Remaining after moving: {211-sum(resolved(png,group[0]))}')
    assert best==211, 'Some thumbnails remained blank after 35 seconds'

    time.sleep(8)
    png,_=capture()
    group=find_grid(png)
    assert group, 'Grid missing after final merge'
    (out/'dense-rested.png').write_bytes(png)
    present=sum(resolved(png,group[0]))
    record(f'dense-rested {present}/211 visible after eight more seconds')
    assert present==211, 'The gallery lost thumbnails after the last merge'


def retry_cell(shell, capture, record, out, disconnect, reconnect, snapshots, dump, label, press):
    # Reopen the very same photo under three conditions. Do not rely on
    # a progress indicator: assert the grid and viewer using their pixels.
    def picture(name):
        png, _ = capture()
        (out/(name+'.png')).write_bytes(png)
        return png
    def grid(name):
        start = time.monotonic()
        while time.monotonic() - start < 18:
            png = picture(name)
            group = find_grid(png)
            if group and sum(resolved(png,group[0])) == 211:
                return group[0]
            time.sleep(.2)
        raise AssertionError('48-column gallery did not recover: ' + name)
    def tap(top):
        # This asset was not opened by either of the first two trials.
        x = str(round(23.5 * 22.5))
        y = str(top + round(2.5 * 22.5))
        shell('input','tap',x,y)
    top = grid('retry-original')
    disconnect()
    record('retry-cell 119 pause preview responses')
    try:
        tap(top)
        deadline = time.monotonic() + 8
        while not snapshots()[0] and time.monotonic() < deadline:
            time.sleep(.12)
        held, recovered = snapshots()
        assert held and not recovered, 'No new viewer preview was interrupted'
        record(f'retry-cell 119 previews interrupted={held}')
        offline = picture('retry-unplugged')
        assert not find_grid(offline), 'Tap while disconnected stayed in grid'
        record('retry-cell 119 pending viewer pattern rows=' + str(viewer(offline)))
        # The first response stays on hold even after new requests are
        # admitted. Only a fresh request following a tap can pass this test.
        started = time.monotonic()
        element = None
        while time.monotonic() - started < 17:
            png = picture("retry-wait")
            checks = dump()
            buttons = [n for n in checks if "refresh" in label(n) and n.get("enabled") == "true"]
            if buttons:
                element = buttons[0]
                break
            time.sleep(.25)
        record("retry-cell 119 refresh control available=" + str(element is not None))
        assert element is not None, "Refresh control not found after the preview failed to arrive"
        record("retry-cell 119 refresh seen by " + str(round(1000*(time.monotonic()-started)))+"ms after the first capture")
        assert snapshots()[1] == 0
        picture("retry-on-screen")
        reconnect()
        started = time.monotonic()
        press(element)
        while time.monotonic() - started < 14:
            png = picture("retry-no-return")
            size = viewer(png)
            if size >= 5 and snapshots()[1] > 0:
                break
            time.sleep(.25)
        assert snapshots()[1] > 0, "Retry never received a new response for the same asset"
        assert size >= 5, "Retry received a preview but left the viewer empty"
        elapsed=round(1000*(time.monotonic()-started))
        record(f"retry-cell 119 button recovered the same preview without leaving viewer HTTP 200 in {elapsed}ms, {size} wide rows")
        shell('input','keyevent','4')
        top = grid('retry-back')
    finally:
        reconnect()
    record('retry-cell 119 previews available, 211/211 visible')
    for trial in range(2):
        tag='retry-'+str(trial)
        started = time.monotonic()
        tap(top)
        while time.monotonic() - started < 18:
            png=picture(tag+'-opened')
            score=viewer(png)
            if score >= 5 and snapshots()[1] > 0:
                break
            time.sleep(.2)
        assert score>=5, 'Previously cancelled photo did not load again'
        assert snapshots()[1] > 0, 'No HTTP 200 delivery of a previously cancelled preview'
        if not trial:
            record('retry-cell 119 same preview delivered HTTP 200')
        elapsed=round(1000*(time.monotonic()-started))
        record(f'retry-cell 119 trial {trial+1} visible by {elapsed}ms with {score} wide colour rows')
        shell('input','keyevent','4')
        top=grid(tag+'-restored')
    record('retry-cell 119 returned twice, 211/211 visible')
