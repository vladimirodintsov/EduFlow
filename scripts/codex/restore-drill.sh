#!/usr/bin/env bash
# Only the private, synthetic PGDATA created by check.sh. No external connections.
set -euo pipefail
umask 077
run=$1
checks=$2
[[ -f $run/db/postmaster.pid && -f $run/test_ops && ! -e $run/drill ]]
dest="$run/drill"
mkdir -m700 "$dest" "$dest/db" "$dest/keys"
cleanup() {
  if [[ -f $dest/db/postmaster.pid ]]; then
    pg_ctl -D "$dest/db" -m fast -w stop
  fi
}
trap cleanup EXIT
dotnet "$checks" "$run" snapshot >"$run/before"
pg_ctl -D "$run/db" -m fast -w stop
# Ephemeral drill key, never stored in the archive or command line.
key=$(openssl rand -hex 32)
cipher=(gpg --homedir "$dest/keys" --batch --pinentry-mode loopback --passphrase-fd 3 --no-symkey-cache)
tar -C "$run" -cf - db | "${cipher[@]}" --symmetric --cipher-algo AES256 3<<<"$key" >"$run/db.gpg"
start=$(date +%s%3N)
"${cipher[@]}" --decrypt 3<<<"$key" <"$run/db.gpg" >"$dest/db.tar"
unset key
tar -C "$dest" -xf "$dest/db.tar"
tar -C "$run" -df "$dest/db.tar"
pg_ctl -D "$dest/db" -l "$dest/postgres.log" -o "-h '' -k '$dest'" -w start
dotnet "$checks" "$dest" snapshot >"$run/after"
cmp "$run/before" "$run/after"
echo "A8 restore verified: $(( $(date +%s%3N) - start )) ms, lost rows=0 (quiescent snapshot)"
pg_ctl -D "$run/db" -l "$run/postgres.log" -o "-h '' -k '$run'" -w start
