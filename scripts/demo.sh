#!/usr/bin/env bash
# Disposable, loopback-only university demo. No externally supplied database.
set -euo pipefail
cd "$(dirname "$0")/.."
case ${1:---offline} in
  --offline) mode=offline ;;
  --telegram) mode=telegram ;;
  *) echo 'Usage: bash scripts/demo.sh [--offline|--telegram]' >&2; exit 2 ;;
esac
web_host=127.0.0.1
if [[ ${EDUFLOW_DEMO_IMAGE:-} == 1 && -e /.dockerenv ]]; then
  umask 077
  venv=/opt/bot
  web_host=0.0.0.0
elif [[ $(uname -s) == Darwin ]]; then
  umask 077
  export PATH="$HOME/.dotnet:$(brew --prefix postgresql@16)/bin:$(brew --prefix node@24)/bin:$(brew --prefix openssl@3)/bin:$(brew --prefix python@3.12)/bin:$PATH"
  DOTNET_ROOT=$(dotnet --list-sdks | awk '/^10[.]/{print $2}' | tail -1 | tr -d '[]')
  [[ -n $DOTNET_ROOT ]] || { echo "Install .NET SDK 10" >&2; exit 1; }
  export DOTNET_ROOT="${DOTNET_ROOT%/sdk}"
  venv="$(git rev-parse --absolute-git-dir)/eduflow-demo-venv"
  python3.12 -m venv "$venv"
  "$venv/bin/python" -m pip install -r telegram-bot/requirements.txt
  "$venv/bin/python" -m pip check
  dotnet restore backend/EduFlow.sln
  (cd frontend && npm ci)
else
  source scripts/codex/setup.sh
fi
export TZ=UTC PYTHONDONTWRITEBYTECODE=1
if [[ $web_host == 127.0.0.1 ]]; then
  dotnet build backend/EduFlow.sln --no-restore 9>&-
  (cd frontend && npm run build)
fi
run=$(mktemp -d /tmp/eduflow-demo.XXXXXXXX)
echo "Demo directory: $run"
api='' web=''
cleanup() {
  for pid in "$web" "$api"; do
    if [[ -n $pid ]]; then
      kill "$pid" 2>/dev/null || true
      wait "$pid" || true
    fi
  done
  if [[ -f $run/db/postmaster.pid ]]; then pg_ctl -D "$run/db" -m fast -w stop; fi
}
trap cleanup EXIT
trap 'exit 130' INT TERM
initdb -D "$run/db" -U ef --auth-local=trust --auth-host=reject --locale=C -E UTF8 >"$run/init.log"
pg_ctl -D "$run/db" -l "$run/postgres.log" -o "-h '' -k '$run'" -w start
checks=backend/tests/EduFlow.DatabaseChecks/bin/Debug/net10.0/EduFlow.DatabaseChecks.dll
dotnet "$checks" "$run" demo-init
db="Host=$run;Database=eduflow_a2"
ConnectionStrings__Migrator="$db;Username=eduflow_migrator" dotnet backend/src/EduFlow.Migrator/bin/Debug/net10.0/EduFlow.Migrator.dll
dotnet "$checks" "$run" demo-seed

openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj /CN=127.0.0.1 \
  -addext 'subjectAltName=IP:127.0.0.1' -keyout "$run/demo.key" -out "$run/demo.crt" 2>"$run/tls.log"
openssl rand -hex 32 >"$run/bot.key"
api_url=https://127.0.0.1:15001
origin=https://127.0.0.1:15175
export NO_PROXY="127.0.0.1,localhost,${NO_PROXY:-}" no_proxy="127.0.0.1,localhost,${no_proxy:-}"
export API_BASE_URL="$api_url" BOT_KEY_FILE="$run/bot.key" SSL_CERT_FILE="$run/demo.crt"
export PYTHONPATH="$PWD/telegram-bot"
if [[ $mode == telegram ]]; then
  if [[ -z ${BOT_TOKEN:-} && ! -s telegram-bot/.env ]]; then
    read -rs -p 'Telegram BOT_TOKEN (ввод скрыт): ' BOT_TOKEN
    echo
    export BOT_TOKEN
  fi
  username=$(cd telegram-bot && "$venv/bin/python" ../scripts/demo.py identify)
  if [[ -n ${BOT_TOKEN:-} ]]; then export -n BOT_TOKEN; fi
else
  export BOT_TOKEN=123456:dummy
  username=eduflow_offline_bot
fi

(cd backend/src/EduFlow.Api
 exec env -i PATH="$PATH" HOME="$HOME" DOTNET_ROOT="$DOTNET_ROOT" TZ=UTC \
   ConnectionStrings__Accounts="$db;Username=eduflow_accounts" \
   ConnectionStrings__Default="$db;Username=eduflow_runtime" \
   Accounts__PublicOrigin="$origin" Frontend__Origin="$origin" \
   Bot__KeyFile="$run/bot.key" Bot__Username="$username" \
   ASPNETCORE_Kestrel__Certificates__Default__Path="$run/demo.crt" \
   ASPNETCORE_Kestrel__Certificates__Default__KeyPath="$run/demo.key" \
   ASPNETCORE_URLS="$api_url" dotnet bin/Debug/net10.0/EduFlow.Api.dll
) >"$run/api.log" 2>&1 & api=$!
(cd frontend
 export NODE_EXTRA_CA_CERTS="$run/demo.crt"
 exec node --input-type=module -e '
   import {preview} from "vite"
   import {readFileSync} from "node:fs"
   const dir = process.argv[1]
   await preview({configFile:false, preview:{
     host:process.argv[2], port:15175, strictPort:true,
     https:{key:readFileSync(dir+"/demo.key"),cert:readFileSync(dir+"/demo.crt")},
     proxy:{"/api":process.env.API_BASE_URL}
   }})
 ' "$run" "$web_host"
) >"$run/web.log" 2>&1 & web=$!
for i in {1..90}; do
  kill -0 "$api" "$web"
  if curl -fs --max-time 3 --cacert "$run/demo.crt" "$origin/api/v1/auth/csrf" >/dev/null; then break; fi
  sleep 1
done
kill -0 "$api" "$web"
curl -fsS --max-time 10 --cacert "$run/demo.crt" "$origin/api/v1/auth/csrf" >/dev/null
"$venv/bin/python" scripts/demo.py seed "$origin"
openssl x509 -in "$run/demo.crt" -noout -fingerprint -sha256
echo "$origin/login · anna@example.test / boris@example.test · synthetic smoke purple moon"
if [[ $mode == telegram ]]; then
  echo "Telegram: @$username · запуск polling"
  (cd telegram-bot && export BOT_TOKEN && exec "$venv/bin/python" main.py)
else
  "$venv/bin/python" scripts/demo.py offline
fi
