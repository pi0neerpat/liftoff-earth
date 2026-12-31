using System;
using System.Collections.Generic;
using UnityEngine;

namespace LiftoffPassthru
{
    [Serializable]
    internal sealed class MpCoursePacket
    {
        public double originHeight;
        public string courseJson;
    }

    [Serializable]
    internal sealed class MpRaceStanding
    {
        public byte peerId, slotIndex;
        public string callsign;
        public int lap, nextGate;
        public float bestLapSec, totalSec;
        public bool finished;
        public int finishRank;
    }

    [Serializable]
    internal sealed class MpRaceStatePacket
    {
        public int raceId;
        public int phase;
        public double countdownRemaining, raceElapsed;
        public string courseName;
        public bool isLap;
        public MpRaceStanding[] standings;
    }

    [Serializable]
    internal sealed class MpRaceEventPacket
    {
        public int raceId;
        public string kind;
        public int lap, nextGate;
        public float lapSec, totalSec;
    }

    internal sealed class MultiplayerRaceMode
    {
        public int Phase { get; private set; }
        public double CountdownRemaining { get; private set; }
        public double RaceElapsed { get; private set; }
        public IReadOnlyList<MpRaceStanding> Standings => standings;
        public string ActiveCourseName { get; private set; }
        public bool IsActive => Phase != 0;
        internal bool GridPaused { get; private set; }

        readonly MultiplayerSession session;
        readonly List<MpRaceStanding> standings = new List<MpRaceStanding>();
        RaceController controller;
        int activeRaceId;
        bool wasLinkedDuringGrid;
        int unpauseRetries;
        double nextUnpauseRetry;
        double startTime, nextState;
        bool isLap;
        int gateCount, finishCount, previousLap;
        float previousTotal;
        readonly double[] lastActive = new double[MpProtocol.MaxPlayers];

        internal MultiplayerRaceMode(MultiplayerSession owner) { session = owner; }

        public bool StartSyncedRace()
        {
            var race = RaceController.Instance;
            if (!session.IsHost || !race || Phase == 1 || Phase == 2) return false;
            var participants = new List<MpRaceStanding>();
            foreach (var p in session.Peers)
            {
                if ((p.StateFlags & MpProtocol.Linked) == 0 || (p.StateFlags & MpProtocol.Spectating) != 0) continue;
                participants.Add(new MpRaceStanding { peerId = p.PeerId, slotIndex = p.SlotIndex,
                    callsign = p.Callsign, lap = 1, nextGate = race.StartGateIndex });
            }
            if (participants.Count == 0) return false;
            var course = race.ExportActiveCourseSnapshot();
            if (course == null || !session.PublishCourse(course)) return false;
            Reset();
            activeRaceId++;
            standings.AddRange(participants);
            foreach (var s in standings) lastActive[s.slotIndex] = Wire.Now();
            gateCount = course.gates.Count;
            isLap = course.isLap;
            ActiveCourseName = MpProtocol.TruncateUtf8(course.name, 96);
            Phase = 1;
            CountdownRemaining = 3.0;
            startTime = Wire.Now() + CountdownRemaining;
            session.SetMode(MultiplayerModeId.Race);
            PrepareGrid();
            SendState();
            return true;
        }

        void PrepareGrid()
        {
            if (Phase != 1) return;
            if (controller || !RaceController.Instance || !Link.Instance || !Link.Instance.Linked) return;
            if (session.IsClient && (!session.CourseReady || session.RemoteCourseName != ActiveCourseName)) return;
            var local = standings.Find(s => s.peerId == session.LocalPeerId);
            if (local == null) return;
            controller = RaceController.Instance;
            int count = standings.Count;
            int denseIndex = 0;
            foreach (var s in standings)
                if (s.slotIndex < local.slotIndex) denseIndex++;
            float slotOffset = (denseIndex - (count - 1) * 0.5f) * 2.5f;
            controller.PrepareMultiplayerGridStart(slotOffset);
            controller.LocalRaceProgressChanged += Progress;
            Link.Instance.SendSettings(("Paused", "1"));
            GridPaused = true;
            wasLinkedDuringGrid = Link.Instance.Linked;
        }

        void ReleaseGrid()
        {
            if (!GridPaused) return;
            GridPaused = false;
            wasLinkedDuringGrid = false;
            if (!HomeMenu.Paused && Link.Instance)
            {
                Link.Instance.SendSettings(("Paused", "0"));
                unpauseRetries = 2;
                nextUnpauseRetry = Wire.Now() + 0.25;
            }
        }

        internal void DetachGrid()
        {
            if (controller)
            {
                controller.LocalRaceProgressChanged -= Progress;
                controller.StopRace();
            }
            controller = null;
        }

        internal void Reset()
        {
            ReleaseGrid();
            DetachGrid();
            Phase = finishCount = 0;
            previousLap = 1;
            previousTotal = 0;
            CountdownRemaining = RaceElapsed = 0;
            ActiveCourseName = "";
            standings.Clear();
        }

        public void StopSyncedRace()
        {
            if (!session.IsHost) return;
            Reset();
            session.SetMode(MultiplayerModeId.FreeRoam, force: true);
            SendState();
        }

        internal void Tick(double now)
        {
            if (unpauseRetries > 0 && now >= nextUnpauseRetry)
            {
                if (HomeMenu.Paused || GridPaused || !Link.Instance || !Link.Instance.LinkRequested)
                    unpauseRetries = 0;
                else
                {
                    Link.Instance.SendSettings(("Paused", "0"));
                    unpauseRetries--;
                    nextUnpauseRetry = now + 0.25;
                }
            }
            if (Phase != 1 && Phase != 2) return;
            if (!controller) PrepareGrid();
            if (Phase == 1 && GridPaused)
            {
                bool linked = Link.Instance && Link.Instance.Linked;
                if (linked && !wasLinkedDuringGrid) Link.Instance.SendSettings(("Paused", "1"));
                wasLinkedDuringGrid = linked;
            }
            bool changed = false;
            if (session.IsHost)
            {
                for (int i = standings.Count - 1; i >= 0; i--)
                {
                    var s = standings[i];
                    bool present = false;
                    foreach (var p in session.Peers)
                    {
                        if (p.PeerId != s.peerId) continue;
                        // A grid reset briefly clears Link.Latest while Liftoff relinks.
                        if ((p.StateFlags & MpProtocol.Linked) != 0) lastActive[s.slotIndex] = now;
                        present = now - lastActive[s.slotIndex] <= 5;
                        break;
                    }
                    if (present || s.finished) continue;
                    standings.RemoveAt(i);
                    changed = true;
                }
                if (standings.Count == 0) { StopSyncedRace(); return; }
            }
            if (Phase == 1)
            {
                CountdownRemaining = Math.Max(0, startTime - now);
                if (CountdownRemaining == 0)
                {
                    Phase = 2;
                    ReleaseGrid();
                    changed = true;
                }
            }
            if (Phase == 2) RaceElapsed = Math.Max(0, now - startTime);
            if (session.IsHost && (changed || now >= nextState)) SendState();
        }

        internal void SendState()
        {
            if (!session.IsHost) return;
            if (Phase == 2 && standings.Count > 0 && standings.TrueForAll(s => s.finished)) Phase = 3;
            var state = new MpRaceStatePacket
            {
                raceId = activeRaceId,
                phase = Phase, countdownRemaining = CountdownRemaining, raceElapsed = RaceElapsed,
                courseName = ActiveCourseName, isLap = isLap, standings = standings.ToArray()
            };
            session.SendReliableToAll(MpProtocol.RaceStateJson, JsonUtility.ToJson(state));
            nextState = Wire.Now() + (Phase == 1 ? 0.25 : 0.5);
        }

        internal void ReceiveState(MpRaceStatePacket state, double now)
        {
            if (state == null || state.phase < 0 || state.phase > 3 || state.standings == null ||
                state.standings.Length > MpProtocol.MaxPlayers || !MpProtocol.Finite(state.countdownRemaining) ||
                state.countdownRemaining < 0 || state.countdownRemaining > 3 ||
                !MpProtocol.Finite(state.raceElapsed) || state.raceElapsed < 0) return;
            if (state.phase == 0) { Reset(); return; }
            foreach (var s in state.standings)
            {
                if (s == null || s.slotIndex >= MpProtocol.MaxPlayers || !MpProtocol.Finite(s.bestLapSec) ||
                    !MpProtocol.Finite(s.totalSec)) return;
                s.callsign = MpProtocol.TruncateUtf8(s.callsign, 24);
            }
            if (state.raceId != activeRaceId)
            {
                Reset();
                activeRaceId = state.raceId;
            }
            else if (state.phase < Phase) return;
            double transit = 0;
            foreach (var peer in session.Peers)
                if (peer.PeerId == 1) transit = Math.Min(0.5, peer.PingMs * 0.0005);
            Phase = state.phase;
            isLap = state.isLap;
            ActiveCourseName = MpProtocol.TruncateUtf8(state.courseName, 96);
            standings.Clear();
            standings.AddRange(state.standings);
            CountdownRemaining = Phase == 1 ? Math.Max(0, state.countdownRemaining - transit) : 0;
            RaceElapsed = state.raceElapsed + (Phase == 2 ? transit : 0);
            startTime = now + CountdownRemaining - RaceElapsed;
            if (Phase != 1) ReleaseGrid();
        }

        void Progress(int lap, int nextGate, float lapSec, float totalSec)
        {
            if (Phase != 2 || !controller) return;
            string kind = controller.RaceFinished ? "finish" :
                lap < previousLap || totalSec < previousTotal || nextGate < 0 ? "reset" :
                lap > previousLap ? "lap" : "gate";
            previousLap = lap;
            previousTotal = totalSec;
            var e = new MpRaceEventPacket { raceId = activeRaceId, kind = kind, lap = lap,
                nextGate = nextGate, lapSec = lapSec, totalSec = totalSec };
            if (session.IsHost) ReceiveEvent(session.LocalPeerId, e);
            else session.SendReliableToHost(MpProtocol.RaceEventJson, JsonUtility.ToJson(e));
        }

        internal void ReceiveEvent(byte id, MpRaceEventPacket e)
        {
            if (!session.IsHost || Phase != 2 || e == null || e.raceId != activeRaceId || e.lap < 0 || e.nextGate < -1 ||
                e.nextGate >= gateCount || !MpProtocol.Finite(e.lapSec) || !MpProtocol.Finite(e.totalSec) ||
                e.lapSec < 0 || e.totalSec < 0) return;
            var s = standings.Find(row => row.peerId == id);
            if (s == null || s.finished || (e.kind != "reset" && e.totalSec < s.totalSec)) return;
            switch (e.kind)
            {
                case "reset":
                    s.bestLapSec = 0;
                    break;
                case "gate": break;
                case "finish":
                case "lap":
                    if (e.kind == "finish")
                    {
                        s.finished = true;
                        s.finishRank = ++finishCount;
                    }
                    if (e.lapSec > 0 && (s.bestLapSec == 0 || e.lapSec < s.bestLapSec)) s.bestLapSec = e.lapSec;
                    break;
                default: return;
            }
            s.lap = e.lap;
            s.nextGate = e.nextGate;
            s.totalSec = e.totalSec;
            SendState();
        }
    }
}
