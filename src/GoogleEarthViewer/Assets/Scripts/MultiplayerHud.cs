using UnityEngine;

namespace LiftoffPassthru
{
    internal sealed class MultiplayerHud : MonoBehaviour
    {
        public static MultiplayerHud Instance { get; private set; }
        public float PauseContentHeight { get; private set; } = 420f;

        private string _callsign, _host, _port, _error;
        private bool _ownsTyping, _wasConnected;
        private int _tabFrame = -1;
        private float _width, _y;
        private GUIStyle _center, _countdown, _warning;
        private string[] _addresses;
        private double _refreshAt;

        private void Awake() => Instance = this;

        // Same bottom-left screen pixels as RaceHud.PointerInRaceHud. All flight overlays are passive.
        public static bool PointerInPanel(Vector2 guiMousePos) => false;

        private void Update()
        {
            var session = MultiplayerSession.Instance;
            bool connected = session && session.IsConnected;
            if (!HomeMenu.Paused || HomeMenu.Open || _tabFrame < Time.frameCount - 1 || (_wasConnected && !connected))
                ReleaseTyping();
            _wasConnected = connected;
        }

        private void ReleaseTyping()
        {
            if (!_ownsTyping) return;
            HomeMenu.Typing = false;
            _ownsTyping = false;
        }

        private void OnDisable() => ReleaseTyping();

        private void OnDestroy()
        {
            ReleaseTyping();
            if (Instance == this) Instance = null;
        }

        private Rect Row(float height = 32f)
        {
            var rect = new Rect(10f, _y, _width, height);
            _y += height + 4f;
            return rect;
        }

        private void Heading(string label)
        {
            _y += 5f;
            GUI.Label(Row(22f), label, HomeSkin.Heading);
        }

        private void Note(string text, bool warning = false)
        {
            if (string.IsNullOrEmpty(text)) return;
            var style = warning ? _warning : HomeSkin.Note;
            GUI.Label(Row(Mathf.Max(18f, style.CalcHeight(new GUIContent(text), _width))), text, style);
        }

        public void DrawPauseTab(float contentWidth)
        {
            HomeSkin.Ensure();
            var e = Event.current;
            if (_ownsTyping && e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
            {
                GUI.FocusControl(null);
                GUIUtility.keyboardControl = 0;
                ReleaseTyping();
                e.Use();
            }
            _tabFrame = Time.frameCount;
            var session = MultiplayerSession.Instance;
            var config = ViewerKey.Config;
            if (!session || config == null)
            {
                ReleaseTyping();
                GUI.Label(new Rect(10f, 8f, contentWidth - 20f, 24f), "Multiplayer unavailable", HomeSkin.Note);
                return;
            }
            if (_callsign == null)
            {
                _callsign = config.mpCallsign ?? "";
                _host = config.mpLastHost ?? "";
                _port = (config.mpPort > 0 ? config.mpPort : MpProtocol.DefaultHostPort).ToString();
                _warning = new GUIStyle(HomeSkin.Note);
                _warning.normal.textColor = HomeSkin.Danger;
            }

            _width = contentWidth - 20f;
            _y = 3f;
            UiControls.InsetCard(new Rect(0f, 0f, contentWidth, PauseContentHeight));
            bool offline = session.Role == MultiplayerRole.Offline && !session.IsConnected;
            Heading(offline ? "Multiplayer" : session.IsHost ? "Hosting" : "Direct Join");
            if (session.StatusMessage != session.LastError) Note(session.StatusMessage);
            Note(session.LastError, true);
            Note(_error, true);
            if (offline) DrawForm(session);
            else
            {
                Note(session.ConnectedEndpoint);
                Note((session.RoomIsMoon ? "Moon · " : "Earth · ") + session.RoomPlaceLabel);
                if (UiControls.Danger(Row(), "Disconnect"))
                {
                    GUI.FocusControl(null);
                    ReleaseTyping();
                    _error = null;
                    session.Disconnect();
                    return;
                }
                if (session.IsHost) DrawAddresses(session);
                DrawPeers(session);
                DrawRace(session);
            }

            bool show = UiControls.ToggleRow(Row(33f), "Show nameplates", config.mpShowNameplates);
            if (show != config.mpShowNameplates)
            {
                config.mpShowNameplates = show;
                Save();
            }
            PauseContentHeight = _y + 5f;
            string focus = GUI.GetNameOfFocusedControl();
            if (offline && (focus == "mp_callsign" || focus == "mp_port" || focus == "mp_host"))
                HomeMenu.Typing = _ownsTyping = true;
            else ReleaseTyping();
        }

        private void DrawForm(MultiplayerSession session)
        {
            string previousName = _callsign, previousPort = _port, previousHost = _host;
            var row = Row(18f);
            float left = _width - 92f;
            GUI.Label(new Rect(row.x, row.y, left, row.height), "Callsign", HomeSkin.Note);
            GUI.Label(new Rect(row.x + left + 8f, row.y, 84f, row.height), "Host port", HomeSkin.Note);
            row = Row();
            GUI.SetNextControlName("mp_callsign");
            _callsign = GUI.TextField(new Rect(row.x, row.y, left, row.height), _callsign, 24);
            GUI.SetNextControlName("mp_port");
            _port = GUI.TextField(new Rect(row.x + left + 8f, row.y, 84f, row.height), _port);
            int.TryParse(_port, out int port);
            if (_callsign != previousName || _port != previousPort) _error = null;
            Note(PortError(port), true);
            if (UiControls.Primary(Row(), "Host Room") && PortError(port) == null)
                OpenRoom(session, null, port);
            DrawAddresses(session);

            Heading("Direct Join");
            Note("IP:port or hostname");
            GUI.SetNextControlName("mp_host");
            _host = GUI.TextField(Row(), _host, 300);
            if (_host != previousHost) _error = null;
            if (UiControls.Secondary(Row(), "Connect") &&
                MpProtocol.TryParseEndpoint(_host, port, out string address, out int targetPort, out _error))
                OpenRoom(session, address, targetPort);

            Heading("LAN Rooms");
            var rooms = session.LanRooms;
            if (rooms.Count == 0) Note("Looking for nearby rooms…");
            for (int i = 0; i < rooms.Count; i++)
            {
                var room = rooms[i];
                row = Row(40f);
                GUI.Label(new Rect(row.x, row.y, _width - 70f, 20f),
                    $"{room.HostCallsign}  ·  {room.PlayerCount}/{room.MaxPlayers}", HomeSkin.Body);
                GUI.Label(new Rect(row.x, row.y + 20f, _width - 70f, 20f),
                    (room.IsMoon ? "Moon · " : "") + room.PlaceLabel, HomeSkin.Hint);
                if (UiControls.Secondary(new Rect(row.xMax - 64f, row.y + 4f, 64f, 32f), "Join") &&
                    !string.IsNullOrWhiteSpace(room.Address))
                {
                    OpenRoom(session, room.Address, room.Port);
                    break;
                }
            }
        }

        private static string PortError(int port)
        {
            if (MpProtocol.IsReservedPort(port)) return "Ports 47630 and 47631 are reserved for Liftoff.";
            return MpProtocol.IsValidGamePort(port) ? null : "Use a port from 1 to 65535.";
        }

        private void OpenRoom(MultiplayerSession session, string address, int port)
        {
            _error = PortError(port);
            if (_error != null) return;
            string name = _callsign.Trim();
            GUI.FocusControl(null);
            ReleaseTyping();
            bool ok = address == null ? session.StartHost(port, name) : session.Connect(address, port, name);
            if (!ok)
            {
                if (string.IsNullOrEmpty(session.LastError)) _error = "Could not open the room.";
                return;
            }
            var config = ViewerKey.Config;
            config.mpCallsign = _callsign = session.LocalCallsign;
            if (int.TryParse(_port, out int localPort) && MpProtocol.IsValidGamePort(localPort)) config.mpPort = localPort;
            if (address != null)
            {
                _host = address.Contains(":") ? $"[{address}]:{port}" : $"{address}:{port}";
                config.mpLastHost = _host;
            }
            Save();
        }

        private void Save()
        {
            if (!ViewerKey.SaveConfig()) _error = "Could not save multiplayer preferences.";
        }

        private void DrawAddresses(MultiplayerSession session)
        {
            double now = Wire.Now();
            if (_addresses == null || now >= _refreshAt)
            {
                _addresses = session.GetLocalAdvertisableAddresses();
                _refreshAt = now + 5;
            }
            Note("Local / VPN addresses");
            foreach (string ip in _addresses)
            {
                var row = Row(28f);
                GUI.Label(new Rect(row.x, row.y, _width - 66f, row.height), ip, HomeSkin.Hint);
                if (UiControls.Secondary(new Rect(row.xMax - 60f, row.y, 60f, row.height), "Copy"))
                    GUIUtility.systemCopyBuffer = ip;
            }
        }

        private void DrawPeers(MultiplayerSession session)
        {
            Heading("Connected Peers");
            foreach (var peer in session.Peers)
            {
                if (peer == null) continue;
                var row = Row(21f);
                HomeSkin.Fill(new Rect(row.x, row.y + 5f, 11f, 11f), HomeSkin.Circle, DroneTrail.ColorForPlayer(peer.SlotIndex));
                bool local = peer.IsLocal || peer.PeerId == session.LocalPeerId;
                GUI.Label(new Rect(row.x + 17f, row.y, _width - 87f, row.height), peer.Callsign, HomeSkin.Body);
                GUI.Label(row, peer.PingMs + " ms", HomeSkin.Count);
                byte flags = peer.StateFlags;
                Note(((local ? "(you)  " : "") + ((flags & 1) != 0 ? "Linked  " : "") +
                    ((flags & 2) != 0 ? "Paused  " : "") + ((flags & 4) != 0 ? "Building  " : "") +
                    ((flags & 8) != 0 ? "Racing  " : "") + ((flags & 16) != 0 ? "Spectating" : "")).Trim());
            }
        }

        private void DrawRace(MultiplayerSession session)
        {
            var race = session.RaceMode;
            if (session.IsHost)
            {
                Heading("Race Controls");
                if (race != null)
                {
                    if (UiControls.Primary(Row(), "Start Synced Race"))
                        _error = race.StartSyncedRace() ? null : "Could not start the race. Check the active course.";
                    if (UiControls.Secondary(Row(), "Stop Race")) race.StopSyncedRace();
                }
                bool enabled = GUI.enabled;
                if (race != null && race.IsActive) GUI.enabled = false;
                if (UiControls.Secondary(Row(), "Push Active Course")) session.BroadcastCurrentCourse();
                GUI.enabled = enabled;
                if (UiControls.Secondary(Row(), "Sync Room Here")) session.SyncRoomAnchorToCurrentPlace();
            }
            else if (session.IsClient && session.HasRemoteCourse)
            {
                Note(session.RemoteCourseName);
                if (UiControls.Secondary(Row(), "Save Course Copy"))
                    _error = session.SaveReceivedCourseLocally() ? null : "Could not save the course.";
            }
            if (race == null || !race.IsActive) return;
            Heading("Standings");
            Note($"{race.ActiveCourseName} · {RaceStatus(race)}");
            foreach (var entry in race.Standings)
                Note(entry.finished ? $"#{entry.finishRank}  {entry.callsign}  {entry.totalSec:0.00} s"
                    : $"{entry.callsign}  ·  Lap {entry.lap}  ·  Gate {entry.nextGate}");
        }

        private static string RaceStatus(MultiplayerRaceMode race) =>
            race.Phase == 1 ? "Countdown" : race.Phase == 3 ? "Finished" : $"{race.RaceElapsed:0.0} s";

        private void OnGUI()
        {
            using (ViewerUi.Begin())
            {
                HomeSkin.Ensure();
                if (Event.current.type != EventType.Repaint || HomeMenu.Open || HomeMenu.Paused) return;
                var session = MultiplayerSession.Instance;
                if (!session || !session.IsConnected || session.Role == MultiplayerRole.Offline) return;
                if (_center == null)
                {
                    _center = new GUIStyle(HomeSkin.Body) { alignment = TextAnchor.MiddleCenter, fontSize = 13, fontStyle = FontStyle.Bold };
                    _center.normal.textColor = Color.white;
                    _countdown = new GUIStyle(_center) { fontSize = 54 };
                }
                if (ViewerKey.Config != null && ViewerKey.Config.mpShowNameplates && RemoteDroneManager.Instance)
                {
                    var camera = Camera.main;
                    if (camera && camera.isActiveAndEnabled) DrawNameplates(camera);
                }
                DrawRoster(session);
                DrawCountdown(session.RaceMode);
            }
        }

        private void DrawRoster(MultiplayerSession session)
        {
            float scale = ViewerUi.Scale;
            float width = Mathf.Min(180f, ViewerUi.Width - 24f);
            // RaceHud moves down on narrow screens. Shrink to its actual left edge.
            while (width >= 48f && RaceHud.PointerInRaceHud(new Vector3((16f + width) * scale, Screen.height - 42f * scale)))
                width -= 8f;
            if (width < 48f) return;
            var rect = new Rect(12f, 34f, width, 24f);
            GUI.Box(rect, GUIContent.none, HomeSkin.Glass);
            var race = session.RaceMode;
            string status = race != null && race.IsActive ? RaceStatus(race) : session.IsHost ? "Hosting" : "Connected";
            string count = session.Peers.Count + (session.Peers.Count == 1 ? " pilot" : " pilots");
            GUI.Label(rect, width < 140f ? count : count + " · " + status, _center);
        }

        private void DrawNameplates(Camera camera)
        {
            float scale = Mathf.Max(.01f, ViewerUi.Scale);
            var center = new Vector2(ViewerUi.Width, ViewerUi.Height) * .5f;
            var bounds = new Rect(0, 0, ViewerUi.Width, ViewerUi.Height);
            var visuals = RemoteDroneManager.Instance.ActiveVisuals;
            for (int i = 0; i < visuals.Count; i++)
            {
                var drone = visuals[i];
                if (!drone || drone.IsStale) continue;
                Color tint = DroneTrail.ColorForPlayer(drone.SlotIndex);
                var screenPos = camera.WorldToScreenPoint(drone.WorldPosition);
                var point = new Vector2(screenPos.x, Screen.height - screenPos.y) / scale;
                if (screenPos.z > 0 && bounds.Contains(point))
                {
                    float distance = Vector3.Distance(camera.transform.position, drone.WorldPosition);
                    _center.fontSize = Mathf.RoundToInt(Mathf.Lerp(16f, 11f, Mathf.InverseLerp(4f, 120f, distance)));
                    string label = $"{drone.Callsign}  ·  {distance:0} m";
                    float width = Mathf.Min(bounds.width, _center.CalcSize(new GUIContent(label)).x + 18f);
                    var rect = new Rect(Mathf.Clamp(point.x - width * .5f, 0, bounds.width - width),
                        Mathf.Clamp(point.y - 42f, 0, Mathf.Max(0, bounds.height - 24f)), width, 24f);
                    GUI.Box(rect, GUIContent.none, HomeSkin.Glass);
                    _center.normal.textColor = tint;
                    GUI.Label(rect, label, _center);
                }
                else
                {
                    var direction = point - center;
                    if (screenPos.z <= 0) direction = -direction;
                    if (direction.sqrMagnitude < .001f) direction = Vector2.down;
                    var limit = Vector2.Max(Vector2.one, center - Vector2.one * 18f);
                    var edge = center + direction / Mathf.Max(Mathf.Abs(direction.x) / limit.x, Mathf.Abs(direction.y) / limit.y);
                    var matrix = GUI.matrix;
                    GUIUtility.RotateAroundPivot(Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg, edge);
                    tint.a = .8f;
                    HomeSkin.Fill(new Rect(edge.x - 11f, edge.y - 11f, 22f, 22f), HomeSkin.Chevron, tint);
                    GUI.matrix = matrix;
                }
            }
            _center.normal.textColor = Color.white;
            _center.fontSize = 13;
        }

        private void DrawCountdown(MultiplayerRaceMode race)
        {
            if (race == null) return;
            string text;
            float alpha = 1f;
            if (race.Phase == 1)
                text = Mathf.Clamp(Mathf.CeilToInt((float)race.CountdownRemaining), 1, 3).ToString();
            else if (race.Phase == 2 && race.RaceElapsed >= 0 && race.RaceElapsed < 1.2)
            {
                text = "GO!";
                alpha = 1f - Mathf.InverseLerp(.55f, 1.2f, (float)race.RaceElapsed);
            }
            else return;
            var rect = new Rect(ViewerUi.Width * .5f - 78f, ViewerUi.Height * .32f - 38f, 156f, 76f);
            Color old = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.Box(rect, GUIContent.none, HomeSkin.Glass);
            GUI.Label(rect, text, _countdown);
            GUI.color = old;
        }
    }
}
