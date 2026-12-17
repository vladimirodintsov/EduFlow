#!/usr/bin/env bash
# May also be sourced by check.sh in its own process.
set -euo pipefail
umask 077
cd "$(dirname "${BASH_SOURCE[0]}")/../.."
[[ $(uname -sm) == 'Linux x86_64' && $EUID != 0 ]] || {
  echo 'Requires Linux x86_64 and a non-root user.' >&2
  exit 1
}
cache="$(git rev-parse --absolute-git-dir)/eduflow-codex"
mkdir -p "$cache"
exec 9>"$cache/setup.lock"
flock -n 9 || { echo 'Another EduFlow setup/check is running.' >&2; exit 1; }
export HOME="$cache" DOTNET_CLI_HOME="$cache" NUGET_PACKAGES="$cache/nuget"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false
sdk=8.0.428
pg=16.14.0-beta.17
export DOTNET_ROOT="$cache/sdk-$sdk"
postgres_dir="$cache/pg-$pg"
export PATH="$DOTNET_ROOT:$postgres_dir/package/native/bin:$PATH"

# Publish only complete, verified installations. Interrupted attempts are never reused.
if [[ ! -d $DOTNET_ROOT ]]; then
  stage=$(mktemp -d "$cache/sdk.XXXXXX")
  curl --proto '=https' --proto-redir '=https' --retry 2 -fsSL \
    "https://builds.dotnet.microsoft.com/dotnet/Sdk/$sdk/dotnet-sdk-$sdk-linux-x64.tar.gz" -o "$stage/sdk.gz"
  (cd "$stage"
   echo '33212bb99a2bf003973d41106c7e8fe94208a12958ff601d4a476be379403c85a7dc9183a6ec64dfb44ded7102965be09f35add1758e68e9251bae7891d7b7bf  sdk.gz' | sha512sum -c -
   mkdir unpacked
   tar xzf sdk.gz -C unpacked)
  mv "$stage/unpacked" "$DOTNET_ROOT"
fi
if [[ ! -d $postgres_dir ]]; then
  stage=$(mktemp -d "$cache/pg.XXXXXX")
  (cd "$stage"
   archive=$(npm pack --registry=https://registry.npmjs.org --ignore-scripts --silent "@embedded-postgres/linux-x64@$pg")
   echo "dfe7ecd8365ab907786e5f3d69179399f9675ac800153219efb2590257c2d551  $archive" | sha256sum -c -
   tar xzf "$archive"
   cd package/native/lib
   for lib in libicu*.60.2; do ln -s "$lib" "${lib%.2}"; done)
  mv "$stage" "$postgres_dir"
fi
dotnet --version
postgres --version
node -v
python3 -V
key=$( { python3 -V; cat telegram-bot/requirements.txt; } | sha256sum | cut -d' ' -f1)
venv="$cache/venv-$key"
if [[ ! -f $venv/ready ]]; then
  python3 -m venv "$venv"
  "$venv/bin/python" -m pip install -r telegram-bot/requirements.txt
  touch "$venv/ready"
fi
(cd frontend
 key=$( { node -v; npm -v; cat package.json package-lock.json; } | sha256sum)
 if [[ ! -x node_modules/.bin/vite || ! -f node_modules/.codex-key || $(cat node_modules/.codex-key) != "$key" ]]; then
   npm ci --no-audit
   echo "$key" >node_modules/.codex-key
 fi)
dotnet restore backend/EduFlow.sln 9>&-
echo 'EduFlow setup complete'
