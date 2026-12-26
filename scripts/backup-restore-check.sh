#!/usr/bin/env bash
# Backs up the compose stack's Postgres database with pg_dump, restores the dump into a new
# database on the same server and checks that every table came back with the same row count.
# Run it with the stack up and some data in it, for example after scripts/smoke-test.sh.
# It stops the app (the compose `web` service, the .NET app; `ui` is the nginx client) while it
# works, so nothing writes between the dump and the row counts, and starts it again at the end.
set -euo pipefail

db=${DB_NAME:-tally}
user=${DB_USER:-tally}
restored="${db}_restore_check"
dump=$(mktemp)

psql() { docker compose exec -T -e PGOPTIONS="-c client_min_messages=warning" db psql -U "$user" -v ON_ERROR_STOP=1 -qAt "$@"; }
cleanup() {
  rm -f "$dump"
  psql -d postgres -c "DROP DATABASE IF EXISTS $restored" >/dev/null || true
  docker compose start web >/dev/null || true
}
trap cleanup EXIT

docker compose stop web
docker compose exec -T db pg_dump -U "$user" --format=custom "$db" >"$dump"
echo "ok: backed up $db ($(wc -c <"$dump") bytes)"

psql -d postgres -c "DROP DATABASE IF EXISTS $restored" -c "CREATE DATABASE $restored"
docker compose exec -T db pg_restore -U "$user" --no-owner --exit-on-error -d "$restored" <"$dump"
echo "ok: restored into $restored"

# One query that counts the rows of every table in the public schema, built from the original.
count_query=$(psql -d "$db" -c "
  SELECT string_agg(format('SELECT %L AS table_name, count(*) AS row_count FROM public.%I', table_name, table_name), ' UNION ALL ' ORDER BY table_name)
  FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE'")
count_query="SELECT * FROM ($count_query) AS counts ORDER BY table_name"
before=$(psql -d "$db" -c "$count_query")
after=$(psql -d "$restored" -c "$count_query")

echo "$before" | sed 's/^/  /'
if [ "$before" != "$after" ]; then
  echo "Row counts differ after restore:" >&2
  diff <(echo "$before") <(echo "$after") >&2 || true
  exit 1
fi
# An empty database would match trivially, so insist that the restore carried real users and
# claims. Users are seeded at startup; the claims come from the smoke test or real use.
for table in Users ExpenseClaims; do
  echo "$after" | awk -F'|' -v t="$table" '$1 == t && $2 > 0 { found = 1 } END { exit !found }' \
    || { echo "No rows in $table after restore" >&2; exit 1; }
done
echo "ok: every table has the same row count after restore"
