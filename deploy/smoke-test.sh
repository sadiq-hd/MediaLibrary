#!/usr/bin/env bash
set -euo pipefail
BASE="${1:-http://127.0.0.1:5110}"
printf 'Checking %s\n' "$BASE"
curl -fsS "$BASE/health" >/dev/null
curl -fsS "$BASE/" | grep -q 'أصداء'
curl -fsS "$BASE/search?q=none" | grep -q 'نتائج البحث'
code=$(curl -sS -o /dev/null -w '%{http_code}' "$BASE/admin/")
if [[ "$code" != "302" ]]; then
  echo "Expected HTTP 302 for unauthenticated admin, got $code"; exit 1
fi
printf 'Basic HTTP checks passed. Test media streaming/ranges and admin login with real files manually.\n'
