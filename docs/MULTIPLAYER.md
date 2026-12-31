# Multiplayer prototype

Fly together in the Viewer while each pilot runs Liftoff in an **offline free flight**.
Liftoff owns your drone. The Viewer draws the world and remote drones in your goggles.
Your link to Liftoff stays on your machine.

The room uses a host-authoritative star over UDP. One pilot's Viewer manages the
roster, place and race, and relays poses to the other pilots. No dedicated server
is required. Clients automatically follow the host's place. The room closes
when the host leaves.

Use this prototype only with trusted peers on a LAN or private network.
Room traffic has no authentication or encryption. Do not expose the game
port to the public internet.

## Host or join

1. Start an offline free flight, open the Viewer and check your link. Each pilot
   uses their own local Google Maps API key. Never send a key with an invite.
2. In the Viewer, open **Pause → Multiplayer** or press **M**. Enter a callsign.
3. **Host** — Choose a place, keep UDP port `47640` and select **Host Room**.
   Give the other pilots your reachable address and port. Use **Sync Room Here**
   if you change the room's anchor.
4. **Join** — Pick **Join** under **LAN Rooms**, or enter the host's address
   (for example, `192.168.1.20:47640`) under **Direct Join** and select **Connect**.
   Check the roster and let the tiles settle at the shared place before flying.

## Connecting across networks

- **LAN** — Discovery uses UDP broadcast on `47641`. If the room is missing,
  try Direct Join with the host's LAN address. Guest Wi-Fi may isolate devices.
- **Tailscale or ZeroTier** — Put both pilots on the same private network and
  use the host's VPN address in Direct Join. VPNs often block broadcasts.
  Check that network rules allow UDP from guests to the host's game port.
- **Firewall** — On macOS, allow incoming connections for the Viewer in Firewall
  settings. On Windows, allow the Viewer through Windows Defender Firewall on
  the active network profile. For simulator tests, check Python's access too.
  Allow UDP on the chosen game port and, for LAN discovery, `47641`.
  **Keep bridge ports `47630` and `47631` local. Never forward them.**

## Race together

The host selects a course and chooses **Push Active Course**. Guests can use
**Save Course Copy** to keep it locally. Wait for everyone to load the course,
then choose **Start Synced Race**. Pilots line up side by side behind Gate 1.
The start uses Pause to hold the grid through a three-second countdown and
releases the grid at GO. If you opened Pause during the countdown, resume
manually. The host can end the race with **Stop Race**. Leaving the room
discards the unsaved course and restores your previous local selection.

## Test with one machine

From the repository root, run a simulated host with an orbiting drone.

```sh
tools/mp_peer_sim.py --host --port 47640 --name SimHost --lat 37.8199 --lon -122.4783 --place "Golden Gate" --orbit
```

Join `127.0.0.1:47640` in the Viewer or run an orbiting guest in another terminal.
You can also use this guest with a room hosted by the Viewer.

```sh
tools/mp_peer_sim.py --join 127.0.0.1:47640 --name Bot1 --orbit-radius 25 --altitude 15 --speed 12 --georef-height 0 --rate 25
```

To check discovery or run the Python tests, use the following commands.

```sh
tools/mp_peer_sim.py --lan-scan --timeout 3 --beacon-port 47641
python3 -B -m unittest tools/test_multiplayer.py
```

Use `--bind 127.0.0.1 --no-beacon` for a private loopback host. Add
`--moon` for a Moon room. To send a snapshot to each new guest, pass
`--course-file path.json` with a single UTF-8 race course JSON object
(`RaceCourseData` with 2–200 gates). The simulator validates the course,
keeps only course fields and wraps it in `MpCoursePacket` using
`--georef-height` as the origin height. It rejects non-course files such
as `viewer.json` before opening UDP. Stop with Ctrl-C. The simulator exercises network
traffic only. The loopback test needs permission to bind local UDP sockets.

## Wire reference

| Item | Viewer multiplayer v1 |
| --- | --- |
| UDP ports | Game 47640 by default, LAN beacon 47641. Liftoff bridge 47630/47631 reserved. |
| Header | 8 bytes, little-endian. Magic `0x4C454D50` (`PMEL`), version 1, kind, 16-bit flags. Maximum datagram 1,200 bytes. |
| Kinds 1–6 | Hello, Welcome, Reject, Leave, Ping, Pong |
| Kinds 7–11 | Pose, Roster, ReliableChunk, Ack, LanBeacon |
| Pose | 78 bytes. Peer, sequence, time, position, quaternion, velocity, four motor speeds and state flags. |
| Vertical position | Send `ySea = Unity y + local Georeference height`. Subtract the receiving Viewer's Georeference height to recover Unity y. |
| Reliable messages | Course snapshot, race state and race event JSON, plus notice text. Race state and events carry a `raceId` so delayed progress from an earlier race is ignored. Up to 64 chunks of 1,000 bytes each, acknowledged individually. |

For example, at initial boot a Unity y of 15 m with a Georeference height of
50 m gives `ySea = 65` m. After GoTo with a height of 0 m, the same drone
appears at Unity y 65 m. Both Viewers must share the same horizontal anchor.

## Limits

Up to eight pilots including the host. No co-op building, drone-to-drone
collisions, public lobby, STUN or hole-punching server. Map access stays
personal to each machine. Only fly with people you trust.
