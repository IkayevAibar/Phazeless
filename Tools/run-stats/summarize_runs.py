#!/usr/bin/env python3
"""Compare Phazeless run logs side by side.

Usage:
    python summarize_runs.py <file.jsonl | folder> [...] [--check]

Every run the game plays writes one JSON Lines file (one event per line) into
its "runs" folder (on Windows: %USERPROFILE%/AppData/LocalLow/<company>/Phazeless/runs,
or the folder given by -phazelessRunLogDir). Give this script files or folders;
it prints one row per run: result, floor, time, kills, damage taken and dealt,
accuracy, parries, deaths, time in fights / walking / menus, the longest kill.

--check also adds up the events and says whether they agree with the run's
last line and with the health the players lost (for testing the log itself).

Only the standard library; Python 3.7 or newer.
"""
import json
import os
import sys


def read_events(path):
    events = []
    bad = 0
    with open(path, encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            try:
                events.append(json.loads(line))
            except ValueError:
                bad += 1  # a run cut short by a crash may end in half a line
    return events, bad


def files_of(args):
    out = []
    for a in args:
        if os.path.isdir(a):
            for name in sorted(os.listdir(a)):
                if name.endswith(".jsonl"):
                    out.append(os.path.join(a, name))
        elif a.endswith(".jsonl") and os.path.isfile(a):
            out.append(a)
        else:
            print("not a run log or folder: %s" % a, file=sys.stderr)
    return out


def clock(seconds):
    s = int(seconds or 0)
    return "%d:%02d" % (s // 60, s % 60) if s < 3600 else "%d:%02d:%02d" % (s // 3600, s // 60 % 60, s % 60)


def summarize(events):
    r = {"result": "?", "floor": 0, "floors": 0, "seconds": 0.0, "kills": 0, "deaths": 0, "taken": 0.0, "dealt": 0.0,
         "swings": 0, "hits": 0, "cancelled": 0, "parries": 0, "combat": 0.0, "walk": 0.0, "menu": 0.0, "slowest_kill": 0.0,
         "seed": "?", "role": "?", "drops": 0, "boss": None}
    players = set()
    r["custom"] = {}
    own = {"run_begin", "run_end", "floor_begin", "floor_end", "body", "room_woke", "room_cleared", "boss_begin", "boss_end", "hit", "swing",
           "clash", "parry", "block", "guard_break", "knockdown", "death", "raised", "heal", "loot", "drop", "pickup", "reward_offer",
           "reward_choice", "sample", "display", "hitch"}
    frames = frame_ms = worst = 0.0
    hitches = 0
    for e in events:
        ev = e.get("ev")
        if ev not in own:
            r["custom"][ev] = r["custom"].get(ev, 0) + 1  # events of the combat code's own (RunLog.Record)
        if ev == "run_begin":
            r["seed"] = e.get("seed")
            r["role"] = e.get("role")
            r["floors"] = e.get("floors", 0)
        elif ev == "floor_begin":
            r["floor"] = max(r["floor"], e.get("floor", 0))
        elif ev == "hit":
            lost = e.get("lost", e.get("final")) or 0  # what the health lost (a killing blow: what was left)
            if e.get("to_kind") == "player":
                r["taken"] += lost
            elif e.get("by_kind") == "player":
                r["dealt"] += lost
        elif ev == "swing":
            r["swings"] += 1
            if e.get("result") == "hit":
                r["hits"] += 1
            elif e.get("result") == "cancelled":
                r["cancelled"] += 1
        elif ev == "parry" and str(e.get("who", "")).startswith("P"):
            r["parries"] += 1
        elif ev == "death":
            if e.get("kind") == "player":
                r["deaths"] += 1
            elif str(e.get("killer") or "").startswith("P"):
                r["kills"] += 1
                r["slowest_kill"] = max(r["slowest_kill"], e.get("fight_s") or 0)
        elif ev == "loot" and e.get("item"):
            r["drops"] += 1
        elif ev == "boss_end":
            r["boss"] = e.get("fight_s")
        elif ev == "sample":
            for p in e.get("players", []):
                players.add(p.get("id"))
            f = e.get("frame") or {}
            if f.get("n") and e.get("mode") != "menu":
                frames += f["n"]
                frame_ms += f["n"] * f.get("avg_ms", 0.0)
                worst = max(worst, f.get("worst_ms", 0.0))
        elif ev == "hitch":
            hitches += 1
        elif ev == "run_end":
            r["result"] = e.get("result", "?")
            r["seconds"] = e.get("seconds", 0.0)
            r["combat"] = e.get("combat_s", 0.0)
            r["walk"] = e.get("walk_s", 0.0)
            r["menu"] = e.get("menu_s", 0.0)
            r["floor"] = max(r["floor"], e.get("floor", 0))
    if r["result"] == "?" and events:
        r["seconds"] = events[-1].get("t", 0.0)
        r["result"] = "cut-short"
    r["players"] = max(1, len(players))
    r["fps"] = (1000.0 * frames / frame_ms) if frame_ms > 0 else None  # (logs from before frame times: none)
    r["worst_frame"] = worst
    r["hitches"] = hitches
    return r


def check(events):
    """Do the events add up? Returns a list of problems (empty: they do)."""
    problems = []
    end = next((e for e in events if e.get("ev") == "run_end"), None)
    if end is None:
        return ["no run_end line (the run was cut short)"]
    t_prev = -1.0
    for e in events:
        t = e.get("t", 0.0)
        if t + 1e-6 < t_prev:
            problems.append("time goes back at %s (%.2f < %.2f)" % (e.get("ev"), t, t_prev))
            break
        t_prev = t
    s = summarize(events)
    for key, mine in (("taken", s["taken"]), ("dealt", s["dealt"]), ("kills", s["kills"]), ("swings", s["swings"])):
        theirs = end.get(key)
        if theirs is None:
            continue
        if abs(theirs - mine) > max(1.0, 0.01 * abs(theirs)):
            problems.append("%s: events say %.1f, the last line %.1f" % (key, mine, theirs))
    if abs(end.get("seconds", 0) - t_prev) > 1.5:
        problems.append("seconds: last line %.1f, last event at %.1f" % (end.get("seconds", 0), t_prev))
    # Health: every blow on a player took from its two pools exactly what its line says it did
    # (pools as the last blow, sample or new body left them; heals and raises happen in between).
    pools = {}
    checked = mismatched = 0
    for e in events:
        ev = e.get("ev")
        if ev == "body":
            pools[e["who"]] = (e.get("hp"), e.get("hp"))
        elif ev == "sample":
            for p in e.get("players", []):
                pools[p.get("id")] = (p.get("wounds"), p.get("daze"))
        elif ev in ("heal", "raised"):
            pools.pop(e.get("who"), None)
        elif ev == "hit" and e.get("to_kind") == "player":
            hp = e.get("hp") or {}
            before = pools.get(e.get("to"))
            if before is not None and None not in before:
                checked += 1
                if abs(before[0] - (e.get("wound") or 0) - hp.get("wounds", 0)) > 0.25 or abs(before[1] - (e.get("daze") or 0) - hp.get("daze", 0)) > 0.25:
                    mismatched += 1
            pools[e.get("to")] = (hp.get("wounds"), hp.get("daze"))
    if mismatched:
        problems.append("health: %d of %d blows on players do not match what the pools lost" % (mismatched, checked))
    return problems


def main(argv):
    do_check = "--check" in argv
    args = [a for a in argv if a != "--check"]
    if not args:
        print(__doc__)
        return 2
    try:
        sys.stdout.reconfigure(encoding="utf-8")
    except AttributeError:
        pass
    rows = []
    for path in files_of(args):
        events, bad = read_events(path)
        s = summarize(events)
        s["name"] = os.path.basename(path)[:-6]
        s["bad"] = bad
        if do_check:
            s["problems"] = check(events)
        rows.append(s)
    if not rows:
        print("no runs found")
        return 1
    head = ("run", "role", "result", "floor", "time", "kills", "deaths", "taken", "dealt", "accuracy", "parries", "fight/walk/menu", "drops", "slowest kill", "boss fight", "fps", "worst frame", "hitches")
    table = []
    for s in rows:
        counted = s["swings"] - s["cancelled"]
        all_t = (s["combat"] + s["walk"] + s["menu"]) or 1.0
        table.append((
            s["name"], s["role"] or "?", s["result"], "%s/%s" % (s["floor"], s["floors"]), clock(s["seconds"]),
            str(s["kills"]), str(s["deaths"]), "%.0f" % s["taken"], "%.0f" % s["dealt"],
            ("%d%%" % round(100.0 * s["hits"] / counted)) if counted else "-", str(s["parries"]),
            "%d/%d/%d%%" % (round(100 * s["combat"] / all_t), round(100 * s["walk"] / all_t), round(100 * s["menu"] / all_t)),
            str(s["drops"]), "%.1f s" % s["slowest_kill"], ("%.0f s" % s["boss"]) if s["boss"] is not None else "-",
            ("%.0f" % s["fps"]) if s["fps"] else "-", ("%.0f ms" % s["worst_frame"]) if s["fps"] else "-", str(s["hitches"]) if s["fps"] else "-",
        ))
    widths = [max(len(h), *(len(row[i]) for row in table)) for i, h in enumerate(head)]
    print("  ".join(h.ljust(w) for h, w in zip(head, widths)))
    for row in table:
        print("  ".join(c.ljust(w) for c, w in zip(row, widths)))
    if len(rows) > 1:
        n = len(rows)
        print("mean: kills %.1f, taken %.0f, dealt %.0f, time %s" % (
            sum(s["kills"] for s in rows) / n, sum(s["taken"] for s in rows) / n, sum(s["dealt"] for s in rows) / n,
            clock(sum(s["seconds"] for s in rows) / n)))
    for s in rows:
        if s["custom"]:
            print("%s: other events: %s" % (s["name"], ", ".join("%s x%d" % kv for kv in sorted(s["custom"].items()))))
    status = 0
    for s in rows:
        if s["bad"]:
            print("%s: %d unreadable line(s)" % (s["name"], s["bad"]))
        if do_check:
            if s["problems"]:
                status = 1
                for p in s["problems"]:
                    print("%s: %s" % (s["name"], p))
            else:
                print("%s: the events add up" % s["name"])
    return status


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
