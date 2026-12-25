"""What only a real deployment can show: files on real storage, encrypted email, restarts and outages. Run by run.sh."""
import hashlib, json, os, struct, subprocess, sys, time, urllib.error, urllib.request, uuid, zlib
from concurrent.futures import ThreadPoolExecutor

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


def compose(*args, data=None, binary=False, code=0):
    files = ["-f", "compose.yaml"] + (["-f", "smb.yaml"] if STORAGE == "SMB" else [])
    done = subprocess.run(["docker", "compose", *files, "--profile", "*", *args], input=data, capture_output=True)
    if done.returncode != code: sys.exit(f"FAIL  {' '.join(args)[:200]}\n{done.stderr.decode()[-1500:]}")
    return done.stdout if binary else done.stdout.decode()


def png(size=64, noise=False):
    row = b"\0" + (os.urandom(3 * size) if noise else b"\x20\x60\xc0" * size) # noise does not compress, like a real photo
    chunk = lambda k, d: struct.pack(">I", len(d)) + k + d + struct.pack(">I", zlib.crc32(k + d))
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 2, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(row * size)) + chunk(b"IEND", b"")


def upload(to=None, picture=None):
    edge = uuid.uuid4().hex
    form = f'--{edge}\r\nContent-Disposition: form-data; name="kind"\r\n\r\nPhoto\r\n'.encode()
    form += f'--{edge}\r\nContent-Disposition: form-data; name="file"; filename="p.png"\r\nContent-Type: image/png\r\n\r\n'.encode() + (picture or png()) + f"\r\n--{edge}--\r\n".encode()
    return call("POST", f"/api/assets/{to or asset}/attachments", form, {"Content-Type": f"multipart/form-data; boundary={edge}"})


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


def crash(image):
    """Starts a server with a setting it cannot use. Returns its exit code, or None if it is still there after 30 seconds."""
    name = f"{os.environ['COMPOSE_PROJECT_NAME']}-crash"
    try:
        done = subprocess.run(["docker", "run", "--rm", "--name", name, "--env", "Storage__Provider=Nonsense", image], capture_output=True, text=True, timeout=30)
        return done.returncode if "Storage__Provider must be" in done.stderr else f"another problem: {done.stderr[-500:]}"
    except subprocess.TimeoutExpired:
        subprocess.run(["docker", "rm", "--force", name], capture_output=True)


code = crash("custodia-deployment-test:local"); check("a server that crashes stops its container", code == 134, code)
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
s, b = call("POST", "/api/settings/email/test", {"to": "someone@example.com"}); check("send a test email over a trusted encrypted connection", s == 200 and b["delivery"] == "Accepted" and b["messageId"], (s, b))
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
s, b = call("POST", "/api/settings/email/test", {"to": "someone@example.com"}); check("so do the saved passwords", s == 200, (s, b))

if STORAGE == "S3":
    compose("stop", "s3")
    s, b = upload(); check("without storage, a photo is refused with a reason", s == 503, (s, b))
    s, b = call("GET", "/api/assets?pageSize=1"); check("everything else keeps working", s == 200, s)
    compose("start", "s3")
    for _ in range(30):
        if readable(photo): break
        time.sleep(1)
    check("photos return with the storage", readable(photo))

DATABASE = os.environ["DATABASE"]
db, mysql = DATABASE.lower(), DATABASE in ("MySql", "MariaDb")
CLIENT = "mariadb" if DATABASE == "MariaDb" else "mysql"


def as_api(text):
    """Runs SQL with the API's own account and returns what the database says, refusals included."""
    tool = ('PGPASSWORD="$1" psql -h 127.0.0.1 -U custodia_app -d custodia -Atc "$0"' if DATABASE == "PostgreSQL" else
            f'MYSQL_PWD="$1" {CLIENT} -h 127.0.0.1 -u custodia_app custodia -N --init-command="SET sql_mode=ANSI_QUOTES" -e "$0"' if mysql else
            '/opt/mssql-tools18/bin/sqlcmd -C -I -S localhost -d custodia -U custodia_app -P "$1" -Q "$0"')
    return compose("exec", "-T", db, "sh", "-c", f"{tool} 2>&1 || true", text, os.environ["APP_PASSWORD"])


# Backup and restore, with the commands from docs/backup.md.
def sql(text, name="custodia"):
    """Runs SQL as the database's administrator."""
    tool = ('psql -v ON_ERROR_STOP=1 -U custodia -d "$1" -Atc "$0"' if DATABASE == "PostgreSQL" else
            f'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" {CLIENT} -u root -N --init-command="SET sql_mode=ANSI_QUOTES" -e "$0" "$1"' if mysql else
            '/opt/mssql-tools18/bin/sqlcmd -b -C -I -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -d "$1" -Q "$0"')
    return compose("exec", "-T", db, "sh", "-c", tool, text, name)


# With the options from docs/backup.md.
DUMP = f'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" {CLIENT}{"-dump" if CLIENT == "mariadb" else "dump"} -u root --single-transaction --no-tablespaces custodia'
LOAD = f'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" {CLIENT} -u root "$0"'
BAK = "/var/opt/mssql/data/custodia.bak"
in_data = lambda *args, data=None: compose("run", "--rm", "-T", "--no-deps", "--entrypoint", "tar", "api", *args, data=data, binary=True)


def content(item):
    return call("GET", f"/api/attachments/{item['id']}/content")


def email_works():
    return call("POST", "/api/settings/email/test", {"to": "someone@example.com"})


said = as_api('SELECT "Name" FROM "Organisations"'); check("the API's database account can read", "Deployment test" in said, said)
for text in ('DELETE FROM "AuditEvents"', 'DROP TABLE "Loans"', 'CREATE TABLE "Extra" (id int)'):
    said = as_api(text); check(f"but not run {text}", "denied" in said or "must be owner" in said or "do not have permission" in said, said)


# An older release must not touch a database that a newer one has upgraded.
STATUS = ("run", "--rm", "migrate", "migrator/Custodia.Migrator.dll", "status")
sql("""INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion") VALUES ('29990101000000_Future', '99')""")
compose("run", "--rm", "migrate", code=2)
compose(*STATUS, code=2)
sql("""DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" = '29990101000000_Future'""")
compose(*STATUS)
check("a database from a newer release is left alone", True)


def fingerprint():
    """Every asset as a client reads it, with its version, place and person."""
    found, page = [], 1
    while rows := call("GET", f"/api/assets?pageSize=200&page={page}")[1]["items"]: found += rows; page += 1
    return len(found), hashlib.sha256(json.dumps(sorted(found, key=lambda a: a["id"]), sort_keys=True).encode()).hexdigest()


# A register of a realistic size. For a bigger one by hand: LARGE_ROWS=100000 LARGE_PHOTOS=300 LARGE_PIXELS=1000
ROWS, PHOTOS, PIXELS = (int(os.environ.get(name, usual)) for name, usual in (("LARGE_ROWS", 10_000), ("LARGE_PHOTOS", 200), ("LARGE_PIXELS", 64)))
start = time.time()
for first in range(0, ROWS, 20_000):
    csv = "Tag,Name,Category,Location,Serial number,Custodian\n" + "".join(f"BIG-{i:06},Item {i},Bulk {i % 12},Site {i % 25},SN{i},Holder {i % 300}\n" for i in range(first, min(first + 20_000, ROWS)))
    edge = uuid.uuid4().hex
    form = f'--{edge}\r\nContent-Disposition: form-data; name="file"; filename="big.csv"\r\nContent-Type: text/csv\r\n\r\n{csv}\r\n--{edge}--\r\n'.encode()
    s, job = call("POST", "/api/imports", form, {"Content-Type": f"multipart/form-data; boundary={edge}"})
    if s >= 300: sys.exit(f"FAIL  upload the large import {s} {job}")
    s, b = call("POST", f"/api/imports/{job['id']}/commit", {"mapping": job["suggestedMapping"], "mode": "Create", "createMissing": True})
    check(f"import {csv.count(chr(10)) - 1} assets", s == 200 and b["created"] == csv.count("\n") - 1, (s, b))
targets = [a["id"] for page in range(1, PHOTOS // 200 + 2) for a in call("GET", f"/api/assets?search=BIG-&pageSize=200&page={page}")[1]["items"]][:PHOTOS]
with ThreadPoolExecutor(4) as pool: sent = list(pool.map(lambda t: upload(t, png(PIXELS, noise=True)), targets))
check(f"add {PHOTOS} photos", len(sent) == PHOTOS and all(s == 201 for s, _ in sent), [r for r in sent if r[0] != 201][:2])
print(f"      made in {time.time() - start:.0f} s", flush=True)

before, picture = fingerprint(), content(photo)[1]
start = time.time()
compose("stop", "api")
code = json.loads(subprocess.run(["docker", "inspect", "--format", "{{json .State.ExitCode}}", compose("ps", "--all", "--quiet", "api").strip()], check=True, capture_output=True).stdout)
check("a normal stop is clean", code == 0, code)
if DATABASE == "PostgreSQL":
    dump = compose("exec", "-T", db, "pg_dump", "-U", "custodia", "-Fc", "custodia", binary=True)
elif mysql:
    dump = compose("exec", "-T", db, "sh", "-c", DUMP, binary=True)
    check("the dump is complete", b"Dump completed" in dump[-200:], dump[-200:])
else:
    sql(f"BACKUP DATABASE custodia TO DISK = '{BAK}' WITH INIT, CHECKSUM", "master")
    dump = compose("exec", "-T", db, "cat", BAK, binary=True)
files, keys = in_data("-cf", "-", "-C", "/data", "files", "reports"), in_data("-cf", "-", "-C", "/data", "keys")
compose("start", "api")
compose("up", "--detach", "--wait", "api")
print(f"      {len(dump) / 1e6:.0f} MB database and {len(files) / 1e6:.0f} MB files backed up in {time.time() - start:.0f} s", flush=True)
check("back up the database, files and key", min(len(dump), len(files), len(keys)) > 1000, (len(dump), len(files), len(keys)))
sign_in()
s, later = upload(); check("carry on working after the backup", s == 201, later)

# The server is lost. Only a bucket, which is kept elsewhere, is still there.
if STORAGE == "SMB": compose("exec", "-T", "smb", "find", "/share", "-mindepth", "1", "-delete")
compose("rm", "--force", "--stop", "--volumes", "api", db)
for name in subprocess.run(["docker", "volume", "ls", "-q", "--filter", f"label=com.docker.compose.project={os.environ['COMPOSE_PROJECT_NAME']}"], check=True, capture_output=True, text=True).stdout.split():
    if name.endswith("_data"): subprocess.run(["docker", "volume", "rm", name], check=True, capture_output=True)
start = time.time()
compose("up", "--detach", "--wait", db)
if DATABASE == "PostgreSQL":
    empty = compose("exec", "-T", db, "psql", "-U", "custodia", "-Atc", "SELECT count(*) FROM pg_tables WHERE schemaname = 'public'").strip()
    check("the new database is empty", empty == "0", empty)
    compose("exec", "-T", db, "pg_restore", "-U", "custodia", "-d", "custodia", "--exit-on-error", data=dump)
elif mysql:
    empty = sql("SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'custodia'").strip()
    check("the new database is empty", empty == "0", empty)
    compose("exec", "-T", db, "sh", "-c", LOAD, "custodia", data=dump)
    compose("run", "--rm", "migrate") # gives the API's new account its rights
else:
    check("the new database is empty", "nothing here" in sql("IF DB_ID('custodia') IS NULL PRINT 'nothing here'", "master"))
    compose("exec", "-T", db, "sh", "-c", f"cat > {BAK}", data=dump)
    sql(f"RESTORE DATABASE custodia FROM DISK = '{BAK}' WITH CHECKSUM", "master")
    sql(f"CREATE LOGIN custodia_app WITH PASSWORD = '{os.environ['APP_PASSWORD']}'", "master")
    compose("run", "--rm", "migrate") # connects the restored database user to the new login
in_data("-xf", "-", "-C", "/data", data=files)
compose(*STATUS) # fails unless the database is complete and up to date
compose("up", "--detach", "--wait", "api")
sign_in()
check("sign in with the same password", token is not None)
print(f"      restored in {time.time() - start:.0f} s", flush=True)
after = fingerprint(); check(f"all {before[0]} assets are back, exactly as they were", after == before, (before, after))
check("work after the backup is not", content(later)[0] == 404, content(later)[0])
s, b = email_works(); check("without the key, saved passwords do not work and it says so", s == 422 and "again" in b["title"], (s, b))
if STORAGE == "SMB": check("the photo is the same", content(photo)[1] == picture)

in_data("-xf", "-", "-C", "/data", data=keys)
compose("up", "--detach", "--force-recreate", "--wait", "api")
sign_in()
check("with the key, the photo is the same", content(photo)[1] == picture)
found = compose("run", "--rm", "--no-deps", "api", "api/Custodia.Api.dll", "check-files") # fails if any file is missing or changed
check("the file check agrees", "All are there and unchanged" in found, found[-300:])
with ThreadPoolExecutor(4) as pool: opened = list(pool.map(lambda r: readable(r[1]), sent))
check(f"all {PHOTOS} other photos open", all(opened), opened.count(False))
s, b = email_works(); check("and saved passwords work", s == 200, (s, b))
s, extra = upload(); check("and new photos can be added", s == 201, extra)

s, b = call("DELETE", f"/api/attachments/{photo['id']}", headers={"If-Match": '"1"'}); check("delete the photo", s == 204, (s, b))
check("its files are gone from the storage", stored(photo) == 0, stored(photo))

# A file that is lost without Custodia knowing.
name = extra["id"].replace("-", "")
if STORAGE == "SMB": compose("exec", "-T", "smb", "find", "/share", "-name", name, "-delete")
else: aws("s3", "rm", "s3://custodia/" + next(line.split()[-1] for line in aws("s3", "ls", "--recursive", "s3://custodia/").splitlines() if line.endswith(name)))
found = compose("run", "--rm", "--no-deps", "api", "api/Custodia.Api.dll", "check-files", code=1)
check("a lost file is named", "p.jpg is missing." in found and "Problems were found" in found, found[-300:])

if mysql:
    # Rights that every account has. Only here, because they reach the whole server and other tests share theirs.
    ways = [("GRANT DELETE ON *.* TO PUBLIC", "REVOKE DELETE ON *.* FROM PUBLIC"), ("CREATE ROLE everybody; GRANT everybody TO PUBLIC", "DROP ROLE everybody")] if "MariaDB" in sql("SELECT VERSION()") \
        else [("CREATE ROLE everybody; SET GLOBAL mandatory_roles = 'everybody'", "SET GLOBAL mandatory_roles = ''; DROP ROLE everybody")]
    for give, take in ways:
        sql(give)
        refused = compose("run", "--rm", "migrate", code=1)
        sql(take)
        check(f"refused after: {give}", "has rights on the whole database or server" in refused, refused[-300:])
    compose("run", "--rm", "migrate")

    # These databases save every change to a table at once, so a migration that stops halfway leaves a mixture. There is one migration so far, so here a table that is in the way stops the first.
    broken = os.environ["CONNECTION"].replace("Database=custodia;", "Database=custodia_broken;")
    migrate = lambda *args, **more: compose("run", "--rm", "-e", f"Database__ConnectionString={broken}", "migrate", *args, **more)
    tables = lambda: int(sql("SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'custodia_broken'"))
    sql('CREATE DATABASE custodia_broken; CREATE TABLE custodia_broken."UserSessions" (id int); GRANT ALL ON custodia_broken.* TO custodia WITH GRANT OPTION')
    migrate(code=1)
    check("a migration that fails stops halfway", 2 < tables() < 40, tables())
    migrate(code=1)
    migrate("migrator/Custodia.Migrator.dll", "status", code=3)
    check("and is never taken for a finished one", True)
    sql("DROP DATABASE custodia_broken; CREATE DATABASE custodia_broken")
    compose("exec", "-T", db, "sh", "-c", LOAD, "custodia_broken", data=dump)
    migrate()
    migrate("migrator/Custodia.Migrator.dll", "status")
    count = sql('SELECT COUNT(*) FROM "Assets" WHERE "ArchivedAt" IS NULL', "custodia_broken").strip()
    check("restoring the backup into an empty database repairs it", int(count) == before[0], count)
sys.exit(failed)
