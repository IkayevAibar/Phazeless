#!/bin/bash
# Co-op smoke test with real processes (Git Bash, Windows): one headless host and two headless
# bot clients of the development player talk over UDP on 127.0.0.1, and this script checks
# what they logged.
#
#   Tools/net-smoke-test.sh [player.exe] [port] [output dir]
#
# Build the player first: Phazeless > Build Windows Dev Player in the editor, or
#   Unity.exe -batchmode -quit -projectPath . -executeMethod Phazeless.EditorTools.PlayerBuild.BuildWindowsDevFromCommandLine
#
# What happens:
#   host      -phazelessHost, -phazelessTestEvents: once client A is in it shoves crate 0, kills
#             the dummy (which gets up 3 s later) and hits it for 25. Quits by itself.
#   client A  joins at once; its bot walks 3 s towards -x. Stays until the host has gone,
#             is then offline again, and quits a few seconds later.
#   client B  joins late (after the hit), its bot walks 2 s towards +x, and leaves after 12 s.
# Then a second round on the next port: a host and client C, whose bot walks up to the dummy
# and cuts at it with its sword (intents only: the blade that does the damage is the host's).
# The first blow must be the same on both sides. Then the host is killed. C must notice (the
# transport gives up on a silent peer after 8 s) and go back offline.
#
# Every process logs "[PhazelessNet] trace ht=<host time> net=<id>|crate=0 pos=x,y,z" about twice a
# second: the host what it simulated at that host time, a client what it shows for that host
# time. The script joins them on (ht, id): the same body at the same host time must be at the
# same place on both sides.
#
# Exit code 0 if every check passed. Nothing is left running: the players quit by themselves,
# and any that has not when the script ends is killed (only those this script started).

cd "$(dirname "$0")/.." || exit 2
EXE="${1:-Builds/Win64Dev/Phazeless.exe}"
PORT="${2:-47777}"
OUT="${3:-Builds/net-smoke}"
TOLERANCE=0.03   # metres between host and client for the same body at the same host time

if [ ! -f "$EXE" ]; then
  echo "No player at $EXE. Build it first (see the top of this script)."
  exit 2
fi
mkdir -p "$OUT"
OUT="$(cd "$OUT" && pwd)"
rm -f "$OUT"/host.log "$OUT"/clientA.log "$OUT"/clientB.log "$OUT"/host2.log "$OUT"/clientC.log
winpath() { cygpath -m "$1" 2>/dev/null || echo "$1"; }

PIDS=()
cleanup() {
  for pid in "${PIDS[@]}"; do
    if kill -0 "$pid" 2>/dev/null; then
      echo "killing player pid $pid that was still running"
      kill "$pid" 2>/dev/null
    fi
  done
}
trap cleanup EXIT

FAILED=0
pass() { echo "PASS  $1"; }
fail() { echo "FAIL  $1"; FAILED=$((FAILED + 1)); }
check() { # check <description> <command...>
  local what="$1"; shift
  if "$@" >/dev/null 2>&1; then pass "$what"; else fail "$what"; fi
}
has() { grep -q -E "$2" "$1"; }                 # has <file> <regex>
count() { grep -c -E "$2" "$1"; }               # count <file> <regex>
facts() { grep -E "$2" "$1" | tr -d '\r'; }     # the matching lines
value() { sed -n -E "s/.*[ ]$2=([^ ]*).*/\1/p" | tr -d '\r'; }   # value <unused> <key>: reads lines from stdin

wait_for() { # wait_for <file> <regex> <seconds> <what>
  local deadline=$(( $(date +%s) + $3 ))
  while ! grep -q -E "$2" "$1" 2>/dev/null; do
    if [ "$(date +%s)" -ge "$deadline" ]; then
      fail "timed out after $3 s waiting for: $4"
      return 1
    fi
    sleep 0.5
  done
  return 0
}

wait_exit() { # wait_exit <pid> <seconds> <name>
  local deadline=$(( $(date +%s) + $2 ))
  while kill -0 "$1" 2>/dev/null; do
    if [ "$(date +%s)" -ge "$deadline" ]; then
      fail "$3 did not quit by itself within $2 s"
      return 1
    fi
    sleep 0.5
  done
  wait "$1"
  local code=$?
  if [ "$code" -eq 0 ]; then pass "$3 quit by itself with exit code 0"; else fail "$3 exited with code $code"; fi
}

launch() { # launch <log name> <args...>
  local log="$OUT/$1.log"; shift
  "$EXE" -batchmode -nographics -logFile "$(winpath "$log")" "$@" >/dev/null 2>&1 &
  PIDS+=($!)
  LAST_PID=$!
}

# Same body, same host time, on the host and on a client: prints "<pairs> <max distance> <where>".
compare_traces() { # compare_traces <host log> <client log>
  awk '
    { sub(/\r$/, "") }
    $1 == "[PhazelessNet]" && $2 == "trace" {
      key = $3 " " $4
      split(substr($5, 5), p, ",")
      if (FNR == NR) { hx[key] = p[1]; hy[key] = p[2]; hz[key] = p[3]; next }
      if (key in hx) {
        d = sqrt((p[1] - hx[key]) ^ 2 + (p[2] - hy[key]) ^ 2 + (p[3] - hz[key]) ^ 2)
        n++
        if (d > max) { max = d; at = key }
      }
    }
    END { printf "%d %.4f %s\n", n, max, (at == "" ? "-" : at) }
  ' "$1" "$2"
}

# How far a traced body went on a peer between its first and last trace line: prints metres.
travel() { # travel <log> <net=N | crate=0>
  awk -v id="$2" '
    { sub(/\r$/, "") }
    $1 == "[PhazelessNet]" && $2 == "trace" && $4 == id {
      split(substr($5, 5), p, ",")
      if (!seen) { x0 = p[1]; y0 = p[2]; z0 = p[3]; seen = 1 }
      x1 = p[1]; y1 = p[2]; z1 = p[3]
    }
    END { printf "%.3f\n", seen ? sqrt((x1 - x0) ^ 2 + (y1 - y0) ^ 2 + (z1 - z0) ^ 2) : 0 }
  ' "$1"
}

less_than() { awk -v a="$1" -v b="$2" 'BEGIN { exit !(a < b) }'; }
between() { awk -v v="$1" -v lo="$2" -v hi="$3" 'BEGIN { exit !(v >= lo && v <= hi) }'; }

HOST="$OUT/host.log"; A="$OUT/clientA.log"; B="$OUT/clientB.log"

echo "== starting the host on UDP port $PORT (logs in $OUT)"
launch host -phazelessHost "$PORT" -phazelessTrace -phazelessTestEvents -phazelessQuitAfter 60
HOST_PID=$LAST_PID
wait_for "$HOST" "\[PhazelessNet\] hosting port=$PORT" 90 "the host to listen" || { cat "$HOST" 2>/dev/null | tail -20; exit 1; }

echo "== starting client A"
launch clientA -phazelessJoin "127.0.0.1:$PORT" -phazelessBot -1,0,3 -phazelessTrace -phazelessQuitAfter 80
A_PID=$LAST_PID
wait_for "$A" "\[PhazelessNet\] connected to 127.0.0.1:$PORT" 60 "client A to connect"

# The host's events run 3 .. 11 s after A joined; B comes after the last of them.
wait_for "$A" "\[PhazelessNet\] damaged net=[0-9]+ part=Chest" 40 "client A to see the hit on the dummy"
sleep 1
echo "== starting client B (late joiner)"
launch clientB -phazelessJoin "127.0.0.1:$PORT" -phazelessBot 1,0,2 -phazelessTrace -phazelessQuitAfter 12
B_PID=$LAST_PID
wait_for "$B" "\[PhazelessNet\] connected to 127.0.0.1:$PORT" 60 "client B to connect"

echo "== waiting for client B to leave, the host to close and client A to go back offline and quit"
wait_exit "$B_PID" 60 "client B"
wait_exit "$HOST_PID" 90 "the host"
wait_exit "$A_PID" 60 "client A"

echo
echo "== checks"
for f in "$HOST" "$A" "$B"; do
  n=$(count "$f" "Exception: |\[PhazelessNet\] failed|Crash!!!")
  if [ "$n" -eq 0 ]; then pass "$(basename "$f"): no exception, crash or failure line"; else fail "$(basename "$f"): $n exception / failure line(s)"; facts "$f" "Exception: |\[PhazelessNet\] failed" | head -5; fi
done

# --- joining
check "host: client A connected and got slot 1" has "$HOST" "client connected id=[0-9]+ slot=1 players=2"
check "client A: sees its own player (slot 1)" has "$A" "sees Player net=[0-9]+ owner=[0-9]+ slot=1 mine=1"
check "client A: sees the host's player (slot 0)" has "$A" "sees Player net=[0-9]+ owner=0 slot=0 mine=0"
check "client A: sees the dummy" has "$A" "sees Dummy net=[0-9]+"
A_NET=$(facts "$A" "sees Player .* mine=1" | head -1 | value x net)
DUMMY_NET=$(facts "$A" "sees Dummy " | head -1 | value x net)
echo "      client A's character is net=$A_NET, the dummy is net=$DUMMY_NET"

# --- the client's intent moves its host-simulated body
moved=$(travel "$HOST" "net=$A_NET")
if less_than 3 "$moved"; then pass "host: client A's body walked $moved m on the host (bot: 3 s towards -x)"; else fail "host: client A's body only moved $moved m on the host"; fi
# The last line that counts intents: the host's very last tick, logged while it is closing the
# session, no longer speaks as the host and has no such count.
intents=$(facts "$HOST" "char net=$A_NET .* intents=" | tail -1 | value x intents)
if less_than 500 "${intents:-0}"; then pass "host: received $intents intent packets from client A"; else fail "host: only ${intents:-0} intent packets from client A"; fi
check "host: no intent was refused" has "$HOST" "refusedIntents=0"

# --- what the clients show is what the host simulated
read pairs max where <<<"$(compare_traces "$HOST" "$A")"
if [ "$pairs" -ge 100 ] && less_than "$max" "$TOLERANCE"; then pass "client A vs host: $pairs (body, host time) pairs, max distance $max m (at $where)"; else fail "client A vs host: $pairs pairs, max distance $max m (at $where), tolerance $TOLERANCE"; fi
read pairs max where <<<"$(compare_traces "$HOST" "$B")"
if [ "$pairs" -ge 20 ] && less_than "$max" "$TOLERANCE"; then pass "client B vs host: $pairs (body, host time) pairs, max distance $max m (at $where)"; else fail "client B vs host: $pairs pairs, max distance $max m (at $where), tolerance $TOLERANCE"; fi
shown=$(travel "$A" "net=$A_NET")
if less_than 3 "$shown"; then pass "client A: saw its own character walk $shown m"; else fail "client A: saw its own character move only $shown m"; fi

for name in A B; do
  f="$OUT/client$name.log"
  line=$(facts "$f" "\[PhazelessNet\] playout " | tail -1)
  behind=$(echo "$line" | value x behind); resyncs=$(echo "$line" | value x resyncs); malformed=$(echo "$line" | value x malformed)
  if between "${behind:-9}" 0.03 0.30 && [ "${resyncs:-9}" -le 1 ] && [ "${malformed:-9}" -eq 0 ]; then
    pass "client $name: ${behind} s of snapshots in hand ahead of what it shows, clock resyncs $resyncs, malformed messages 0"
  else
    fail "client $name: playout line is '$line'"
  fi
  own=$(facts "$f" "\[PhazelessNet\] char .* mine=1 " | tail -1)
  poses=$(echo "$own" | value x poses); starved=$(echo "$own" | value x starved)
  if [ -n "$poses" ] && [ "$poses" -gt 100 ] && [ "$starved" -le $((poses / 10)) ]; then
    pass "client $name: $poses snapshots of its own character, $starved frames without a fresh one"
  else
    fail "client $name: snapshots '$poses', starved frames '$starved'"
  fi
done

# --- crates
check "host: shoved crate 0" has "$HOST" "event pushCrate index=0"
crate=$(travel "$HOST" "crate=0")
shown=$(travel "$A" "crate=0")
if less_than 0.5 "$crate" && less_than 0.5 "$shown"; then pass "crate 0 went $crate m on the host and $shown m on client A"; else fail "crate 0 went $crate m on the host and $shown m on client A"; fi

# --- health
check "host: killed the dummy" has "$HOST" "event killDummy net=$DUMMY_NET"
check "client A: saw the dummy die" has "$A" "\[PhazelessNet\] died net=$DUMMY_NET"
check "client A: saw the dummy get up again" has "$A" "\[PhazelessNet\] revived net=$DUMMY_NET"
dealt=$(facts "$HOST" "event hitDummy" | tail -1 | value x dealt)
check "client A: saw the damage number of the hit ($dealt)" has "$A" "damaged net=$DUMMY_NET part=Chest dmg=$dealt"
hp=$(facts "$HOST" "event hitDummy" | tail -1 | value x hp)
check "client A: the dummy's health is $hp, as on the host" has "$A" "char net=$DUMMY_NET kind=Dummy .* hp=$hp dead=0"

# --- late joiner
check "host: client B connected and got slot 2" has "$HOST" "client connected id=[0-9]+ slot=2 players=3"
check "client B: sees all four characters" has "$B" "sees .* chars=4"
check "client B: the dummy's health is $hp for it too (hit before it joined)" has "$B" "char net=$DUMMY_NET kind=Dummy .* hp=$hp dead=0"
check "client A: saw client B's character appear" has "$A" "sees Player net=[0-9]+ owner=[0-9]+ slot=2 mine=0"

# --- a client leaves
check "client B: left on its own (no error)" has "$B" "\[PhazelessNet\] session ended[[:space:]]*$"
check "host: client B's disconnect was noticed" has "$HOST" "client disconnected id=[0-9]+ players=2"
check "client A: client B's character went away" has "$A" "lost Player net=[0-9]+ owner=[0-9]+ chars=3"
check "host: three characters left afterwards" has "$HOST" "tick .* role=host state=Hosting players=2 chars=3"

# --- the host closes
check "client A: was told the host closed the session" has "$A" "\[PhazelessNet\] session ended: .*host"
check "client A: is offline again with a player and a dummy" has "$A" "\[PhazelessNet\] offline again player=.* dummy=1"
last=$(facts "$A" "\[PhazelessNet\] offlinePlayer " | tail -1)
height=$(echo "$last" | sed -n -E 's/.*pos=[^,]*,([^,]*),.*/\1/p')
if echo "$last" | grep -q "grounded=1 limp=0" && between "${height:-0}" 0.90 1.05; then
  pass "client A: its offline player stands after the session (pelvis height $height)"
else
  fail "client A: offline player after the session: '$last'"
fi
check "client A: ticks say offline at the end" has "$A" "tick .* role=client state=Offline"

# --- second round: the host process dies without saying goodbye
echo
echo "== second round: a host that is killed (no goodbye), on UDP port $((PORT + 1))"
HOST2="$OUT/host2.log"; C="$OUT/clientC.log"
rm -f "$HOST2" "$C"
launch host2 -phazelessHost "$((PORT + 1))" -phazelessTrace -phazelessQuitAfter 120
HOST2_PID=$LAST_PID
if wait_for "$HOST2" "\[PhazelessNet\] hosting port=$((PORT + 1))" 90 "the second host to listen"; then
  launch clientC -phazelessJoin "127.0.0.1:$((PORT + 1))" -phazelessBot hunt,0,3.5 -phazelessTrace -phazelessQuitAfter 50
  C_PID=$LAST_PID
  if wait_for "$C" "\[PhazelessNet\] sees Player .* mine=1" 60 "client C to be in the session"; then
    C_NET=$(facts "$C" "sees Player .* mine=1" | head -1 | value x net)
    DUMMY2_NET=$(facts "$C" "sees Dummy " | head -1 | value x net)
    # --- a sword blow across two processes: C's intents swing the blade the host simulates
    if wait_for "$HOST2" "\[PhazelessNet\] sword net=$C_NET hit=$DUMMY2_NET " 30 "client C's sword to hit the dummy on the host"; then
      blow=$(facts "$HOST2" "\[PhazelessNet\] sword net=$C_NET hit=$DUMMY2_NET " | head -1)
      part=$(echo "$blow" | value x part); dmg=$(echo "$blow" | value x dmg)
      pass "host: client C's sword (net=$C_NET) hit the dummy (net=$DUMMY2_NET) on $part for $dmg"
      check "host: the dummy took that damage ($dmg)" has "$HOST2" "\[PhazelessNet\] damaged net=$DUMMY2_NET part=$part dmg=$dmg"
      wait_for "$C" "\[PhazelessNet\] damaged net=$DUMMY2_NET part=$part dmg=$dmg" 5 "client C to be told of its blow ($part, $dmg)" \
        && pass "client C: was told of the same blow ($part, $dmg)"
      first=$(facts "$C" "\[PhazelessNet\] damaged net=$DUMMY2_NET " | head -1 | sed "s/.*damaged //")
      if [ "$first" = "net=$DUMMY2_NET part=$part dmg=$dmg" ]; then pass "client C: that was the first damage it saw on the dummy"; else fail "client C: the first damage it saw on the dummy was '$first'"; fi
      check "host: no blade but client C's hit anything" test "$(count "$HOST2" "\[PhazelessNet\] sword ")" -eq "$(count "$HOST2" "\[PhazelessNet\] sword net=$C_NET ")"
      check "client C: its own copy of the blade reported no hit" test "$(count "$C" "\[PhazelessNet\] sword ")" -eq 0
    fi
    sleep 3
    kill "$HOST2_PID" 2>/dev/null
    wait "$HOST2_PID" 2>/dev/null
    killed=$(date +%s)
    echo "      killed the host (pid $HOST2_PID)"
    if wait_for "$C" "\[PhazelessNet\] session ended: " 25 "client C to notice that the host is gone"; then
      pass "client C: noticed the dead host after about $(( $(date +%s) - killed )) s: $(facts "$C" "session ended: " | tail -1 | sed 's/.*session ended: //')"
    fi
  fi
  wait_exit "$C_PID" 60 "client C"
  check "client C: is offline again with a player and a dummy" has "$C" "\[PhazelessNet\] offline again player=.* dummy=1"
  last=$(facts "$C" "\[PhazelessNet\] offlinePlayer " | tail -1)
  height=$(echo "$last" | sed -n -E 's/.*pos=[^,]*,([^,]*),.*/\1/p')
  if echo "$last" | grep -q "grounded=1 limp=0" && between "${height:-0}" 0.90 1.05; then
    pass "client C: its offline player stands after the session (pelvis height $height)"
  else
    fail "client C: offline player after the session: '$last'"
  fi
  n=$(count "$C" "Exception: |\[PhazelessNet\] failed|Crash!!!")
  if [ "$n" -eq 0 ]; then pass "clientC.log: no exception, crash or failure line"; else fail "clientC.log: $n exception / failure line(s)"; fi
fi

echo
if [ "$FAILED" -eq 0 ]; then echo "net-smoke-test: ALL CHECKS PASSED"; else echo "net-smoke-test: $FAILED CHECK(S) FAILED (logs in $OUT)"; fi
exit $((FAILED > 0))
