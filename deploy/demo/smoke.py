"""Checks a running demo from outside, as a client would. Usage: CUSTODIA_PASSWORD=... python3 deploy/demo/smoke.py [http://localhost:8080] [--pdf]"""
import io, json, os, struct, sys, urllib.error, urllib.request, uuid, zlib

BASE = next((a for a in sys.argv[1:] if a.startswith("http")), "http://localhost:8080")
token = None


def call(method, path, body=None, headers=None):
    data = body if isinstance(body, bytes) or body is None else json.dumps(body).encode()
    head = {"X-API-Version": "2026-12", "Content-Type": "application/json", **({"Authorization": f"Bearer {token}"} if token else {}), **(headers or {})}
    try:
        with urllib.request.urlopen(urllib.request.Request(BASE + path, data, head, method=method), timeout=60) as r:
            raw, status, kind = r.read(), r.status, r.headers.get("Content-Type", "")
    except urllib.error.HTTPError as e:
        raw, status, kind = e.read(), e.code, e.headers.get("Content-Type", "")
    return status, json.loads(raw) if "json" in kind and raw else raw


def check(name, ok, detail=""):
    print(f"{'pass' if ok else 'FAIL'}  {name} {detail}")
    check.failed |= not ok


check.failed = False


def png(size=64):
    row = b"\0" + b"\x20\x60\xc0" * size
    chunk = lambda k, d: struct.pack(">I", len(d)) + k + d + struct.pack(">I", zlib.crc32(k + d))
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 2, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(row * size)) + chunk(b"IEND", b"")


s, b = call("GET", "/health/ready"); check("healthy", s == 200)
s, b = call("GET", "/api/assets"); check("private without sign-in", s == 401)
s, b = call("POST", "/api/auth/sign-in", {"userName": "admin", "password": os.environ["CUSTODIA_PASSWORD"], "deviceName": "smoke"}); check("sign in", s == 200)
token = b["token"]
s, b = call("GET", "/api/assets?pageSize=1"); check("sample assets", b["total"] == 250, f"{b['total']}")
asset = b["items"][0]
s, b = call("POST", "/api/assets/scan", {"code": asset["tag"].lower()}); check("scan a tag", b["matchedBy"] == "Tag")
edge = uuid.uuid4().hex
form = "".join(f'--{edge}\r\nContent-Disposition: form-data; name="{k}"\r\n\r\n{v}\r\n' for k, v in (("kind", "Photo"), ("caption", "Smoke test"))).encode()
form += f'--{edge}\r\nContent-Disposition: form-data; name="file"; filename="p.png"\r\nContent-Type: image/png\r\n\r\n'.encode() + png() + f"\r\n--{edge}--\r\n".encode()
s, photo = call("POST", f"/api/assets/{asset['id']}/attachments", form, {"Content-Type": f"multipart/form-data; boundary={edge}"}); check("upload a photo", s == 201, "" if s == 201 else photo)
if s == 201:
    s, b = call("GET", f"/api/attachments/{photo['id']}/content"); check("photo comes back as JPEG", b[:3] == b"\xff\xd8\xff")
    s, b = call("DELETE", f"/api/attachments/{photo['id']}", headers={"If-Match": '"1"'}); check("delete the photo", s == 204)
s, reports = call("GET", "/api/reports"); check("reports ready", len(reports) == 9, f"{len(reports)}")
for report in reports:
    s, b = call("POST", f"/api/reports/{report['slug']}/run", {"format": "xlsx"}); check(f"report {report['slug']}", s == 200 and b[:2] == b"PK")
s, templates = call("GET", "/api/labels/templates")
s, b = call("POST", "/api/labels/print", {"templateId": templates[0]["id"], "assetIds": [asset["id"]]}); check("print a label", s == 200 and b"<svg" in b)
if "--pdf" in sys.argv:
    s, b = call("POST", "/api/reports/asset-register/run", {"format": "pdf"}); check("PDF report", s == 200 and b[:5] == b"%PDF-", f"{len(b)} bytes")
    s, b = call("POST", "/api/labels/print", {"templateId": templates[0]["id"], "assetIds": [asset["id"]], "format": "pdf"}); check("PDF label", s == 200 and b[:5] == b"%PDF-")
s, b = call("GET", "/api/stocktakes"); check("stocktake in progress", len(b) == 1, f"{b[0]['progress']['percentComplete']}%")
s, b = call("GET", "/api/loans?show=overdue"); check("overdue loans", b["total"] == 2)
s, b = call("GET", "/api/reminders?days=30"); check("reminders", len(b) > 0, f"{len(b)}")
s, b = call("GET", "/api/licence"); check("licence", s == 200 and b["isValid"], f"{b['maxConcurrentUsers']} seats")
s, b = call("GET", "/"); check("web app", s == 200 and b"/assets/" in b)
s, b = call("POST", "/api/auth/sign-out"); check("sign out", s == 204 and call("GET", "/api/auth/me")[0] == 401)
sys.exit(check.failed)
