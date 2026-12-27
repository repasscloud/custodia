#!/usr/bin/env bash
# Refuses an image that must not reach a customer: it has to trust the production licence key, and not the demo key.
#   deploy/check-image.sh <image>
set -euo pipefail
# .NET stores text as UTF-16, so there is a zero byte after each letter.
trusts() { docker run --rm --entrypoint grep "$1" -qaP "$(printf '%s' "$2" | sed 's/./&\\x00/g')" /app/api/Custodia.Infrastructure.dll; }
trusts "$1" custodia-p256-2026 || { echo "FAIL  the production licence key is missing"; exit 1; }
for key in custodia-demo-2026 vector-p256 rehearsal-p256; do
  if trusts "$1" "$key"; then echo "FAIL  the image trusts $key"; exit 1; fi
done
echo "pass  trusts the production licence key, and no demo or test key"
