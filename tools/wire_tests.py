"""Automated wire tests for the Liftoff side of the passthrough (docs/DRONE_CONTRACT.md).

  python -I tools/wire_tests.py [--only NAME[,NAME...]]

Needs Liftoff running a free flight with the Skyeliner and the passthrough plugin, and NOTHING else on UDP port 47630
(so the Unity viewer must not be in Play mode and the Valheim plugin must not be running). Each scenario drives
tools/fakepeer_drone.py as a fake host, reads what Liftoff reports, and checks it. Liftoff is left unlinked.
Exit code 0 when everything passed.
"""
import os
import re
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
FAKE = os.path.join(HERE, "fakepeer_drone.py")

POSE = re.compile(r"^\[\s*([\d.]+)\] pose\s+[\d.]+/s flags ([01]+) pos .* above pad\s*([+-]?[\d.]+) m, \|v\| ([\d.]+) m/s")
STATUS = re.compile(r"^\[\s*([\d.]+)\] status (\d): (.*)$")
OBJECTS = re.compile(r"^\[\s*([\d.]+)\] \(\+\s*([\d.]+)s after link\) Liftoff reports objects (\d+)")
PORTAL_LANDED = re.compile(r"^\[\s*([\d.]+)\] PORTAL_LANDED \([^)]+\) target \([^)]+\) err ([\d.]+) m")


def run(args, seconds):
    cmd = [sys.executable, "-I", FAKE, "valheim"] + args + ["--seconds", str(seconds)]
    out = subprocess.run(cmd, capture_output=True, text=True, timeout=seconds + 40)
    lines = (out.stdout + out.stderr).splitlines()
    poses, statuses, objects = [], [], []
    for ln in lines:
        m = POSE.match(ln)
        if m:
            poses.append((float(m.group(1)), int(m.group(2), 2), float(m.group(3)), float(m.group(4))))
        m = STATUS.match(ln)
        if m:
            statuses.append((float(m.group(1)), int(m.group(2)), m.group(3)))
        m = OBJECTS.match(ln)
        if m:
            objects.append((float(m.group(2)), int(m.group(3))))
    return lines, poses, statuses, objects


def above_at(poses, t, tol=1.2):
    near = [p for p in poses if abs(p[0] - t) <= tol and p[1] & 4]   # flag 4 = spawned
    return near[-1][2] if near else None


class Result:
    def __init__(self):
        self.passed = 0
        self.failed = 0

    def check(self, what, ok, detail=""):
        if ok:
            self.passed += 1
        else:
            self.failed += 1
        print(f"  {'PASS' if ok else 'FAIL'}  {what}" + (f"   ({detail})" if detail else ""))


def preflight(res):
    print("preflight: Liftoff is answering in a free flight")
    lines, poses, statuses, _ = run([], 4)
    alive = bool(statuses)
    res.check("Liftoff answers on the wire", alive, "no status in 4 s: is Liftoff running the plugin, and is port 47630 free?")
    in_flight = alive and statuses[-1][1] != 0
    res.check("Liftoff is in a free flight", in_flight, statuses[-1][2] if statuses else "")
    # Poses come from Liftoff's physics step: none means the game is paused (pause menu open, or game time stopped).
    flowing = len(poses) >= 2
    res.check("Liftoff's physics is running (pose stream, not paused)", flowing,
              "no poses in 4 s: close Liftoff's pause menu / click into the Liftoff window, then rerun" if not flowing else f"{len(poses)} pose reports")
    return alive and in_flight and flowing


def t_hold(res):
    print("launch hold: drone waits 1.5 m above the pad and stays linked (gate mode)")
    lines, poses, statuses, _ = run(["--link", "--ground-gate", "--mesh-ground"], 16)
    h = above_at(poses, 14.0)
    res.check("drone is 1.4 to 1.6 m above the pad after 14 s", h is not None and 1.4 <= h <= 1.6, f"{h}")
    still = [p for p in poses if p[0] >= 4 and (p[1] & 4)]
    res.check("drone never moves while held", bool(still) and max(p[3] for p in still) < 0.2,
              f"max speed {max((p[3] for p in still), default=0):.2f} m/s")
    res.check("status says to raise the throttle", any("raise the throttle" in s[2] for s in statuses))
    res.check("link is never lost ('no drone found' absent)", not any("no drone found" in s[2] for s in statuses))


def t_release(res):
    print("launch release: ForceLaunch drops the drone onto the ground")
    lines, poses, statuses, _ = run(["--link", "--ground-gate", "--mesh-ground", "--force-launch", "5"], 13)
    before = above_at(poses, 4.0)
    after = above_at(poses, 12.0)
    res.check("held at 1.5 m before the release", before is not None and 1.4 <= before <= 1.6, f"{before}")
    res.check("on the ground (within 0.15 m of the pad) after it", after is not None and abs(after) <= 0.15, f"{after}")


def t_ground_drop(res):
    print("ground drop: Liftoff reports and holds when the host loses the ground")
    lines, poses, statuses, _ = run(["--link", "--ground-gate", "--mesh-ground", "--ground-drop", "5"], 12)
    res.check("status names the missing ground during the drop", any("no ground" in s[2] for s in statuses),
              "; ".join(sorted({s[2][:40] for s in statuses})[:4]))
    h = above_at(poses, 11.0)
    res.check("drone is still linked and held at the end", h is not None and 1.4 <= h <= 1.6, f"{h}")


def t_far_objects(res):
    print("negative radius: an unlisted far tile is removed at once (the invisible floor)")
    lines, poses, statuses, objects = run(["--link", "--ground-gate", "--mesh-ground", "--far-test", "neg"], 14)
    three = [o for o in objects if o[1] == 3]
    two_after = [o for o in objects if o[1] == 2 and three and o[0] > three[0][0]]
    res.check("Liftoff first reports 3 objects", bool(three), str(objects))
    res.check("then drops to 2 within 3 s of the host no longer listing the far tile (listed until +6 s)",
              bool(two_after) and two_after[0][0] <= 9.0, f"dropped at +{two_after[0][0] if two_after else None} s")


def t_legacy(res):
    print("legacy host (Valheim style, no ground gate): unchanged behaviour")
    lines, poses, statuses, _ = run(["--link"], 12)
    h = above_at(poses, 11.0)
    res.check("drone placed on the pad, not held up (within 0.3 m)", h is not None and abs(h) <= 0.3, f"{h}")
    res.check("no launch-hold status", not any("raise the throttle" in s[2] for s in statuses))


def t_host_vanishes(res):
    print("host vanishes: Liftoff unlinks itself after 10 s of silence")
    run(["--link", "--ground-gate", "--mesh-ground", "--no-unlink"], 5)          # links, then disappears
    lines, poses, statuses, _ = run([], 16)                                         # a silent observer
    first = statuses[0][2] if statuses else ""
    last = statuses[-1][2] if statuses else ""
    res.check("Liftoff was still linked right after the host vanished", "not linked" not in first, first[:60])
    res.check("Liftoff unlinked itself within about 12 s", "not linked" in last, last[:60])


def t_portal(res):
    print("portal teleport: cross a blocker wall and stay below the entrance floor")
    lines, poses, statuses, _ = run(
        ["--link", "--ground-gate", "--mesh-ground", "--force-launch", "4", "--portal-teleport", "40,42,-30,90"], 9)
    landed = next((m for line in lines if (m := PORTAL_LANDED.match(line))), None)
    err = float(landed[2]) if landed else None
    res.check("Liftoff reports a plugin version tag", any("[v" in s[2] for s in statuses),
              statuses[-1][2] if statuses else "")
    res.check("Liftoff received the ground and both walls", any("objects 3, meshes 3" in s[2] for s in statuses))
    res.check("portal lands within 1.5 m of target (past blocker wall, below pad floor)",
              err is not None and err <= 1.5, f"err={err}")
    after = [height for t, flags, height, _ in poses if landed and t >= float(landed[1]) + 1 and flags & 4]
    res.check("delayed entrance FloorY leaves the drone below the pad", bool(after) and max(after) <= -6.5, str(after))


SCENARIOS = [("hold", t_hold), ("release", t_release), ("ground_drop", t_ground_drop),
             ("far_objects", t_far_objects), ("legacy", t_legacy), ("host_vanishes", t_host_vanishes),
             ("portal", t_portal)]


def main():
    only = None
    if "--only" in sys.argv:
        only = set(sys.argv[sys.argv.index("--only") + 1].split(","))
    res = Result()
    if not preflight(res):
        print("\nstopped: fix the preflight failures above")
        return 2
    for name, fn in SCENARIOS:
        if only and name not in only:
            continue
        fn(res)
    print(f"\n=== {res.passed} passed, {res.failed} failed ===")
    return 0 if res.failed == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
