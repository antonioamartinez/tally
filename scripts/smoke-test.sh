#!/usr/bin/env bash
# Smoke test for the compose stack. Run it after `docker compose up -d --build`: it checks that
# the built containers answer real requests end to end, through the same ports a browser uses.
# Needs curl and jq.
set -euo pipefail

api=${API_URL:-http://localhost:8080}
ui=${UI_URL:-http://localhost:3000}

# Migrations run before the app listens, so give the first start a while.
for _ in $(seq 60); do
  if curl -fsS "$api/health" >/dev/null 2>&1; then break; fi
  sleep 2
done
test "$(curl -fsS "$api/health")" = Healthy
echo "ok: API is healthy"

grep -q "<form" <<<"$(curl -fsS "$api/Account/Login")"
echo "ok: Razor Pages sign-in page renders"

grep -q 'id="root"' <<<"$(curl -fsS "$ui/")"
echo "ok: React client is served by nginx"

status=$(curl -s -o /dev/null -w '%{http_code}' "$ui/api/claims")
test "$status" = 401
echo "ok: API refuses a request without a token"

# Sign in as the seeded employee through the nginx proxy, the way the React client does.
token=$(curl -fsS -X POST "$ui/api/auth/token" -H 'content-type: application/json' \
  -d '{"email":"employee@tally.local","password":"tally-demo-password"}' | jq -er .accessToken)
echo "ok: demo employee can sign in"

description="Smoke test $(date -u +%Y%m%dT%H%M%SZ)"
curl -fsS -X POST "$ui/api/claims" -H "authorization: Bearer $token" -H 'content-type: application/json' \
  -d "{\"description\":\"$description\",\"category\":\"Travel\",\"amount\":12.34,\"currency\":\"USD\",\"incurredOn\":\"$(date -u +%F)\"}" \
  | jq -e '.status == "Submitted"' >/dev/null
curl -fsS "$ui/api/claims" -H "authorization: Bearer $token" \
  | jq -e --arg d "$description" 'any(.items[]; .description == $d)' >/dev/null
echo "ok: a submitted claim is stored and listed"
