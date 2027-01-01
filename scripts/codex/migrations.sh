#!/usr/bin/env bash
set -euo pipefail
run=$1
checks=backend/tests/EduFlow.DatabaseChecks/bin/Debug/net10.0/EduFlow.DatabaseChecks.dll
migrate() {
  ConnectionStrings__Migrator="Host=$run;Database=$1;Username=eduflow_migrator" \
    dotnet backend/src/EduFlow.Migrator/bin/Debug/net10.0/EduFlow.Migrator.dll
}
dotnet ef migrations has-pending-model-changes --context AppDbContext --no-build -p backend/src/EduFlow.Infrastructure
dotnet "$checks" "$run" prepare
# An empty provisioned database must fail API startup before the HTTP server starts.
if ConnectionStrings__Default="Host=$run;Database=eduflow_a2;Username=eduflow_runtime" \
    timeout 30 dotnet backend/src/EduFlow.Api/bin/Debug/net10.0/EduFlow.Api.dll >"$run/empty.log" 2>&1; then
  exit 1
fi
grep -qF 'Missing or incompatible database schema' "$run/empty.log"
if migrate legacy >"$run/legacy.log" 2>&1; then
  echo 'Unexpected legacy migration success' >&2
  exit 1
fi
grep -F 'Refusing InitialCreate' "$run/legacy.log"
migrate eduflow_a2
dotnet ef database update TelegramOidcCredentials --context AppDbContext --no-build -p backend/src/EduFlow.Infrastructure --connection "Host=$run;Database=upgrade;Username=eduflow_migrator"
dotnet "$checks" "$run" foundation
migrate upgrade
migrate a4upgrade
dotnet "$checks" "$run" accounts
migrate a5upgrade
dotnet "$checks" "$run" telegram
migrate a6iso
dotnet "$checks" "$run" tenant 2>&1 | tee "$run/tenant.log"
if migrate unmapped >"$run/unmapped.log" 2>&1; then
  echo "Unexpected unmapped migration success" >&2
  exit 1
fi
grep -F "A3 requires verified ownership mapping" "$run/unmapped.log"
dotnet "$checks" "$run" verify
# The test cluster rejects any DDL from this point on.
migrate eduflow_a2
