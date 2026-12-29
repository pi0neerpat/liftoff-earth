using UnityEngine;

namespace LiftoffPassthru
{
    internal sealed class RaceHud : MonoBehaviour
    {
        private const float Margin = 12f, Gap = 6f, ToolHeight = 28f;
        private const float GateRowPitch = 36f;
        private static readonly Color PanelColor = new Color(0.025f, 0.05f, 0.065f, 0.9f);
        private static readonly GUIContent Lap = new GUIContent("LAP");
        private static readonly GUIContent Gate = new GUIContent("GATE");
        private static readonly GUIContent Finish = new GUIContent("FINISH");
        private static readonly GUIContent Separator = new GUIContent("·");
        private static readonly GUIContent Restart = new GUIContent("Restart");
        private static readonly string[] ModeOptions = { "Lap", "Point-to-Point" };
        private static readonly GUIContent LapMode = new GUIContent(ModeOptions[0]);
        private static readonly GUIContent PointToPointMode = new GUIContent(ModeOptions[1]);
        private static readonly GUIContent StartRole = new GUIContent("START");
        private static readonly GUIContent FinishRole = new GUIContent("FINISH");
        private static readonly GUIContent BothRoles = new GUIContent("START / FINISH");
        private static readonly GUIContent Waiting = new GUIContent("Fly through the start gate");
        private static readonly GUIContent LapComplete = new GUIContent("Lap complete");
        private static readonly GUIContent NewBestLap = new GUIContent("New best lap");
        private static readonly GUIContent Colon = new GUIContent(":");
        private static readonly GUIContent Dot = new GUIContent(".");
        private static readonly GUIContent Slash = new GUIContent("/");
        private static readonly GUIContent[] Digits =
        {
            new GUIContent("0"), new GUIContent("1"), new GUIContent("2"), new GUIContent("3"), new GUIContent("4"),
            new GUIContent("5"), new GUIContent("6"), new GUIContent("7"), new GUIContent("8"), new GUIContent("9")
        };

        private GUIStyle _heading, _text, _number, _center, _renameTitle, _gateRow, _toolButton, _dangerButton;
        private Vector2 _managerScroll, _gateScroll, _selectedScroll;
        private float _managerRowHeight;
        private Texture2D _marker;
        private bool _confirmClear, _confirmDelete, _editingName, _renameCommitted, _requestRenameFocus;
        private string _confirmRaceId, _editingRaceId, _editingNameValue, _editingOriginal;
        private int _cacheRevision = -1;
        private readonly GUIContent _raceCountLabel = new GUIContent();
        private readonly GUIContent _placeLabel = new GUIContent();
        private readonly GUIContent _gateCountLabel = new GUIContent();
        private readonly GUIContent _selectedGateHeading = new GUIContent();
        private readonly GUIContent _activeRaceNameContent = new GUIContent();
        private GUIContent[] _raceNames = new GUIContent[0];
        private GUIContent[] _raceDetails = new GUIContent[0];
        private GUIContent[] _raceModes = new GUIContent[0];
        private GUIContent[] _gateLabels = new GUIContent[0];
        private GUIContent[] _gateRoles = new GUIContent[0];
        private readonly GUIContent _selectedGateDetails = new GUIContent();
        private string[] _managerRowIds = System.Array.Empty<string>();
        private static Rect _raceHudRect;
        private static Rect _builderPanel, _gatesPanel, _selectedPanel, _managerPanel;
        private Rect _renameRect;
        private bool _renameVisible;
        private static RaceHud _instance;
        private static int _renameCancelledFrame = -1;

        private void Awake()
        {
            HomeSkin.Ensure();
            EnsureStyles();
            _instance = this;
            _marker = CreateMarker();
        }

        private void EnsureStyles()
        {
            if (_heading != null) return;
            _heading = new GUIStyle(HomeSkin.Heading) { fontSize = 15 };
            _text = new GUIStyle(HomeSkin.Body) { fontSize = 13 };
            _text.normal.textColor = HomeSkin.SecondaryText;
            _number = new GUIStyle(_heading) { fontSize = 14, alignment = TextAnchor.MiddleCenter };
            _center = new GUIStyle(_text) { alignment = TextAnchor.MiddleCenter };
            _renameTitle = new GUIStyle(HomeSkin.Ghost)
            {
                alignment = TextAnchor.MiddleLeft,
                fontSize = 15,
                padding = new RectOffset(8, 58, 3, 3)
            };
            _gateRow = new GUIStyle(HomeSkin.Card)
            {
                font = HomeSkin.Body.font,
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
                padding = new RectOffset(10, 10, 3, 3)
            };
            _gateRow.normal.textColor = _gateRow.hover.textColor = _gateRow.active.textColor =
                _gateRow.onNormal.textColor = _gateRow.onHover.textColor = _gateRow.onActive.textColor = HomeSkin.Text;
            _toolButton = new GUIStyle(HomeSkin.Ghost) { fontSize = 13, padding = new RectOffset(6, 6, 3, 3) };
            _dangerButton = new GUIStyle(HomeSkin.DangerButton) { fontSize = 13, padding = new RectOffset(6, 6, 3, 3) };
        }

        private void OnDestroy()
        {
            if (_marker) Destroy(_marker);
            if (_instance == this)
            {
                CancelRename();
                _instance = null;
            }
            _builderPanel = _gatesPanel = _selectedPanel = _managerPanel = default;
            _raceHudRect = Rect.zero;
        }

        internal static bool PointerInBuilderPanel(Vector3 screen)
        {
            var point = new Vector2(screen.x, Screen.height - screen.y) / ViewerUi.Scale;
            return _builderPanel.Contains(point) || _gatesPanel.Contains(point) || _selectedPanel.Contains(point) || _managerPanel.Contains(point);
        }

        internal static bool PointerInRaceHud(Vector3 screen)
        {
            var point = new Vector2(screen.x, Screen.height - screen.y) / ViewerUi.Scale;
            var race = RaceController.Instance;
            return race && race.IsRacing && !HomeMenu.Open && !HomeMenu.Paused && _raceHudRect.Contains(point);
        }

        internal static void ScrollManagerRowIntoViewForTour(int index)
        {
            if (_instance) _instance._managerScroll.y = index * _instance._managerRowHeight;
        }

        private void OnGUI()
        {
            var race = RaceController.Instance;
            if (!race || !race.IsRacing || HomeMenu.Open || HomeMenu.Paused || KeyPrompt.Active)
                _raceHudRect = Rect.zero;
            if (!race || HomeMenu.Open || HomeMenu.Paused || KeyPrompt.Active) return;
            using (ViewerUi.Begin())
            using (race.IsBuilderActive || race.IsRacing ? UiTourRunner.BeginGuiPass() : default)
            {
                var previousSkin = GUI.skin;
                GUI.skin = HomeSkin.Skin;
                try
                {
                    if (race.IsBuilderActive)
                    {
                        RefreshRaceCache(race);
                        if (race.IsManagerOpen) DrawManager(race);
                        else DrawBuilder(race);
                    }
                    else
                    {
                        _builderPanel = _gatesPanel = _selectedPanel = _managerPanel = default;
                        _confirmClear = _confirmDelete = false;
                        if (race.IsRacing) DrawRace(race);
                    }
                }
                finally { GUI.skin = previousSkin; }
            }
        }

        private void DrawBuilder(RaceController race)
        {
            _renameCommitted = false;
            bool renameWasVisible = _renameVisible;
            _renameVisible = false;
            if (_editingName) HandleRenameInput(race, _renameRect, renameWasVisible);
            if (_renameCommitted) return;

            float w = ViewerUi.Width, h = ViewerUi.Height;
            float topWidth = Mathf.Min(760f, Mathf.Min(Mathf.Max(620f, w - 216f), w - 2f * Margin));
            float topX = (w - topWidth) * 0.5f;
            _builderPanel = new Rect(topX, topX >= 204f ? Margin : 38f, topWidth, 50f);
            _managerPanel = default;
            float sideY = Mathf.Max(_builderPanel.yMax + 10f, 38f);
            float sideHeight = Mathf.Max(0f, h - sideY - 78f);
            float gatesWidth = Mathf.Min(288f, (w - 3f * Margin) * 0.52f);
            _gatesPanel = new Rect(Margin, sideY, gatesWidth, Mathf.Min(500f, sideHeight));
            float selectedWidth = Mathf.Min(264f, w - gatesWidth - 3f * Margin);
            _selectedPanel = race.SelectedIndex >= 0
                ? new Rect(w - Margin - selectedWidth, sideY, selectedWidth, Mathf.Min(486f, sideHeight))
                : default;

            GUI.Box(_builderPanel, GUIContent.none, HomeSkin.Glass);
            UiTourRunner.RecordControl("race.builder.panel", _builderPanel);
            float x = _builderPanel.x + 9f, y = _builderPanel.y + 9f;
            var racesButton = new Rect(x, y, 86f, 32f);
            if (Button(racesButton, "← Races", "race.builder.races_button"))
            {
                _confirmClear = false;
                race.OpenRaceManager();
                return;
            }

            var exit = new Rect(_builderPanel.xMax - 127f, y, 118f, 32f);
            var mode = new Rect(exit.x - Gap - 224f, y, 224f, 32f);
            var title = new Rect(racesButton.xMax + Gap, y, mode.x - racesButton.xMax - 2f * Gap, 32f);
            UiTourRunner.RecordControl("race.builder.title", title);
            if (_editingName && _editingRaceId == race.ActiveRaceId)
                DrawRenameField(title, title, true);
            else
            {
                if (GUI.Button(title, _activeRaceNameContent, _renameTitle))
                    BeginRename(race.ActiveRaceId, race.ActiveRaceName);
                GUI.Label(new Rect(title.xMax - 52f, y, 46f, 32f), "Rename", _text);
            }
            EqualSegmented(mode, race);
            if (Button(exit, "Exit to Pause", "race.builder.exit"))
            {
                race.ExitBuilderToPause();
                return;
            }

            GUI.Box(_gatesPanel, GUIContent.none, HomeSkin.Glass);
            x = _gatesPanel.x + Margin;
            y = _gatesPanel.y + 6f;
            float width = _gatesPanel.width - 2f * Margin;
            GUI.Label(new Rect(x, y, width, 28f), "COURSE BUILDER", _heading);
            var place = new Rect(x, y + 32f, width, 36f);
            UiTourRunner.RecordControl("race.builder.place_gate", place);
            if (UiControls.Primary(place, "+ Place Gate (Space)"))
            {
                race.PlaceGateAhead();
                return;
            }
            GUI.Label(new Rect(x, place.yMax + 2f, width, 28f), "WASD / QE to fly · Right-click to look", _text);

            DrawGateList(race);
            if (!race.IsBuilderActive) return;
            if (race.SelectedIndex >= 0 && _selectedPanel.height > 0f) DrawSelectedGate(race);
            else _selectedPanel = default;

            float helpWidth = Mathf.Min(620f, w - 2f * Margin);
            var help = new Rect((w - helpWidth) * 0.5f, h - 40f, helpWidth, 28f);
            GUI.Box(help, GUIContent.none, HomeSkin.ShortcutPanel);
            GUI.Label(help, "WASD / QE Fly · Shift Fast · Right-Click Look · Drag Gate · Space Place Gate", _center);
            if (Event.current.type == EventType.Repaint && race.RaceCamera &&
                race.TryGetTestStartMarkerWorldPos(out var marker))
            {
                var viewport = race.RaceCamera.WorldToViewportPoint(marker);
                if (viewport.z > 0f && viewport.x > 0f && viewport.x < 1f && viewport.y > 0f && viewport.y < 1f)
                {
                    var pill = new Rect(viewport.x * w - 52f, (1f - viewport.y) * h - 38f, 104f, 28f);
                    if (!_builderPanel.Overlaps(pill) && !_gatesPanel.Overlaps(pill) && !_selectedPanel.Overlaps(pill))
                        GUI.Label(pill, "START HERE", HomeSkin.Badge[2]);
                }
            }
            string notice = race.TransientNotice;
            if (notice != null)
                GUI.Label(new Rect(help.x, help.y - 32f, help.width, 28f), notice, _center);
        }

        private void EqualSegmented(Rect rect, RaceController race)
        {
            float halfWidth = rect.width * 0.5f;
            int next = UiControls.Segmented(rect, ModeOptions, race.IsPointToPoint ? 1 : 0, "race.builder.mode_toggle");
            UiTourRunner.RecordControl("race.builder.mode_toggle", race.IsPointToPoint
                ? new Rect(rect.x, rect.y, halfWidth, rect.height)
                : new Rect(rect.x + halfWidth, rect.y, halfWidth, rect.height));
            if (next != (race.IsPointToPoint ? 1 : 0))
                race.SetRaceLapMode(race.ActiveRaceId, next == 0);
        }

        private static string[] MakeManagerRowIds(int count)
        {
            var ids = new string[count * 7];
            for (int i = 0; i < count; i++)
            {
                string prefix = "race.manager.row." + i + ".";
                int at = i * 7;
                ids[at] = prefix + "title"; ids[at + 1] = prefix + "open";
                ids[at + 2] = prefix + "start"; ids[at + 3] = prefix + "mode";
                ids[at + 4] = prefix + "duplicate"; ids[at + 5] = prefix + "clear";
                ids[at + 6] = prefix + "delete";
            }
            return ids;
        }

        private void DrawManager(RaceController race)
        {
            _renameCommitted = false;
            bool renameWasVisible = _renameVisible;
            _renameVisible = false;
            if (_editingName) HandleRenameInput(race, _renameRect, renameWasVisible);
            if (_renameCommitted) return;

            float w = ViewerUi.Width, h = ViewerUi.Height;
            float width = Mathf.Min(820f, w - 2f * Margin);
            float panelX = (w - width) * 0.5f;
            float panelY = panelX >= 204f ? Margin : 38f;
            _managerPanel = new Rect(panelX, panelY, width, Mathf.Min(620f, h - panelY - Margin));
            _builderPanel = _gatesPanel = _selectedPanel = default;
            GUI.Box(_managerPanel, GUIContent.none, HomeSkin.Glass);
            UiTourRunner.RecordControl("race.manager.panel", _managerPanel);

            float x = panelX + 14f, y = panelY + 10f, contentWidth = width - 28f;
            var create = new Rect(_managerPanel.xMax - 150f, y + 11f, 136f, 34f);
            GUI.Label(new Rect(x, y, create.x - x - Gap, 30f), _placeLabel, _heading);
            GUI.Label(new Rect(x, y + 30f, create.x - x - Gap, 28f), _raceCountLabel, _text);
            UiTourRunner.RecordControl("race.manager.new", create);
            if (UiControls.Primary(create, "+ New Race"))
            {
                race.CreateRace();
                return;
            }

            float footerY = _managerPanel.yMax - 44f;
            if (Button(new Rect(create.x, footerY, 136f, 32f), "Back to Pause", "race.manager.close"))
            {
                race.ExitBuilderToPause();
                return;
            }

            y += 62f;
            var list = new Rect(x, y, contentWidth, footerY - y - 8f);
            var races = race.Races;
            if (races.Count == 0)
            {
                var empty = new Rect(x, y, contentWidth, 64f);
                GUI.Box(empty, GUIContent.none, HomeSkin.Card);
                GUI.Label(new Rect(x + 12f, y + 3f, contentWidth - 24f, 28f), "No races on this map yet", _heading);
                GUI.Label(new Rect(x + 12f, y + 31f, contentWidth - 24f, 28f), "Select + New Race to build one.", _text);
                return;
            }

            bool compact = contentWidth < 640f;
            float rowHeight = compact ? 140f : 94f;
            _managerRowHeight = rowHeight;
            float viewHeight = races.Count * rowHeight;
            float rowWidth = contentWidth - (viewHeight > list.height ? 16f : 0f);
            _managerScroll = UiTourRunner.BeginScrollView(list, _managerScroll, new Rect(0f, 0f, rowWidth, viewHeight));
            int first = Mathf.Max(0, Mathf.FloorToInt(_managerScroll.y / rowHeight));
            int end = Mathf.Min(races.Count, first + Mathf.CeilToInt(list.height / rowHeight) + 1);
            for (int i = first; i < end; i++)
            {
                var row = new Rect(0f, i * rowHeight, rowWidth, rowHeight - Gap);
                if (DrawManagerRow(race, i, list, row, compact)) break;
            }
            UiTourRunner.EndScrollView();
        }

        private bool DrawManagerRow(RaceController race, int index, Rect list, Rect row, bool compact)
        {
            var course = race.Races[index];
            int id = index * 7;
            GUI.Box(row, GUIContent.none, HomeSkin.Card);
            const float actionsWidth = 324f;
            float actionX = compact ? 10f : row.width - actionsWidth - 10f;
            float titleRight = compact ? row.width - 10f : actionX - 12f;
            var title = new Rect(10f, row.y + 7f, titleRight - 10f, 30f);
            if (UiTourRunner.Active) UiTourRunner.RecordControl(_managerRowIds[id], title);
            if (_editingName && _editingRaceId == course.id)
            {
                var windowTitle = new Rect(title.position + list.position - _managerScroll, title.size);
                DrawRenameField(title, windowTitle, list.Overlaps(windowTitle));
            }
            else
            {
                if (GUI.Button(title, _raceNames[index], _renameTitle)) BeginRename(course.id, course.name);
                GUI.Label(new Rect(title.xMax - 52f, title.y, 46f, 30f), "Rename", _text);
            }

            GUI.Label(new Rect(10f, row.y + 38f, titleRight - 10f, 28f), _raceDetails[index], _text);
            float y = row.y + (compact ? 66f : 9f);
            var mode = new Rect(actionX, y, 140f, 32f);
            var edit = new Rect(mode.xMax + Gap, y, 84f, 32f);
            var start = new Rect(edit.xMax + Gap, y, 88f, 32f);
            if (UiTourRunner.Active) UiTourRunner.RecordControl(_managerRowIds[id + 3], mode);
            if (GUI.Button(mode, _raceModes[index], _toolButton))
            {
                race.SetRaceLapMode(course.id, !course.isLap);
                return true;
            }
            if (UiTourRunner.Active) UiTourRunner.RecordControl(_managerRowIds[id + 1], edit);
            if (UiControls.Secondary(edit, "Edit"))
            {
                ResetConfirmation();
                race.OpenRaceEditor(course.id);
                return true;
            }
            if (UiTourRunner.Active) UiTourRunner.RecordControl(_managerRowIds[id + 2], start);
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && course.gates.Count >= 2;
            bool startClicked = UiControls.Primary(start, "Start");
            GUI.enabled = enabled;
            if (startClicked)
            {
                ResetConfirmation();
                race.StartRaceById(course.id);
                return true;
            }

            y += 36f;
            bool confirming = _confirmRaceId == course.id;
            bool clearing = confirming && _confirmClear, deleting = confirming && _confirmDelete;
            var duplicate = new Rect(actionX, y, 84f, ToolHeight);
            var clear = new Rect(duplicate.xMax + Gap, y, 112f, ToolHeight);
            var delete = new Rect(clear.xMax + Gap, y, 116f, ToolHeight);
            if (UiTourRunner.Active) UiTourRunner.RecordControl(_managerRowIds[id + 4], duplicate);
            if (GUI.Button(duplicate, clearing || deleting ? "Cancel" : "Duplicate", _toolButton))
            {
                if (clearing || deleting) ResetConfirmation();
                else
                {
                    race.DuplicateRace(course.id);
                    return true;
                }
            }
            if (UiTourRunner.Active) UiTourRunner.RecordControl(_managerRowIds[id + 5], clear);
            if (GUI.Button(clear, clearing ? "Confirm Clear" : "Clear", _toolButton))
            {
                if (clearing)
                {
                    race.ClearRace(course.id);
                    ResetConfirmation();
                    return true;
                }
                _confirmRaceId = course.id;
                _confirmClear = true;
                _confirmDelete = false;
            }
            if (UiTourRunner.Active) UiTourRunner.RecordControl(_managerRowIds[id + 6], delete);
            if (GUI.Button(delete, deleting ? "Confirm Delete" : "Delete", _dangerButton))
            {
                if (deleting)
                {
                    race.DeleteRace(course.id);
                    ResetConfirmation();
                    return true;
                }
                _confirmRaceId = course.id;
                _confirmClear = false;
                _confirmDelete = true;
            }
            return false;
        }

        private void RefreshRaceCache(RaceController race)
        {
            var races = race.Races;
            if (UiTourRunner.Active && _managerRowIds.Length != races.Count * 7)
                _managerRowIds = MakeManagerRowIds(races.Count);
            if (_cacheRevision == race.Revision) return;

            _cacheRevision = race.Revision;
            _activeRaceNameContent.text = race.ActiveRaceName;
            _activeRaceNameContent.tooltip = race.ActiveRaceName + " · " + (race.IsPointToPoint ? "Point-to-Point" : "Lap");
            _placeLabel.text = _placeLabel.tooltip = race.PlaceName;
            _raceCountLabel.text = "RACES  ·  " + races.Count;
            _gateCountLabel.text = race.GateCount.ToString();
            _raceNames = new GUIContent[races.Count];
            _raceDetails = new GUIContent[races.Count];
            _raceModes = new GUIContent[races.Count];
            for (int i = 0; i < races.Count; i++)
            {
                var course = races[i];
                _raceNames[i] = new GUIContent(course.name, course.name);
                int count = course.gates.Count;
                string detail = count == 1 ? "1 gate" : count + " gates";
                if (count < 2) detail += "  ·  Add at least 2 gates";
                else if (course.bestLapSeconds > 0f) detail += "  ·  Best lap " + course.bestLapSeconds.ToString("0.0") + " s";
                _raceDetails[i] = new GUIContent(detail);
                _raceModes[i] = course.isLap ? LapMode : PointToPointMode;
            }
            _gateLabels = new GUIContent[race.GateCount];
            _gateRoles = new GUIContent[race.GateCount];
            int start = race.StartGateIndex, finish = race.FinishGateIndex;
            for (int i = 0; i < race.GateCount; i++)
            {
                _gateLabels[i] = new GUIContent("#" + (i + 1));
                _gateRoles[i] = i == start ? (i == finish ? BothRoles : StartRole) : (i == finish ? FinishRole : null);
            }
            if (race.SelectedIndex >= 0)
            {
                var gate = race.GateAt(race.SelectedIndex);
                _selectedGateHeading.text = "SELECTED GATE #" + (race.SelectedIndex + 1);
                _selectedGateDetails.text = gate.width.ToString("0.0") + " × " + gate.height.ToString("0.0") + " m";
            }
        }

        private void ResetConfirmation()
        {
            _confirmRaceId = null;
            _confirmClear = _confirmDelete = false;
        }

        private void DrawRenameField(Rect rect, Rect windowRect, bool visible)
        {
            _renameRect = windowRect;
            _renameVisible = visible;
            GUI.SetNextControlName("RaceRename");
            _editingNameValue = GUI.TextField(rect, _editingNameValue, HomeSkin.Skin.textField);
            FocusRenameField();
            HomeMenu.Typing = true;
        }

        private void BeginRename(string id, string name)
        {
            _editingRaceId = id;
            _editingOriginal = _editingNameValue = name;
            _editingName = true;
            HomeMenu.Typing = true;
            _requestRenameFocus = true;
        }

        private void FocusRenameField()
        {
            if (!_requestRenameFocus) return;
            GUI.FocusControl("RaceRename");
            _requestRenameFocus = false;
        }

        private void HandleRenameInput(RaceController race, Rect rect, bool wasVisible)
        {
            Event e = Event.current;
            if (e == null) return;
            if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter))
            {
                CommitRename(race);
                e.Use();
            }
            else if (e.type == EventType.MouseDown && (!wasVisible || !rect.Contains(e.mousePosition)))
                CommitRename(race);
        }

        private void CommitRename(RaceController race)
        {
            string name = _editingNameValue == null ? "" : _editingNameValue.Trim();
            if (name.Length > 0 && _editingRaceId != null && race.RenameRace(_editingRaceId, name))
                _renameCommitted = true;
            _editingName = false;
            _editingRaceId = null;
            HomeMenu.Typing = false;
            GUIUtility.keyboardControl = 0;
        }

        internal static bool CancelRename()
        {
            var hud = _instance;
            if (!hud || !hud._editingName)
                return _renameCancelledFrame == Time.frameCount;
            hud._editingNameValue = hud._editingOriginal;
            hud._editingName = false;
            _renameCancelledFrame = Time.frameCount;
            hud._editingRaceId = null;
            HomeMenu.Typing = false;
            GUIUtility.keyboardControl = 0;
            Event.current?.Use();
            return true;
        }

        private static bool Button(Rect rect, string label, string id)
        {
            UiTourRunner.RecordControl(id, rect);
            return UiControls.Secondary(rect, label);
        }

        private void DrawGateList(RaceController race)
        {
            var panel = _gatesPanel;
            float x = panel.x + Margin, width = panel.width - 2f * Margin;
            float y = panel.y + 106f;
            GUI.Label(new Rect(x, y, 56f, 28f), "GATES", _heading);
            GUI.Label(new Rect(x + 58f, y, 44f, 28f), _gateCountLabel, HomeSkin.Badge[0]);
            if (GUI.Button(new Rect(x + width - 92f, y, 92f, ToolHeight),
                race.ShowFlightTrack ? "Track On" : "Track Off", _toolButton))
                race.ShowFlightTrack = !race.ShowFlightTrack;

            float footerY = panel.yMax - 12f - 34f;
            float actionsY = footerY - 2f * (ToolHeight + Gap);
            var list = new Rect(x, y + 30f, width, Mathf.Max(0f, actionsY - y - 36f));
            int count = race.GateCount;
            if (count == 0)
            {
                GUI.Box(list, GUIContent.none, HomeSkin.Card);
                GUI.Label(new Rect(x + 8f, list.y + 10f, width - 16f, 24f), "No gates placed yet", _heading);
                GUI.Label(new Rect(x + 8f, list.y + 38f, width - 16f, 16f), "Click + Place Gate or press Space", _text);
            }
            else
            {
                float height = count * GateRowPitch;
                float rowWidth = width - (height > list.height ? 16f : 0f);
                _gateScroll = UiTourRunner.BeginScrollView(list, _gateScroll, new Rect(0f, 0f, rowWidth, height));
                int first = Mathf.Max(0, Mathf.FloorToInt(_gateScroll.y / GateRowPitch));
                int end = Mathf.Min(count, first + Mathf.CeilToInt(list.height / GateRowPitch) + 1);
                for (int i = first; i < end; i++)
                {
                    var row = new Rect(0f, i * GateRowPitch, rowWidth, 30f);
                    bool selected = i == race.SelectedIndex;
                    var select = new Rect(row.x, row.y, row.width - 34f, row.height);
                    if (GUI.Toggle(select, selected, _gateLabels[i], _gateRow) && !selected) race.SelectGate(i);
                    bool portal = race.GateAt(i).isPortal;
                    if (portal)
                        GUI.Label(new Rect(select.xMax - 62f, row.y + 1f, 60f, ToolHeight), "PORTAL", HomeSkin.Badge[2]);
                    if (_gateRoles[i] != null)
                    {
                        float endX = select.xMax - (portal ? 64f : 3f);
                        GUI.Label(new Rect(endX - 108f, row.y + 1f, 108f, ToolHeight), _gateRoles[i],
                            HomeSkin.Badge[_gateRoles[i] == FinishRole ? 2 : 1]);
                    }
                    var testStart = new Rect(row.xMax - 30f, row.y + 1f, 30f, ToolHeight);
                    bool marked = i == race.TestStartGateIndex;
                    if (GUI.Toggle(testStart, marked, "▶", _toolButton) != marked)
                        race.SetTestStartGate(marked ? -1 : i);
                }
                UiTourRunner.EndScrollView();
            }

            bool enabled = GUI.enabled;
            GUI.enabled = enabled && count > 0;
            if (_confirmClear)
            {
                if (Pair(x, actionsY, width, "Confirm Clear", "Cancel", out bool cancel, _dangerButton))
                {
                    race.ClearCourse();
                    _confirmClear = false;
                }
                if (cancel) _confirmClear = false;
            }
            else
            {
                int selected = race.SelectedIndex;
                GUI.enabled = enabled && selected > 0;
                if (GUI.Button(new Rect(x, actionsY, 30f, ToolHeight), "▲", _toolButton)) race.ReorderSelected(-1);
                GUI.enabled = enabled && selected >= 0 && selected < count - 1;
                if (GUI.Button(new Rect(x + 36f, actionsY, 30f, ToolHeight), "▼", _toolButton)) race.ReorderSelected(1);
                GUI.enabled = enabled && count > 0;
                if (Pair(x + 72f, actionsY, width - 72f, selected >= 0 ? "Remove" : "Undo Last", "Clear All", out bool clear))
                {
                    if (selected < 0) race.SelectGate(count - 1);
                    race.DeleteSelected();
                }
                if (clear) _confirmClear = true;
            }

            GUI.enabled = enabled;
            bool ready = race.GateCount >= 2;
            GUI.enabled = enabled && ready;
            float testWidth = (width - 2f * Gap) / 3f;
            float testY = footerY - ToolHeight - Gap;
            bool lastFive = GUI.Button(new Rect(x, testY, testWidth, ToolHeight), "Last 5", _toolButton);
            bool lastTen = GUI.Button(new Rect(x + testWidth + Gap, testY, testWidth, ToolHeight), "Last 10", _toolButton);
            bool testHere = GUI.Button(new Rect(x + 2f * (testWidth + Gap), testY, testWidth, ToolHeight), "Test Here", _toolButton);
            GUI.enabled = enabled;
            if (lastFive || lastTen)
            {
                race.StartTestFlightLastGates(lastFive ? 5 : 10);
                return;
            }
            if (testHere)
            {
                int gate = race.TestStartGateIndex >= 0 ? race.TestStartGateIndex : race.SelectedIndex;
                race.StartTestFlightFromGate(gate >= 0 ? gate : race.StartGateIndex);
                return;
            }
            float saveWidth = (width - Gap) * 0.36f;
            if (Button(new Rect(x, footerY, saveWidth, 34f), "Save", "race.builder.save")) race.SaveCourse();

            var start = new Rect(x + saveWidth + Gap, footerY, width - saveWidth - Gap, 34f);
            UiTourRunner.RecordControl("race.builder.start_race", start);
            GUI.enabled = enabled && ready;
            bool startClicked = UiControls.Primary(start, "Start Race");
            GUI.enabled = enabled;
            if (startClicked) race.StartRace();
        }

        private void DrawSelectedGate(RaceController race)
        {
            var panel = _selectedPanel;
            GUI.Box(panel, GUIContent.none, HomeSkin.Glass);
            const float contentHeight = 512f, rowStep = ToolHeight + Gap;
            var list = new Rect(panel.x + 10f, panel.y + 6f, panel.width - 20f, panel.height - 12f);
            float width = list.width - (list.height < contentHeight ? 16f : 0f);
            _selectedScroll = UiTourRunner.BeginScrollView(list, _selectedScroll, new Rect(0f, 0f, width, contentHeight));
            GUI.Label(new Rect(0f, 0f, width, 28f), _selectedGateHeading, _heading);
            GUI.Label(new Rect(0f, 26f, width, 28f), _selectedGateDetails, _text);

            GUI.Label(new Rect(0f, 56f, width, 28f), "POSITION", _heading);
            float y = 84f;
            if (GUI.Button(new Rect(0f, y, width, ToolHeight), "Move to Aim", _toolButton)) race.MoveSelectedToAim();
            y += rowStep;
            float halfWidth = (width - Gap) * 0.5f;
            if (Pair(0f, y, halfWidth, "←", "→", out bool right)) race.MoveSelectedRelativeToCamera(Vector3.left);
            if (right) race.MoveSelectedRelativeToCamera(Vector3.right);
            if (Pair(halfWidth + Gap, y, halfWidth, "↑", "↓", out bool down)) race.MoveSelectedRelativeToCamera(Vector3.up);
            if (down) race.MoveSelectedRelativeToCamera(Vector3.down);
            y += rowStep;
            if (Pair(0f, y, width, "Fwd", "Back", out bool back)) race.MoveSelectedRelativeToCamera(Vector3.forward);
            if (back) race.MoveSelectedRelativeToCamera(Vector3.back);

            y += rowStep;
            GUI.Label(new Rect(0f, y, width, 28f), "SIZE & ANGLE", _heading);
            y += 28f;
            if (Pair(0f, y, width, "Width −", "Width +", out bool wider)) race.ResizeSelected(-1f, 0f);
            if (wider) race.ResizeSelected(1f, 0f);
            y += rowStep;
            if (Pair(0f, y, width, "Height −", "Height +", out bool taller)) race.ResizeSelected(0f, -1f);
            if (taller) race.ResizeSelected(0f, 1f);
            y += rowStep;
            if (Pair(0f, y, width, "Yaw −15°", "Yaw +15°", out bool yaw)) race.RotateSelected(-15f, 0f);
            if (yaw) race.RotateSelected(15f, 0f);
            y += rowStep;
            if (Pair(0f, y, width, "Pitch −10°", "Pitch +10°", out bool pitch)) race.RotateSelected(0f, -10f);
            if (pitch) race.RotateSelected(0f, 10f);

            y += rowStep;
            GUI.Label(new Rect(0f, y, width, 28f), "ROLE", _heading);
            y += 28f;
            if (Pair(0f, y, width, "Set Start", "Set Finish", out bool finish)) race.SetStartSelected();
            if (finish) race.SetFinishSelected();
            y += rowStep;
            bool portal = race.GateAt(race.SelectedIndex).isPortal;
            if (GUI.Button(new Rect(0f, y, width, ToolHeight), portal ? "Portal Gate: On" : "Portal Gate: Off", _toolButton))
                race.TogglePortalSelected();
            y += rowStep;
            bool marked = race.TestStartGateIndex == race.SelectedIndex;
            if (GUI.Button(new Rect(0f, y, width, ToolHeight), marked ? "Clear Start Here" : "Set Start Here", _toolButton))
                race.SetTestStartGate(marked ? -1 : race.SelectedIndex);
            y += rowStep;
            if (GUI.Button(new Rect(0f, y, width, ToolHeight), "Duplicate Gate", _toolButton)) race.DuplicateSelected();
            UiTourRunner.EndScrollView();
        }

        private bool Pair(float x, float y, float width, string left, string right, out bool rightClicked, GUIStyle leftStyle = null)
        {
            float half = (width - Gap) * 0.5f;
            bool leftClicked = GUI.Button(new Rect(x, y, half, ToolHeight), left, leftStyle ?? _toolButton);
            rightClicked = GUI.Button(new Rect(x + half + Gap, y, half, ToolHeight), right, _toolButton);
            return leftClicked;
        }

        private void DrawRace(RaceController race)
        {
            const float y = 12f, height = 36f;
            bool finished = race.RaceFinished;
            bool lap = !race.IsPointToPoint;
            int gate = (race.NextGateIndex - race.StartGateIndex + race.GateCount) % race.GateCount + 1;
            float timeWidth = 50f;
            float width = finished ? 144f + timeWidth : 151f + timeWidth +
                8f * (DigitCount(gate) + DigitCount(race.GateCount)) +
                (lap ? 45f + 8f * DigitCount(race.CurrentLap) : 0f);
            width += race.IsTestFlight ? 186f : 72f;
            float x = (ViewerUi.Width - width) * 0.5f;
            float top = x >= 204f ? y : 38f;
            _raceHudRect = new Rect(x, top, width, height);
            GUI.Box(_raceHudRect, GUIContent.none, HomeSkin.Glass);
            var edit = new Rect(_raceHudRect.xMax - 72f, top + 3f, 66f, 30f);
            var restart = new Rect(edit.x - 74f, top + 3f, 68f, 30f);
            UiTourRunner.RecordControl("race.hud.restart", restart);
            if (GUI.Button(edit, "Edit (B)", _toolButton))
            {
                race.EditCurrentRace();
                return;
            }
            if (GUI.Button(restart, Restart, _toolButton)) race.RestartRace();
            if (race.IsTestFlight)
            {
                var full = new Rect(restart.x - 60f, top + 3f, 54f, 30f);
                if (GUI.Button(full, "Full", _toolButton))
                {
                    race.StartRace();
                    return;
                }
                GUI.Label(new Rect(full.x - 54f, top + 3f, 48f, 30f), "TEST", HomeSkin.Badge[2]);
            }
            if (Event.current.type != EventType.Repaint) return;
            float left = x + 10f;
            if (finished)
            {
                GUI.Label(new Rect(left, top, 48f, height), Finish, _text);
                DrawTime(race.LastLapSeconds, left + 50f, top, height);
            }
            else
            {
                if (lap)
                {
                    GUI.Label(new Rect(left, top, 31f, height), Lap, _text);
                    left = DrawNumber(race.CurrentLap, left + 27f, top, height, 1);
                    GUI.Label(new Rect(left + 4f, top, 14f, height), Separator, _center);
                    left += 18f;
                }
                GUI.Label(new Rect(left, top, 33f, height), Gate, _text);
                left = DrawNumber(gate, left + 33f, top, height, 1);
                GUI.Label(new Rect(left, top, 8f, height), Slash, _number);
                left = DrawNumber(race.GateCount, left + 8f, top, height, 1);
                GUI.Label(new Rect(left + 4f, top, 14f, height), Separator, _center);
                DrawTime(race.LapElapsed, left + 18f, top, height);
            }

            string notice = race.TransientNotice;
            if (!finished && notice != null)
            {
                float noticeY = top > y ? top - 32f : top + height + 4f;
                float center = ViewerUi.Width * 0.5f;
                if (!race.RaceStarted)
                {
                    Fill(new Rect(center - 103f, noticeY, 206f, 28f), PanelColor);
                    GUI.Label(new Rect(center - 103f, noticeY, 206f, 28f), Waiting, _center);
                }
                else if (notice == "Lap complete" || notice == "New best lap")
                {
                    Fill(new Rect(center - 103f, noticeY, 206f, 28f), PanelColor);
                    GUI.Label(new Rect(center - 97f, noticeY, 113f, 28f), notice == "New best lap" ? NewBestLap : LapComplete, _center);
                    DrawTime(race.LastLapSeconds, center + 27f, noticeY, 28f);
                }
            }

            var camera = race.RaceCamera;
            if (camera && race.TryGetNextGateWorldPos(out var world)) DrawMarker(camera, world);
        }

        private static Texture2D CreateMarker()
        {
            const int size = 24;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "Race gate marker",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float radius = new Vector2(x + 0.5f - size * 0.5f, y + 0.5f - size * 0.5f).magnitude;
                    float coverage = Mathf.Clamp01(11.5f - radius);
                    float white = Mathf.Clamp01(10f - radius);
                    float alpha = coverage * Mathf.Lerp(0.62f, 1f, white);
                    pixels[y * size + x] = new Color(white, white, white, alpha);
                }
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        private void DrawMarker(Camera camera, Vector3 world)
        {
            float w = ViewerUi.Width, h = ViewerUi.Height;
            var viewport = camera.WorldToViewportPoint(world);
            var screen = new Vector2(viewport.x * w, (1f - viewport.y) * h);
            if (!(viewport.z > 0f && viewport.x >= 0.03f && viewport.x <= 0.97f &&
                viewport.y >= 0.03f && viewport.y <= 0.97f))
            {
                const float padding = 24f;
                var center = new Vector2(w * 0.5f, h * 0.5f);
                Vector2 direction;
                if (Mathf.Abs(viewport.z) < 0.0001f)
                {
                    Vector3 local = camera.transform.InverseTransformPoint(world);
                    direction = new Vector2(local.x, -local.y);
                }
                else
                {
                    direction = screen - center;
                    if (viewport.z < 0f) direction = -direction;
                }
                if (direction.sqrMagnitude < 0.0001f) direction = Vector2.down;
                float edge = Mathf.Min((center.x - padding) / Mathf.Abs(direction.x),
                    (center.y - padding) / Mathf.Abs(direction.y));
                screen = center + direction * edge;
            }

            GUI.DrawTexture(new Rect(screen.x - 6f, screen.y - 6f, 12f, 12f), _marker);
        }

        private void DrawTime(float seconds, float x, float y, float height)
        {
            int tenths = Mathf.Clamp(Mathf.FloorToInt(seconds * 10f), 0, 59999);
            x = DrawNumber(tenths / 600, x, y, height, 2);
            GUI.Label(new Rect(x, y, 5f, height), Colon, _number);
            x = DrawNumber(tenths / 10 % 60, x + 5f, y, height, 2);
            GUI.Label(new Rect(x, y, 5f, height), Dot, _number);
            DrawNumber(tenths % 10, x + 5f, y, height, 1);
        }

        private float DrawNumber(int number, float x, float y, float height, int minimumDigits)
        {
            int count = Mathf.Max(minimumDigits, DigitCount(number));
            float end = x + 8f * count;
            for (int i = count - 1; i >= 0; i--)
            {
                GUI.Label(new Rect(x + i * 8f, y, 8f, height), Digits[number % 10], _number);
                number /= 10;
            }
            return end;
        }

        private static int DigitCount(int number)
        {
            int count = 1;
            while (number >= 10) { count++; number /= 10; }
            return count;
        }

        private static void Fill(Rect rect, Color color)
        {
            var old = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = old;
        }
    }
}
