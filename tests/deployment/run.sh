#!/usr/bin/env bash
# Builds the image and tests it against real services in containers, then removes them all.
#   tests/deployment/run.sh PostgreSQL SMB
#   tests/deployment/run.sh SqlServer S3
#   tests/deployment/run.sh MySql S3
#   tests/deployment/run.sh MariaDb SMB
# Needs Docker, openssl and Python 3. SMB also needs a Docker host whose kernel supports cifs, as Docker Desktop and most Linux systems do.
set -euo pipefail
cd "$(dirname "$0")"
export DATABASE=$1 STORAGE=$2 PORT=${PORT:-8090} WORK PASSWORD APP_PASSWORD COMPOSE_PROJECT_NAME SAMPLE=office
COMPOSE_PROJECT_NAME=custodia-test-$(tr '[:upper:]' '[:lower:]' <<< "$1-$2")
PASSWORD=Aa1-$(openssl rand -hex 12)
APP_PASSWORD=Aa1-$(openssl rand -hex 12)
WORK=$(mktemp -d)
case $DATABASE in
  PostgreSQL) export CONNECTION="Host=postgresql;Database=custodia;Username=custodia;Password=$PASSWORD" APP_CONNECTION="Host=postgresql;Database=custodia;Username=custodia_app;Password=$APP_PASSWORD" ;;
  SqlServer) export CONNECTION="Server=sqlserver;Database=custodia;User Id=sa;Password=$PASSWORD;TrustServerCertificate=True" APP_CONNECTION="Server=sqlserver;Database=custodia;User Id=custodia_app;Password=$APP_PASSWORD;TrustServerCertificate=True" ;;
  MySql | MariaDb)
    server=$(tr '[:upper:]' '[:lower:]' <<< "$DATABASE")
    export CONNECTION="Server=$server;Database=custodia;User ID=custodia;Password=$PASSWORD" APP_CONNECTION="Server=$server;Database=custodia;User ID=custodia_app;Password=$APP_PASSWORD" ;;
  *) echo "The database must be PostgreSQL, SqlServer, MySql or MariaDb" >&2; exit 2 ;;
esac
files=(-f compose.yaml)
case $STORAGE in SMB) files+=(-f smb.yaml) ;; S3) ;; *) echo "The storage must be SMB or S3" >&2; exit 2 ;; esac
compose() { docker compose "${files[@]}" --profile "$DATABASE" --profile "$STORAGE" "$@"; }
finish() {
  code=$?
  if [ $code -ne 0 ]; then compose logs api | grep -iE "certificate|revocation|chain" | sort -u | head; compose ps -a; compose logs --tail 25 api mail "$(tr '[:upper:]' '[:lower:]' <<< "$STORAGE")"; fi || true
  docker compose "${files[@]}" --profile '*' down --volumes --timeout 5 > /dev/null 2>&1 || true
  rm -rf "$WORK"
  exit $code
}
trap finish EXIT

# A private certificate authority, and a mail server certificate signed by it.
mkdir "$WORK/certs"; chmod 755 "$WORK"
(
  cd "$WORK/certs"
  openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj "/CN=Custodia test authority" -keyout ca.key -out ca.pem -addext "keyUsage=critical,keyCertSign,cRLSign"
  openssl req -newkey rsa:2048 -nodes -subj "/CN=mail" -keyout mail.key -out mail.csr
  printf 'subjectAltName=DNS:mail\nextendedKeyUsage=serverAuth\nbasicConstraints=CA:FALSE\n' > mail.ext
  openssl x509 -req -in mail.csr -CA ca.pem -CAkey ca.key -CAcreateserial -days 2 -extfile mail.ext -out mail.pem
  rm ca.key; chmod 644 ./*
) 2> /dev/null

compose config --quiet
docker build --quiet --build-arg DEMO=true -f ../../deploy/Dockerfile -t custodia-deployment-test:local ../..
database=$(tr '[:upper:]' '[:lower:]' <<< "$DATABASE")
storage=$(tr '[:upper:]' '[:lower:]' <<< "$STORAGE")
if [ "$STORAGE" = SMB ]; then compose up --detach --build --wait "$database" "$storage" mail; else compose up --detach "$storage"; compose up --detach --wait "$database" mail; fi
if [ "$DATABASE" = SqlServer ]; then # PostgreSQL makes the account itself, with the script customers use
  compose exec -T sqlserver sh -c '/opt/mssql-tools18/bin/sqlcmd -b -C -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -Q "$0"' "CREATE LOGIN custodia_app WITH PASSWORD = '$APP_PASSWORD'"
fi
case $DATABASE in MySql | MariaDb) # the script customers use covers one database, and this test has one for each sample
  compose exec -T "$database" sh -c 'MYSQL_PWD=$MYSQL_ROOT_PASSWORD $(command -v mariadb || command -v mysql) --user=root --execute="$0"' 'GRANT ALL ON `custodia\_%`.* TO custodia WITH GRANT OPTION' ;;
esac

# Every sample organisation, each in its own database. The office comes last and stays for the other checks.
main=$CONNECTION main_app=$APP_CONNECTION
for SAMPLE in university construction office; do
  echo "== $SAMPLE"
  CONNECTION=$main APP_CONNECTION=$main_app
  [ $SAMPLE = office ] || CONNECTION=${main/Database=custodia/Database=custodia_$SAMPLE} APP_CONNECTION=${main_app/Database=custodia/Database=custodia_$SAMPLE}
  compose run --rm migrate
  compose run --rm migrate # again, as when nothing is new
  CUSTODIA_PASSWORD=$(compose run --rm seed | sed -n 's/.*password: *//p' | tr -d '\r ')
  export CUSTODIA_PASSWORD
  compose up --detach --wait api
  python3 ../../deploy/demo/smoke.py "http://localhost:$PORT"
done
python3 check.py
