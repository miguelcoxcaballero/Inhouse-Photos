"""Bulk fixtures for the empty, loopback-only Android Actions test.

The server supplies its own API, session and jobs. All originals are derived
from an FFmpeg test card created in this specific job. No network inputs.
"""
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timedelta, timezone
from http.client import HTTPConnection
from pathlib import Path
import json
import os
import re
import struct
import subprocess
import time

# The Takeout exercise leaves 211 images from yesterday and 3 older assets.
EXTRA = 4808 - 211


def populate(directory, compose, environment, port):
    assert os.getenv("GITHUB_ACTIONS") == "true"
    assert os.getenv("GITHUB_REF") == "refs/heads/qa/photos-gallery-depth"
    assert os.getenv("ANDROID_SERIAL") == "emulator-5554"
    assert re.fullmatch(r"[0-9]+", port) and int(port)>1024
    assert directory.name.startswith("inhouse-import-")
    assert str(directory / "fixtures") == environment["INHOUSE_BATCH_FIXTURES"]
    assert environment["INHOUSE_ISOLATED_IMPORT"] == "1"
    def query():
        raw = subprocess.check_output(
            [*compose, "exec", "-T", "database", "psql", "-U", "postgres", "-d", "immich",
             "-At", "-c", "select count(*), count(thumbhash) from asset"],
            cwd=directory, env=environment, text=True, timeout=15)
        return tuple(map(int,raw.strip().split("|")))
    baseline, _ = query()
    assert baseline==214, baseline
    card = (directory/"fixtures/sample-106.jpg").read_bytes()
    assert card[:2]==b"\xff\xd8" and card[-2:]==b"\xff\xd9"
    boundary = "DenseAndroidFixture2027"
    host = "127.0.0.1"
    login = HTTPConnection(host, int(port), timeout=12)
    login.request("POST","/api/auth/login",
                  json.dumps({"email":"test-photo@inhouse.invalid","password":environment["INHOUSE_DEMO_PASSWORD"]}),
                  {"Content-Type":"application/json"})
    answer=login.getresponse()
    assert answer.status in (200,201), answer.status
    token=json.loads(answer.read())["accessToken"]
    login.close()
    headers={"Authorization":"Bearer "+token,
             "Content-Type":"multipart/form-data; boundary="+boundary}
    start=time.monotonic()
    midnight=datetime.now(timezone.utc).replace(hour=0,minute=0,second=0,microsecond=0)-timedelta(days=1)
    def send(worker):
        connection=HTTPConnection(host,int(port),timeout=45)
        accepted=set()
        try:
            for n in range(worker,EXTRA,3):
                stamp=(midnight+timedelta(hours=14,seconds=n)).isoformat().replace("+00:00","Z")
                name=f"Generated-{n:05d}.jpg"
                marker=name.encode("ascii")
                original=card[:2]+b"\xff\xfe"+struct.pack(">H",len(marker)+2)+marker+card[2:]
                lead="".join(f'--{boundary}\r\nContent-Disposition: form-data; name="{key}"\r\n\r\n{value}\r\n'
                            for key,value in (("fileCreatedAt",stamp),("fileModifiedAt",stamp),("storageSaver","false")))
                body=(lead+f'--{boundary}\r\nContent-Disposition: form-data; name="assetData"; filename="{name}"\r\n'
                      'Content-Type: image/jpeg\r\n\r\n').encode("ascii")
                body+=original+f"\r\n--{boundary}--\r\n".encode("ascii")
                connection.request("POST","/api/assets",body,headers)
                reply=connection.getresponse()
                if reply.status not in (200,201):
                    raise RuntimeError(f"Synthetic fixture {n} HTTP {reply.status}")
                result=json.loads(reply.read())
                assert result["status"]=="created"
                accepted.add(result["id"])
                if worker==0 and n%600==0:
                    print(f"LIBRARY generated at least {n//3+1} on worker 1 of 3 after {time.monotonic()-start:.1f}s",flush=True)
        finally:
            connection.close()
        return accepted
    with ThreadPoolExecutor(3) as pool:
        accepted=set().union(*pool.map(send,range(3)))
    assert len(accepted)==EXTRA
    expected=baseline+EXTRA
    print(f"LIBRARY {EXTRA} unique API receipts, 4808 test cards and 3 historical items",flush=True)
    deadline=time.monotonic()+1200
    before=-1
    while time.monotonic()<deadline:
        count,ready=query()
        assert count==expected, (count,expected)
        if ready==expected or (ready//500)>before:
            print(f"LIBRARY server thumbhashes {ready} of {expected} at {time.monotonic()-start:.1f}s",flush=True)
            before=ready//500
        if ready==expected:return
        time.sleep(8)
    raise RuntimeError("The isolated server did not finish its thumbnail jobs")
