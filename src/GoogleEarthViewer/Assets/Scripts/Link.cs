using System;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace LiftoffPassthru
{
    /// <summary>
    /// Viewer end of the link (docs/DRONE_CONTRACT.md): the host's side of it. Poses and model in; pad, goggles
    /// heartbeat and the world out. Listens on the host port; one host at a time.
    /// </summary>
    internal sealed class Link : MonoBehaviour
    {
        internal static Link Instance;

        internal sealed class Snapshot
        {
            public double Time;
            public uint Hash;
            public byte Flags;
            public Vector3 Pos, Vel, AngVel, CamPos;
            public Quaternion Rot, CamRot;
            public float Fov, Near;
            public int CamMask;
            public float[] Rpm = Array.Empty<float>();
            public int DynCount;
            public ushort[] DynNode = Array.Empty<ushort>();
            public Vector3[] DynPos = Array.Empty<Vector3>();
            public Quaternion[] DynRot = Array.Empty<Quaternion>();
            public byte[] DynBits = Array.Empty<byte>();
            public bool HasSticks;
            public bool ExternalCamera;
            public float Throttle, Yaw, Pitch, Roll;
        }

        private Endpoint _ep;
        private readonly MemoryStream _ms = new MemoryStream(1 << 16);
        private readonly byte[] _receiveBuffer = new byte[1 << 16];
        private BinaryReader _packetReader;
        private uint _seq;
        private int _turtleCounter;
        private int _portalTeleportCounter;
        private bool _portalHoldActive;
        private double _portalHoldUntil, _lastPoseSent;
        private byte _portalStartFlags;
        private Vector3 _portalHoldTarget;
        internal bool PortalTeleportPending => _portalHoldActive;
        internal Vector3 PortalTeleportTarget => _portalHoldTarget;

        private readonly Snapshot[] _snaps = new Snapshot[64];
        private Snapshot _poseScratch = new Snapshot();
        private int _snapStart, _snapCount;
        internal Snapshot Latest;
        internal byte LiftoffState;
        internal int PoseCount;
        internal string LiftoffStatus = "";
        internal string BindError { get; private set; } = "";
        internal string ProtocolMismatch { get; private set; } = "";
        private ushort _mismatchedVersion;
        private double _statusTime = -100;
        private uint _modelHash;
        private string _modelDir;

        internal bool LinkRequested;
        private double _linkRequestedAt;
        private bool _awaitingRelinkSpawn, _requirePadMatch;
        /// <summary>Set by the world provider: send the ground-gate byte with Link and Ground messages (contract, ground gate).</summary>
        internal bool GroundGate;
        internal Vector3 PadV;
        internal float PadYaw;
        internal DroneProxy Proxy;
        internal DroneTrail Trail { get; private set; }

        // Reuse the sampled pose until the frame or pose history changes.
        private int _sampleFrame = -1;
        private bool _sampled;
        private readonly Snapshot _sampleSnapshot = new Snapshot();

        internal bool LiftoffAlive => Wire.Now() - _statusTime < 2.5;
        internal bool PoseFresh(double maxAge) => Latest != null && Wire.Now() - Latest.Time < maxAge;
        internal bool Linked => LinkRequested && PoseFresh(1.0) && (Latest.Flags & Wire.FlagLinked) != 0;
        internal bool Spawned => Linked && (Latest.Flags & Wire.FlagSpawned) != 0;

        internal event Action<Link> LinkSent;
        internal event Action Unlinked;
        /// <summary>Liftoff asked again for this mesh key (MeshBlob resend).</summary>
        internal event Action<uint> MeshRequested;

        private void Awake()
        {
            Instance = this;
            _packetReader = new BinaryReader(new MemoryStream(_receiveBuffer, true));
            Trail = new GameObject("DroneContrail").AddComponent<DroneTrail>();
            Trail.transform.SetParent(transform, false);
            for (int i = 0; i < _snaps.Length; i++) _snaps[i] = new Snapshot();
            try
            {
                _ep = new Endpoint(Wire.PortHost, Wire.PortLiftoff);
            }
            catch (Exception e)
            {
                BindError = $"UDP port {Wire.PortHost} unavailable ({e.Message})";
                Debug.LogError("Link bind failed: " + BindError);
                return;
            }
            Debug.Log($"Link: listening on 127.0.0.1:{Wire.PortHost} -> 127.0.0.1:{Wire.PortLiftoff} (protocol v{Wire.Version})");
            if (File.Exists(Path.Combine(Path.GetDirectoryName(ViewerKey.ConfigPath), "network.cfg")))
                Debug.LogWarning("Link: network.cfg is present, but this build uses local 127.0.0.1 loopback only");
        }

        private void OnDestroy()
        {
            try
            {
                Shutdown();
            }
            finally
            {
                _packetReader?.Dispose();
                if (Proxy) Destroy(Proxy.gameObject);
                if (Trail) Destroy(Trail.gameObject);
                if (Instance == this) Instance = null;
            }
        }

        internal void Shutdown()
        {
            var endpoint = _ep;
            if (endpoint == null) return;
            try
            {
                if (LinkRequested)
                {
                    if (LiftoffPaused) SendSettings(("Paused", "0"));
                    Send(Wire.Unlink);
                }
            }
            finally
            {
                LinkRequested = _relinkWanted = _portalHoldActive = false;
                _ep = null;
                endpoint.Dispose();
            }
        }

        private float _deadSince = -1f, _aliveSince = -1f;
        private bool _relinkWanted;

        /// <summary>
        /// Liftoff closed or restarted while linked: stop the link cleanly and remember to relink once Liftoff is back in a
        /// free flight, instead of leaving a dead link and a frozen goggles view.
        /// </summary>
        private void WatchLiftoff()
        {
            bool alive = LiftoffAlive;
            if (LinkRequested)
            {
                if (alive) { _deadSince = -1f; return; }
                if (_deadSince < 0f) _deadSince = Time.unscaledTime;
                if (Time.unscaledTime - _deadSince < 5f) return;
                _deadSince = -1f;
                ClearTrail();
                FlightCamera.Instance?.GogglesOff();
                LinkRequested = _portalHoldActive = false;
                if (Proxy) Proxy.SetVisible(false);
                Unlinked?.Invoke();
                _relinkWanted = true;
                PlaceController.Status = "Liftoff stopped answering. I'll relink when it is back in a free flight.";
                Debug.LogWarning("Liftoff stopped answering: link dropped, will relink when it returns");
            }
            else if (_relinkWanted && !SelfTest.Running && !HomeMenu.Open && !HomeMenu.Paused && !KeyPrompt.Active &&
                     alive && LiftoffState != Wire.StateMenu)
            {
                if (_aliveSince < 0f) _aliveSince = Time.unscaledTime;
                if (Time.unscaledTime - _aliveSince < 3f || !PlaceController.Instance) return;
                _aliveSince = -1f; _relinkWanted = false;
                PlaceController.Status = "Liftoff is back: relinking";
                FlightCamera.RequestAutoGoggles();
                PlaceController.Instance.LinkHere();
            }
            else _aliveSince = -1f;
        }

        private void Update()
        {
            if (ViewerBoot.IsQuitting) return;
            Receive();
            if (_portalHoldActive && Wire.Now() >= _portalHoldUntil) _portalHoldActive = false;
            WatchLiftoff();

            if (ViewerSettings.Pressed(ViewerSettings.UnlinkKeys)) DoUnlink("unlinked");
            else if (ViewerSettings.Pressed(ViewerSettings.LinkKeys))
            {
                // Google tiles: a launch spot on open street-level ground; otherwise the flat placeholder world's pad.
                if (PlaceController.Instance && WorldTiles.Instance && WorldTiles.Instance.Tileset)
                {
                    FlightCamera.RequestAutoGoggles();
                    PlaceController.Instance.LinkHere();
                }
                else PlaceController.Status = "Enter your Google Maps key first (see the README).";
            }
            else if (ViewerSettings.Pressed(ViewerSettings.ResetKeys) && LinkRequested) Send(Wire.Reset);
        }

        internal void ApplyProxy(bool sampled, Snapshot pose, bool hold)
        {
            if (!Proxy) return;
            if (!HomeMenu.Open && Spawned && sampled && pose.Hash == _modelHash)
            {
                if (!hold)
                    Proxy.Apply(pose.Pos, pose.Rot, pose, Time.deltaTime);
                Proxy.SetVisible(!hold || Proxy.HasAppliedPose);
            }
            else Proxy.SetVisible(false);
        }

        // ---------- actions ----------

        internal void DoLink(Vector3 pad, float yaw = 0f)
        {
            if (_ep == null) return;
            ClearTrail();
            HomeMenu.ClearPause();
            _portalHoldActive = false;
            _lastPoseSent = double.NegativeInfinity;
            _linkRequestedAt = Wire.Now();
            _awaitingRelinkSpawn = LinkRequested;
            _requirePadMatch = LinkRequested && !Spawned;
            LinkRequested = true; _relinkWanted = false;
            PadV = pad; PadYaw = yaw;
            _snapStart = _snapCount = 0; Latest = null;
            LinkSent?.Invoke(this);
            var w = Wire.Begin(_ms, Wire.Link, ++_seq);
            w.WriteD(pad); w.Write(yaw);
            if (GroundGate) w.Write((byte)1);
            w.Flush(); _ep.Send(_ms);
            if (LiftoffPaused) SendSettings(("Paused", "1"));
            Debug.Log($"Link sent: pad {pad}, yaw {yaw:0}, ground gate {GroundGate}");
            if (!LiftoffAlive) Debug.LogWarning("Link sent, but Liftoff isn't answering: is it running with the passthrough plugin?");
            else if (LiftoffState == Wire.StateMenu) Debug.LogWarning("Liftoff is in its menus: start a free flight, then link again");
        }

        private static bool LiftoffPaused =>
            HomeMenu.Paused || (RaceController.Instance && RaceController.Instance.IsBuilderActive);

        internal void DoUnlink(string message)
        {
            if (ViewerBoot.IsQuitting) return;
            _relinkWanted = _portalHoldActive = false;
            _awaitingRelinkSpawn = _requirePadMatch = false;
            bool wasPaused = LiftoffPaused;
            HomeMenu.ClearPause();
            FlightCamera.AutoGogglesPending = false;
            if (!LinkRequested) return;
            ClearTrail();
            FlightCamera.Instance?.GogglesOff();
            LinkRequested = false;
            if (wasPaused) SendSettings(("Paused", "0"));
            Send(Wire.Unlink);
            if (Proxy) Proxy.SetVisible(false);
            Unlinked?.Invoke();
            Debug.Log("Unlinked: " + message);
        }

        internal void SendGoggles(bool on)
        {
            if (_ep == null) return;
            var w = Wire.Begin(_ms, Wire.Goggles, ++_seq);
            w.Write((byte)(on ? 1 : 0));
            w.Flush(); _ep.Send(_ms);
        }

        internal void SendGround(bool ready)
        {
            if (_ep == null) return;
            var w = Wire.Begin(_ms, Wire.Ground, ++_seq);
            w.Write((byte)(ready ? 1 : 0));
            w.Flush(); _ep.Send(_ms);
        }

        public void SetPadAndReset(Vector3 pad, float yaw)
        {
            if (LinkRequested)
            {
                // Relink so older plugins also wait for ground at the new pad.
                FlightCamera.RequestAutoGoggles();
                DoLink(pad, yaw);
            }
            else
            {
                PadV = pad;
                PadYaw = yaw;
                ClearTrail();
                _snapStart = _snapCount = 0;
                Latest = null;
            }
            WorldStream.Instance?.NotifyReset(pad);
        }

        public void SendPortalTeleport(Vector3 exitPosViewer, Quaternion deltaRot)
        {
            if (!Linked) return;
            _portalTeleportCounter++;
            SendSettings(("PortalTeleport", string.Format(CultureInfo.InvariantCulture,
                "{0}|{1:R}|{2:R}|{3:R}|{4:R}|{5:R}|{6:R}|{7:R}", _portalTeleportCounter,
                exitPosViewer.x, exitPosViewer.y, exitPosViewer.z, deltaRot.x, deltaRot.y, deltaRot.z, deltaRot.w)));
            Debug.Log($"Portal teleport sent: exit {exitPosViewer} (rot {deltaRot.eulerAngles:F1})");
            _portalHoldActive = true;
            _portalStartFlags = Latest.Flags;
            _portalHoldTarget = exitPosViewer;
            _portalHoldUntil = Wire.Now() + 0.30;
            ClearTrail();
            _snapStart = _snapCount = 0;
            Latest = null;
            WorldStream.Instance?.Recenter(exitPosViewer);
        }

        public void SendTurtleFlip()
        {
            if (!Linked) return;
            _turtleCounter++;
            SendSettings(("TurtleFlip", _turtleCounter.ToString()));
        }

        /// <summary>Sends each floor sample supplied by the caller at 5 Hz, including repeated heights.</summary>
        public void SendFloorY(float floorY) =>
            SendSettings(("FloorY", floorY.ToString("F2", CultureInfo.InvariantCulture)));

        /// <summary>Sends settings Liftoff applies (CONTRACT Settings).</summary>
        internal void SendSettings(params (string key, string value)[] pairs)
        {
            if (_ep == null) return;
            var w = Wire.Begin(_ms, Wire.Settings, ++_seq);
            w.Write(pairs.Length);
            foreach (var (k, v) in pairs) { w.Write(k); w.Write(v); }
            w.Flush(); _ep.Send(_ms);
        }

        internal void Send(byte type)
        {
            if (_ep == null) return;
            if (type == Wire.Reset) { _portalHoldActive = false; ClearTrail(); _snapStart = _snapCount = 0; Latest = null; }
            if (type == Wire.Reset) WorldStream.Instance?.NotifyReset(PadV);
            var w = Wire.Begin(_ms, type, ++_seq); w.Flush(); _ep.Send(_ms);
        }

        internal void SendRaw(MemoryStream ms) => _ep?.Send(ms);
        internal uint NextSeq() => ++_seq;

        // ---------- receiving ----------

        private void Receive()
        {
            if (_ep == null) return;
            var r = _packetReader;
            for (int budget = 0; budget < 2000; budget++)
            {
                // Expand before receiving: MemoryStream clears the expanded region.
                r.BaseStream.SetLength(_receiveBuffer.Length);
                if (!_ep.TryReceive(_receiveBuffer, out int length)) break;
                r.BaseStream.SetLength(length);
                r.BaseStream.Position = 0;
                if (!Wire.ReadHeader(r, out byte type, out _, out double time))
                {
                    if (Wire.TryPeekVersion(_receiveBuffer, length, out ushort gotVersion) && gotVersion != Wire.Version && gotVersion != _mismatchedVersion)
                    {
                        _mismatchedVersion = gotVersion;
                        ProtocolMismatch = $"Plugin mismatch (Viewer v{Wire.Version}, Liftoff v{gotVersion}) — reinstall plugin and restart Liftoff";
                        Debug.LogWarning("Link: " + ProtocolMismatch);
                    }
                    continue;
                }
                ProtocolMismatch = "";
                _mismatchedVersion = 0;
                try
                {
                    switch (type)
                    {
                        case Wire.Status:
                        {
                            LiftoffState = r.ReadByte();
                            string s = r.ReadString();
                            if (s != LiftoffStatus && !s.StartsWith("flying")) Debug.Log("Liftoff: " + s);
                            LiftoffStatus = s; _statusTime = Wire.Now();
                            break;
                        }
                        case Wire.Model:
                        {
                            uint hash = r.ReadUInt32();
                            string dir = r.ReadString();
                            _statusTime = Wire.Now();
                            if (hash != _modelHash || dir != _modelDir) LoadModel(hash, dir);
                            break;
                        }
                        case Wire.Pose:
                            ReadPose(r, time);
                            _statusTime = Wire.Now();
                            break;
                        case Wire.NeedMesh:
                        {
                            int n = r.ReadInt32();
                            for (int i = 0; i < n; i++) MeshRequested?.Invoke(r.ReadUInt32());
                            break;
                        }
                    }
                }
                catch (Exception e) { Debug.LogWarning($"Bad packet {type}: {e.Message}"); }
            }
        }

        private void LoadModel(uint hash, string dir)
        {
            try
            {
                var file = ModelFile.Load(Path.Combine(dir, "model.bin"));
                var replacement = DroneProxy.Create(file, dir, hash, Trail);
                if (Proxy) { Proxy.SetVisible(false); Proxy.Trail = null; Destroy(Proxy.gameObject); }
                Proxy = replacement;
                _modelHash = hash; _modelDir = dir;
            }
            catch (Exception e)
            {
                Debug.LogError($"Drone model {hash:X8} from {dir} failed to load: {e}");
            }
        }

        // The two processes' Stopwatch clocks are not comparable (different runtimes), so Liftoff's send times are mapped
        // onto this clock: offset = the smallest (receive - send) seen, which keeps Liftoff's exact 10 ms step spacing.
        // Re-anchored if it jumps (Liftoff restarted).
        private double _clockOffset;
        private bool _haveOffset;

        private double ToLocal(double remote)
        {
            double off = Wire.Now() - remote;
            if (!_haveOffset || Math.Abs(off - _clockOffset) > 0.5)
            {
                _haveOffset = true; _clockOffset = off;
                Debug.Log($"Liftoff clock offset {off:0.000} s");
            }
            else if (off < _clockOffset) _clockOffset = off;
            else _clockOffset += (off - _clockOffset) * 0.002;   // follow slow drift upward
            return remote + _clockOffset;
        }

        private void ReadPose(BinaryReader r, double sent)
        {
            // A late datagram must not re-anchor the clock and look newer than the exit.
            if (double.IsNaN(sent) || double.IsInfinity(sent) || (LinkRequested && sent <= _lastPoseSent)) return;
            var s = _poseScratch;
            s.Hash = r.ReadUInt32(); s.Flags = r.ReadByte();
            s.Pos = r.ReadD3(); s.Rot = Normalize(r.ReadQ()); s.Vel = r.ReadV3(); s.AngVel = r.ReadV3();
            s.CamPos = r.ReadV3();
            s.ExternalCamera = (s.Flags & Wire.FlagCameraMode) != 0
                ? (s.Flags & Wire.FlagExternalCamera) != 0
                : s.CamPos.sqrMagnitude > 0.35f * 0.35f;
            s.CamRot = Normalize(r.ReadQ()); s.Fov = r.ReadSingle(); s.Near = r.ReadSingle(); s.CamMask = r.ReadInt32();
            if (s.ExternalCamera)
            {
                s.CamPos = s.Pos + s.Rot * s.CamPos;
                s.CamRot = Normalize(s.Rot * s.CamRot);
            }
            int nr = r.ReadByte();
            if (r.BaseStream.Length - r.BaseStream.Position < nr * sizeof(float) + sizeof(ushort))
                throw new EndOfStreamException("Incomplete pose RPM data");
            if (s.Rpm.Length != nr) s.Rpm = new float[nr];
            for (int i = 0; i < nr; i++) s.Rpm[i] = r.ReadSingle();
            int nd = r.ReadUInt16();
            if (r.BaseStream.Length - r.BaseStream.Position < nd * 31)
                throw new EndOfStreamException("Incomplete pose animated node data");
            if (s.DynNode.Length < nd)
            {
                int capacity = Math.Max(nd, s.DynNode.Length * 2);
                s.DynNode = new ushort[capacity]; s.DynPos = new Vector3[capacity];
                s.DynRot = new Quaternion[capacity]; s.DynBits = new byte[capacity];
            }
            s.DynCount = nd;
            for (int i = 0; i < nd; i++) { s.DynNode[i] = r.ReadUInt16(); s.DynPos[i] = r.ReadV3(); s.DynRot[i] = Normalize(r.ReadQ()); s.DynBits[i] = r.ReadByte(); }
            if (r.BaseStream.Length - r.BaseStream.Position >= 17 && r.ReadByte() != 0)
            {
                s.HasSticks = true;
                s.Throttle = Mathf.Clamp(r.ReadSingle(), -1f, 1f);
                s.Yaw = Mathf.Clamp(r.ReadSingle(), -1f, 1f);
                s.Pitch = Mathf.Clamp(r.ReadSingle(), -1f, 1f);
                s.Roll = Mathf.Clamp(r.ReadSingle(), -1f, 1f);
            }
            else
            {
                s.HasSticks = false;
                s.Throttle = s.Yaw = s.Pitch = s.Roll = 0f;
            }
            _lastPoseSent = sent;
            // Drain queued entrance poses before Update expires the hold, even after a long frame.
            if (_portalHoldActive && ((s.Flags ^ _portalStartFlags) & Wire.FlagPortalPhase) == 0) return;
            double time = ToLocal(sent);
            if (LinkRequested && time < _linkRequestedAt) return;
            s.Time = time;
            if (Latest != null && s.Time <= Latest.Time) return;
            if (_awaitingRelinkSpawn && (s.Flags & Wire.FlagLinked) != 0)
            {
                // A Pose can be sent before Liftoff receives Link. Gated spawns start 1.5 m above the pad.
                bool spawned = (s.Flags & Wire.FlagSpawned) != 0;
                bool nearPad = (s.Pos - PadV).sqrMagnitude <= 2f * 2f;
                if (spawned && !nearPad) return;
                // With overlapping requests even an unspawned Pose can belong to the previous pad.
                if (spawned || !_requirePadMatch) _awaitingRelinkSpawn = false;
            }
            _portalHoldActive = false;
            if (LiftoffState == Wire.StateMenu)
                LiftoffState = (s.Flags & Wire.FlagLinked) != 0 ? Wire.StateLinked : Wire.StateFlight;
            // A teleport (respawn, reset) must not be interpolated across.
            if (Latest != null && (s.Hash != Latest.Hash ||
                ((s.Flags ^ Latest.Flags) & (Wire.FlagPortalPhase | Wire.FlagSpawned)) != 0 ||
                (s.Pos - Latest.Pos).sqrMagnitude > 25f * 25f))
            { _snapStart = _snapCount = 0; ClearTrail(); }
            int index = (_snapStart + _snapCount) % _snaps.Length;
            // Keep incomplete or out-of-order messages out of the published history.
            _poseScratch = _snaps[index];
            _snaps[index] = s;
            if (_snapCount == _snaps.Length) _snapStart = (_snapStart + 1) % _snaps.Length;
            else _snapCount++;
            Latest = s; PoseCount++;
            _sampleFrame = -1;
        }

        /// <summary>Drone pose for this frame: interpolated ViewDelay behind Liftoff, or extrapolated up to 0.25 s.</summary>
        internal bool SamplePose(out Vector3 pos, out Quaternion rot)
        {
            bool ok = SampleFrame();
            pos = ok ? _sampleSnapshot.Pos : Vector3.zero;
            rot = ok ? _sampleSnapshot.Rot : Quaternion.identity;
            return ok;
        }

        private bool SampleFrame()
        {
            if (_sampleFrame != Time.frameCount)
            {
                _sampleFrame = Time.frameCount;
                _sampled = Sample(Wire.Now() - ViewerSettings.ViewDelay, _sampleSnapshot);
            }
            return _sampled;
        }

        internal bool SampleRenderPose(out Snapshot sample)
        {
            sample = _sampleSnapshot;
            return SampleFrame();
        }

        private bool Sample(double t, Snapshot sampled)
        {
            if (_snapCount == 0) return false;
            var last = Latest;
            if (t >= last.Time)
            {
                float dt = Mathf.Min((float)(t - last.Time), 0.25f);
                CopySample(last, sampled);
                sampled.Pos += last.Vel * dt;
                Vector3 omega = last.AngVel;
                float w = omega.magnitude;
                if (w > 1e-5f)
                    sampled.Rot = Normalize(Quaternion.AngleAxis(w * dt * Mathf.Rad2Deg, omega / w) * last.Rot);
                if (last.ExternalCamera && _snapCount > 1)
                {
                    var previous = _snaps[(_snapStart + _snapCount - 2) % _snaps.Length];
                    if (previous.ExternalCamera)
                    {
                        float f = Mathf.Min(dt / (float)Math.Max(last.Time - previous.Time, 1e-6), 2f);
                        sampled.CamPos += (last.CamPos - previous.CamPos) * f;
                        sampled.CamRot = Normalize(Quaternion.SlerpUnclamped(previous.CamRot, last.CamRot, 1f + f));
                    }
                }
                return true;
            }
            for (int i = _snapCount - 2; i >= 0; i--)
            {
                var a = _snaps[(_snapStart + i) % _snaps.Length];
                if (a.Time > t) continue;
                var b = _snaps[(_snapStart + i + 1) % _snaps.Length];
                float f = (float)((t - a.Time) / Math.Max(b.Time - a.Time, 1e-6));
                CopySample(f < 0.5f ? a : b, sampled);
                sampled.Pos = Vector3.LerpUnclamped(a.Pos, b.Pos, f);
                sampled.Rot = Normalize(Quaternion.Slerp(a.Rot, b.Rot, f));
                if (a.ExternalCamera && b.ExternalCamera)
                {
                    sampled.CamPos = Vector3.LerpUnclamped(a.CamPos, b.CamPos, f);
                    sampled.CamRot = Normalize(Quaternion.Slerp(a.CamRot, b.CamRot, f));
                }
                return true;
            }
            CopySample(_snaps[_snapStart], sampled);
            return true;
        }

        private static Quaternion Normalize(Quaternion q)
        {
            double m = (double)q.x * q.x + (double)q.y * q.y + (double)q.z * q.z + (double)q.w * q.w;
            if (!(m > 0d) || double.IsInfinity(m) || double.IsNaN(m)) return Quaternion.identity;
            double length = Math.Sqrt(m);
            return new Quaternion((float)(q.x / length), (float)(q.y / length), (float)(q.z / length), (float)(q.w / length));
        }

        private static void CopySample(Snapshot from, Snapshot to)
        {
            to.Time = from.Time; to.Hash = from.Hash; to.Flags = from.Flags; to.Pos = from.Pos; to.Rot = from.Rot;
            to.Vel = from.Vel; to.AngVel = from.AngVel; to.CamPos = from.CamPos; to.CamRot = from.CamRot;
            to.ExternalCamera = from.ExternalCamera; to.Fov = from.Fov; to.Near = from.Near; to.CamMask = from.CamMask;
            to.HasSticks = from.HasSticks; to.Throttle = from.Throttle; to.Yaw = from.Yaw; to.Pitch = from.Pitch; to.Roll = from.Roll;
            if (to.Rpm.Length != from.Rpm.Length) to.Rpm = new float[from.Rpm.Length];
            Array.Copy(from.Rpm, to.Rpm, from.Rpm.Length);
            if (to.DynNode.Length < from.DynCount)
            { to.DynNode = new ushort[from.DynCount]; to.DynPos = new Vector3[from.DynCount]; to.DynRot = new Quaternion[from.DynCount]; to.DynBits = new byte[from.DynCount]; }
            to.DynCount = from.DynCount;
            Array.Copy(from.DynNode, to.DynNode, from.DynCount); Array.Copy(from.DynPos, to.DynPos, from.DynCount);
            Array.Copy(from.DynRot, to.DynRot, from.DynCount); Array.Copy(from.DynBits, to.DynBits, from.DynCount);
        }

        public void ClearTrail()
        {
            _sampleFrame = -1;
            Trail?.ClearTrail();
            Proxy?.ResetTrailTracking();
        }
    }
}
