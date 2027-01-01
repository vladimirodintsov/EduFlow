#!/usr/bin/env bash
set -euo pipefail
if [[ ${GITHUB_ACTIONS:-} == true ]]; then
  set -E
  trap 'echo "::error file=${BASH_SOURCE[0]},line=$LINENO::Check failed (exit $?)" >&2' ERR
fi
source "$(dirname "${BASH_SOURCE[0]}")/setup.sh"
export TZ=UTC PYTHONDONTWRITEBYTECODE=1
echo "Testing working tree at $(git rev-parse HEAD)"
dotnet build backend/EduFlow.sln --no-restore 9>&-
run=$(mktemp -d)
echo "Test logs: $run"
VSTEST_ARTIFACTS_DIRECTORY="$run" dotnet test backend/EduFlow.sln --no-build 9>&-
"$venv/bin/python" -m pip check
(cd telegram-bot
 BOT_TOKEN=123456:dummy BOT_KEY_FILE=/dev/null "$venv/bin/python" -m unittest test_bot)
(cd frontend; npm run build; npm run lint)

# A unique private socket and database for each invocation. Never use an existing API.
api=''
web=''
cleanup() {
  for pid in "$web" "$api"; do
    if [[ -n $pid ]]; then
      kill "$pid" 2>/dev/null || true
      wait "$pid" || true
    fi
  done
  if [[ -f $run/db/postmaster.pid ]]; then
    pg_ctl -D "$run/db" -m fast -w stop
  fi
}
trap cleanup EXIT
trap 'exit 130' INT TERM
initdb -D "$run/db" -U ef --auth-local=trust --auth-host=reject --locale=C -E UTF8 >"$run/init.log"
pg_ctl -D "$run/db" -l "$run/postgres.log" -o "-h '' -k '$run'" -w start
bash scripts/codex/migrations.sh "$run"
checks=backend/tests/EduFlow.DatabaseChecks/bin/Debug/net10.0/EduFlow.DatabaseChecks.dll
bash scripts/codex/restore-drill.sh "$run" "$checks"
dotnet "$checks" "$run" smoke-seed
openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj /CN=localhost \
  -addext 'subjectAltName=IP:127.0.0.1' -keyout "$run/api.key" -out "$run/api.crt" >"$run/tls.log" 2>&1
chmod 600 "$run/api.key"
(cd backend/src/EduFlow.Api
 exec env -i PATH="$PATH" HOME="$HOME" DOTNET_ROOT="$DOTNET_ROOT" TZ=UTC \
   ASPNETCORE_ENVIRONMENT=Development \
   ConnectionStrings__Accounts="Host=$run;Database=eduflow_a2;Username=eduflow_accounts" \
   ConnectionStrings__Default="Host=$run;Database=eduflow_a2;Username=eduflow_runtime" \
   ASPNETCORE_Kestrel__Certificates__Default__Path="$run/api.crt" \
   ASPNETCORE_Kestrel__Certificates__Default__KeyPath="$run/api.key" \
   ASPNETCORE_URLS=https://127.0.0.1:0 dotnet bin/Debug/net10.0/EduFlow.Api.dll
) >"$run/api.log" 2>&1 & api=$!

for i in {1..60}; do
  kill -0 "$api"
  url=$(sed -n 's/.*Now listening on: \(https:\/\/127\.0\.0\.1:[0-9]*\).*/\1/p' "$run/api.log")
  if [[ -n $url ]]; then break; fi
  sleep 1
done
[[ -n $url ]] || { echo 'API startup timeout' >&2; exit 1; }
curl --noproxy '*' --cacert "$run/api.crt" -fsS --max-time 15 "$url/api/v1/auth/csrf" >/dev/null
(cd frontend
 # Keep the readiness URL contiguous even when CI enables ANSI colors.
 NO_COLOR=1 VITE_API_BASE="$url/api/v1" exec node node_modules/vite/bin/vite.js --host 127.0.0.1 --port 15173 --strictPort
) >"$run/web.log" 2>&1 & web=$!
for i in {1..30}; do
  kill -0 "$web"
  if grep -q 'http://127.0.0.1:15173/' "$run/web.log"; then break; fi
  sleep 1
done
grep -q 'http://127.0.0.1:15173/' "$run/web.log"
curl --noproxy '*' -fsS --max-time 10 http://127.0.0.1:15173/ >/dev/null
kill -0 "$web" "$api"
NO_PROXY=127.0.0.1 no_proxy=127.0.0.1 API="$url" SMOKE_CLUSTER="$run" SMOKE_CHECKS="$checks" \
  python3 scripts/smoke_test.py | tee "$run/smoke.log"
if grep -qF 'synthetic-test-key-0123456789abcdef' "$run"/*.log; then
  echo "A8 secret detected" >&2
  exit 1
fi
