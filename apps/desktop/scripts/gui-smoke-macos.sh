#!/usr/bin/env bash
# GUI smoke test of the installed macOS app (B11): the real app starts its sidecar,
# the API listens on 127.0.0.1 and refuses requests without the one-time token, and
# quitting the app stops the API. (WKWebView cannot be driven by Playwright, so the
# screens themselves are covered by the browser end-to-end tests and closed testing.)
#
#   scripts/gui-smoke-macos.sh <path/to/小帳房.app> <data-dir>
set -uo pipefail
trap 'echo "✗ failed at line $LINENO" >&2; tail -30 "$RUNNER_TEMP/gui-smoke-app.log" >&2 || true' ERR
set -e
app="$1"
data="$2"
fail() { echo "✗ $*" >&2; pkill -x littleledger || true; pkill -f "Contents/MacOS/littleledger-server" || true; exit 1; }

Storage__DataDirectory="$data" "$app/Contents/MacOS/littleledger" >"$RUNNER_TEMP/gui-smoke-app.log" 2>&1 &
main=$!

server=""
for _ in $(seq 1 60); do
  server=$(pgrep -f "Contents/MacOS/littleledger-server" | head -1 || true)
  [ -n "$server" ] && break
  sleep 1
done
[ -n "$server" ] || fail "the app did not start littleledger-server within 60 s"

port=""
for _ in $(seq 1 60); do
  port=$(lsof -nP -a -p "$server" -iTCP -sTCP:LISTEN 2>/dev/null | awk 'NR>1 {split($9,a,":"); print a[length(a)]; exit}' || true)
  [ -n "$port" ] && break
  sleep 1
done
[ -n "$port" ] || fail "the sidecar is not listening"
listen=$(lsof -nP -a -p "$server" -iTCP -sTCP:LISTEN 2>/dev/null | awk 'NR>1 {print $9; exit}' || true)
case "$listen" in 127.0.0.1:*) ;; *) fail "the sidecar listens on $listen instead of 127.0.0.1";; esac
code=$(curl -s -o /dev/null -w '%{http_code}' "http://127.0.0.1:$port/api/v1/health" || true)
[ "$code" = "401" ] || fail "health without the token returned $code, expected 401"
kill -0 "$main" 2>/dev/null || fail "the app exited by itself"
echo "✓ app started its sidecar on 127.0.0.1:$port (token required)"

osascript -e 'tell application id "tw.littleledger.desktop" to quit' || kill -TERM "$main"
for _ in $(seq 1 20); do
  pgrep -f "Contents/MacOS/littleledger-server" >/dev/null || break
  sleep 0.5
done
pgrep -f "Contents/MacOS/littleledger-server" >/dev/null && fail "the API kept running 10 s after the app quit"
echo "✓ quitting the app stopped the API"
