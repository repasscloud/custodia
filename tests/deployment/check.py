"""What only a real deployment can show: files on real storage, encrypted email, restarts and outages. Run by run.sh."""
import json, os, struct, subprocess, sys, time, urllib.error, urllib.request, uuid, zlib

BASE, STORAGE, SECRET = f"http://localhost:{os.environ['PORT']}", os.environ["STORAGE"], os.environ["PASSWORD"]
token, failed = None, False


def call(method, path, body=None, headers=None):
    data = body if isinstance(body, bytes) or body is None else json.dumps(body).encode()
    head = {"X-API-Version": "2026-12", "Content-Type": "application/json", **({"Authorization": f"Bearer {token}"} if token else {}), **(headers or {})}
    try:
        with urllib.request.urlopen(urllib.request.Request(BASE + path, data, head, method=method), timeout=90) as r:
            raw, status, kind = r.read(), r.status, r.headers.get("Content-Type", "")
    except urllib.error.HTTPError as e:
        raw, status, kind = e.read(), e.code, e.headers.get("Content-Type", "")
    return status, json.loads(raw) if "json" in kind and raw else raw


def check(name, ok, detail=""):
    global failed
    print(f"{'pass' if ok else 'FAIL'}  {name} {'' if ok else detail}", flush=True)
    failed |= not ok


def compose(*args):
    files = ["-f", "compose.yaml"] + (["-f", "smb.yaml"] if STORAGE == "SMB" else [])
    return subprocess.run(["docker", "compose", *files, "--profile", "*", *args], check=True, capture_output=True, text=True).stdout


def png(size=64):
    row = b"\0" + b"\x20\x60\xc0" * size
    chunk = lambda k, d: struct.pack(">I", len(d)) + k + d + struct.pack(">I", zlib.crc32(k + d))
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 2, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(row * size)) + chunk(b"IEND", b"")


def upload():
    edge = uuid.uuid4().hex
    form = f'--{edge}\r\nContent-Disposition: form-data; name="kind"\r\n\r\nPhoto\r\n'.encode()
    form += f'--{edge}\r\nContent-Disposition: form-data; name="file"; filename="p.png"\r\nContent-Type: image/png\r\n\r\n'.encode() + png() + f"\r\n--{edge}--\r\n".encode()
    return call("POST", f"/api/assets/{asset}/attachments", form, {"Content-Type": f"multipart/form-data; boundary={edge}"})


def aws(*args):
    return compose("run", "--rm", "aws", *args)


def stored(photo):
    """How many files the storage itself holds for this photo, asked without going through Custodia."""
    listing = compose("exec", "-T", "smb", "find", "/share", "-type", "f") if STORAGE == "SMB" else aws("s3", "ls", "--recursive", "s3://custodia/")
    return sum(photo["id"].replace("-", "") in line for line in listing.splitlines())


def readable(photo):
    s, b = call("GET", f"/api/attachments/{photo['id']}/content")
    return s == 200 and b[:3] == b"\xff\xd8\xff"


def sign_in():
    global token
    token = None
    s, b = call("POST", "/api/auth/sign-in", {"userName": "admin", "password": os.environ["CUSTODIA_PASSWORD"], "deviceName": "check"})
    token = b["token"]


sign_in()
asset = call("GET", "/api/assets?pageSize=1")[1]["items"][0]["id"]

if STORAGE == "S3":
    s, before = upload(); check("a photo goes to the server's folder first", s == 201, before)
    aws("s3", "mb", "s3://custodia")
    bucket = {"kind": "S3", "bucket": "custodia", "endpoint": "http://s3:9000", "accessKey": "custodia-test", "secretKey": SECRET, "allowHttp": True}
    s, b = call("PUT", "/api/settings/storage", {**bucket, "secretKey": "wrong"}, {"If-Match": '"0"'}); check("a wrong storage key is refused", s == 503, (s, b))
    s, b = call("PUT", "/api/settings/storage", bucket, {"If-Match": '"0"'}); check("change to S3 in the settings", s == 204, (s, b))
    check("the older photo still opens", readable(before))
s, b = call("POST", "/api/settings/storage/test"); check("the storage test passes", s == 204, (s, b))
s, photo = upload(); check("upload a photo", s == 201, photo)
check("the photo and its thumbnail are on the storage", stored(photo) == 2, stored(photo))

email = {"provider": "Custom", "method": "Smtp", "host": "mail", "port": 1025, "security": "StartTls", "userName": "custodia", "secret": SECRET, "from": "Custodia <custodia@example.com>"}
s, b = call("PUT", "/api/settings/email", email, {"If-Match": '"0"'}); check("save the email settings", s == 204, (s, b))
s, b = call("POST", "/api/settings/email/test", {"to": "someone@example.com"}); check("send a test email over a trusted encrypted connection", s == 204, (s, b))
inbox = json.loads(compose("exec", "-T", "mail", "wget", "-qO-", "http://127.0.0.1:8025/api/v1/messages"))["messages"]
check("the email arrived", [m["To"][0]["Address"] for m in inbox] == ["someone@example.com"], inbox)
s, b = call("PUT", "/api/settings/email", {**email, "host": "other-name"}, {"If-Match": '"1"'})
s, b = call("POST", "/api/settings/email/test", {"to": "someone@example.com"}); check("a certificate for another name is refused", s == 422 and "certificate" in b["title"], (s, b))
s, b = call("PUT", "/api/settings/email", {**email, "secret": "wrong"}, {"If-Match": '"2"'})
s, b = call("POST", "/api/settings/email/test", {"to": "someone@example.com"}); check("a wrong email password is explained", s == 422 and "password" in b["title"], (s, b))
s, b = call("PUT", "/api/settings/email", email, {"If-Match": '"3"'}); check("correct it", s == 204, (s, b))

compose("up", "--detach", "--force-recreate", "--wait", "api")
sign_in()
check("the photo survives a new container", readable(photo))
s, b = call("POST", "/api/settings/email/test", {"to": "someone@example.com"}); check("so do the saved passwords", s == 204, (s, b))

if STORAGE == "S3":
    compose("stop", "s3")
    s, b = upload(); check("without storage, a photo is refused with a reason", s == 503, (s, b))
    s, b = call("GET", "/api/assets?pageSize=1"); check("everything else keeps working", s == 200, s)
    compose("start", "s3")
    for _ in range(30):
        if readable(photo): break
        time.sleep(1)
    check("photos return with the storage", readable(photo))

s, b = call("DELETE", f"/api/attachments/{photo['id']}", headers={"If-Match": '"1"'}); check("delete the photo", s == 204, (s, b))
check("its files are gone from the storage", stored(photo) == 0, stored(photo))
sys.exit(failed)
