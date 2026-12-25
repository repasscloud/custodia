#!/usr/bin/env bash
# Follows "Install" and "HTTPS" in docs/deployment.md with the real files in deploy/examples, then removes everything.
#   tests/deployment/install.sh [image]
#   DATABASE_FILE=mariadb.yaml tests/deployment/install.sh    or mysql.yaml, in place of PostgreSQL
# Needs Docker, curl, openssl and Python 3. Without an image, it builds a demo one, because only demo builds accept the sample licence.
set -euo pipefail
cd "$(dirname "$0")/../.."
IMAGE=${1:-custodia-install-test:local} HTTPS=${HTTPS_PORT:-8453} HTTP=${HTTP_PORT:-8481} NAME=assets.test
[ $# -gt 0 ] || docker build --quiet --build-arg DEMO=true -f deploy/Dockerfile -t "$IMAGE" . > /dev/null
W=$(mktemp -d) COMPOSE_PROJECT_NAME=custodia-install-test failed=0
export COMPOSE_PROJECT_NAME
finish() {
  code=$?
  cd "$W"
  if [ $code -ne 0 ] || [ $failed -ne 0 ]; then docker compose logs --tail 25 api proxy || true; code=1; fi
  docker compose --profile '*' down --volumes --timeout 5 > /dev/null 2>&1 || true
  # The database's files belong to a user in its container.
  docker run --rm -v "$W:/w" alpine:3.23 sh -c 'rm -rf /w/data' > /dev/null 2>&1 || true
  cd /; rm -rf "$W"
  exit $code
}
trap finish EXIT
check() { if [ "$2" = "$3" ]; then echo "pass  $1"; else echo "FAIL  $1: expected $3, got $2"; failed=1; fi; }

cp -R deploy/examples/. "$W"; cp deploy/demo/demo-licence.json "$W/licence-received.json"; cd "$W"

# 1. Copy and fill in .env, with a certificate from the organisation's own authority.
SECRET=Aa1+/._-$(openssl rand -hex 12)== # every other character that .env.example allows
sed -e "s|^CUSTODIA_IMAGE=.*|CUSTODIA_IMAGE=$IMAGE|" -e "s|^ORGANISATION_NAME=.*|ORGANISATION_NAME=Install test|" -e "s|^POSTGRES_PASSWORD=.*|POSTGRES_PASSWORD=$SECRET|" -e "s|^DATABASE_APP_PASSWORD=.*|DATABASE_APP_PASSWORD=Aa2-$(openssl rand -hex 12)|" \
  -e "s|^#PublicUrl=.*|PublicUrl=https://$NAME|" -e 's|^#Organisation__TimeZone|Organisation__TimeZone|' -e "s|^#CUSTODIA_HOST=.*|CUSTODIA_HOST=$NAME|" \
  -e "s|^#COMPOSE_FILE=compose.yaml:https.*|COMPOSE_FILE=compose.yaml:${DATABASE_FILE:+$DATABASE_FILE:}https.yaml:test.yaml|" -e 's|^#CUSTODIA_TLS=|CUSTODIA_TLS=|' .env.example > .env
chmod 600 .env
# Other ports, so that this can run beside another server, and two more computers on the network.
cat > test.yaml <<YAML
services:
  api: { ports: !override [] }
  proxy: { ports: !override ['127.0.0.1:$HTTP:80', '127.0.0.1:$HTTPS:443'], networks: { default: { aliases: [$NAME] } } }
  one: &computer { image: 'curlimages/curl:8.16.0', profiles: [computers], entrypoint: [sleep, '600'], volumes: ['./ca.pem:/ca.pem:ro'] }
  two: *computer
YAML

# 2. Make the data folders.
mkdir -p config/certs data/files data/reports data/keys data/proxy
docker run --rm -v "$W/data:/data" alpine:3.23 chown 1654 /data/files /data/reports /data/keys
(
  openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj "/CN=Install test authority" -keyout ca.key -out ca.pem -addext "keyUsage=critical,keyCertSign,cRLSign"
  openssl req -newkey rsa:2048 -nodes -subj "/CN=$NAME" -keyout config/certs/custodia.key -out host.csr
  printf 'subjectAltName=DNS:%s\nextendedKeyUsage=serverAuth\nbasicConstraints=CA:FALSE\n' "$NAME" > host.ext
  openssl x509 -req -in host.csr -CA ca.pem -CAkey ca.key -CAcreateserial -days 2 -extfile host.ext -out config/certs/custodia.pem
) 2> /dev/null
chmod 644 ca.pem config/certs/*

# 3 to 5. The licence, the database, the first administrator, and start.
cp licence-received.json config/licence.json
docker compose run --rm migrate > /dev/null
export CUSTODIA_ADMIN_PASSWORD=$SECRET
docker compose run --rm -e CUSTODIA_ADMIN_PASSWORD migrate migrator/Custodia.Migrator.dll create-admin owner > /dev/null
unset CUSTODIA_ADMIN_PASSWORD
docker compose up --detach --wait

# 6. Check, as a computer that trusts the authority.
web() { curl --silent --cacert ca.pem --resolve "$NAME:$HTTPS:127.0.0.1" -H 'X-API-Version: 2026-12' "$@"; }
at="https://$NAME:$HTTPS"
for _ in $(seq 20); do web --output /dev/null "$at/health/ready" && break; sleep 1; done
check "healthy over HTTPS" "$(web "$at/health/ready")" Healthy
check "browsers are told to keep using HTTPS" "$(web --head "$at/" | tr -d '\r' | sed -n 's/^strict-transport-security: //Ip')" max-age=31536000
check "plain HTTP is sent to HTTPS" "$(curl --silent --output /dev/null --write-out '%{http_code} %{redirect_url}' --resolve "$NAME:$HTTP:127.0.0.1" "http://$NAME:$HTTP/")" "308 https://$NAME/"
json() { python3 -c 'import json,sys; v = json.load(sys.stdin)
for k in sys.argv[1].split("."): v = v[k]
print(v)' "$1"; }
TOKEN=$(web --json "{\"userName\":\"owner\",\"password\":\"$SECRET\",\"deviceName\":\"test\"}" "$at/api/auth/sign-in" | json token)
own() { web -H "Authorization: Bearer $TOKEN" "$@"; }
check "the first administrator signs in" "$(own "$at/api/auth/me" | json role)" "System Administrator"
check "the licence is accepted" "$(own "$at/api/licence" | json isValid)" True
check "the server can write its files" "$(own --output /dev/null --write-out '%{http_code}' --request POST "$at/api/settings/storage/test")" 204
check "and keep passwords encrypted" "$(own "$at/api/settings" | json canKeepSecrets)" True
head -c 19000000 /dev/zero > big; head -c 27000000 /dev/zero > bigger
send() { own --output /dev/null --write-out '%{http_code}' --form "file=@$1;filename=a.csv" "$at/api/imports"; }
check "a 19 MB file reaches Custodia, which reads it" "$(send big)" 422
check "a 27 MB file is stopped before it" "$(send bigger)" 413

# Everyone comes through one proxy, but the sign-in limit must count each computer by itself.
docker compose --profile computers up --detach one two > /dev/null 2>&1
guess() { docker compose exec -T "$1" curl --silent --cacert /ca.pem --output /dev/null --write-out '%{http_code}\n' -H 'X-API-Version: 2026-12' "${@:2}" --json '{"userName":"nobody","password":"wrong","deviceName":"x"}' "https://$NAME/api/auth/sign-in"; }
check "one computer that keeps guessing is stopped" "$(for _ in $(seq 25); do guess one; done | tail -1)" 429
check "also when it pretends to be another" "$(guess one -H 'X-Forwarded-For: 203.0.113.9')" 429
check "and nobody else is affected" "$(guess two)" 401
exit $failed
