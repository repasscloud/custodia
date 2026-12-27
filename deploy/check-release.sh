#!/usr/bin/env bash
# Checks that a version is ready to publish, and prints its changelog section. The release workflow runs this on every tag.
#   deploy/check-release.sh v1.4.2
set -euo pipefail
cd "$(dirname "$0")/.."
stop() { echo "Not ready: $1" >&2; exit 1; }
[[ ${1:-} =~ ^v([0-9]+\.[0-9]+\.[0-9]+)(-rc\.[0-9]+)?$ ]] || stop "the tag must look like v1.4.2 or v1.4.2-rc.1"
version=${BASH_REMATCH[1]} test_release=${BASH_REMATCH[2]}
grep -qF "<Version>$version</Version>" Directory.Build.props || stop "Directory.Build.props is not $version"
grep -qE "^version: ${version//./\\.}\+[0-9]+$" app/pubspec.yaml || stop "app/pubspec.yaml is not $version"
grep -qxF "CUSTODIA_IMAGE=ghcr.io/repasscloud/custodia:$version" deploy/examples/.env.example || stop "deploy/examples/.env.example does not name $version"
notes=$(awk -v v="$version" '/^## /{on=($2==v)} on' CHANGELOG.md)
[ -n "$notes" ] || stop "CHANGELOG.md has no section for $version"
# A test release may come before the date is known.
[ -n "$test_release" ] || [[ ${notes%%$'\n'*} =~ ^"## $version - "[0-9]{4}-[0-9]{2}-[0-9]{2}$ ]] || stop "the heading in CHANGELOG.md must be '## $version - YYYY-MM-DD'"
printf '%s\n' "$notes" | tail -n +2
