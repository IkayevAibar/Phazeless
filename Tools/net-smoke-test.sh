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
# Those two rounds run with -phazelessSkeletons 0 on every process: the arena without enemies
# they were written for.
# A third round, on the port after that, has a skeleton: the host (-phazelessSkeletons 1)
# spawns it and thinks for it; client D walks its player into the skeleton's range and leaves
# it standing there. The skeleton must walk up and cut it down with its sword, every blow the
# same on both sides; the player gets up again 5 s after its death. D's own arena keeps the
# skeleton the Sandbox scene asks for, which must be back when the host has closed the session.
# A fourth round has no network at all: one player process, offline, whose player (driven by
# -phazelessBot) walks into range of the scene's skeleton, is killed by it and gets up again.
# (In the Committed combat mode, the default, an idle player parries by itself until its guard is
# worn down: the skeleton needs most of a minute for it, hence the long waits of these two rounds.)
# Those four rounds are the sandbox's: every process there gets -phazelessSandbox (the built game
# starts in the Menu scene, which goes on into the Dungeon scene with any -phazeless... option).
# A fifth round is the dungeon's (no -phazelessSandbox): a host and client E, both played by
# -phazelessAutopilot, clear a three-room floor of seed 12 together with their swords and go
# down the exit; client F joins late, after the first room is clear, and stands at the start.
# Its enemies are ghouls (-phazelessEnemies ghouls, given to the host alone).
# The client must build the host's floor (same signature), see the same doors open, the same
# skeletons die, the same floor number, and the same positions (trace lines, as above).
# A sixth round, the dungeon again, is about what the dead drop (-phazelessAutoTake): the host's
# player and client G's each pick up something they do not hold; both sides must agree on who
# holds what and on where the rest lies, and client L, who joins afterwards, sees it too.
# A seventh round is the run's end (RunRules): a host and client J, both played by the autopilot
# with 3 health each (-phazelessPlayerHealth on the host counts for every player), go down to the
# first skeleton they meet; the run must end for both once both are down at once (a player down
# is raised by the other meanwhile, if it can), client K joins on the end screen and must see it,
# and the host (-phazelessAutoRestart) begins a new run that both clients build.
#
# Those three dungeon rounds run with -phazelessNoRewards (the host's counts): the floors they were
# written for, without the altars the autopilot would stop at.
# An eighth round is the rewards between rooms: a host and client M, both played by the autopilot
# with 2000 health, clear rooms; each is offered its own cards when a room is cleared and takes one
# at the altar (the client asks, the host decides: phz.choose, phz.reward); client N joins after
# the first room is clear and must be offered nothing of it.
#
# Last, a single duel of two AIs (-phazelessDuel), and then whether every process that had something
# to make heard and seen was told of it: in batch mode nothing is played or drawn, but
# [PhazelessFeedback] counts the events, the hosts' and the clients' alike.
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
THROWN_TOLERANCE=0.06   # the same where bodies are kicked and thrown against walls (the dungeon round)

if [ ! -f "$EXE" ]; then
  echo "No player at $EXE. Build it first (see the top of this script)."
  exit 2
fi
mkdir -p "$OUT"
OUT="$(cd "$OUT" && pwd)"
rm -f "$OUT"/host.log "$OUT"/clientA.log "$OUT"/clientB.log "$OUT"/host2.log "$OUT"/clientC.log "$OUT"/host3.log "$OUT"/clientD.log "$OUT"/offline.log "$OUT"/dhost.log "$OUT"/dclientE.log "$OUT"/dclientF.log "$OUT"/ihost.log "$OUT"/iclientG.log "$OUT"/iclientL.log "$OUT"/rhost.log "$OUT"/rclientJ.log "$OUT"/rclientK.log "$OUT"/whost.log "$OUT"/wclientM.log "$OUT"/wclientN.log "$OUT"/duel.log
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
count_before() { STOP="$2" WHAT="$3" awk '$0 ~ ENVIRON["STOP"] { exit } $0 ~ ENVIRON["WHAT"] { n++ } END { print n + 0 }' "$1"; }   # count_before <file> <regex to stop at> <regex>: the lines matching <regex> before the first that matches the other
facts_after() { START="$2" WHAT="$3" awk 'seen && $0 ~ ENVIRON["WHAT"] { print } $0 ~ ENVIRON["START"] { seen = 1 }' "$1" | tr -d '\r'; }   # facts_after <file> <regex to start after> <regex>: the lines matching <regex> after the first that matches the other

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

wait_after() { # wait_after <file> <regex to start after> <regex> <seconds> <what>: a line matching <regex> after the first that matches the other
  local deadline=$(( $(date +%s) + $4 ))
  while [ -z "$(facts_after "$1" "$2" "$3" 2>/dev/null | head -1)" ]; do
    if [ "$(date +%s)" -ge "$deadline" ]; then
      fail "timed out after $4 s waiting for: $5"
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
  # -phazelessSandbox: the built game starts in the Menu scene, which goes straight on into the Dungeon
  # scene when given any -phazeless... option, and that one into the sandbox; every round here is the sandbox's.
  "$EXE" -batchmode -nographics -logFile "$(winpath "$log")" -phazelessSandbox "$@" >/dev/null 2>&1 &
  PIDS+=($!)
  LAST_PID=$!
}

launch_dungeon() { # launch_dungeon <log name> <args...>: the Dungeon scene (the built game's first)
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
launch host -phazelessHost "$PORT" -phazelessSkeletons 0 -phazelessTrace -phazelessTestEvents -phazelessQuitAfter 60
HOST_PID=$LAST_PID
wait_for "$HOST" "\[PhazelessNet\] hosting port=$PORT" 90 "the host to listen" || { cat "$HOST" 2>/dev/null | tail -20; exit 1; }

echo "== starting client A"
launch clientA -phazelessJoin "127.0.0.1:$PORT" -phazelessSkeletons 0 -phazelessBot -1,0,3 -phazelessTrace -phazelessQuitAfter 80
A_PID=$LAST_PID
wait_for "$A" "\[PhazelessNet\] connected to 127.0.0.1:$PORT" 60 "client A to connect"

# The host's events run 3 .. 11 s after A joined; B comes after the last of them.
wait_for "$A" "\[PhazelessNet\] damaged net=[0-9]+ part=Chest" 40 "client A to see the hit on the dummy"
sleep 1
echo "== starting client B (late joiner)"
launch clientB -phazelessJoin "127.0.0.1:$PORT" -phazelessSkeletons 0 -phazelessBot 1,0,2 -phazelessTrace -phazelessQuitAfter 12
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
for f in "$HOST" "$A" "$B"; do
  check "$(basename "$f"): no skeleton anywhere in this round (-phazelessSkeletons 0)" test "$(count "$f" "Skeleton")" -eq 0
done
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
launch host2 -phazelessHost "$((PORT + 1))" -phazelessSkeletons 0 -phazelessTrace -phazelessQuitAfter 120
HOST2_PID=$LAST_PID
if wait_for "$HOST2" "\[PhazelessNet\] hosting port=$((PORT + 1))" 90 "the second host to listen"; then
  launch clientC -phazelessJoin "127.0.0.1:$((PORT + 1))" -phazelessSkeletons 0 -phazelessBot hunt,0,3.5 -phazelessTrace -phazelessQuitAfter 50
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

# --- third round: a skeleton
echo
echo "== third round: the host has a skeleton, on UDP port $((PORT + 2))"
HOST3="$OUT/host3.log"; D="$OUT/clientD.log"
launch host3 -phazelessHost "$((PORT + 2))" -phazelessSkeletons 1 -phazelessSkeletonWears mail+helmet -phazelessTrace -phazelessQuitAfter 130
HOST3_PID=$LAST_PID
if wait_for "$HOST3" "\[PhazelessNet\] hosting port=$((PORT + 2))" 90 "the third host to listen"; then
  check "host: was told to have one skeleton" has "$HOST3" "\[PhazelessNet\] skeletons count=1"
  # (The host writes this line a moment after the one that was waited for: it is waited for too.)
  wait_for "$HOST3" "\[PhazelessNet\] spawned Skeleton net=[0-9]+ pos=4\.000,[-0-9.]+,8\.000" 20 "the host to spawn the skeleton at its spawn point (4, 8)" \
    && pass "host: spawned the skeleton at its spawn point (4, 8)"
  SKEL_NET=$(facts "$HOST3" "spawned Skeleton " | head -1 | value x net)
  DUMMY3_NET=$(facts "$HOST3" "spawned Dummy " | head -1 | value x net)
  D_NET=""
  # No -phazelessSkeletons here: this arena has the one skeleton the Sandbox scene asks for, offline.
  # Its player (the second in the session: it appears at -1.6, -0.8) walks 4 s north and a
  # little east, past the dummy at (0, 3.5) on its west side, into the skeleton's range, and
  # stands, looking north: the skeleton comes at it from the east. One straight walk from there
  # cannot both keep 1.5 m from the dummy and end 1 m inside the skeleton's 6 m (every 0.01 of
  # drift east is 4 cm nearer the dummy and 9 cm further inside): with 0.07 it passes the dummy
  # at 1.3 m and stops 1.0 m inside the range. (0 gives 1.6 m and 0.4 m, 0.1 gives 1.16 m and 1.3 m.)
  launch clientD -phazelessJoin "127.0.0.1:$((PORT + 2))" -phazelessBot 0.07,1,4 -phazelessTrace -phazelessQuitAfter 155
  D_PID=$LAST_PID
  if wait_for "$D" "\[PhazelessNet\] sees Player .* mine=1" 60 "client D to be in the session"; then
    D_NET=$(facts "$D" "sees Player .* mine=1" | head -1 | value x net)
    echo "      the skeleton is net=$SKEL_NET, client D's character is net=$D_NET"
    check "client D: sees the host's skeleton (net=$SKEL_NET)" has "$D" "sees Skeleton net=$SKEL_NET "
    check "host: the skeleton wears what the host was told (-phazelessSkeletonWears)" has "$HOST3" "\[PhazelessNet\] wears net=$SKEL_NET worn=mail\+helmet"
    check "client D: sees the same on it" has "$D" "\[PhazelessNet\] wears net=$SKEL_NET worn=mail\+helmet"
    check "client D: nobody else wears anything" test "$(count "$D" "\[PhazelessNet\] wears ")" -eq 1
    wait_for "$D" "sees .* chars=4" 10 "client D to see four characters (two players, the dummy, the skeleton)" \
      && pass "client D: sees four characters (two players, the dummy, the skeleton)"
    if wait_for "$HOST3" "\[PhazelessNet\] sword net=$SKEL_NET hit=$D_NET " 40 "the skeleton's sword to hit client D's player on the host"; then
      blow=$(facts "$HOST3" "\[PhazelessNet\] sword net=$SKEL_NET hit=$D_NET " | head -1)
      part=$(echo "$blow" | value x part); dmg=$(echo "$blow" | value x dmg)
      pass "host: the skeleton's sword (net=$SKEL_NET) hit client D's player (net=$D_NET) on $part for $dmg"
      wait_for "$D" "\[PhazelessNet\] damaged net=$D_NET part=$part dmg=$dmg" 5 "client D to be told of that blow ($part, $dmg)" \
        && pass "client D: was told of the same blow ($part, $dmg)"
      first=$(facts "$D" "\[PhazelessNet\] damaged net=$D_NET " | head -1 | sed "s/.*damaged //")
      if [ "$first" = "net=$D_NET part=$part dmg=$dmg" ]; then pass "client D: that was the first damage it saw on its player"; else fail "client D: the first damage it saw on its player was '$first'"; fi
    fi
    # An idle player has 100 health. From the side the skeleton's cut lands on the chest, for
    # about 40, and knocks the player down; it waits until the player is up before the next.
    D_DIED=""
    if wait_for "$HOST3" "\[PhazelessNet\] died net=$D_NET" 90 "the skeleton to kill client D's idle player"; then
      D_DIED=1   # (how many blows it took is counted below, when the logs are complete)
      wait_for "$D" "\[PhazelessNet\] died net=$D_NET" 5 "client D to see its player die" && pass "client D: saw its player die"
      if wait_for "$HOST3" "\[PhazelessNet\] revived net=$D_NET" 12 "client D's player to get up again on the host"; then
        pass "host: client D's player got up again"
        wait_for "$D" "\[PhazelessNet\] revived net=$D_NET" 5 "client D to see its player get up" && pass "client D: saw its player get up again"
      fi
    fi
    check "host: the skeleton's brain went for client D's player" has "$HOST3" "char net=$SKEL_NET kind=Skeleton .* phase=(Chase|WindUp|Cut|Recover) target=Net_Player_1"
    check "client D: shows the skeleton as a character like the others" has "$D" "char net=$SKEL_NET kind=Skeleton .* poses=[0-9]+"
  fi
  echo "== waiting for the third host to close and client D to go back offline and quit"
  wait_exit "$HOST3_PID" 150 "the third host"
  wait_exit "$D_PID" 60 "client D"
  # Who hit whom, counted now that the host and the client have stopped writing (a blow that
  # lands while a check reads the log is in one of its two counts and not in the other). And
  # only with both ids known: with an empty id every one of these would count nothing on both
  # sides and pass.
  if [ -z "$SKEL_NET" ] || [ -z "$D_NET" ]; then
    fail "the skeleton's net id ('$SKEL_NET') or client D's ('$D_NET') is not known: who hit whom in this round was not checked"
  else
    if [ -n "$D_DIED" ]; then
      # The blows that killed: the losses of health before the death. (The sword's own line
      # for a blow is written after the blow's "damaged" and, for the last one, after "died".)
      blows=$(count_before "$HOST3" "\[PhazelessNet\] died net=$D_NET" "\[PhazelessNet\] damaged net=$D_NET ")
      if [ "$blows" -ge 1 ]; then pass "host: the skeleton killed client D's player with $blows blow(s) of its sword"; else fail "host: client D's player died without a blow"; fi
      # Every one of them, in order, with the same bone and the same number on both sides.
      on_host=$(facts "$HOST3" "\[PhazelessNet\] damaged net=$D_NET " | sed "s/.*damaged //" | head -"$blows")
      on_client=$(facts "$D" "\[PhazelessNet\] damaged net=$D_NET " | sed "s/.*damaged //" | head -"$blows")
      if [ -n "$on_host" ] && [ "$on_host" = "$on_client" ]; then pass "client D: saw the same $blows blow(s) as the host, bone and damage"; else fail "client D: its blows differ from the host's: host '$on_host' client '$on_client'"; fi
    fi
    check "host: the skeleton's sword did hit client D's player" test "$(count "$HOST3" "\[PhazelessNet\] sword net=$SKEL_NET hit=$D_NET ")" -ge 1
    check "host: every loss of health of client D's player was a blow of the skeleton's sword" test "$(count "$HOST3" "\[PhazelessNet\] damaged net=$D_NET ")" -eq "$(count "$HOST3" "\[PhazelessNet\] sword net=$SKEL_NET hit=$D_NET ")"
    check "host: nobody's sword but the skeleton's hit anything" test "$(count "$HOST3" "\[PhazelessNet\] sword ")" -eq "$(count "$HOST3" "\[PhazelessNet\] sword net=$SKEL_NET ")"
    check "host: the skeleton's sword hit nobody but client D's player" test "$(count "$HOST3" "\[PhazelessNet\] sword net=$SKEL_NET ")" -eq "$(count "$HOST3" "\[PhazelessNet\] sword net=$SKEL_NET hit=$D_NET ")"
    check "host: the skeleton was never hurt" test "$(count "$HOST3" "\[PhazelessNet\] damaged net=$SKEL_NET ")" -eq 0
    check "client D: its own copies of the blades reported no hit" test "$(count "$D" "\[PhazelessNet\] sword ")" -eq 0
  fi
  # Client D's player walked past the dummy, not into it.
  if [ -z "$DUMMY3_NET" ]; then
    fail "the dummy's net id in the third round is not known"
  else
    pushed=$(travel "$HOST3" "net=$DUMMY3_NET")
    if less_than "$pushed" 0.1 && [ "$(count "$HOST3" "\[PhazelessNet\] damaged net=$DUMMY3_NET ")" -eq 0 ]; then pass "host: nobody touched the dummy (it moved $pushed m)"; else fail "host: the dummy was pushed $pushed m or hurt"; fi
  fi
  read pairs max where <<<"$(compare_traces "$HOST3" "$D")"
  if [ "$pairs" -ge 100 ] && less_than "$max" "$TOLERANCE"; then pass "client D vs host: $pairs (body, host time) pairs, max distance $max m (at $where)"; else fail "client D vs host: $pairs pairs, max distance $max m (at $where), tolerance $TOLERANCE"; fi
  moved=$(travel "$HOST3" "net=$SKEL_NET"); shown=$(travel "$D" "net=$SKEL_NET")
  if less_than 1 "$moved" && less_than 1 "$shown"; then pass "the skeleton went $moved m on the host and $shown m on client D"; else fail "the skeleton went $moved m on the host and $shown m on client D"; fi
  check "client D: is offline again with a player, a dummy and its own skeleton" has "$D" "\[PhazelessNet\] offline again player=.* dummy=1 skeletons=1"
  # (Only a line written after it went offline again: there are such lines from before the session too.)
  last=$(facts_after "$D" "\[PhazelessNet\] offline again " "\[PhazelessNet\] offlineSkeleton " | tail -1)
  height=$(echo "$last" | sed -n -E 's/.*pos=[^,]*,([^,]*),.*/\1/p')
  if [ -n "$last" ] && echo "$last" | grep -q "dead=0 limp=0 phase=Idle target=none" && between "${height:-0}" 0.90 1.05; then
    pass "client D: its offline skeleton stands idle after the session (pelvis height $height)"
  else
    fail "client D: offline skeleton after the session: '$last'"
  fi
  for f in "$HOST3" "$D"; do
    n=$(count "$f" "Exception: |\[PhazelessNet\] failed|Crash!!!")
    if [ "$n" -eq 0 ]; then pass "$(basename "$f"): no exception, crash or failure line"; else fail "$(basename "$f"): $n exception / failure line(s)"; facts "$f" "Exception: |\[PhazelessNet\] failed" | head -5; fi
  done
fi

# --- fourth round: no network, the scene's own skeleton against the offline player
echo
echo "== fourth round: offline, the player walks into the skeleton's range"
OFF="$OUT/offline.log"
launch offline -phazelessBot 0.45,0.9,2.2 -phazelessTrace -phazelessQuitAfter 115
OFF_PID=$LAST_PID
if wait_for "$OFF" "\[PhazelessNet\] offline bot who=Player" 90 "the offline player to be taken over by the script"; then
  wait_for "$OFF" "\[PhazelessNet\] offlineSkeleton who=Skeleton pos=(3\.9|4\.0)[0-9]*,[-0-9.]+,(7\.9|8\.0)[0-9]* " 10 "the offline scene to report its skeleton, standing at (4, 8)" \
    && pass "offline: the scene has one skeleton, standing at (4, 8)"
  if wait_for "$OFF" "\[PhazelessNet\] offline sword who=Skeleton hit=Player " 30 "the skeleton's sword to hit the offline player"; then
    blow=$(facts "$OFF" "\[PhazelessNet\] offline sword who=Skeleton hit=Player " | head -1)
    pass "offline: the skeleton's sword hit the player on $(echo "$blow" | value x part) for $(echo "$blow" | value x dmg)"
  fi
  OFF_DIED=""
  if wait_for "$OFF" "\[PhazelessNet\] offline died who=Player" 90 "the skeleton to kill the idle offline player"; then
    OFF_DIED=1
    wait_for "$OFF" "\[PhazelessNet\] offline revived who=Player" 12 "the offline player to get up again" && pass "offline: the player got up again"
  fi
fi
wait_exit "$OFF_PID" 150 "the offline player process"
# Counted now that the process has stopped writing: the sword's line for a blow comes after the
# blow's "damaged" line (and after "died", for the one that kills), and the skeleton goes on
# fighting the player that got up.
if [ -n "$OFF_DIED" ]; then
  blows=$(count_before "$OFF" "\[PhazelessNet\] offline died who=Player" "\[PhazelessNet\] offline damaged who=Player ")
  if [ "$blows" -ge 1 ]; then pass "offline: the skeleton killed the player with $blows blow(s) of its sword"; else fail "offline: the player died without a blow"; fi
  check "offline: every loss of health of the player was a blow of the skeleton's sword" test "$(count "$OFF" "\[PhazelessNet\] offline damaged who=Player ")" -eq "$(count "$OFF" "\[PhazelessNet\] offline sword who=Skeleton hit=Player ")"
fi
check "offline: the skeleton was never hurt" test "$(count "$OFF" "\[PhazelessNet\] offline damaged who=Skeleton ")" -eq 0
check "offline: the dummy was never hurt" test "$(count "$OFF" "\[PhazelessNet\] offline damaged who=Training Dummy ")" -eq 0
n=$(count "$OFF" "Exception: |\[PhazelessNet\] failed|Crash!!!")
if [ "$n" -eq 0 ]; then pass "offline.log: no exception, crash or failure line"; else fail "offline.log: $n exception / failure line(s)"; fi

# --- fifth round: the dungeon, host + client E clearing rooms, client F joining late
echo
echo "== fifth round: the dungeon in co-op on UDP port $((PORT + 3))"
DH="$OUT/dhost.log"; E="$OUT/dclientE.log"; F="$OUT/dclientF.log"
launch_dungeon dhost -phazelessHost "$((PORT + 3))" -phazelessDungeonSeed 12 -phazelessRooms 3 -phazelessEnemies ghouls -phazelessAutopilot -phazelessNoRewards -phazelessTrace -phazelessQuitAfter 150
DH_PID=$LAST_PID
if wait_for "$DH" "\[PhazelessNet\] floor epoch=1 " 90 "the dungeon host to build its floor"; then
  SIG1=$(facts "$DH" "\[PhazelessNet\] floor epoch=1 " | head -1 | value x signature)
  check "dungeon host: hosts the dungeon (generator in the hello), floor 1 of seed 12, signature $SIG1" has "$DH" "\[PhazelessNet\] floor epoch=1 floor=1 seed=12 signature=$SIG1 "
  launch_dungeon dclientE -phazelessJoin "127.0.0.1:$((PORT + 3))" -phazelessAutopilot -phazelessTrace -phazelessQuitAfter 140
  E_PID=$LAST_PID
  if wait_for "$E" "\[PhazelessNet\] built floor epoch=1 " 60 "client E to build the host's floor"; then
    check "client E: built floor 1 of seed 12 with the host's signature" has "$E" "\[PhazelessNet\] built floor epoch=1 floor=1 seed=12 signature=$SIG1 host=$SIG1 "
    wait_for "$DH" "\[PhazelessNet\] client id=1 built floor epoch=1 signature=$SIG1" 10 "the host to hear that client E built it" && pass "dungeon host: client E reported the same signature"
  fi
  if wait_for "$DH" "\[PhazelessDungeon\] cleared room=1" 90 "host and client E to clear room 1"; then
    pass "dungeon host: room 1 is clear"
    launch_dungeon dclientF -phazelessJoin "127.0.0.1:$((PORT + 3))" -phazelessTrace -phazelessQuitAfter 30
    F_PID=$LAST_PID
  fi
  wait_for "$DH" "\[PhazelessNet\] floor epoch=2 " 120 "the host to go down to floor 2" && pass "dungeon host: went down to floor 2"
  wait_for "$E" "\[PhazelessNet\] built floor epoch=2 " 20 "client E to follow to floor 2" && pass "client E: followed to floor 2"
fi
[ -n "$F_PID" ] && wait_exit "$F_PID" 90 "dungeon client F"
[ -n "$E_PID" ] && wait_exit "$E_PID" 170 "dungeon client E"
wait_exit "$DH_PID" 180 "the dungeon host"

# Counted once nobody writes any more.
SIG2=$(facts "$DH" "\[PhazelessNet\] floor epoch=2 " | head -1 | value x signature)
if [ -n "$SIG2" ]; then
  check "client E: built floor 2 (seed 13) with the host's signature $SIG2" has "$E" "\[PhazelessNet\] built floor epoch=2 floor=2 seed=13 signature=$SIG2 host=$SIG2 "
  check "client E: its run says floor 2 too" has "$E" "\[PhazelessDungeon\] floor=2 seed=13 .*signature=$SIG2 following=host"
fi
# The doors: what the host opened on floor 1, the client saw open, in the same order. (Door 0
# opens as the floor is built, on each side at its own moment: the doors after it are compared.)
floor1_doors() { # floor1_doors <log> <regex of the floor-1 line> <regex of the floor-2 line>
  awk -v a="$2" -v b="$3" '$0 ~ b { exit } go && /\[PhazelessDungeon\] door=[1-9][0-9]* open=True/ { sub(/\r$/, ""); sub(/.*door=/, "door="); print } $0 ~ a { go = 1 }' "$1" | tr '\n' ' '
}
host_doors=$(floor1_doors "$DH" "PhazelessNet. floor epoch=1 " "PhazelessNet. floor epoch=2 ")
client_doors=$(floor1_doors "$E" "PhazelessNet. built floor epoch=1 " "PhazelessNet. built floor epoch=2 ")
if [ -n "$host_doors" ] && [ "$host_doors" = "$client_doors" ]; then pass "client E saw the same doors open on floor 1 as the host, in the same order: $host_doors"; else fail "doors on floor 1: host '$host_doors' client E '$client_doors'"; fi
# Doors only ever open: a peer that saw one close was told about the wrong floor.
for f in "$DH" "$E" "$F"; do
  [ -f "$f" ] || continue
  check "$(basename "$f"): no door ever closed" test "$(count "$f" "\[PhazelessDungeon\] door=[0-9]+ open=False")" -eq 0
done
# The deaths: every skeleton that died on the host on floors 1 and 2 died on client E (the
# host may go on playing after E has left, so later floors are not compared).
# (Host side: also only before client E left, which may be before the host stops playing.)
upto3() { awk '/\[PhazelessNet\] (floor|built floor) epoch=3 |\[PhazelessNet\] client disconnected id=1 / { exit } { print }' "$1"; }
host_dead=$(upto3 "$DH" | grep -E "\[PhazelessNet\] died net=[0-9]+ kind=Skeleton" | tr -d '\r' | sed 's/.*died //' | sort -u | tr '\n' ' ')
client_dead=$(upto3 "$E" | grep -E "\[PhazelessNet\] died net=[0-9]+ kind=Skeleton" | tr -d '\r' | sed 's/.*died //' | sort -u | tr '\n' ' ')
if [ -n "$host_dead" ] && [ "$host_dead" = "$client_dead" ]; then pass "client E saw the same skeletons die as the host on floors 1-2: $host_dead"; else fail "skeleton deaths on floors 1-2: host '$host_dead' client E '$client_dead'"; fi
# Who they are: the host was told to have ghouls only, and nobody told the clients but the host.
for f in "$DH" "$E" "$F"; do
  [ -f "$f" ] || continue
  ghouls=$(count "$f" "\[PhazelessNet\] holds net=[0-9]+ kind=Skeleton enemy=ghoul mine=0 loadout=dagger")
  all=$(count "$f" "\[PhazelessNet\] holds net=[0-9]+ kind=Skeleton ")
  if [ "$ghouls" -ge 1 ] && [ "$ghouls" -eq "$all" ]; then pass "$(basename "$f"): every enemy is a ghoul with a dagger ($ghouls)"; else fail "$(basename "$f"): $ghouls ghoul(s) with a dagger among $all enemies"; fi
done
# Real blows: every loss of a skeleton's health on the host that a weapon made was a blow of a player's sword
# (hazards and cards hurt too: their lines say so, source=...; kicks and slams hurt nobody since protocol 15).
skel_ids=$(facts "$DH" "\[PhazelessNet\] spawned Skeleton net=" | value x net | sort -u)
player_ids=$(facts "$DH" "\[PhazelessNet\] spawned player net=" | value x net | sort -u | tr '\n' '|' | sed 's/|$//')
hurt=0; other=0; all_hurt=0
for id in $skel_ids; do
  hurt=$((hurt + $(count "$DH" "\[PhazelessNet\] damaged net=$id kind=Skeleton .*source=Weapon")))
  other=$((other + $(count "$DH" "\[PhazelessNet\] damaged net=$id kind=Skeleton .*source=(Kick|WallSlam|BodyHit|Crate|Burst|Spikes|FloorSpikes|Fire|Shock|Shove|Lightning|Cleave)")))
  all_hurt=$((all_hurt + $(count "$DH" "\[PhazelessNet\] damaged net=$id kind=Skeleton")))
done
# The players' blows on skeletons. An id is used again after a floor is gone, so it may be a player's on one
# floor and a skeleton's on the next, and players can hit each other: the line "damaged net=<id> kind=<kind>"
# that comes before a blow's own line says whose it was.
cut=$(tr -d '\r' < "$DH" | awk -v players="^net=($player_ids)\$" '
  /\[PhazelessNet\] damaged net=/ { for (i = 1; i < NF; i++) if ($i == "damaged") { id = $(i + 1); sub(/net=/, "", id); kind[id] = $(i + 2) } }
  /\[PhazelessNet\] sword net=/ { for (i = 1; i < NF; i++) if ($i == "sword" && $(i + 1) ~ players) { id = $(i + 2); sub(/hit=/, "", id); if (kind[id] == "kind=Skeleton") n++ } }
  END { print n + 0 }')
# (A skeleton that fell out of the dungeon is killed with one hit that is no blow: logged as "lost skeleton".)
lost=$(count "$DH" "\[PhazelessDungeon\] lost skeleton=")
if [ "$hurt" -ge 2 ] && [ "$hurt" -eq $((cut + lost)) ]; then pass "dungeon host: the skeletons lost health $hurt time(s): $cut sword blow(s), $lost fall(s) out of the dungeon"; else fail "dungeon host: skeletons hurt $hurt time(s), sword blows on them $cut, lost $lost"; fi
if [ "$all_hurt" -eq $((hurt + other)) ]; then pass "dungeon host: $other more loss(es) of a skeleton's health to hazards and cards, each with its source"; else fail "dungeon host: skeletons hurt $all_hurt time(s), $hurt by weapons, $other by the rest"; fi
# Since 19 December (protocol 15) the kick and what it throws hurt nobody: no loss of health with such a source.
kicked=$(count "$DH" "\[PhazelessNet\] damaged net=[0-9]+ kind=[A-Za-z]+ .*source=(Kick|WallSlam|BodyHit|Crate|Burst)")
kicks=$(count "$DH" "\[PhazelessDungeon\] kick by=")
check "dungeon host: $kicks kick(s), none of them nor any slam hurt anybody" test "$kicked" -eq 0
read pairs max where <<<"$(compare_traces "$DH" "$E")"
# (Bodies are kicked into walls here: the sharpest stop there is. Seen: 0.044 m for one sample at a wall slam.)
if [ "$pairs" -ge 100 ] && less_than "$max" "$THROWN_TOLERANCE"; then pass "client E vs dungeon host: $pairs (body, host time) pairs, max distance $max m (at $where)"; else fail "client E vs dungeon host: $pairs pairs, max distance $max m (at $where), tolerance $THROWN_TOLERANCE"; fi
# The late joiner: the cleared state at once.
if [ -n "$F_PID" ]; then
  check "client F (late): built the floor the others were on" has "$F" "\[PhazelessNet\] built floor epoch=[0-9]+ floor=[0-9]+ seed=1[23] signature=([0-9A-F]+) host=\1 "
  check "client F (late): got room 1 as cleared" has "$F" "\[PhazelessDungeon\] cleared room=1"
  check "client F (late): got door 1 open" has "$F" "\[PhazelessDungeon\] door=1 open=True"
  check "client F (late): sees a dead skeleton" has "$F" "\[PhazelessNet\] char net=[0-9]+ kind=Skeleton .* dead=1"
  check "client F (late): never thought a skeleton alive that the host had dead before it came" test "$(count "$F" "\[PhazelessNet\] revived net=[0-9]+ kind=Skeleton")" -eq 0
fi
for f in "$DH" "$E" "$F"; do
  [ -f "$f" ] || continue
  n=$(count "$f" "Exception: |\[PhazelessNet\] failed|Crash!!!|built a different dungeon")
  if [ "$n" -eq 0 ]; then pass "$(basename "$f"): no exception, crash or failure line"; else fail "$(basename "$f"): $n exception / failure line(s)"; facts "$f" "Exception: |\[PhazelessNet\] failed" | head -5; fi
done

# --- sixth round: what the dead drop, picked up by the host's player and by a client's
# (with -phazelessDropAll: the dead drop everything, as when this round was written; the rare
# loot of the game is tested by the PlayMode tests)
echo
echo "== sixth round: weapons and shields picked up in the dungeon, on UDP port $((PORT + 4))"
IH="$OUT/ihost.log"; G="$OUT/iclientG.log"; L="$OUT/iclientL.log"
launch_dungeon ihost -phazelessHost "$((PORT + 4))" -phazelessDungeonSeed 12 -phazelessRooms 4 -phazelessAutopilot -phazelessAutoTake -phazelessNoRewards -phazelessDropAll -phazelessQuitAfter 110
IH_PID=$LAST_PID; G_PID=""; L_PID=""
if wait_for "$IH" "\[PhazelessNet\] floor epoch=1 " 90 "the sixth round's host to build its floor"; then
  # The client says it starts with a halberd: the two players then want different things, and a shield costs it the halberd.
  launch_dungeon iclientG -phazelessJoin "127.0.0.1:$((PORT + 4))" -phazelessAutopilot -phazelessAutoTake -phazelessLoadout halberd -phazelessQuitAfter 100
  G_PID=$LAST_PID
  wait_for "$G" "\[PhazelessNet\] holds net=[0-9]+ kind=Player mine=1 " 60 "client G to have a player"
  G_NET=$(facts "$G" "\[PhazelessNet\] holds net=[0-9]+ kind=Player mine=1 " | head -1 | value x net)
  wait_for "$IH" "\[PhazelessNet\] holds net=$G_NET kind=Player mine=0 loadout=halberd" 20 "the host to give client G the halberd it starts with" && pass "dungeon host: client G (net=$G_NET) starts with the halberd it asked for"
  wait_for "$IH" "\[PhazelessDungeon\] item id=[0-9]+ kind=[a-z]+ dropped" 90 "a dead skeleton to drop its weapon" && pass "dungeon host: a dead skeleton dropped its weapon"
  wait_for "$IH" "\[PhazelessDungeon\] item id=[0-9]+ .*taken by=Net_Player_0" 90 "the host's player to pick something up" && pass "dungeon host: its own player picked something up"
  wait_for "$IH" "\[PhazelessDungeon\] item id=[0-9]+ .*taken by=Net_Player_1" 90 "client G's player to pick something up" && pass "dungeon host: client G's player picked something up"
  launch_dungeon iclientL -phazelessJoin "127.0.0.1:$((PORT + 4))" -phazelessQuitAfter 18
  L_PID=$LAST_PID
fi
[ -n "$L_PID" ] && wait_exit "$L_PID" 60 "dungeon client L"
[ -n "$G_PID" ] && wait_exit "$G_PID" 130 "dungeon client G"
wait_exit "$IH_PID" 140 "the sixth round's host"
taken=$(facts "$IH" "\[PhazelessDungeon\] item id=[0-9]+ .*taken by=Net_Player_1" | head -1)
got=$(echo "$taken" | value x holds)
if [ -n "$got" ]; then
  item=$(echo "$taken" | value x id)
  check "client G: saw its own hands hold the $got it was given" has "$G" "\[PhazelessNet\] holds net=$G_NET kind=Player mine=1 loadout=${got/+/\\+}"
  check "host: item $item was given once only" test "$(count "$IH" "\[PhazelessDungeon\] item id=$item .*taken by=")" -eq 1
fi
other=$(facts "$IH" "\[PhazelessDungeon\] item id=[0-9]+ .*taken by=Net_Player_0" | head -1 | value x holds)
[ -n "$other" ] && check "client G: saw the host's player hold its $other" has "$G" "\[PhazelessNet\] holds net=[0-9]+ kind=Player mine=0 loadout=${other/+/\\+}"
# Every item a client saw at rest lay there on the host too.
for f in "$G" "$L"; do
  [ -f "$f" ] || continue
  read n max <<<"$(awk '
    { sub(/\r$/, "") }
    / lies epoch=/ { split($6, a, "="); split(a[2], p, ","); key = $3 " " $4 " " $5
      if (FNR == NR) { m[key]++; i = m[key]; x[key, i] = p[1]; y[key, i] = p[2]; z[key, i] = p[3]; next }
      best = 999; for (i = 1; i <= m[key]; i++) { d = sqrt((p[1] - x[key, i]) ^ 2 + (p[2] - y[key, i]) ^ 2 + (p[3] - z[key, i]) ^ 2); if (d < best) best = d }
      n++; if (best > max) max = best }
    END { printf "%d %.4f\n", n, max }' "$IH" "$f")"
  if [ "${n:-0}" -ge 3 ] && less_than "$max" "$TOLERANCE"; then pass "$(basename "$f"): $n sightings of items at rest, at most $max m from the host's"; else fail "$(basename "$f"): $n sightings of items at rest, at most $max m from the host's, tolerance $TOLERANCE"; fi
done
for f in "$IH" "$G" "$L"; do
  [ -f "$f" ] || continue
  n=$(count "$f" "Exception: |\[PhazelessNet\] failed|\[PhazelessDungeon\] failed|Crash!!!|items .*malformed=[1-9]")
  if [ "$n" -eq 0 ]; then pass "$(basename "$f"): no exception, crash, failure or malformed item message"; else fail "$(basename "$f"): $n such line(s)"; facts "$f" "Exception: |failed|malformed=[1-9]" | head -5; fi
done

# --- seventh round: the end of a run in co-op, a joiner on the end screen, and the next run
echo
echo "== seventh round: the end of a run in co-op, on UDP port $((PORT + 5))"
RH="$OUT/rhost.log"; RJ="$OUT/rclientJ.log"; RK="$OUT/rclientK.log"
launch_dungeon rhost -phazelessHost "$((PORT + 5))" -phazelessDungeonSeed 30 -phazelessRooms 3 -phazelessPlayerHealth 3 -phazelessAutopilot -phazelessNoRewards -phazelessAutoRestart 25 -phazelessQuitAfter 170
RH_PID=$LAST_PID; RJ_PID=""; RK_PID=""
if wait_for "$RH" "\[PhazelessNet\] floor epoch=1 " 90 "the seventh round's host to build its floor"; then
  check "run host: a run of 5 floors begins on seed 30" has "$RH" "\[PhazelessDungeon\] run begins seed=30 floors=5"
  launch_dungeon rclientJ -phazelessJoin "127.0.0.1:$((PORT + 5))" -phazelessAutopilot -phazelessQuitAfter 160
  RJ_PID=$LAST_PID
  wait_for "$RJ" "\[PhazelessNet\] run told phase=playing seed=30 " 60 "client J to be told the run" && pass "client J: told the run (seed 30, playing)"
  if wait_for "$RH" "\[PhazelessDungeon\] run over result=lost" 120 "both players to be down at once"; then
    pass "run host: the run is lost once everybody is down: $(facts "$RH" "\[PhazelessDungeon\] run over result=lost" | head -1 | sed 's/.*run over //')"
    wait_for "$RJ" "\[PhazelessDungeon\] run over \(as the host says\) result=lost" 10 "client J to be told the run is over" && pass "client J: told the run is over"
    launch_dungeon rclientK -phazelessJoin "127.0.0.1:$((PORT + 5))" -phazelessQuitAfter 45
    RK_PID=$LAST_PID
    wait_for "$RK" "\[PhazelessNet\] run told phase=lost seed=30 " 25 "client K (joining on the end screen) to be told the run is over" && pass "client K: joined on the end screen and was told the run is over"
    wait_for "$RH" "\[PhazelessNet\] new run seed=30 floor=1 run=2" 40 "the host to begin the next run" && pass "run host: began the next run (same seed: it was given)"
    # (Its floor's epoch depends on how far the lost run went: the first floor built after the end.)
    wait_after "$RJ" "\[PhazelessDungeon\] run over \(as the host says\)" "\[PhazelessNet\] built floor epoch=[0-9]+ floor=1 seed=30 " 20 "client J to build the next run's floor" && pass "client J: built the next run's first floor"
    wait_for "$RJ" "\[PhazelessNet\] run told phase=playing seed=30 floor=1 .*seconds=0" 20 "client J to be told the next run plays" && pass "client J: told the next run is on"
    [ -f "$RK" ] && wait_after "$RK" "\[PhazelessDungeon\] run over \(as the host says\)" "\[PhazelessNet\] built floor epoch=[0-9]+ floor=1 seed=30 " 20 "client K to build the next run's floor" && pass "client K: built the next run's first floor"
  fi
fi
[ -n "$RK_PID" ] && wait_exit "$RK_PID" 90 "run client K"
[ -n "$RJ_PID" ] && wait_exit "$RJ_PID" 190 "run client J"
wait_exit "$RH_PID" 200 "the seventh round's host"
downs=$(count "$RH" "\[PhazelessDungeon\] down player=")
if [ "$downs" -ge 2 ]; then pass "run host: players went down $downs time(s), raised $(count "$RH" "\[PhazelessDungeon\] raised player=") time(s)"; else fail "run host: players went down $downs time(s)"; fi
check "run host: nobody got up by themselves (no revived player but by a raise)" test "$(count "$RH" "\[PhazelessNet\] revived net=[0-9]+ kind=Player")" -le "$(count "$RH" "\[PhazelessDungeon\] raised player=")"
for f in "$RH" "$RJ" "$RK"; do
  [ -f "$f" ] || continue
  n=$(count "$f" "Exception: |\[PhazelessNet\] failed|\[PhazelessDungeon\] failed|Crash!!!|built a different dungeon")
  if [ "$n" -eq 0 ]; then pass "$(basename "$f"): no exception, crash or failure line"; else fail "$(basename "$f"): $n such line(s)"; facts "$f" "Exception: |failed" | head -5; fi
done

# --- eighth round: rewards between rooms in co-op, a late joiner
echo
echo "== eighth round: rewards between rooms in co-op, on UDP port $((PORT + 6))"
WH="$OUT/whost.log"; WM="$OUT/wclientM.log"; WN="$OUT/wclientN.log"
launch_dungeon whost -phazelessHost "$((PORT + 6))" -phazelessDungeonSeed 12 -phazelessRooms 4 -phazelessPlayerHealth 2000 -phazelessAutopilot -phazelessQuitAfter 150
WH_PID=$LAST_PID; WM_PID=""; WN_PID=""
if wait_for "$WH" "\[PhazelessNet\] floor epoch=1 " 90 "the eighth round's host to build its floor"; then
  launch_dungeon wclientM -phazelessJoin "127.0.0.1:$((PORT + 6))" -phazelessAutopilot -phazelessQuitAfter 140
  WM_PID=$LAST_PID
  wait_for "$WM" "\[PhazelessNet\] built floor epoch=1 " 60 "client M to build the host's floor" && pass "client M: built the host's floor"
  if wait_for "$WH" "\[PhazelessDungeon\] reward offered slot=1 room=" 120 "client M's player to be offered a reward"; then
    pass "reward host: offered client M its own cards: $(facts "$WH" "\[PhazelessDungeon\] reward offered slot=1 " | head -1 | sed 's/.*reward offered //')"
    FIRST_ROOM=$(facts "$WH" "\[PhazelessDungeon\] reward offered slot=1 " | head -1 | value x room)
    FIRST_FLOOR=$(facts "$WH" "\[PhazelessDungeon\] reward offered slot=1 " | head -1 | value x floor)
    check "reward host: offered its own player cards for room $FIRST_ROOM too" has "$WH" "\[PhazelessDungeon\] reward offered slot=0 room=$FIRST_ROOM "
    launch_dungeon wclientN -phazelessJoin "127.0.0.1:$((PORT + 6))" -phazelessQuitAfter 25
    WN_PID=$LAST_PID
    wait_for "$WH" "\[PhazelessDungeon\] reward taken slot=0 " 90 "the host's player to take a reward" && pass "reward host: its own player took $(facts "$WH" "\[PhazelessDungeon\] reward taken slot=0 " | head -1 | value x card)"
    wait_for "$WM" "\[PhazelessNet\] asks for reward room=" 90 "client M to ask for a reward" && pass "client M: asked the host for a card"
    wait_for "$WH" "\[PhazelessDungeon\] reward taken slot=1 " 30 "the host to give client M its card" && pass "reward host: gave client M $(facts "$WH" "\[PhazelessDungeon\] reward taken slot=1 " | head -1 | value x card)"
  fi
fi
[ -n "$WN_PID" ] && wait_exit "$WN_PID" 60 "reward client N"
[ -n "$WM_PID" ] && wait_exit "$WM_PID" 170 "reward client M"
wait_exit "$WH_PID" 180 "the eighth round's host"
if [ -n "$FIRST_ROOM" ]; then
  check "reward host: client N (late) was offered nothing of room $FIRST_ROOM of floor $FIRST_FLOOR, cleared before it came" test "$(count "$WH" "\[PhazelessDungeon\] reward offered slot=2 room=$FIRST_ROOM floor=$FIRST_FLOOR ")" -eq 0
fi
check "reward host: no card was given twice in one room to one player" test "$(facts "$WH" "\[PhazelessDungeon\] reward taken " | sed -E 's/.*(slot=[0-9]+ room=[0-9]+ floor=[0-9]+).*/\1/' | sort | uniq -d | wc -l)" -eq 0
check "reward host: nothing was refused for a forged or broken reason" test "$(count "$WH" "\[PhazelessDungeon\] reward refused .*why=(BadCard|NoOffer)")" -eq 0
for f in "$WH" "$WM" "$WN"; do
  [ -f "$f" ] || continue
  n=$(count "$f" "Exception: |\[PhazelessNet\] failed|\[PhazelessDungeon\] failed|Crash!!!|built a different dungeon")
  if [ "$n" -eq 0 ]; then pass "$(basename "$f"): no exception, crash or failure line"; else fail "$(basename "$f"): $n such line(s)"; facts "$f" "Exception: |failed" | head -5; fi
done

echo
echo "== sounds and effects: one duel, and everybody's count"
launch_dungeon duel -phazelessDuel skeleton,autopilot -phazelessDuelSeed 3 -phazelessDuelRounds 1 -phazelessQuitAfter 60
wait_exit "$LAST_PID" 90 "the duel"
for f in "$OUT"/duel.log "$HOST" "$A" "$C" "$HOST3" "$D" "$OFF" "$OUT"/dhost.log "$OUT"/dclientE.log "$IH" "$G"; do
  [ -f "$f" ] || { fail "$(basename "$f") is missing"; continue; }
  check "$(basename "$f"): told of $(facts "$f" "\[PhazelessFeedback\] told of" | sed -E 's/.*told of ([0-9]+).*/\1/' | tail -1) events to hear and see, and played none of them" has "$f" "\[PhazelessFeedback\] told of [1-9][0-9]* events, 0 heard, 0 seen"
done

echo
if [ "$FAILED" -eq 0 ]; then echo "net-smoke-test: ALL CHECKS PASSED"; else echo "net-smoke-test: $FAILED CHECK(S) FAILED (logs in $OUT)"; fi
exit $((FAILED > 0))
