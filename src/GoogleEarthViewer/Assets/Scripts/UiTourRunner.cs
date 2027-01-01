using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace LiftoffPassthru
{
    internal sealed class UiTourRunner : MonoBehaviour
    {
        internal static bool Active { get; private set; }
        internal static bool SuppressDiskWrites => Active;
        internal static bool Targeting(string id) => Active && _instance && _instance._step?.controlId == id;
        internal static int TrackedRecentIndex { get; private set; } = -1;

        private static UiTourRunner _instance;
        private const double TourBudgetSeconds = 240.0;
        private double _tourDeadline;
        private float RemainingSeconds => (float)(_tourDeadline - Time.realtimeSinceStartupAsDouble);
        private static string _baseOutDir, _outDir;
        private static bool _fultonOnly, _arenaSweep;
        private static Vector2Int _size = new Vector2Int(1280, 720);
        private static bool _prepared;
        private Vector2 _originOffset;
        private readonly Stack<(Vector2 Offset, bool NativePushed, bool ParentActive, EventType PrevType)> _originStack =
            new Stack<(Vector2, bool, bool, EventType)>();
        private Vector2 _activeWindowPos, _activeWindowDelta;
        private EventType _activeEventType;
        private bool _inSyntheticPass;
        private int _lastInjectedFrame = -1;
        private int _controlFrame = -1;
        private bool _inputPositionMismatch;
        private string _targetInput;
        private readonly List<string> _inputTrace = new List<string>();
        private readonly Dictionary<string, Rect> _controls = new Dictionary<string, Rect>();
        private readonly Dictionary<(string Prefix, int Index), string> _segmentIds =
            new Dictionary<(string, int), string>();
        private readonly Queue<MouseInput> _input = new Queue<MouseInput>();

        internal readonly struct MouseInput
        {
            internal readonly EventType Type;
            internal readonly Vector2 WindowPos, Delta;
            internal readonly int Button, ClickCount;

            internal MouseInput(EventType type, Vector2 windowPos, Vector2 delta, int button, int clickCount)
            {
                Type = type;
                WindowPos = windowPos;
                Delta = delta;
                Button = button;
                ClickCount = clickCount;
            }
        }

        [Serializable]
        private sealed class Step
        {
            public string name, action, controlId, before, after, error, screenshot;
            public float clickX, clickY;
            public Rect targetRect;
            public bool passed, skipped;
        }

        [Serializable]
        private sealed class ArenaPerf
        {
            public string mode, pose;
            public string toggle = "";
            public int frames, treesDrawn, shrubsDrawn, grassDrawn, buildings, drawCalls;
            public float avgFrameMs, p95FrameMs, fps;
        }

        [Serializable]
        private sealed class Report
        {
            public bool passed;
            public int width, height;
            public string runDir;
            public string fullScreenMode;
            public float dpi;
            public int cameraPixelWidth, cameraPixelHeight;
            public bool cameraAllowHDR;
            public List<ArenaPerf> arenaPerf = new List<ArenaPerf>();
            public List<Step> steps = new List<Step>();
            public List<string> exceptions = new List<string>();
        }

        private readonly Report _report = new Report();
        private Step _step;
        private double _stepStartedAt;

        internal static void Prepare()
        {
            if (_prepared) return;
            _prepared = true;
            _fultonOnly = _arenaSweep = false;
            string[] args = System.Environment.GetCommandLineArgs();
            for (int i = 1; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg == "-ui-tour")
                {
                    Active = true;
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("-", StringComparison.Ordinal))
                        _outDir = args[++i];
                }
                else if (arg.StartsWith("-ui-tour=", StringComparison.Ordinal))
                {
                    Active = true;
                    _outDir = arg.Substring("-ui-tour=".Length);
                }
                else if (arg == "--fulton-only" || arg == "-fulton-only") _fultonOnly = true;
                else if (arg == "--arena-sweep" || arg == "-arena-sweep") _arenaSweep = true;
                else if (arg == "-ui-tour-size" && i + 1 < args.Length)
                {
                    string[] size = args[i + 1].Split('x');
                    if (size.Length == 2 &&
                        int.TryParse(size[0], NumberStyles.None, CultureInfo.InvariantCulture, out int w) &&
                        int.TryParse(size[1], NumberStyles.None, CultureInfo.InvariantCulture, out int h))
                        _size = new Vector2Int(Mathf.Clamp(w, 640, 4096), Mathf.Clamp(h, 480, 4096));
                }
            }
        }

        internal static void TryAttach(GameObject host)
        {
            Prepare();
            if (!Active) return;
            try
            {
                if (string.IsNullOrWhiteSpace(_outDir))
                    throw new ArgumentException("-ui-tour requires an output directory.");
                _baseOutDir = Path.GetFullPath(_outDir);
                Directory.CreateDirectory(_baseOutDir);
                string stem = DateTime.UtcNow.ToString("r_yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
                // Unix rename cannot replace a nonempty directory, even for simultaneous tours.
                string staging = Path.Combine(_baseOutDir, Guid.NewGuid().ToString("N"));
                string orbit = Path.Combine(staging, "orbit");
                try
                {
                    Directory.CreateDirectory(orbit);
                    for (int i = 0; ; i++)
                    {
                        _outDir = Path.Combine(_baseOutDir, i == 0 ? stem : stem + "_" + i.ToString(CultureInfo.InvariantCulture));
                        if (Directory.Exists(_outDir) || File.Exists(_outDir)) continue;
                        try { Directory.Move(staging, _outDir); break; }
                        catch (IOException) when (Directory.Exists(_outDir) || File.Exists(_outDir)) { }
                    }
                }
                finally
                {
                    if (Directory.Exists(orbit)) Directory.Delete(orbit);
                    if (Directory.Exists(staging)) Directory.Delete(staging);
                }
                _instance = host.AddComponent<UiTourRunner>();
                _instance._report.runDir = Path.GetFileName(_outDir);
                try
                {
                    File.WriteAllText(Path.Combine(_baseOutDir, "latest_run.txt"), _instance._report.runDir + "\n");
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    Debug.LogWarning("UI tour latest_run.txt: " + ViewerKey.Mask(e.Message));
                }
            }
            catch (Exception e)
            {
                Debug.LogError("UI tour: " + ViewerKey.Mask(e.Message));
                Application.Quit(1);
            }
        }

        internal readonly struct GuiPassScope : IDisposable
        {
            private readonly UiTourRunner _tour;
            private readonly Event _current;
            private readonly EventType _savedType, _type;
            private readonly Vector2 _savedPosition, _savedDelta;
            private readonly int _savedButton, _savedClickCount, _hotControl;
            private readonly PointerType _savedPointerType;
            private readonly EventModifiers _savedModifiers;

            internal GuiPassScope(UiTourRunner tour, Event current, MouseInput input)
            {
                _tour = tour;
                _current = current;
                _savedType = current.type;
                _savedPosition = current.mousePosition;
                _savedDelta = current.delta;
                _savedButton = current.button;
                _savedClickCount = current.clickCount;
                _savedPointerType = current.pointerType;
                _savedModifiers = current.modifiers;
                _type = input.Type;
                _hotControl = GUIUtility.hotControl;

                current.type = input.Type;
                current.button = input.Button;
                current.clickCount = input.ClickCount;
                current.pointerType = PointerType.Mouse;
                current.modifiers = EventModifiers.None;
            }

            public void Dispose()
            {
                if (_current == null) return;
                try
                {
                    Matrix4x4 matrix = GUI.matrix;
                    _tour._inputTrace.Add($"{_type}/{_current.rawType}->{_current.type} " +
                        $"windowMouse={_tour._activeWindowPos:F2} " +
                        $"hotControl={_hotControl}->{GUIUtility.hotControl} scale=({matrix.m00:F3},{matrix.m11:F3}) {_tour._targetInput}");
                }
                finally
                {
                    _current.type = _savedType;
                    _current.button = _savedButton;
                    _current.clickCount = _savedClickCount;
                    _current.pointerType = _savedPointerType;
                    _current.modifiers = _savedModifiers;
                    _current.delta = _savedDelta;
                    _current.mousePosition = _savedPosition;
                    _tour._inSyntheticPass = false;
                }
            }
        }

        internal static GuiPassScope BeginGuiPass()
        {
            if (!Active || !_instance) return default;
            var tour = _instance;
            tour._originOffset = Vector2.zero;
            tour._originStack.Clear();
            Event current = Event.current;
            if (current == null || current.type != EventType.Repaint) return default;

            if (tour._input.Count != 0 && tour._lastInjectedFrame != Time.frameCount)
            {
                tour._lastInjectedFrame = Time.frameCount;
                var input = tour._input.Dequeue();
                var scope = new GuiPassScope(tour, current, input);
                tour._targetInput = "target not reached";
                tour._activeWindowPos = input.WindowPos;
                tour._activeWindowDelta = input.Delta;
                tour._activeEventType = input.Type;
                tour._inSyntheticPass = true;
                tour.SyncSyntheticMouse();
                return scope;
            }

            tour.BeginControlFrame();
            return default;
        }

        private void BeginControlFrame()
        {
            if (_controlFrame == Time.frameCount) return;
            _controlFrame = Time.frameCount;
            _controls.Clear();
        }

        private Vector2 CurrentLocalMouse() => (_activeWindowPos / ViewerUi.Scale) - _originOffset;

        private void SyncSyntheticMouse()
        {
            if (!_inSyntheticPass) return;
            Event e = Event.current;
            if (e == null) return;
            Vector2 localPosition = CurrentLocalMouse();
            e.mousePosition = localPosition;
            e.delta = _activeWindowDelta / ViewerUi.Scale;
            _inputPositionMismatch |= e.mousePosition != localPosition;
        }

        internal static Vector2 BeginScrollView(Rect position, Vector2 scrollPosition, Rect viewRect,
            bool alwaysShowHorizontal = false, bool alwaysShowVertical = false)
        {
            if (PushSyntheticClip(position, position.position - scrollPosition)) return scrollPosition;
            Vector2 nextScroll = GUI.BeginScrollView(position, scrollPosition, viewRect, alwaysShowHorizontal, alwaysShowVertical);
            PushOrigin(position.position - nextScroll, nativePushed: true);
            return nextScroll;
        }

        internal static void EndScrollView()
        {
            if (PopOrigin()) GUI.EndScrollView();
        }

        internal static void BeginGroup(Rect position)
        {
            if (PushSyntheticClip(position, position.position)) return;
            GUI.BeginGroup(position);
            PushOrigin(position.position, nativePushed: true);
        }

        internal static void EndGroup()
        {
            if (PopOrigin()) GUI.EndGroup();
        }

        private static bool PushSyntheticClip(Rect position, Vector2 offset)
        {
            if (!Active || !_instance || !_instance._inSyntheticPass) return false;
            // Native GUIClip can mask input using the OS cursor during a synthetic pass.
            _instance.SyncSyntheticMouse();
            Event current = Event.current;
            EventType prevType = current?.type ?? EventType.Ignore;
            bool parentActive = prevType == _instance._activeEventType;
            bool allowInside = position.Contains(_instance.CurrentLocalMouse()) ||
                (GUIUtility.hotControl != 0 && (_instance._activeEventType == EventType.MouseDrag ||
                    _instance._activeEventType == EventType.MouseUp));
            PushOrigin(offset, nativePushed: false, parentActive: parentActive, prevType: prevType);
            if (!allowInside && parentActive)
                current.type = EventType.Ignore;
            _instance.SyncSyntheticMouse();
            return true;
        }

        private static void PushOrigin(Vector2 offset, bool nativePushed, bool parentActive = false, EventType prevType = EventType.Ignore)
        {
            if (!Active || !_instance) return;
            _instance._originStack.Push((_instance._originOffset, nativePushed, parentActive, prevType));
            _instance._originOffset += offset;
        }

        private static bool PopOrigin()
        {
            if (!Active || !_instance) return true;
            var (offset, nativePushed, parentActive, prevType) = _instance._originStack.Pop();
            _instance._originOffset = offset;
            if (nativePushed) return true;
            _instance.SyncSyntheticMouse();

            Event current = Event.current;
            if (parentActive && current != null && current.type == EventType.Ignore)
                current.type = prevType;
            return false;
        }

        internal static void RecordControl(string id, Rect localRect)
        {
            if (!Active || !_instance) return;
            if (_instance._inSyntheticPass)
            {
                _instance.SyncSyntheticMouse();
                if (id == _instance._step.controlId)
                {
                    Event e = Event.current;
                    _instance._targetInput = $"targetMouse={e.mousePosition:F2} localRect={localRect:F2} " +
                        $"inside={localRect.Contains(e.mousePosition)} targetEvent={e.type}";
                }
                return;
            }
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            _instance.BeginControlFrame();
            float scale = ViewerUi.Scale;
            _instance._controls[id] = new Rect((localRect.position + _instance._originOffset) * scale, localRect.size * scale);
        }

        internal static void RecordSegment(string idPrefix, int index, Rect localRect)
        {
            if (!Active || !_instance || string.IsNullOrEmpty(idPrefix)) return;
            if (!_instance._inSyntheticPass && Event.current.type != EventType.Repaint) return;
            var key = (idPrefix, index);
            if (!_instance._segmentIds.TryGetValue(key, out string id))
                _instance._segmentIds[key] = id = idPrefix + "." + index.ToString(CultureInfo.InvariantCulture);
            RecordControl(id, localRect);
        }

        private static bool OnScreen(Rect r) => r.width > 0 && r.height > 0 &&
            r.xMin >= -0.5f && r.yMin >= -0.5f &&
            r.xMax <= Screen.width + 0.5f && r.yMax <= Screen.height + 0.5f;

        private Rect Target(string id)
        {
            Require(_controls.TryGetValue(id, out Rect rect), "Control was not drawn: " + id);
            _step.targetRect = rect;
            Require(OnScreen(rect), "Control is outside the window: " + id);
            return rect;
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static IEnumerator Frames(int count)
        {
            for (int i = 0; i < count; i++) yield return null;
        }

        private void Mouse(EventType type, Vector2 windowPos, Vector2 delta = default)
        {
            _input.Enqueue(new MouseInput(type, windowPos, delta, button: 0, clickCount: 1));
        }

        private IEnumerator WaitForInput()
        {
            float deadline = Time.realtimeSinceStartup + 3f;
            while (_input.Count != 0 && Time.realtimeSinceStartup < deadline) yield return null;
            Require(_input.Count == 0, "The Viewer stopped drawing before the input was delivered.");
            Require(!_inputPositionMismatch, "The IMGUI event did not retain the requested mouse position.");
            yield return Frames(2);
        }

        private IEnumerator ClickControl(string id)
        {
            yield return Frames(2);
            Vector2 point = Target(id).center;
            _step.clickX = point.x;
            _step.clickY = point.y;
            Mouse(EventType.MouseMove, point);
            Mouse(EventType.MouseDown, point);
            Mouse(EventType.MouseUp, point);
            yield return WaitForInput();
        }

        private IEnumerator ClickRect(Vector2 point)
        {
            Require(point.x >= 0f && point.x < Screen.width && point.y >= 0f && point.y < Screen.height,
                "Synthetic mouse position is outside the window.");
            _step.clickX = point.x;
            _step.clickY = point.y;
            Mouse(EventType.MouseMove, point);
            Mouse(EventType.MouseDown, point);
            Mouse(EventType.MouseUp, point);
            yield return WaitForInput();
        }

        private IEnumerator ScrollPreviewControlIntoView(HomeMenu home, string id)
        {
            yield return Frames(2);
            Require(_controls.TryGetValue(id, out Rect control), "Preview control was not drawn: " + id);
            Rect viewport = home.PreviewViewportForTour;
            float scale = ViewerUi.Scale;
            if (control.yMin / scale < viewport.yMin || control.yMax / scale > viewport.yMax)
            {
                home.ScrollPreviewByForTour(control.center.y / scale - viewport.center.y);
                yield return Frames(3);
            }
        }

        private static Rect ScaleRect(Rect rect, float scale) =>
            new Rect(rect.position * scale, rect.size * scale);

        private static Rect Intersect(Rect first, Rect second)
        {
            float xMin = Mathf.Max(first.xMin, second.xMin), yMin = Mathf.Max(first.yMin, second.yMin);
            return new Rect(xMin, yMin, Mathf.Max(0f, Mathf.Min(first.xMax, second.xMax) - xMin),
                Mathf.Max(0f, Mathf.Min(first.yMax, second.yMax) - yMin));
        }

        private IEnumerator DragControl(string id, float startNormX, float endNormX)
        {
            yield return Frames(2);
            Rect rect = Target(id);
            var start = new Vector2(Mathf.Lerp(rect.xMin, rect.xMax, startNormX), rect.center.y);
            var end = new Vector2(Mathf.Lerp(rect.xMin, rect.xMax, endNormX), rect.center.y);
            _step.clickX = start.x;
            _step.clickY = start.y;
            Mouse(EventType.MouseMove, start);
            Mouse(EventType.MouseDown, start);
            Mouse(EventType.MouseDrag, end, end - start);
            Mouse(EventType.MouseUp, end);
            yield return WaitForInput();
        }

        private void LogStepElapsed()
        {
            if (_step != null)
                Debug.Log($"UI tour step {_step.name} elapsed={Time.realtimeSinceStartupAsDouble - _stepStartedAt:F2}s");
        }

        private void BeginStep(string name, string action, string controlId = "")
        {
            LogStepElapsed();
            _stepStartedAt = Time.realtimeSinceStartupAsDouble;
            _inputTrace.Clear();
            _inputPositionMismatch = false;
            _step = new Step
            {
                name = name, action = action, controlId = controlId,
                before = "", after = "", error = "", screenshot = "",
            };
            _report.steps.Add(_step);
        }

        private static string Display<T>(T value) => ViewerKey.Mask(Convert.ToString(value, CultureInfo.InvariantCulture));

        private IEnumerator Change<T>(string name, string id, Func<T> read, T expected, string screenshot = null)
        {
            BeginStep(name, "click", id);
            _step.before = Display(read());
            yield return ClickControl(id);
            T value = read();
            _step.after = Display(value);
            Require(EqualityComparer<T>.Default.Equals(value, expected), "Expected " + Display(expected) + " after clicking " + id);
            if (screenshot != null) yield return Capture(screenshot);
            _step.passed = true;
        }

        private IEnumerator Flip(string name, string id, Func<bool> read)
        {
            bool original = read();
            yield return Change(name, id, read, !original);
            yield return Change("Restore " + name, id, read, original);
        }

        private IEnumerator Capture(string filename)
        {
            string path = Path.Combine(_outDir, filename);
            string stem = Path.GetFileNameWithoutExtension(filename);
            string extension = Path.GetExtension(filename);
            for (int i = 1; File.Exists(path) || Directory.Exists(path); i++)
            {
                filename = stem + "_" + i.ToString(CultureInfo.InvariantCulture) + extension;
                path = Path.Combine(_outDir, filename);
            }
            yield return new WaitForEndOfFrame();
            if (_stillValid != null && !_stillValid()) yield break;
            ScreenCapture.CaptureScreenshot(path);
            yield return Frames(2);
            float deadline = Time.realtimeSinceStartup + 8f;
            while (Time.realtimeSinceStartup < deadline && !(File.Exists(path) && new FileInfo(path).Length > 0))
                yield return null;
            Require(File.Exists(path) && new FileInfo(path).Length > 0, "Screenshot was not written: " + filename);
            _step.screenshot = filename;
        }

        private void CheckLayout(string firstId, string secondId)
        {
            Require(_controls.TryGetValue(firstId, out Rect first), "Missing panel: " + firstId);
            Require(_controls.TryGetValue(secondId, out Rect second), "Missing panel: " + secondId);
            Require(!first.Overlaps(second), "Panels overlap: " + firstId + ", " + secondId);
            foreach (var entry in _controls)
                Require(OnScreen(entry.Value), "Control is outside the window: " + entry.Key);
        }

        private void CheckPauseLayout(bool environment = false)
        {
            CheckLayout("pause.drawer", "pause.hotkeys");
            Rect drawer = _controls["pause.drawer"], hotkeys = _controls["pause.hotkeys"];
            Require(drawer.xMin < Screen.width * 0.25f && drawer.yMin >= 34f * ViewerUi.Scale,
                "Pause drawer is not in the upper-left area.");
            Require(hotkeys.center.x > Screen.width * 0.5f && hotkeys.center.y > Screen.height * 0.5f,
                "Pause shortcuts are not in the lower-right area.");
            Require(_controls.ContainsKey("pause.tab.flight") && _controls.ContainsKey("pause.tab.environment"),
                "Expected Flight and Environment tabs.");
            Require(Mathf.Abs(_controls["pause.tab.flight"].width - _controls["pause.tab.environment"].width) <= 2f,
                "Flight and Environment tabs have different widths.");
            if (environment)
            {
                CheckSegments("pause.env.time", 5);
                CheckSegments("pause.env.sky", 4);
            }
            else CheckSegments("pause.detail", ViewerConfig.Presets.Length);
            foreach (var entry in _controls)
                if (entry.Key != "pause.hotkeys")
                    Require(!entry.Key.Contains("hotkeys"), "Pause shortcuts unexpectedly have a button or tab.");
        }

        private void CheckSegments(string prefix, int count)
        {
            for (int i = 0; i < count; i++)
                Require(_controls.ContainsKey(prefix + "." + i), "Missing segment: " + prefix + "." + i);
            float width = _controls[prefix + ".0"].width;
            for (int i = 1; i < count; i++)
                Require(Mathf.Abs(width - _controls[prefix + "." + i].width) <= 2f,
                    "Segment widths differ: " + prefix);
        }

        private void CheckRaceControls(string prefix)
        {
            float minHeight = 26f * ViewerUi.Scale;
            var controls = new List<KeyValuePair<string, Rect>>();
            foreach (var entry in _controls)
            {
                if (!entry.Key.StartsWith(prefix, StringComparison.Ordinal) || entry.Key.EndsWith(".panel") ||
                    entry.Key == "race.builder.mode_toggle") continue;
                Require(entry.Value.height >= minHeight, "Race control is too short: " + entry.Key);
                controls.Add(entry);
            }
            for (int i = 0; i < controls.Count; i++)
                for (int j = i + 1; j < controls.Count; j++)
                {
                    Rect overlap = Intersect(controls[i].Value, controls[j].Value);
                    // Adjacent segments can share a boundary within floating-point error after scaling.
                    Require(overlap.width <= 0.01f || overlap.height <= 0.01f,
                        "Race controls overlap: " + controls[i].Key + ", " + controls[j].Key);
                }
        }

        private void CheckHomeLayout(bool requireThumbnail = false)
        {
            CheckLayout("home.places.panel", "home.side.panel");
            CheckHomeQuitLayout();
            foreach (string id in _controls.Keys)
                Require(!id.Contains("hotkeys"), "Home rendered a shortcuts panel.");
            if (_controls.TryGetValue("home.thumbnail", out Rect thumbnail))
            {
                Require(OnScreen(thumbnail) && !thumbnail.Overlaps(_controls["home.places.panel"]) &&
                    !thumbnail.Overlaps(_controls["home.side.panel"]) &&
                    (!_controls.TryGetValue("home.banner", out Rect banner) || !thumbnail.Overlaps(banner)),
                    "Home thumbnail is clipped or overlaps Places, Settings, or the status banner.");
            }
            else if (requireThumbnail && Screen.width == 1280 && Screen.height == 720 &&
                PlaceController.Instance && PlaceController.Instance.RecentCount > 0)
                Require(false, "Home thumbnail was missing at 1280x720 despite having a recent place.");
            if (!_controls.TryGetValue("home.place.0.row", out Rect row)) return;
            Require(_controls.TryGetValue("home.place.0.card", out Rect card) && card.height / ViewerUi.Scale <= 100f,
                "Home place card was not recorded or exceeds 100 logical px.");
            Require(_controls.TryGetValue("home.place.0.fly", out Rect fly) && !fly.Overlaps(row),
                "Home place card controls overlap.");
            if (_controls.TryGetValue("home.place.0.cache_clear", out Rect clear))
                Require(clear.height >= 26f * ViewerUi.Scale && card.Contains(clear.min) && card.Contains(clear.max) &&
                    !clear.Overlaps(fly) && !clear.Overlaps(row), "Home cache control is clipped or overlaps another card control.");
        }

        private void CheckHomeQuitLayout()
        {
            Require(_controls.TryGetValue("home.quit", out Rect quit) && OnScreen(quit),
                "Home Quit was not drawn fully inside the window.");
            foreach (var control in _controls)
                if (control.Key != "home.quit")
                    Require(!quit.Overlaps(control.Value), "Home Quit overlaps " + control.Key + ".");
        }

        private void CheckFlightHud()
        {
            Require(_controls.TryGetValue("hud.perf_overlay", out Rect perf), "Perf Overlay was not drawn in Flight.");
            Require(_controls.TryGetValue("hud.speed", out Rect speed), "Speed HUD was not drawn in Flight.");
            Require(_controls.TryGetValue("hud.altitude", out Rect altitude), "Altitude HUD was not drawn in Flight.");
            float scale = ViewerUi.Scale;
            Rect fps = new Rect(12f, 10f, 180f, 20f);
            Require(perf.yMin / scale <= (ViewerUi.Width >= 440f ? 20f : 34f), "Perf Overlay is too low in Flight.");
            Require(perf.width <= 520f * scale + 0.5f,
                $"Perf Overlay width {perf.width:0.##} px exceeds the compact limit of {520f * scale:0.##} px.");
            fps = new Rect(fps.position * scale, fps.size * scale);
            Require(!perf.Overlaps(fps), "Perf Overlay overlaps the FPS counter.");
            Require(!perf.Overlaps(speed) && !perf.Overlaps(altitude), "Perf Overlay overlaps flight telemetry.");
            if (ViewerUi.Width >= 480f)
                Require(Screen.width - speed.xMax >= 40f * scale, "Flight telemetry has less than 40 px of right padding.");
            Require(altitude.yMin - speed.yMax >= 16f * scale, "Flight telemetry rows are less than 16 px apart.");
        }

        private void CheckDroneTrail()
        {
            var trail = Link.Instance.Trail;
            Require(trail && trail.PlayerIndex == 0 && trail.TrailColor == Color.white,
                "The drone contrail is missing or its default player color is not white.");
            Require(DroneTrail.PlayerPalette.Length >= 7 &&
                new HashSet<Color>(DroneTrail.PlayerPalette).Count == DroneTrail.PlayerPalette.Length,
                "The drone contrail palette must contain at least seven distinct colors.");
        }

        private const float RequiredStableSeconds = 2f;
        private const ulong FnvOffset = 14695981039346656037UL;
        private readonly List<ulong> _tileHashes = new List<ulong>();
        private SettlementState? _lastSettledState;

        private static Vector3Int Millimeters(Vector3 value) => Vector3Int.RoundToInt(value * 1000f);

        private static ulong HashBytes(ulong hash, ulong value, int bytes)
        {
            for (int index = 0; index < bytes; index++)
            {
                hash = unchecked((hash ^ (value & 255UL)) * 1099511628211UL);
                value >>= 8;
            }
            return hash;
        }

        private static ulong HashVector(ulong hash, Vector3 value)
        {
            Vector3Int mm = Millimeters(value);
            hash = HashBytes(hash, unchecked((uint)mm.x), 4);
            hash = HashBytes(hash, unchecked((uint)mm.y), 4);
            return HashBytes(hash, unchecked((uint)mm.z), 4);
        }

        private ulong GeometrySignature(WorldTiles world)
        {
            _tileHashes.Clear();
            var tiles = world.TrackedTiles;
            for (int index = 0; index < tiles.Count; index++)
            {
                var tile = tiles[index];
                if (!tile.IsMain || !tile.Active) continue;
                Bounds bounds = tile.Renderer.bounds;
                ulong hash = HashVector(HashVector(FnvOffset, bounds.center), bounds.size);
                var mesh = tile.MeshFilter.sharedMesh;
                hash = HashBytes(hash, mesh ? (uint)mesh.vertexCount : 0u, 4);
                _tileHashes.Add(HashBytes(hash, mesh && mesh.subMeshCount > 0 ? mesh.GetIndexCount(0) : 0u, 4));
            }
            _tileHashes.Sort();
            ulong sig = FnvOffset;
            foreach (ulong hash in _tileHashes) sig = HashBytes(sig, hash, 8);
            return sig;
        }

        private readonly struct SettlementState
        {
            private readonly int _cameraId, _fov;
            private readonly Vector3Int _position;
            private readonly (int, int, int, int) _rotation;
            private readonly float? _pitch;
            private readonly (bool, double, double, double, float) _origin;
            private readonly (bool pending, Vector3 target) _portal;
            private readonly (double, double, double, double) _detail;
            private readonly (int, int) _screen;
            public readonly int Active, MainActive;
            public readonly ulong Sig;

            public SettlementState(WorldTiles world, Camera camera, int mainActive, ulong sig)
            {
                var rotation = camera.transform.rotation;
                _cameraId = camera.GetInstanceID();
                _position = Millimeters(camera.transform.position);
                _rotation = (Mathf.RoundToInt(rotation.x * 100000f), Mathf.RoundToInt(rotation.y * 100000f),
                    Mathf.RoundToInt(rotation.z * 100000f), Mathf.RoundToInt(rotation.w * 100000f));
                _fov = Mathf.RoundToInt(camera.fieldOfView * 1000f);
                var flight = FlightCamera.Instance;
                _pitch = flight ? flight.TourSkyPitchOverride : null;
                var geo = world.Georeference;
                _origin = (world.IsMoon, geo.latitude, geo.longitude, geo.height, world.LoadStartedAt);
                var link = Link.Instance;
                _portal = (link && link.PortalTeleportPending, link ? link.PortalTeleportTarget : Vector3.zero);
                var config = ViewerKey.Config;
                _detail = (world.Tileset.maximumScreenSpaceError, world.Tileset.culledScreenSpaceError,
                    config.maximumScreenSpaceError, config.culledScreenSpaceError);
                _screen = (Screen.width, Screen.height);
                Active = world.ActiveTileCount;
                MainActive = mainActive;
                Sig = sig;
            }

            public bool PortalPending => _portal.pending;

            public bool SameGeometry(in SettlementState other) =>
                Active == other.Active && MainActive == other.MainActive && Sig == other.Sig &&
                _origin.Equals(other._origin) && _detail.Equals(other._detail) && _screen.Equals(other._screen);

            public bool Matches(in SettlementState other) =>
                SameGeometry(other) && _cameraId == other._cameraId && _position == other._position &&
                _rotation.Equals(other._rotation) && _fov == other._fov && _pitch == other._pitch &&
                _portal.Equals(other._portal);
        }

        private string CheckSettlement(out SettlementState state, out float progress, out int createdLastSecond)
        {
            state = default;
            progress = 0f;
            var world = WorldTiles.Instance;
            createdLastSecond = world ? world.TilesCreatedLastSecond : 0;
            if (!world || !world.Tileset || !world.Tileset.gameObject.activeInHierarchy ||
                !world.Tileset.enabled || world.Tileset.suspendUpdate) return "tileset_unavailable";
            progress = world.Tileset.ComputeLoadProgress();
            var camera = Camera.main;
            if (!camera || !world.Georeference) return "view_unavailable";
            ulong sig = GeometrySignature(world);
            state = new SettlementState(world, camera, _tileHashes.Count, sig);
            if (!(world.LoadStartedAt >= 0f && world.FirstLocalGroundAt >= world.LoadStartedAt)) return "ground";
            if (!world.DynamicLoadingFullRange) return "range";
            if (world.PlaceLoadPending || world.Releasing || world.SnapshotHoldingGround) return "world_transition";
            if (state.PortalPending) return "teleport";
            if (!(progress >= 100f)) return "progress";
            if (createdLastSecond != 0) return "tile_creation";
            int minActive = world.IsMoon ? 1 : 40;
            if (state.MainActive < minActive || state.Active < minActive) return "tile_count";
            return null;
        }

        private IEnumerator WaitForMapFullyLoaded(float timeoutSeconds)
        {
            timeoutSeconds = Mathf.Min(timeoutSeconds, RemainingSeconds);
            _lastSettledState = null;
            float startedAt = Time.realtimeSinceStartup;
            float stableSince = -1f, progress = 0f;
            int createdLastSecond = 0;
            SettlementState state = default, previous = default;
            string reason = "timeout";
            while (Time.realtimeSinceStartup - startedAt < timeoutSeconds)
            {
                float now = Time.realtimeSinceStartup;
                reason = CheckSettlement(out state, out progress, out createdLastSecond);
                if (reason != null || !state.Matches(previous)) stableSince = -1f;
                else
                {
                    if (stableSince < 0f) stableSince = now;
                    if (now - stableSince >= RequiredStableSeconds)
                    {
                        _lastSettledState = state;
                        break;
                    }
                }
                reason ??= "stabilizing";
                previous = state;
                yield return null;
            }

            bool settled = _lastSettledState.HasValue;
            Debug.Log(string.Format(CultureInfo.InvariantCulture,
                "UI tour map settled: settled={0} elapsed={1:0.0}s progress={2:0.##}% active={3} main_active={4} created_last_sec={5} sig={6:X16} reason={7}",
                settled ? "true" : "false", Time.realtimeSinceStartup - startedAt, progress, state.Active,
                state.MainActive, createdLastSecond, state.Sig, reason ?? "ok"));
            Require(settled, "Map did not settle before the screenshot.");
        }

        private void VerifyMapStillSettled(string context, bool geometryOnly = false)
        {
            string reason = CheckSettlement(out var state, out float progress, out int createdLastSecond);
            if (geometryOnly && reason == null && _lastSettledState.HasValue && state.SameGeometry(_lastSettledState.Value)) return;
            if (reason == null && _lastSettledState.HasValue && state.Matches(_lastSettledState.Value)) return;
            Debug.Log(string.Format(CultureInfo.InvariantCulture,
                "UI tour map settled: settled=false stage=pre_capture target={0} reason={1} progress={2:0.##}% active={3} main_active={4} created_last_sec={5} sig={6:X16} expected_sig={7:X16}",
                context, reason ?? "state_changed", progress, state.Active, state.MainActive, createdLastSecond,
                state.Sig, _lastSettledState?.Sig ?? 0UL));
            Require(false, "Map no longer settled before " + context);
        }

        private IEnumerator CheckCloudFrames()
        {
            var skybox = RenderSettings.skybox;
            Require(skybox && skybox.HasProperty("_CloudCoverage") && skybox.GetFloat("_CloudCoverage") > 0f,
                "The Earth skybox is missing or has no cloud coverage.");
            const int frames = 20;
            float elapsed = 0f;
            for (int i = 0; i < frames; i++)
            {
                yield return null;
                elapsed += Time.unscaledDeltaTime;
            }
            float averageMs = elapsed * 1000f / frames;
            _step.after = averageMs.ToString("0.0", CultureInfo.InvariantCulture) + " ms average over 20 frames";
            Require(averageMs > 0f && averageMs < 50f, "Cloud scene frame time exceeded the tour budget. " + _step.after);
        }

        private static string ThumbnailFileState()
        {
            string dir = PlaceThumbnailStore.ThumbnailDirectory;
            if (!Directory.Exists(dir)) return null;
            string[] files = Directory.GetFiles(dir);
            Array.Sort(files, StringComparer.Ordinal);
            for (int i = 0; i < files.Length; i++)
            {
                var file = new FileInfo(files[i]);
                files[i] += "|" + file.Length + "|" + file.LastWriteTimeUtc.Ticks;
            }
            return string.Join("\n", files);
        }

        private static int PresetIndex(string preset) => Array.FindIndex(ViewerConfig.Presets, value => value.name == preset);

        private readonly struct GreeneryPose
        {
            internal readonly Vector3 Eye, Aim;
            internal readonly float Fov;

            internal GreeneryPose(Vector3 eye, Vector3 aim, float fov) => (Eye, Aim, Fov) = (eye, aim, fov);

            internal Quaternion Rotation(Matrix4x4 frame) =>
                Quaternion.LookRotation(frame.MultiplyVector(Aim - Eye), frame.MultiplyVector(Vector3.up));

            internal void Apply(Camera camera, Matrix4x4 frame)
            {
                camera.transform.SetPositionAndRotation(frame.MultiplyPoint3x4(Eye), Rotation(frame));
                camera.fieldOfView = Fov;
                camera.nearClipPlane = 0.30f;
            }
        }

        private static readonly GreeneryPose Wide = new GreeneryPose(
            new Vector3(122.88f, 302.417f, -368.64f), new Vector3(-30.72f, 100.739f, 20.48f), 65f);
        private static readonly GreeneryPose Close = new GreeneryPose(
            new Vector3(133.12f, 97f, -174.08f), new Vector3(106f, 94f, -88f), 68f);
        private GreeneryPose _greeneryPose;
        private float _orbitElevation, _orbitAimElevation, _lockedDatum;
        private Func<bool> _stillValid;

        private GreeneryPose OrbitPose(float angle) => new GreeneryPose(
            new Vector3(168.96f + 50f * Mathf.Cos(angle), _orbitElevation, -40.96f + 50f * Mathf.Sin(angle)),
            new Vector3(168.96f, _orbitAimElevation, -40.96f), 68f);

        private void CheckGreeneryView(GreeneryMode mode)
        {
            var region = RegionGreenery.Instance;
            var camera = Camera.main;
            var env = EnvironmentController.Instance;
            var world = WorldTiles.Instance;
            var stats = region.Stats;
            Require(region.Ready && region.TourDatumLocked && region.Mode == mode && stats.datumOffset == _lockedDatum &&
                Shader.GetGlobalFloat("_GreeneryMode") == (float)mode, "Greenery fit or mode changed.");
            Require(mode == GreeneryMode.Original ? stats.drawCalls == 0 : stats.drawCalls > 0 && (region.IsArenaPack || stats.treesDrawn > 0),
                "Greenery draws disagree with the selected mode.");
            var frame = region.FittedRegionToWorld;
            Require((camera.transform.position - frame.MultiplyPoint3x4(_greeneryPose.Eye)).sqrMagnitude < 1e-6f &&
                Quaternion.Angle(camera.transform.rotation, _greeneryPose.Rotation(frame)) < 0.1f &&
                camera.fieldOfView == _greeneryPose.Fov && Mathf.Approximately(camera.nearClipPlane, 0.30f),
                "Greenery camera pose changed.");
            Require(env.TimeOfDayHours == 15.5f && env.Sky == EnvironmentController.SkyPreset.PartlyCloudy &&
                env.FogEnabled && !env.HeadlightAuto && !env.HeadlightEnabled &&
                Screen.width == 1280 && Screen.height == 720 && world.Tileset.maximumScreenSpaceError == 10 &&
                world.Tileset.showCreditsOnScreen && !ResearchTileCacheHost.Enabled,
                "Greenery lighting, display, credits or detail changed.");
        }

        private bool _retryGreenery;
        private int _greeneryRetryCount;

        private bool RetryGreeneryGroup(int firstStep)
        {
            if (!_retryGreenery) return false;
            Debug.Log($"UI tour geometry changed, repeating {_report.steps[firstStep].name}.");
            _greeneryRetryCount++;
            _report.steps.RemoveRange(firstStep, _report.steps.Count - firstStep);
            _retryGreenery = false;
            return true;
        }

        private IEnumerator CaptureGreeneryGroup(HomeMenu home, SettlementState baseline,
            params (GreeneryMode mode, string filename)[] captures)
        {
            var region = RegionGreenery.Instance;
            foreach (var (mode, filename) in captures)
            {
                bool inApp = filename == "ggp_in_app.png";
                if (inApp)
                {
                    HomeMenu.SetPaused(true);
                    yield return Frames(2);
                    if (home.PauseTabForTour != 1)
                        yield return Change("Open Greenery", "pause.tab.environment", () => home.PauseTabForTour, 1);
                    home.ScrollPauseEnvironmentToBottomForTour();
                    yield return Frames(3);
                    CheckSegments("pause.env.greenery", 4);
                    for (int i = 0; i < 4; i++) Target("pause.env.greenery." + i);
                    yield return Change("Select Clip", "pause.env.greenery.2", () => region.Mode, GreeneryMode.Clip);
                }
                else region.SetMode(mode);
                BeginStep("Golden Gate Park " + filename, "capture");
                yield return Frames(2);
                region.LogTelemetryNow(Path.GetFileNameWithoutExtension(filename));
                bool StillValid()
                {
                    if (_retryGreenery || CheckSettlement(out var current, out _, out _) != null || !baseline.Matches(current))
                    {
                        _retryGreenery = true;
                        return false;
                    }
                    CheckGreeneryView(mode);
                    return true;
                }
                if (StillValid())
                {
                    VerifyMapStillSettled(filename);
                    _stillValid = StillValid;
                    yield return Capture(_greeneryRetryCount == 0 ? filename :
                        Path.GetFileNameWithoutExtension(filename) + "_r" +
                        _greeneryRetryCount.ToString(CultureInfo.InvariantCulture) + ".png");
                    _stillValid = null;
                }
                if (StillValid())
                {
                    var stats = region.Stats;
                    _step.after = $"sig={baseline.Sig:X16} datum={_lockedDatum:F3} trees={stats.treesDrawn} " +
                        $"shrubs={stats.shrubsDrawn} grass={stats.grassDrawn} draws={stats.drawCalls}";
                    _step.passed = true;
                }
                if (inApp)
                {
                    yield return Change("Restore Flight tab", "pause.tab.flight", () => home.PauseTabForTour, 0);
                    HomeMenu.SetPaused(false);
                }
                if (_retryGreenery) yield break;
            }
        }

        private IEnumerator CaptureGreeneryOrbit()
        {
            BeginStep("Golden Gate Park orbit", "capture");
            var region = RegionGreenery.Instance;
            region.SetMode(GreeneryMode.Clip);

            // Sample the settled close-up ground before moving the main camera.
            var frameToWorld = region.FittedRegionToWorld;
            float correction = 0f;
            for (int i = 0; i < 90; i++)
            {
                Vector3 eye = frameToWorld.MultiplyPoint3x4(OrbitPose(2f * Mathf.PI * i / 90f).Eye);
                Require(WorldTiles.GroundAt(eye.x, eye.z, out float ground, out _, float.MaxValue, mainOnly: true)
                    && !float.IsNaN(ground) && !float.IsInfinity(ground), "Missing ground at orbit eye " + i);
                correction = Mathf.Max(correction, ground + 5f - eye.y);
            }
            if (correction > 0f)
            {
                float lift = correction / frameToWorld.m11 + 0.01f;
                _orbitElevation += lift;
                _orbitAimElevation += lift;
                Debug.Log($"UI tour raised all orbit eyes and aim by {lift:F3} m for clearance.");
            }

            IEnumerator WarmOrbitHeading()
            {
                float deadline = Time.realtimeSinceStartup + Mathf.Min(1.5f, Mathf.Max(1f, RemainingSeconds * 0.08f));
                yield return Frames(2);
                while (Time.realtimeSinceStartup < deadline && CheckSettlement(out _, out _, out _) != null)
                    yield return null;
            }

            for (int i = 0; i < 4; i++)
            {
                _greeneryPose = OrbitPose(i * Mathf.PI * 0.5f);
                yield return WarmOrbitHeading();
            }
            _greeneryPose = OrbitPose(0f);
            yield return Frames(2);
            region.LogTelemetryNow("orbit");
            var world = WorldTiles.Instance;
            ulong startSig = GeometrySignature(world), previousSig = startSig;
            int orbitSigChanges = 0;
            var endOfFrame = new WaitForEndOfFrame();
            string directory = Path.Combine(_outDir, "orbit");
            Directory.CreateDirectory(directory);
            var rgb = new Texture2D(1280, 720, TextureFormat.RGB24, false);
            try
            {
                for (int frame = 0; frame < 90; frame++)
                {
                    _greeneryPose = OrbitPose(2f * Mathf.PI * frame / 90f);
                    yield return endOfFrame;
                    CheckGreeneryView(GreeneryMode.Clip);
                    ulong sig = GeometrySignature(world);
                    if (sig != previousSig) orbitSigChanges++;
                    previousSig = sig;
                    Require(!Camera.main.targetTexture, "Orbit needs the composited framebuffer.");
                    var previousTarget = RenderTexture.active;
                    try
                    {
                        RenderTexture.active = null;
                        rgb.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0, false);
                    }
                    finally { RenderTexture.active = previousTarget; }
                    File.WriteAllBytes(Path.Combine(directory, $"frame_{frame:0000}.jpg"), rgb.EncodeToJPG(92));
                }
                _step.after = $"90 frames sig={startSig:X16} orbit_sig_changes={orbitSigChanges} elevation={_orbitElevation:F3}";
                Debug.Log("UI tour Golden Gate Park orbit: " + _step.after);
                _step.passed = true;
            }
            finally { Destroy(rgb); }
        }

        private IEnumerator CaptureGoldenGateGreenery(HomeMenu home) => CaptureRegion(home, false);
        private IEnumerator CaptureFultonArena(HomeMenu home) => CaptureRegion(home, true);

        private IEnumerator CaptureRegion(HomeMenu home, bool arena)
        {
            string site = arena ? "Fulton" : "Golden Gate Park";
            string id = arena ? "sf_fulton_1km" : "ggp_1km";
            BeginStep(site + " ground fit", "load");
            var world = WorldTiles.Instance;
            var region = RegionGreenery.Instance;
            var camera = Camera.main;
            var flight = FlightCamera.Instance;
            var env = EnvironmentController.Instance;
            Require(world && region && camera && flight && env && Link.Instance && !Link.Instance.LinkRequested &&
                !ResearchTileCacheHost.Enabled, "Greenery requires an unlinked Earth view with Tile cache off.");
            if (!region.HasPackNamed(id))
            {
                Require(!arena || !(_fultonOnly || _arenaSweep), "Missing " + id);
                _step.skipped = true;
                _step.after = "Missing " + id;
                yield break;
            }
            var badge = GetComponent<VersionOverlay>();
            bool showBadge = badge && badge.enabled, fps = FpsCounter.Visible, stats = StatsOverlay.Visible;
            int width = Screen.width, height = Screen.height;
            var window = Screen.fullScreenMode;
            bool resize = width != 1280 || height != 720;
            float near = camera.nearClipPlane, fov = camera.fieldOfView, far = camera.farClipPlane;
            var clear = camera.clearFlags;
            var position = camera.transform.position;
            var rotation = camera.transform.rotation;
            var previous = flight.TourCameraOverride;
            _greeneryPose = Wide;
            _orbitElevation = 118f;
            _orbitAimElevation = 100f;
            try
            {
                Require(HomeMenu.Open && !HomeMenu.Paused, "Start " + site + " from Home.");
                if (resize) Screen.SetResolution(1280, 720, FullScreenMode.Windowed);
                while (world.Releasing || Screen.width != 1280 || Screen.height != 720) yield return null;
                FpsCounter.Visible = StatsOverlay.Visible = false;
                if (badge) badge.enabled = false;
                world.SetPreset(1);
                env.SetTimeOfDay(15.5f);
                env.SetSky(EnvironmentController.SkyPreset.PartlyCloudy);
                env.SetFogEnabled(true);
                env.SetHeadlight(false);
                // The two centers overlap. Pin v1 for the original comparison.
                region.TourPack = id;
                PlaceController.Instance.GoTo(arena ? 37.7718 : 37.7693, -122.4750, site, forTour: true);
                yield return null;
                while (world.PlaceLoadPending || world.Releasing) yield return null;
                // Let RegionGreenery.LateUpdate prepare the new epoch before sampling its DEM.
                yield return null;
                Require(region.AtSite && region.PackAvailable && region.IsArenaPack == arena, "Greenery unavailable at the pack center.");
                if (arena) _greeneryPose = FultonPose(region, -22f, 3.5f, 129.5f, 38f, 4.2f, 137.5f, 66f);
                flight.TourCameraOverride = main =>
                {
                    main.clearFlags = CameraClearFlags.Skybox;
                    main.farClipPlane = 6000f;
                    _greeneryPose.Apply(main, region.FittedRegionToWorld);
                };
                while (!region.Ready)
                {
                    Require(region.PackAvailable && region.AtSite, "Lost the greenery pack while fitting ground.");
                    yield return null;
                }
                _step.after = $"datum={region.Stats.datumOffset:F3} inliers={region.Stats.inliers}";
                _step.passed = true;
                if (arena)
                {
                    yield return CaptureFultonViews(region);
                    if (!_fultonOnly && !_arenaSweep) WriteReport("report_fulton.json");
                }
                else yield return CaptureParkViews(home, region);
            }
            finally
            {
                _stillValid = null;
                flight.TourCameraOverride = previous;
                region.TourPack = null;
                region.TourDatumLocked = false;
                region.SetMode(GreeneryMode.Original);
                if (HomeMenu.Paused) HomeMenu.SetPaused(false);
                HomeMenu.Open = true;
                camera.nearClipPlane = near;
                camera.farClipPlane = far;
                camera.clearFlags = clear;
                camera.fieldOfView = fov;
                camera.transform.SetPositionAndRotation(position, rotation);
                FpsCounter.Visible = fps;
                StatsOverlay.Visible = stats;
                if (badge) badge.enabled = showBadge;
                if (resize) Screen.SetResolution(width, height, window);
            }
            BeginStep("Return Home after " + site, "restore");
            while (Screen.width != width || Screen.height != height || Screen.fullScreenMode != window) yield return null;
            Require(HomeMenu.Open && !HomeMenu.Paused && home.PauseTabForTour == 0, "Home or Flight tab was not restored.");
            _step.passed = true;
        }

        private IEnumerator CaptureParkViews(HomeMenu home, RegionGreenery region)
        {
            int firstStep;
            do
            {
                firstStep = _report.steps.Count;
                BeginStep("Settle ggp_before.png", "inspect");
                region.TourDatumLocked = false;
                yield return null;
                do
                {
                    yield return WaitForMapFullyLoaded(RemainingSeconds);
                } while (!region.FitCurrent);
                var wideSig = _lastSettledState.Value;
                region.TourDatumLocked = true;
                _lockedDatum = region.Stats.datumOffset;
                _step.after = $"sig={wideSig.Sig:X16} datum={_lockedDatum:F3}";
                _step.passed = true;
                yield return CaptureGreeneryGroup(home, wideSig,
                    (GreeneryMode.Original, "ggp_before.png"), (GreeneryMode.Clip, "ggp_after_clip.png"),
                    (GreeneryMode.ClipExG, "ggp_after_exg.png"), (GreeneryMode.Overlay, "ggp_method_overlay.png"),
                    (GreeneryMode.Clip, "ggp_in_app.png"));
            } while (RetryGreeneryGroup(firstStep));

            _greeneryPose = Close;
            _greeneryRetryCount = 0;
            do
            {
                firstStep = _report.steps.Count;
                BeginStep("Settle ggp_closeup_before.png", "inspect");
                yield return null;
                yield return WaitForMapFullyLoaded(RemainingSeconds);
                var closeupSig = _lastSettledState.Value;
                _step.after = $"sig={closeupSig.Sig:X16} datum={_lockedDatum:F3}";
                _step.passed = true;
                yield return CaptureGreeneryGroup(home, closeupSig,
                    (GreeneryMode.Original, "ggp_closeup_before.png"), (GreeneryMode.Clip, "ggp_closeup_after.png"),
                    (GreeneryMode.ClipExG, "ggp_closeup_exg.png"));
            } while (RetryGreeneryGroup(firstStep));

            yield return CaptureGreeneryOrbit();
        }

        private static GreeneryPose FultonPose(RegionGreenery region, float x, float y, float z,
            float aimX, float aimY, float aimZ, float fov)
        {
            float dem = region.SampleArenaDem(x, z);
            return new GreeneryPose(new Vector3(x, dem + y, z), new Vector3(aimX, dem + aimY, aimZ), fov);
        }

        private static GreeneryPose FultonAimPose(RegionGreenery region, float x, float y, float z,
            float aimX, float aimY, float aimZ, float fov)
        {
            float eyeDem = region.SampleArenaDem(x, z);
            float aimDem = region.SampleArenaDem(aimX, aimZ);
            return new GreeneryPose(new Vector3(x, eyeDem + y, z), new Vector3(aimX, aimDem + aimY, aimZ), fov);
        }

        private IEnumerator CaptureFultonViews(RegionGreenery region)
        {
            var poses = new[]
            {
                ("fulton_street", _greeneryPose),
                ("fulton_seam", FultonPose(region, 9f, 3f, 131.5f, 10f, 4f, 145.5f, 68f)),
                ("fulton_overview", FultonPose(region, -40f, 75f, 35f, 20f, 2f, 220f, 66f))
            };
            var modes = new[]
            {
                (GreeneryMode.Original, "_baseline"),
                (GreeneryMode.ArenaModular, "_option3_modular"),
                (GreeneryMode.ArenaHybrid, "_option4_hybrid")
            };
            string snapshot = ArenaDebugConfig.CaptureState();
            try
            {
                ArenaDebugMenu.Open = false;
                bool streaming = ArenaDebugConfig.Phase3Streaming;
                ArenaDebugConfig.ResetDefaults();
                ArenaDebugConfig.Phase3Streaming = streaming;
                foreach (var (pose, view) in poses)
                {
                    BeginStep("Settle " + pose, "inspect");
                    region.SetMode(GreeneryMode.Original);
                    _greeneryPose = view;
                    yield return null;
                    float deadline = Time.realtimeSinceStartup + Mathf.Min(30f, RemainingSeconds);
                    do
                    {
                        yield return WaitForMapFullyLoaded(deadline - Time.realtimeSinceStartup);
                    } while (!region.TourDatumLocked && !region.FitCurrent);
                    if (!region.TourDatumLocked)
                    {
                        region.TourDatumLocked = true;
                        _lockedDatum = region.Stats.datumOffset;
                    }
                    _step.after = $"sig={_lastSettledState.Value.Sig:X16} datum={_lockedDatum:F3}";
                    _step.passed = true;
                    foreach (var (mode, suffix) in modes)
                    {
                        yield return CaptureArenaView(region, mode, pose, pose + suffix);
                    }
                    if (pose != "fulton_street") continue;

                    BeginStep("fulton_debug_menu", "capture");
                    ArenaDebugMenu.Open = true;
                    float menuWarmupEnd = Time.realtimeSinceStartup + 0.35f;
                    for (int menuFrames = 0; menuFrames < 20 || Time.realtimeSinceStartup < menuWarmupEnd; menuFrames++)
                        yield return null;
                    ArenaDebugMenu.RefreshNow();
                    yield return null;
                    Require(_controls.ContainsKey("debug.menu.panel"), "F8 debug menu was not drawn.");
                    Rect panel = _controls["debug.menu.panel"];
                    Require(OnScreen(panel) && panel.yMax <= Screen.height - 72f * ViewerUi.Scale,
                        "F8 debug menu is outside the window or overlaps Google attribution.");
                    CheckGreeneryView(GreeneryMode.ArenaHybrid);
                    VerifyMapStillSettled(pose, geometryOnly: true);
                    yield return Capture("fulton_debug_menu.png");
                    ArenaDebugMenu.Open = false;
                    yield return Frames(2);
                    _step.passed = true;
                    yield return SweepArena(region, pose);
                    ArenaDebugConfig.ResetDefaults();
                    ArenaDebugConfig.Phase3Streaming = streaming;
                }

                ArenaDebugConfig.ResetDefaults();
                ArenaDebugConfig.Phase3Streaming = streaming;
                ArenaDebugConfig.Mode = ArenaMode.ArenaHybrid;
                region.SetMode(GreeneryMode.ArenaHybrid);

                IEnumerator Inspect(string name, GreeneryPose view)
                {
                    BeginStep(name, "capture");
                    _greeneryPose = view;
                    yield return null;
                    yield return WaitForStreamerReady(10f);
                    yield return WaitForMapFullyLoaded(Mathf.Min(28f, RemainingSeconds));
                    yield return WaitForStreamerReady(10f);
                    yield return CaptureSettledArena(region, GreeneryMode.ArenaHybrid, name);
                }

                yield return Inspect("fulton_bldg_n", FultonAimPose(region, -18f, 8.5f, 340f, -18f, 6f, 300f, 66f));
                yield return Inspect("fulton_bldg_e", FultonAimPose(region, 36f, 8.5f, 185f, -4f, 6f, 185f, 66f));
                yield return Inspect("fulton_bldg_s", FultonAimPose(region, -18f, 8.5f, 132f, -18f, 6f, 168f, 66f));
                yield return Inspect("fulton_bldg_w", FultonAimPose(region, -60f, 8.5f, 185f, -20f, 6f, 185f, 66f));

                const float dx = -0.70710678f, dz = 0.70710678f;
                foreach (var (name, d, eyeY) in new[]
                {
                    ("fulton_tree_d180", 180f, 12f), ("fulton_tree_d135", 135f, 10.5f),
                    ("fulton_tree_d70", 70f, 8.5f), ("fulton_tree_d45", 45f, 7.5f), ("fulton_tree_d20", 20f, 6f)
                })
                    yield return Inspect(name, FultonAimPose(region, 220f + dx * d, eyeY, -180f + dz * d,
                        220f, 9f, -180f, 54f));

                const string west = "sf_multitile_west";
                BeginStep(west, "capture");
                // Outside the current pack, use the clamped DEM for warmup and as a fallback.
                float westEdgeDem = region.SampleArenaDem(-750f, 88f);
                var eye = new Vector3(-750f, westEdgeDem + 18f, 88f);
                var aim = new Vector3(-685f, westEdgeDem + 6f, 92f);
                _greeneryPose = new GreeneryPose(eye, aim, 66f);
                yield return null;
                float westTimeout = Mathf.Min(45f, RemainingSeconds);
                float westDeadline = Time.realtimeSinceStartup + westTimeout;
                yield return WaitForMapFullyLoaded(westTimeout);
                yield return WaitForStreamerReady(10f);
                var frame = region.FittedRegionToWorld;
                var inverse = frame.inverse;
                var worldEye = frame.MultiplyPoint3x4(eye);
                var worldAim = frame.MultiplyPoint3x4(aim);
                var streamer = ArenaTileStreamer.Instance;
                if (ArenaDebugConfig.Phase3Streaming && streamer != null && streamer.StreamingActive)
                {
                    // The streamed atlas can recenter independently of the tour's fitted pack.
                    var streamFrame = streamer.FittedRegionToWorld;
                    var streamInverse = streamFrame.inverse;
                    var sEye = streamInverse.MultiplyPoint3x4(worldEye);
                    var sAim = streamInverse.MultiplyPoint3x4(worldAim);
                    sEye.y = streamer.SampleArenaDem(sEye.x, sEye.z);
                    sAim.y = streamer.SampleArenaDem(sAim.x, sAim.z);
                    float localEyeDem = inverse.MultiplyPoint3x4(streamFrame.MultiplyPoint3x4(sEye)).y;
                    float localAimDem = inverse.MultiplyPoint3x4(streamFrame.MultiplyPoint3x4(sAim)).y;
                    eye.y = localEyeDem + 5f;
                    aim.y = localAimDem + 6f;
                }
                else if (WorldTiles.GroundAt(worldEye.x, worldEye.z, out float groundY, out _, float.MaxValue, mainOnly: true))
                {
                    float localEyeGround = inverse.MultiplyPoint3x4(new Vector3(worldEye.x, groundY, worldEye.z)).y;
                    eye.y = localEyeGround + 5f;
                    aim.y = localEyeGround + 6f;
                    if (WorldTiles.GroundAt(worldAim.x, worldAim.z, out float aimY, out _, float.MaxValue, mainOnly: true))
                    {
                        float localAimGround = inverse.MultiplyPoint3x4(new Vector3(worldAim.x, aimY, worldAim.z)).y;
                        if (Mathf.Abs(localAimGround - localEyeGround) <= 8f)
                            aim.y = localAimGround + 6f;
                    }
                }
                else
                {
                    eye.y = westEdgeDem + 5f;
                    aim.y = westEdgeDem + 6f;
                }
                _greeneryPose = new GreeneryPose(eye, aim, 66f);
                yield return null;
                yield return WaitForMapFullyLoaded(Mathf.Max(10f, Mathf.Min(18f, westDeadline - Time.realtimeSinceStartup)));
                yield return WaitForStreamerReady(10f);
                yield return CaptureSettledArena(region, GreeneryMode.ArenaHybrid, west);
            }
            finally
            {
                ArenaDebugMenu.Open = false;
                ArenaDebugConfig.RestoreState(snapshot);
            }
        }

        private IEnumerator WaitForStreamerReady(float maxSeconds)
        {
            float deadline = Time.realtimeSinceStartup + Mathf.Min(maxSeconds, Mathf.Max(0f, RemainingSeconds));
            while (ArenaDebugConfig.Phase3Streaming && ArenaTileStreamer.Instance &&
                !ArenaTileStreamer.Instance.ReadyForFocus && Time.realtimeSinceStartup < deadline)
                yield return null;
        }

        private IEnumerator CaptureArenaView(RegionGreenery region, GreeneryMode mode, string pose,
            string name, string toggle = "")
        {
            bool capture = toggle == "" || _arenaSweep;
            BeginStep(name, capture ? "capture" : "inspect");
            ArenaDebugConfig.Mode = ArenaDebugConfig.FromGreeneryMode(mode);
            region.SetMode(mode);
            yield return Frames(2);
            if (ArenaDebugConfig.Phase3Streaming && ArenaTileStreamer.Instance != null &&
                (mode == GreeneryMode.ArenaHybrid || mode == GreeneryMode.ArenaModular))
                yield return WaitForStreamerReady(6f);
            CheckGreeneryView(mode);
            if (pose != "fulton_seam" || _fultonOnly || _arenaSweep)
                yield return MeasureArena(region, mode, pose, toggle);
            if (!capture)
            {
                CheckGreeneryView(mode);
                VerifyMapStillSettled(name, geometryOnly: true);
                _step.passed = true;
                yield break;
            }
            yield return CaptureSettledArena(region, mode, name);
        }

        private IEnumerator CaptureSettledArena(RegionGreenery region, GreeneryMode mode, string name)
        {
            region.LogTelemetryNow(name);
            _stillValid = () =>
            {
                CheckGreeneryView(mode);
                VerifyMapStillSettled(name, geometryOnly: true);
                return true;
            };
            yield return Capture(name + ".png");
            _stillValid = null;
            _step.passed = true;
        }

        private IEnumerator SweepArena(RegionGreenery region, string pose)
        {
            var toggles = new (string name, Action set)[]
            {
                ("LinearFilmicLighting_off", () => ArenaDebugConfig.LinearFilmicLighting = false),
                ("ShadowQualityLevel_off", () => ArenaDebugConfig.ShadowQualityLevel = 0),
                ("ShadowQualityLevel_low", () => ArenaDebugConfig.ShadowQualityLevel = 1),
                ("ShadowQualityLevel_high", () => ArenaDebugConfig.ShadowQualityLevel = 3),
                ("MsaaLevel_off", () => ArenaDebugConfig.MsaaLevel = 0),
                ("MsaaLevel_4x", () => ArenaDebugConfig.MsaaLevel = 4),
                ("SkyIblReflections_off", () => ArenaDebugConfig.SkyIblReflections = false),
                ("VectorRoadsEnabled_off", () => ArenaDebugConfig.VectorRoadsEnabled = false),
                ("PbrGroundTextures_off", () => ArenaDebugConfig.PbrGroundTextures = false),
                ("StreetPropsEnabled_off", () => ArenaDebugConfig.StreetPropsEnabled = false),
                ("FoliageMode_legacy", () => ArenaDebugConfig.FoliageMode = 1),
                ("FoliageMode_off", () => ArenaDebugConfig.FoliageMode = 2),
                ("FoliageWindAndTranslucency_off", () => ArenaDebugConfig.FoliageWindAndTranslucency = false),
                ("BuildingPolish_off", () => ArenaDebugConfig.BuildingPolish = false),
                ("ArenaCollisions_off", () => ArenaDebugConfig.ArenaCollisions = false),
                ("PostProcessSsaoBloom_off", () => ArenaDebugConfig.PostProcessSsaoBloom = false),
                ("Phase3Streaming_off", () => ArenaDebugConfig.Phase3Streaming = false),
            };
            bool streaming = ArenaDebugConfig.Phase3Streaming;
            foreach (var (name, set) in toggles)
            {
                ArenaDebugConfig.BeginBatch();
                try
                {
                    ArenaDebugConfig.ResetDefaults();
                    ArenaDebugConfig.Phase3Streaming = streaming;
                    ArenaDebugConfig.Mode = ArenaMode.ArenaHybrid;
                    set();
                }
                finally { ArenaDebugConfig.EndBatch(); }
                yield return CaptureArenaView(region, GreeneryMode.ArenaHybrid, pose, "sweep_" + name, name);
            }
        }

        private IEnumerator MeasureArena(RegionGreenery region, GreeneryMode mode, string pose, string toggle)
        {
            var end = new WaitForEndOfFrame();
            const int sampleCount = 10;
            var samples = new float[18];
            yield return end;
            double previous = Time.realtimeSinceStartupAsDouble;
            float total = 0;
            for (int i = 0; i < sampleCount; i++)
            {
                yield return end;
                double now = Time.realtimeSinceStartupAsDouble;
                samples[i] = (float)((now - previous) * 1000.0);
                total += samples[i];
                previous = now;
            }
            Array.Sort(samples, 0, sampleCount);
            var stats = region.Stats;
            int buildingCount = 0;
            if (mode == GreeneryMode.ArenaModular)
            {
                var streamer = ArenaTileStreamer.Instance;
                var snapshot = ArenaCollisionProvider.CurrentSnapshot;
                buildingCount = ArenaDebugConfig.Phase3Streaming && streamer != null && streamer.StreamingActive &&
                    snapshot != null && snapshot.PackId == streamer.CenterCoord.ResourcePath + "/" + streamer.LoadedMask
                    ? snapshot.Buildings.Length : region.BuildingCount;
            }
            var perf = new ArenaPerf
            {
                mode = mode.ToString(), pose = pose, toggle = toggle, frames = sampleCount,
                avgFrameMs = total / sampleCount, fps = 1000f * sampleCount / total,
                p95FrameMs = samples[Mathf.CeilToInt(.95f * sampleCount) - 1],
                treesDrawn = stats.treesDrawn, shrubsDrawn = stats.shrubsDrawn, grassDrawn = stats.grassDrawn,
                buildings = buildingCount, drawCalls = stats.drawCalls
            };
            _report.arenaPerf.Add(perf);
            Debug.Log(FormattableString.Invariant(
                $"ArenaPerf mode={perf.mode} pose={pose} toggle={toggle} frames={perf.frames} fps={perf.fps:F1} avgMs={perf.avgFrameMs:F2} p95Ms={perf.p95FrameMs:F2} trees={perf.treesDrawn} shrubs={perf.shrubsDrawn} grass={perf.grassDrawn} buildings={perf.buildings} drawCalls={perf.drawCalls}"));
        }

        private IEnumerator Tour(HomeMenu home, Action restoreDetail, Action restoreEnvironment)
        {
            bool focused = _fultonOnly || _arenaSweep;
            string thumbnailFiles = focused ? null : ThumbnailFileState();
            if (focused) BeginStep("Wait for Home", "inspect");
            else BeginStep("Home layout", "inspect");
            float deadline = Time.realtimeSinceStartup + 3f;
            while (!KeyPrompt.Active && (!HomeMenu.Open || !_controls.ContainsKey("home.places.panel")) &&
                Time.realtimeSinceStartup < deadline) yield return null;
            Require(!KeyPrompt.Active, "Home is blocked. Configure the Google Maps API key in the Viewer before running the tour.");
            Require(HomeMenu.Open, "Home did not open before the tour timed out.");
            if (focused)
            {
                _step.passed = true;
                yield return CaptureFultonArena(home);
                yield break;
            }
            CheckHomeLayout(requireThumbnail: true);
            yield return Capture("01_home.png");
            _step.passed = true;

            BeginStep("Home thumbnail arrow selection", "inspect");
            if (_controls.ContainsKey("home.thumbnail"))
            {
                int selectedRow = home.SelectedThumbnailRowForTour;
                home.SelectNextPlaceForTour();
                Require(home.SelectedThumbnailRowForTour != selectedRow ||
                    !PlaceController.Instance || PlaceController.Instance.RecentCount == 0,
                    "Home arrow selection did not advance to another thumbnail.");
                yield return Frames(2);
                CheckHomeLayout(requireThumbnail: true);
                Require(_controls.ContainsKey("home.thumbnail"), "Home thumbnail disappeared after arrow selection.");
                yield return Capture("01b_home_thumbnail_selected.png");
                _step.passed = true;
            }
            else _step.skipped = true;

            BeginStep("Home Quit guard", "click", "home.quit");
            yield return ClickControl("home.quit");
            Require(home.QuitRequestedForTour, "Home Quit did not set the UI tour guard.");
            home.ResetQuitRequestedForTour();
            Require(!home.QuitRequestedForTour, "Home Quit guard did not reset after the tour check.");
            _step.passed = true;

            yield return Change("Open Settings", "home.settings.toggle", () => home.SettingsOpenForTour, true, "02_home_settings.png");
            CheckHomeLayout();
            string originalPreset = ViewerKey.Config.PresetName;
            int originalIndex = PresetIndex(originalPreset);
            int nextIndex = originalIndex == 0 ? 1 : 0;
            yield return Change("Tile detail", "home.settings.detail." + nextIndex, () => ViewerKey.Config.PresetName, ViewerConfig.Presets[nextIndex].name);
            CheckSegments("home.settings.detail", ViewerConfig.Presets.Length);
            if (originalIndex >= 0)
                yield return Change("Restore tile detail", "home.settings.detail." + originalIndex, () => ViewerKey.Config.PresetName, originalPreset);
            else
            {
                BeginStep("Restore custom tile detail", "restore");
                _step.before = ViewerKey.Config.PresetName;
                restoreDetail();
                _step.after = ViewerKey.Config.PresetName;
                Require(_step.after == originalPreset, "Custom tile detail was not restored.");
                _step.passed = true;
            }
            yield return Flip("Tile cache", "home.settings.tile_cache", () => ViewerKey.Config.researchTileCache);
            yield return Change("Close Settings", "home.settings.toggle", () => home.SettingsOpenForTour, false);
            yield return CaptureFultonArena(home);
            restoreDetail();
            restoreEnvironment();
            yield return Frames(2);

            var places = PlaceController.Instance;
            int first = home.FirstVisiblePlaceRecentIndexForTour;
            if (places && places.RecentCount > 0 && first >= 0)
            {
                TrackedRecentIndex = first;
                bool favorite = places.RecentFavorite(first);
                yield return Change("Favorite place", "home.place.0.star", () => places.RecentFavorite(first), !favorite);
                home.ScrollTrackedPlaceIntoViewForTour(first);
                yield return Change("Restore favorite", "home.place.tracked.star", () => places.RecentFavorite(first), favorite);
                TrackedRecentIndex = -1;
                home.ScrollTopForTour();
                yield return Frames(2);

                int count = places.RecentCount;
                yield return Change("Open remove confirmation", "home.place.0.remove", () => home.ConfirmRemoveForTour, home.FirstVisiblePlaceRecentIndexForTour, "03_home_place_confirm.png");
                yield return Change("Keep place", "home.place.0.confirm_keep", () => home.ConfirmRemoveForTour, -1);
                Require(places.RecentCount == count, "Keeping a place changed the recent count.");
                first = home.FirstVisiblePlaceRecentIndexForTour;

                BeginStep("Home place card actions", "inspect");
                Rect fly = Target("home.place.0.fly"), row = Target("home.place.0.row");
                Require(!fly.Overlaps(row), "Fly now and preview controls overlap.");
                Require(HomeMenu.Open && !home.PreviewOpenForTour, "Home was not ready to open a place preview.");
                _step.passed = true;
                yield return Change("Open place preview", "home.place.0.row", () => home.PreviewOpenForTour, true);
                CheckHomeQuitLayout();
                Require(HomeMenu.Open && home.PreviewRecentIndexForTour == first,
                    "Opening a place preview launched the place or selected the wrong recent place.");
                double anchorLat = places.RecentLat(first), anchorLon = places.RecentLon(first);
                float mapScale = ViewerUi.Scale;
                yield return ScrollPreviewControlIntoView(home, "preview.map");
                Require(_controls.TryGetValue("preview.map", out Rect mapRect), "Preview map was not drawn.");
                Require(mapRect.width > 100f * mapScale && mapRect.height > 100f * mapScale,
                    "The place preview map is too small to test pin placement.");
                BeginStep("Move launch spot pin", "click", "preview.map");
                _step.targetRect = mapRect;
                Rect previewViewport = ScaleRect(home.PreviewViewportForTour, mapScale);
                Rect visibleMap = Intersect(Intersect(mapRect, previewViewport), new Rect(0f, 0f, Screen.width, Screen.height));
                Require(visibleMap.width > 20f * mapScale && visibleMap.height > 20f * mapScale,
                    "The preview map is clipped and cannot receive input.");
                Rect area = ScaleRect(home.PreviewAreaRectForTour, mapScale);
                area.position += mapRect.position;
                Rect visibleArea = Intersect(area, visibleMap);
                Require(area.width > 40f * mapScale && area.height > 40f * mapScale &&
                    visibleArea.width >= area.width - 1f && visibleArea.height >= area.height - 1f,
                    "The highlighted preview area is too small or clipped.");
                Vector2 pinPoint = new Vector2(area.xMin + area.width * 0.75f, area.center.y);
                Require(visibleArea.Contains(pinPoint), "The interior launch pin target is clipped.");
                yield return ClickRect(pinPoint);
                float offset = home.PreviewOffsetMetersForTour;
                _step.after = Display(offset);
                Require(home.PreviewHasPinOffsetForTour && offset > 750f &&
                    offset <= MapPicker.PreviewSpawnHalfSizeMeters * Mathf.Sqrt(2f) + 15f,
                    "The interior preview click did not place the launch pin within the 6 km square.");
                _step.passed = true;
                float previewMapDeadline = Time.realtimeSinceStartup + 25f;
                while (!home.PreviewVisibleTilesLoadedForTour && Time.realtimeSinceStartup < previewMapDeadline) yield return null;
                Require(home.PreviewVisibleTilesLoadedForTour, "The visible preview tiles did not load before the screenshot.");
                yield return Frames(2);
                yield return Capture("03_home_place_preview.png");
                BeginStep("Clamp launch spot outside preview area", "click", "preview.map");
                Vector2 outsidePoint = new Vector2(area.xMax + 4f * mapScale, area.center.y);
                Require(visibleMap.Contains(outsidePoint), "The point beyond the highlighted area is clipped.");
                yield return ClickRect(outsidePoint);
                offset = home.PreviewOffsetMetersForTour;
                _step.after = Display(offset);
                Require(home.PreviewHasPinOffsetForTour &&
                    offset >= MapPicker.PreviewSpawnHalfSizeMeters - 15f &&
                    offset <= MapPicker.PreviewSpawnHalfSizeMeters + 15f,
                    "Clicking beyond the east edge did not clamp the launch pin to the 3 km limit.");
                _step.passed = true;
                yield return ScrollPreviewControlIntoView(home, "preview.reset_pin");
                yield return Change("Reset launch spot pin", "preview.reset_pin", () => home.PreviewHasPinOffsetForTour, false);
                Require(places.RecentLat(first) == anchorLat && places.RecentLon(first) == anchorLon,
                    "Moving the preview pin changed the saved place anchor.");
                BeginStep("Preview race controls", "inspect");
                Require(_controls.ContainsKey("preview.fly_now") && _controls.ContainsKey("preview.map") &&
                    _controls.ContainsKey("preview.reset_pin") && _controls.ContainsKey("preview.back"),
                    "Place preview is missing a primary control.");
                _step.passed = true;
                if (home.PreviewRaceCountForTour > 0)
                {
                    yield return ScrollPreviewControlIntoView(home, "preview.race.0");
                    Require(_controls.ContainsKey("preview.race.0") && _controls.ContainsKey("preview.race.0.start"),
                        "Place preview is missing the first race Start control.");
                }
                else _step.after = "No races are built for this place";
                yield return Change("Back from place preview", "preview.back", () => home.PreviewOpenForTour, false);
                Require(HomeMenu.Open, "Returning from the place preview closed Home.");
            }
            else
            {
                BeginStep("Recent place actions and preview", "inspect");
                _step.skipped = true;
                _step.after = "No recent places";
            }

            home.ScrollMoonCardIntoViewForTour();
            yield return Change("Open The Moon", "home.moon.card", () => home.MoonPanelOpenForTour, true, "04_home_moon.png");
            yield return Change("Back from The Moon", "home.moon.back", () => home.MoonPanelOpenForTour, false);
            home.ScrollTopForTour();
            yield return Change("Open map picker", "home.add_place", () => home.PickerOpenForTour, true, "05_home_mappicker.png");
            bool satellite = home.PickerIsSatelliteForTour;
            Require(_controls.ContainsKey("picker.map") && _controls.ContainsKey("picker.satellite"),
                "Map picker is missing Map and Satellite controls.");
            Require(Mathf.Abs(_controls["picker.map"].width - _controls["picker.satellite"].width) <= 2f,
                "Map and Satellite controls have different widths.");
            yield return Change("Switch map layer", satellite ? "picker.map" : "picker.satellite", () => home.PickerIsSatelliteForTour, !satellite);
            yield return Change("Restore map layer", satellite ? "picker.satellite" : "picker.map", () => home.PickerIsSatelliteForTour, satellite);
            yield return Change("Cancel map picker", "picker.cancel", () => home.PickerOpenForTour, false);

            yield return CaptureGoldenGateGreenery(home);
            BeginStep("Restore detail and environment", "restore");
            restoreDetail();
            restoreEnvironment();
            yield return Frames(2);
            var world = WorldTiles.Instance;
            while (world.Releasing || world.PlaceLoadPending) yield return null;
            Require(HomeMenu.Open && !HomeMenu.Paused && home.PauseTabForTour == 0, "Home or Flight tab was not restored.");
            if (originalIndex >= 0) world.SetPreset(originalIndex);
            else
            {
                // Restore custom detail on the first tileset while Home keeps it inactive.
                var tiles = world.Tileset;
                var cfg = ViewerKey.Config;
                tiles.maximumScreenSpaceError = cfg.maximumScreenSpaceError * Mathf.Max(1f, Screen.height / 1080f);
                tiles.culledScreenSpaceError = cfg.culledScreenSpaceError;
                tiles.maximumCachedBytes = (long)cfg.maximumCachedMegabytes * 1024 * 1024;
                tiles.maximumSimultaneousTileLoads = (uint)Mathf.Clamp(cfg.maximumSimultaneousTileLoads, 1, 16);
                tiles.preloadSiblings = cfg.preloadSiblings;
            }
            _step.passed = true;

            int targetRecentIndex = -1;
            if (places && places.RecentCount > 0)
            {
                var sortedPlaces = places.GetSortedRecentIndices(places.SortMode);
                int preferredRow = sortedPlaces.FindIndex(recentIndex =>
                    places.RecentLabel(recentIndex)?.IndexOf("Positano", StringComparison.OrdinalIgnoreCase) >= 0);
                int targetRow = Mathf.Max(0, preferredRow);
                targetRecentIndex = preferredRow >= 0 ? sortedPlaces[targetRow] : home.FirstVisiblePlaceRecentIndexForTour;
                double targetLat = places.RecentLat(targetRecentIndex), targetLon = places.RecentLon(targetRecentIndex);
                Debug.Log($"UI tour launch place: row={targetRow} preferred=Positano matched={preferredRow >= 0}");
                if (targetRow == 0) home.ScrollTopForTour();
                else home.ScrollTrackedPlaceIntoViewForTour(targetRecentIndex);
                yield return Frames(2);
                yield return Change("Open preview for Fly Now", "home.place." + targetRow + ".row", () => home.PreviewOpenForTour, true);
                yield return ScrollPreviewControlIntoView(home, "preview.fly_now");
                yield return Change("Fly now from preview", "preview.fly_now", () => HomeMenu.Open, false, "05_flight_from_place.png");
                Require(places.CurrentLat == targetLat && places.CurrentLon == targetLon,
                    "Fly Now did not load the selected place after Golden Gate Park.");
                targetRecentIndex = 0; // AddRecent moves the launched place to the front before the race preview.
                Require(!RaceController.Instance || !RaceController.Instance.IsRacing,
                    "Fly Now started a race instead of Free Flight.");
                yield return Frames(4);
            }

            BeginStep("Flight pause layout", "inspect");
            HomeMenu.Open = false;
            HomeMenu.SetPaused(true);
            yield return Frames(4);
            CheckPauseLayout();
            yield return Capture("06_pause_flight.png");
            _step.passed = true;
            if (!FpsCounter.Visible)
                yield return Change("Enable FPS Counter", "pause.toggle.fps", () => FpsCounter.Visible, true);
            if (!StatsOverlay.Visible)
                yield return Change("Enable Perf Overlay", "pause.toggle.perf", () => StatsOverlay.Visible, true);
            yield return Frames(3);
            BeginStep("Paused Perf Overlay layout", "inspect");
            Rect pausedFps = ScaleRect(new Rect(12f, 10f, 180f, 20f), ViewerUi.Scale);
            Require(_controls.TryGetValue("hud.perf_overlay", out Rect pausedPerf), "Perf Overlay was not drawn while paused.");
            Require(!pausedPerf.Overlaps(_controls["pause.drawer"]) && !pausedPerf.Overlaps(pausedFps),
                "Perf Overlay overlaps the pause drawer or FPS counter.");
            _step.passed = true;
            yield return Flip("Hide Propellers", "pause.toggle.props", () => DroneProxy.HidePropellers);

            yield return Change("Open Environment", "pause.tab.environment", () => home.PauseTabForTour, 1);
            BeginStep("Environment pause layout", "inspect");
            CheckPauseLayout(environment: true);
            yield return Capture("07_pause_env.png");
            _step.passed = true;
            var env = EnvironmentController.Instance;
            if (env && !(WorldTiles.Instance && WorldTiles.Instance.IsMoon))
            {
                int sky = env.Sky == EnvironmentController.SkyPreset.Clear ? 1 : 0;
                yield return Change("Sky", "pause.env.sky." + sky, () => (int)env.Sky, sky);
                yield return Change("Distance Fog", "pause.toggle.fog", () => env.FogEnabled, !env.FogEnabled);
                bool golden = env.CurrentTimePresetName == "Golden";
                yield return Change("Time preset", golden ? "pause.env.time.3" : "pause.env.time.2", () => env.CurrentTimePresetName, golden ? "Dusk" : "Golden");
                if (golden) yield return Change("Select Golden for the slider", "pause.env.time.2", () => env.CurrentTimePresetName, "Golden");
                BeginStep("Time of day slider", "drag", "pause.env.time_slider");
                float before = env.TimeOfDayHours;
                _step.before = Display(before);
                yield return DragControl("pause.env.time_slider", 0.25f, 0.78f);
                _step.after = Display(env.TimeOfDayHours);
                Require(Mathf.Abs(env.TimeOfDayHours - before) > 1f && Mathf.Abs(env.TimeOfDayHours - 0.78f * 24f) < 1f,
                    "Time of day slider did not reach the drag endpoint.");
                yield return Capture("08_pause_env_changed.png");
                _step.passed = true;
                yield return Change("Partly cloudy sky", "pause.env.sky.1", () => (int)env.Sky, (int)EnvironmentController.SkyPreset.PartlyCloudy);
                yield return Change("Daylight", "pause.env.time.1", () => env.CurrentTimePresetName, "Day");
            }
            else
            {
                BeginStep("Earth environment controls", "inspect");
                _step.skipped = true;
                _step.after = "Earth environment unavailable";
            }

            var race = RaceController.Instance;
            if (race)
            {
                if (home.PauseTabForTour != 0)
                    yield return Change("Return to Flight tab", "pause.tab.flight", () => home.PauseTabForTour, 0);
                yield return Change("Open Race Builder", "pause.race_builder", () => race.IsBuilderActive && race.IsManagerOpen, true);
                BeginStep("Race manager layout", "inspect");
                Require(_controls.ContainsKey("race.manager.panel") && _controls.ContainsKey("race.manager.new"),
                    "Race manager did not draw its panel and New Race control.");
                Require(!_controls.TryGetValue("hud.perf_overlay", out Rect managerPerf) ||
                    !managerPerf.Overlaps(_controls["race.manager.panel"]), "Perf Overlay overlaps the race manager.");
                CheckRaceControls("race.manager.");
                yield return Capture("08b_race_manager.png");
                _step.passed = true;
                yield return Change("Create Race", "race.manager.new", () => race.IsBuilderActive && !race.IsManagerOpen, true);
                string createdRaceId = race.ActiveRaceId;
                BeginStep("Race builder layout", "inspect");
                Require(_controls.ContainsKey("race.builder.panel"), "Race builder panel was not drawn.");
                Require(!_controls.TryGetValue("hud.perf_overlay", out Rect builderPerf) ||
                    !builderPerf.Overlaps(_controls["race.builder.panel"]), "Perf Overlay overlaps the race builder.");
                CheckRaceControls("race.builder.");
                CheckSegments("race.builder.mode_toggle", 2);
                yield return Capture("08c_race_builder.png");
                _step.passed = true;
                yield return Change("Place first race gate", "race.builder.place_gate", () => race.GateCount, 1);
                yield return Change("Place second race gate", "race.builder.place_gate", () => race.GateCount, 2);
                CheckRaceControls("race.builder.");
                CheckSegments("race.builder.mode_toggle", 2);
                BeginStep("Save Race", "click", "race.builder.save");
                yield return ClickControl("race.builder.save");
                Require(race.IsBuilderActive && race.GateCount == 2, "Saving the race changed its gates or exited the builder.");
                _step.passed = true;
                yield return Change("Start Race from Builder", "race.builder.start_race", () => race.IsRacing, true);
                yield return Change("Restart Race", "race.hud.restart", () => race.IsRacing, true);
                HomeMenu.SetPaused(true);
                yield return Frames(4);
                yield return Change("Stop Race", "pause.race_stop", () => race.IsRacing, false);
                HomeMenu.SetPaused(true);
                yield return Change("Open Race Builder after Stop", "pause.race_builder", () => race.IsBuilderActive && race.IsManagerOpen, true);
                int createdRaceIndex = -1;
                for (int i = 0; i < race.Races.Count; i++)
                    if (race.Races[i].id == createdRaceId) { createdRaceIndex = i; break; }
                Require(createdRaceIndex >= 0, "The new race was missing from the race manager.");
                RaceHud.ScrollManagerRowIntoViewForTour(createdRaceIndex);
                yield return Frames(3);
                CheckRaceControls("race.manager.");
                yield return Change("Reopen Race with Edit", "race.manager.row." + createdRaceIndex + ".open",
                    () => race.IsBuilderActive && !race.IsManagerOpen && race.ActiveRaceId == createdRaceId, true);
                yield return Change("Return from Race Builder to Pause", "race.builder.exit", () => HomeMenu.Paused, true);
                Require(!race.IsBuilderActive, "Race Builder remained active after returning to Pause.");
            }
            else
            {
                BeginStep("Race Builder tour", "inspect");
                _step.skipped = true;
                _step.after = "Race Controller unavailable";
            }

            yield return Change("Resume Flight", "pause.btn.resume", () => HomeMenu.Paused, false);
            if (env && !(WorldTiles.Instance && WorldTiles.Instance.IsMoon))
            {
                var camera = FlightCamera.Instance;
                Require(camera && Link.Instance && !Link.Instance.LinkRequested,
                    "The clouds sky view requires an unlinked Flight overview.");
                CheckDroneTrail();
                float? previousPitch = camera.TourSkyPitchOverride;
                try
                {
                    BeginStep("Flight HUD and clouds", "inspect");
                    env.SetSky(EnvironmentController.SkyPreset.PartlyCloudy);
                    env.SetTimeOfDay(15.5f);
                    camera.TourSkyPitchOverride = 10f;
                    yield return WaitForMapFullyLoaded(120f);
                    CheckFlightHud();
                    yield return CheckCloudFrames();
                    VerifyMapStillSettled("09_flight_clouds_perf.png");
                    yield return Capture("09_flight_clouds_perf.png");
                    _step.passed = true;

                    BeginStep("3D clouds sky view", "inspect");
                    camera.TourSkyPitchOverride = 27f;
                    yield return WaitForMapFullyLoaded(15f);
                    yield return CheckCloudFrames();
                    VerifyMapStillSettled("10_flight_clouds_sky.png");
                    yield return Capture("10_flight_clouds_sky.png");
                    _step.passed = true;

                    BeginStep("Overcast clouds sky view", "inspect");
                    env.SetSky(EnvironmentController.SkyPreset.Overcast);
                    yield return WaitForMapFullyLoaded(15f);
                    yield return CheckCloudFrames();
                    VerifyMapStillSettled("10b_overcast_clouds.png");
                    yield return Capture("10b_overcast_clouds.png");
                    _step.passed = true;
                }
                finally
                {
                    camera.TourSkyPitchOverride = previousPitch;
                }
                restoreEnvironment();

                if (race && places && places.RecentCount > 0 && race.Races.Count > 0)
                {
                    HomeMenu.SetPaused(true);
                    yield return Frames(4);
                    yield return Change("Return Home after cloud tour", "pause.btn.home", () => HomeMenu.Open, true);
                    int row = Mathf.Max(0, places.GetSortedRecentIndices(places.SortMode).IndexOf(targetRecentIndex));
                    if (row == 0) home.ScrollTopForTour();
                    else home.ScrollTrackedPlaceIntoViewForTour(targetRecentIndex);
                    yield return Frames(3);
                    yield return Change("Open saved race preview", "home.place." + row + ".row", () => home.PreviewOpenForTour, true);
                    Require(home.PreviewRaceCountForTour > 0, "The saved race was missing from the place preview.");
                    yield return ScrollPreviewControlIntoView(home, "preview.race.0.start");
                    BeginStep("Start race from place preview", "click", "preview.race.0.start");
                    yield return ClickControl("preview.race.0.start");
                    float raceDeadline = Time.realtimeSinceStartup + 5f;
                    while (!race.IsRacing && Time.realtimeSinceStartup < raceDeadline) yield return null;
                    Require(race.IsRacing, "Starting a race from the place preview did not start the race after arrival.");
                    _step.passed = true;
                    yield return Change("Restart preview race", "race.hud.restart", () => race.IsRacing, true);
                    HomeMenu.SetPaused(true);
                    yield return Frames(4);
                    yield return Change("Stop race", "pause.race_stop", () => race.IsRacing, false);
                    HomeMenu.SetPaused(true);
                    yield return Frames(4);
                    yield return Change("Exit race to Home", "pause.btn.home", () => HomeMenu.Open, true);
                    Require(!race.IsRacing, "Returning Home left the race running.");
                }
            }
            else
            {
                BeginStep("Flight HUD and clouds", "inspect");
                _step.skipped = true;
                _step.after = "Earth cloud environment unavailable";
            }

            BeginStep("Thumbnail disk write suppression", "inspect");
            Require(SuppressDiskWrites && ThumbnailFileState() == thumbnailFiles,
                "The place thumbnail directory changed during the UI tour.");
            _step.passed = true;
        }

        private void CaptureException(string message, string stack, LogType type)
        {
            if (type == LogType.Exception || type == LogType.Error)
                _report.exceptions.Add(ViewerKey.Mask(message + "\n" + stack));
        }

        private IEnumerator Start()
        {
            _tourDeadline = Time.realtimeSinceStartupAsDouble + TourBudgetSeconds;
            Application.logMessageReceived += CaptureException;
            try { yield return RunTour(); }
            finally
            {
                Application.logMessageReceived -= CaptureException;
                WriteReport();
            }
            Application.Quit(_report.passed ? 0 : 1);
        }

        private IEnumerator RunTour()
        {
            if (_size.x >= 3840 && _size.y >= 2160)
            {
                Screen.SetResolution(UnityEngine.Display.main.systemWidth, UnityEngine.Display.main.systemHeight, FullScreenMode.FullScreenWindow);
                float deadline = Time.realtimeSinceStartup + 3f;
                yield return null;
                while (Screen.fullScreenMode != FullScreenMode.FullScreenWindow && Time.realtimeSinceStartup < deadline)
                    yield return null;
            }
            else
            {
                Screen.SetResolution(_size.x, _size.y, FullScreenMode.Windowed);
            }
            yield return Frames(4);

            var cfg = ViewerKey.Config;
            var detail = (cfg.tilePreset, cfg.maximumScreenSpaceError, cfg.culledScreenSpaceError,
                cfg.maximumCachedMegabytes, cfg.maximumSimultaneousTileLoads, cfg.preloadSiblings);
            void RestoreDetail() => (cfg.tilePreset, cfg.maximumScreenSpaceError, cfg.culledScreenSpaceError,
                cfg.maximumCachedMegabytes, cfg.maximumSimultaneousTileLoads, cfg.preloadSiblings) = detail;

            bool cache = cfg.researchTileCache, fps = FpsCounter.Visible, stats = StatsOverlay.Visible, props = DroneProxy.HidePropellers;
            var env = EnvironmentController.Instance;
            var sky = env ? env.Sky : default;
            float hours = env ? env.TimeOfDayHours : 0f;
            bool fog = env && env.FogEnabled, headlight = env && env.HeadlightEnabled, headlightAuto = env && env.HeadlightAuto;
            void RestoreEnvironment()
            {
                if (!env) return;
                env.HeadlightAuto = headlightAuto;
                env.HeadlightEnabled = headlight;
                env.SetSky(sky);
                env.SetFogEnabled(fog);
                env.SetTimeOfDay(hours);
            }
            var places = PlaceController.Instance;
            var favorites = new bool[places ? places.RecentCount : 0];
            for (int i = 0; i < favorites.Length; i++) favorites[i] = places.RecentFavorite(i);

            // Drive nested routines here so a failed assertion still reaches cleanup and writes a report.
            var stack = new Stack<IEnumerator>();
            stack.Push(Tour(GetComponent<HomeMenu>(), RestoreDetail, RestoreEnvironment));
            try
            {
                while (stack.Count != 0)
                {
                    IEnumerator routine = stack.Peek();
                    object current;
                    try
                    {
                        if (RemainingSeconds <= 0f)
                        {
                            string reason = CheckSettlement(out var state, out float progress, out int created);
                            throw new TimeoutException($"{TourBudgetSeconds}s tour deadline in {_step?.name}: {reason ?? "settled"} " +
                                $"progress={progress} created={created} active={state.Active} sig={state.Sig:X16}");
                        }
                        if (!routine.MoveNext())
                        {
                            stack.Pop();
                            continue;
                        }
                        current = routine.Current;
                    }
                    catch (Exception e)
                    {
                        if (_step == null) BeginStep("Start tour", "inspect");
                        _step.passed = false;
                        _step.error = ViewerKey.Mask(e.Message);
                        if (_step.controlId.Length != 0)
                            Debug.Log(ViewerKey.Mask($"UI tour {_step.controlId} targetRect={_step.targetRect:F2} " +
                                $"{_step.error} | {string.Join(" | ", _inputTrace)}"));
                        else Debug.Log($"UI tour {_step.name}: {_step.error}");
                        break;
                    }
                    if (current is IEnumerator nested) stack.Push(nested);
                    else yield return current;
                }
            }
            finally
            {
                LogStepElapsed();
                while (stack.Count != 0) (stack.Pop() as IDisposable)?.Dispose();
                _input.Clear();
                if (HomeMenu.Paused) HomeMenu.SetPaused(false);
                RestoreDetail();
                cfg.researchTileCache = cache;
                FpsCounter.Visible = fps;
                StatsOverlay.Visible = stats;
                DroneProxy.HidePropellers = props;
                TrackedRecentIndex = -1;
                for (int i = 0; places && i < favorites.Length && i < places.RecentCount; i++)
                    if (places.RecentFavorite(i) != favorites[i]) places.ToggleFavorite(i);
                RestoreEnvironment();
            }

            yield return Frames(2);
        }

        private void WriteReport(string filename = "report.json")
        {
            _report.passed = _report.exceptions.Count == 0 && _report.steps.TrueForAll(step => step.passed || step.skipped);
            var camera = Camera.main;
            _report.width = Screen.width;
            _report.height = Screen.height;
            _report.fullScreenMode = Screen.fullScreenMode.ToString();
            _report.dpi = Screen.dpi;
            _report.cameraPixelWidth = camera ? camera.pixelWidth : 0;
            _report.cameraPixelHeight = camera ? camera.pixelHeight : 0;
            _report.cameraAllowHDR = camera && camera.allowHDR;
            Debug.Log(FormattableString.Invariant($"UI tour display: screen={_report.width}x{_report.height} mode={_report.fullScreenMode} dpi={_report.dpi:0.##} camera={_report.cameraPixelWidth}x{_report.cameraPixelHeight} allowHDR={_report.cameraAllowHDR}"));
            try
            {
                string path = Path.Combine(_outDir, filename);
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temp, ViewerKey.Mask(JsonUtility.ToJson(_report, true)));
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            catch (Exception e)
            {
                _report.passed = false;
                Debug.LogError("UI tour report: " + ViewerKey.Mask(e.Message));
            }
        }
    }
}
