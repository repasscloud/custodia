#!/bin/sh
# MySQL and MariaDB run this once, when they create the database. It makes the owner, for the migrator, and the account that
# the API signs in with. The migrator then gives the API's account rights to read and change data, but never the schema or the history.
set -eu
: "${DATABASE_APP_PASSWORD:?set DATABASE_APP_PASSWORD in .env}" "${MYSQL_ROOT_PASSWORD:?}"
case "$DATABASE_APP_PASSWORD$MYSQL_ROOT_PASSWORD" in *[!A-Za-z0-9+/=._-]*) echo 'Use only letters, numbers and + / = . _ - in the database passwords. Then delete the database folder in data, and start again.' >&2; exit 1 ;; esac
client=$(command -v mariadb || command -v mysql)
MYSQL_PWD=$MYSQL_ROOT_PASSWORD "$client" --user=root <<SQL
CREATE USER custodia IDENTIFIED BY '$MYSQL_ROOT_PASSWORD';
CREATE USER custodia_app IDENTIFIED BY '$DATABASE_APP_PASSWORD';
GRANT ALL ON custodia.* TO custodia WITH GRANT OPTION;
-- To check that nothing gives the API's account more than it should have.
GRANT SELECT ON mysql.* TO custodia;
SQL
