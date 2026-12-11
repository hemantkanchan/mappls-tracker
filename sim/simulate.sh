#!/usr/bin/env bash
# Simulates a phone: enrols, reports normally, then goes "offline" and flushes
# the backlog in one batch — the same thing the app does after a network outage.
#
#   ./simulate.sh http://localhost:5080
#
set -euo pipefail

SERVER="${1:-http://localhost:5080}"
NAME="${2:-Simulated Van}"

echo "Enrolling against $SERVER"
ENROL=$(curl -sS -X POST "$SERVER/api/devices" \
  -H 'Content-Type: application/json' \
  -d "{\"name\":\"$NAME\"}")

DEVICE_ID=$(echo "$ENROL" | sed -E 's/.*"deviceId":"([^"]+)".*/\1/')
TOKEN=$(echo "$ENROL" | sed -E 's/.*"token":"([^"]+)".*/\1/')

if [ -z "$DEVICE_ID" ] || [ -z "$TOKEN" ]; then
  echo "Enrolment failed: $ENROL" >&2
  exit 1
fi
echo "deviceId=$DEVICE_ID"

post() {
  curl -sS -X POST "$SERVER/api/fixes" \
    -H 'Content-Type: application/json' \
    -H "X-Device-Id: $DEVICE_ID" \
    -H "X-Device-Token: $TOKEN" \
    -d "$1"
  echo
}

now_ms() { echo $(($(date +%s) * 1000)); }

# A short drive around Bengaluru, one point every 10 seconds.
# Coordinates are stored as integer 7-decimal fixed-point values to avoid
# requiring the external bc calculator.
LAT=129716000
LON=775946000

coord_json() {
  local value=$1
  printf '%d.%07d' "$((value / 10000000))" "$((value % 10000000))"
}

echo
echo "--- online: 6 points, 10 s apart"
BATCH=""
for i in $(seq 1 6); do
  TS=$(( $(now_ms) - (6 - i) * 10000 ))
  LAT=$((LAT + 9000))
  LON=$((LON + 4000))
  LAT_TEXT=$(coord_json "$LAT")
  LON_TEXT=$(coord_json "$LON")
  BATCH="$BATCH{\"ts\":$TS,\"lat\":$LAT_TEXT,\"lon\":$LON_TEXT,\"speed\":32,\"bearing\":45,\"acc\":8},"
done
post "{\"fixes\":[${BATCH%,}]}"
sleep 1

echo
echo "--- now simulating a 20 minute outage (no requests at all)"
echo "    (the phone keeps recording; nothing is sent)"
sleep 2

echo
echo "--- back online: flushing the whole backlog in one batch"
BATCH=""
for i in $(seq 1 8); do
  # timestamps continue from 20 minutes ago, so the server sees a real gap
  TS=$(( $(now_ms) - 1200000 + i * 10000 ))
  LAT=$((LAT + 12000))
  LON=$((LON + 6000))
  LAT_TEXT=$(coord_json "$LAT")
  LON_TEXT=$(coord_json "$LON")
  BATCH="$BATCH{\"ts\":$TS,\"lat\":$LAT_TEXT,\"lon\":$LON_TEXT,\"speed\":41,\"bearing\":60,\"acc\":9},"
done
post "{\"fixes\":[${BATCH%,}]}"

echo
echo "--- replaying the same batch (must report duplicates, not new points)"
post "{\"fixes\":[${BATCH%,}]}"

echo
echo "Open $SERVER and click '$NAME' — the trail should show a dashed segment"
echo "across the outage, not a straight line."
