#!/bin/sh
# PostgreSQL runs this once, when it creates the database. It makes the account that the API signs in with.
# The migrator then gives it rights to read and change data, but never the schema or the history.
set -eu
psql --set ON_ERROR_STOP=1 --set password="${DATABASE_APP_PASSWORD:?set DATABASE_APP_PASSWORD in .env}" --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" <<'SQL'
CREATE ROLE custodia_app LOGIN PASSWORD :'password';
SQL
