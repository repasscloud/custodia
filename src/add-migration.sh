#!/usr/bin/env bash
# Adds a migration for every database. Run it after changing the model:  src/add-migration.sh AddColour
# MySQL and MariaDB share one set. "Migrations_match_the_model" fails for a database that was forgotten.
set -euo pipefail
cd "$(dirname "$0")/.."
name=${1:?give the migration a name, such as AddColour}
dotnet tool restore > /dev/null
for database in PostgreSql SqlServer MySql; do
  dotnet ef migrations add "$name" --project "src/Custodia.Migrations.$database"
done
