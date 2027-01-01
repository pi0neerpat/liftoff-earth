using System;
using System.Text;
using Unity.Profiling;
using UnityEngine;

namespace LiftoffPassthru
{
    internal sealed class ArenaDebugMenu : MonoBehaviour
    {
        private static ArenaDebugMenu _instance;
        private static readonly string[] Modes = { "Off", "Trees", "Modular", "Hybrid" };
        private static readonly string[] Shadows = { "Off", "Low 75m", "Med 110m", "High 180m" };
        private static readonly string[] Samples = { "0x", "2x", "4x" };
        private static readonly string[] Foliage = { "Scanned", "Legacy", "Off" };
        private readonly float[] _frames = new float[120], _sorted = new float[120];
        private readonly StringBuilder _text = new StringBuilder(160);
        private int _index, _count;
        private float _nextRefresh;
        private string _perf;
        private bool _open, _ready, _awaitingProfilerSamples;
        private ArenaMode _lastMode;
        private ProfilerRecorder _draws, _passes, _triangles;
        private Vector2 _scroll;
        private GUIStyle _panel, _title, _label, _button, _selected;
        private Texture2D _background, _idle, _accent;

        internal static bool Open
        {
            get => _instance && _instance._open;
            set
            {
                if (!_instance || _instance._open == value || (value && !_instance.isActiveAndEnabled)) return;
                _instance._open = value;
                _instance._awaitingProfilerSamples = value;
                if (value)
                {
                    _instance.ResetFrameStats();
                    _instance._draws = StartCounter("Draw Calls Count");
                    _instance._passes = StartCounter("SetPass Calls Count");
                    _instance._triangles = StartCounter("Triangles Count");
                    _instance.Refresh();
                }
                else _instance.DisposeCounters();
            }
        }

        internal static void Toggle() => Open = !Open;

        internal static void RefreshNow()
        {
            if (_instance && _instance._open) _instance.Refresh();
        }

        private void Awake()
        {
            if (_instance && _instance != this) { enabled = false; Destroy(this); return; }
            useGUILayout = false;
            _instance = this;
            _lastMode = ArenaDebugConfig.Mode;
            ArenaDebugConfig.OnChanged += OnChanged;
            Open = false;
        }

        private void OnChanged()
        {
            if (_lastMode == ArenaDebugConfig.Mode) return;
            _lastMode = ArenaDebugConfig.Mode;
            ResetFrameStats();
        }

        private void ResetFrameStats()
        {
            Array.Clear(_frames, 0, _frames.Length);
            _index = 0;
            _count = 0;
            _nextRefresh = 0f;
        }

        private static ProfilerRecorder StartCounter(string name)
        {
            try { return ProfilerRecorder.StartNew(ProfilerCategory.Render, name); }
            catch (Exception) { return default; }
        }

        private void DisposeCounters()
        {
            if (_draws.Valid) _draws.Dispose();
            if (_passes.Valid) _passes.Dispose();
            if (_triangles.Valid) _triangles.Dispose();
            _draws = _passes = _triangles = default;
        }

        private void OnDisable()
        {
            if (_instance == this) Open = false;
        }

        private void OnDestroy()
        {
            if (_instance != this) return;
            ArenaDebugConfig.OnChanged -= OnChanged;
            Open = false;
            _instance = null;
            if (_background) Destroy(_background);
            if (_idle) Destroy(_idle);
            if (_accent) Destroy(_accent);
        }

        private static void SyncMode()
        {
            var region = RegionGreenery.Instance;
            if (region && region.Ready) region.SetMode(ArenaDebugConfig.ToGreeneryMode(ArenaDebugConfig.Mode));
        }

        private void Update()
        {
            if (ViewerBoot.IsQuitting) return;
            _frames[_index] = Time.unscaledDeltaTime * 1000f;
            _index = (_index + 1) % _frames.Length;
            if (_count < _frames.Length) _count++;

            var region = RegionGreenery.Instance;
            bool ready = region && region.Ready;
            if (ready && !_ready && !UiTourRunner.Active) SyncMode();
            _ready = ready;
            if (!KeyPrompt.Active && !HomeMenu.Typing && Input.GetKeyDown(KeyCode.F8)) Toggle();
            if (_open && (Time.unscaledTime >= _nextRefresh ||
                (_awaitingProfilerSamples && _count > 0 && CountersReady))) Refresh();
        }

        private static bool HasSamples(ProfilerRecorder recorder) => recorder.Valid && recorder.Count > 0;

        private bool CountersReady => HasSamples(_draws) && HasSamples(_passes) && HasSamples(_triangles);

        private float _perfHeight;

        private void Refresh()
        {
            _nextRefresh = Time.unscaledTime + 0.25f;
            float sum = 0f;
            for (int i = 0; i < _count; i++) sum += _frames[i];
            Array.Copy(_frames, _sorted, _count);
            Array.Sort(_sorted, 0, _count);
            float avg = _count == 0 ? 0f : sum / _count;
            float p95 = _count == 0 ? 0f : _sorted[Mathf.CeilToInt(_count * 0.95f) - 1];
            _text.Clear();
            _text.AppendFormat("{0:0} FPS    avg {1:0.0} ms    p95 {2:0.0} ms\n", avg > 0 ? 1000f / avg : 0, avg, p95);
            _perfHeight = 60f;
            if (CountersReady)
            {
                if (_count > 0) _awaitingProfilerSamples = false;
                _perfHeight = 94f;
                _text.Append("Draw Calls  ").Append(_draws.LastValue).Append("     SetPass  ").Append(_passes.LastValue);
                _text.Append("\nTriangles  ").Append(_triangles.LastValue).Append('\n');
            }
            var region = RegionGreenery.Instance;
            var world = WorldTiles.Instance;
            var stats = region ? region.Stats : default;
            _text.Append("Arena Calls  ").Append(stats.drawCalls).Append("     Tiles  ").Append(world ? world.ActiveTileCount : 0);
            _text.Append("\nTrees  ").Append(stats.treesDrawn).Append("   Shrubs  ").Append(stats.shrubsDrawn)
                .Append("   Grass  ").Append(stats.grassDrawn);
            _perf = _text.ToString();
        }

        private static Texture2D Solid(Color color)
        {
            var texture = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            texture.SetPixel(0, 0, color);
            texture.Apply(false, true);
            return texture;
        }

        private void EnsureStyles()
        {
            if (_panel != null) return;
            _background = Solid(new Color(0.035f, 0.055f, 0.085f, 0.96f));
            _idle = Solid(new Color(0.15f, 0.20f, 0.26f));
            _accent = Solid(new Color(0.04f, 0.39f, 0.42f));
            _panel = new GUIStyle { normal = { background = _background } };
            _label = new GUIStyle { fontSize = 13, alignment = TextAnchor.MiddleLeft,
                normal = { textColor = new Color(0.87f, 0.92f, 0.98f) } };
            _title = new GUIStyle(_label) { fontSize = 16, fontStyle = FontStyle.Bold };
            _button = new GUIStyle(_label) { alignment = TextAnchor.MiddleCenter, fontSize = 12 };
            _button.normal.background = _idle;
            _button.hover.background = _button.active.background = _accent;
            _button.hover.textColor = _button.active.textColor = Color.white;
            _selected = new GUIStyle(_button);
            _selected.normal.background = _accent;
            _selected.normal.textColor = Color.white;
        }

        private int Choices(ref float y, float width, string label, string[] items, int selected)
        {
            GUI.Label(new Rect(0, y, width, 19), label, _label);
            y += 20;
            float step = (width + 3) / items.Length;
            for (int i = 0; i < items.Length; i++)
                if (GUI.Button(new Rect(i * step, y, step - 3, 24), items[i], selected == i ? _selected : _button))
                    selected = i;
            y += 29;
            return selected;
        }

        private bool Row(ref float y, float width, string label, bool value)
        {
            GUI.Label(new Rect(0, y, width - 50, 25), label, _label);
            if (GUI.Button(new Rect(width - 46, y + 1, 46, 23), value ? "On" : "Off", value ? _selected : _button))
                value = !value;
            y += 28;
            return value;
        }

        private void OnGUI()
        {
            if (!_open || ViewerBoot.IsQuitting || KeyPrompt.Active) return;
            using (ViewerUi.Begin())
            {
                EnsureStyles();
                GUI.depth = -10;
                const float margin = 12f, width = 304f, top = 34f, header = 36f;
                float contentHeight = _perfHeight + 4 * 49f + 10 * 28f + 40f;
                float h = ViewerUi.Height;
                float bottom = HomeMenu.Paused ? h - margin - HomeMenu.HotkeysHeight - margin : h - 140f;
                float height = Mathf.Min(header + contentHeight, bottom - top);
                if (height <= header) return;
                var panelRect = new Rect(ViewerUi.Width - margin - width, top, width, height);
                UiTourRunner.RecordControl("debug.menu.panel", panelRect);
                GUI.Box(panelRect, GUIContent.none, _panel);
                GUI.Label(new Rect(panelRect.x + 10, top, 240, header), "Arena Debug (F8)", _title);
                if (GUI.Button(new Rect(panelRect.xMax - 32, top + 5, 26, 26), "×", _button))
                {
                    Open = false;
                    return;
                }

                var viewport = new Rect(panelRect.x + 10, top + header, width - 20, height - header);
                float w = viewport.width - (viewport.height < contentHeight ? 20f : 0f);
                _scroll = GUI.BeginScrollView(viewport, _scroll, new Rect(0, 0, w, contentHeight));
                GUI.Label(new Rect(0, 0, w, _perfHeight - 4), _perf, _label);
                float y = _perfHeight;
                var next = (ArenaMode)Choices(ref y, w, "Arena Mode", Modes, (int)ArenaDebugConfig.Mode);
                if (next != ArenaDebugConfig.Mode)
                {
                    ArenaDebugConfig.Mode = next;
                    SyncMode();
                }
                ArenaDebugConfig.LinearFilmicLighting = Row(ref y, w, "Lighting & ACES Filmic", ArenaDebugConfig.LinearFilmicLighting);
                ArenaDebugConfig.PostProcessSsaoBloom = Row(ref y, w, "HDR PostFX (SSAO+Bloom)", ArenaDebugConfig.PostProcessSsaoBloom);
                ArenaDebugConfig.ShadowQualityLevel = Choices(ref y, w, "Shadows", Shadows, ArenaDebugConfig.ShadowQualityLevel);
                ArenaDebugConfig.MsaaLevel = 2 * Choices(ref y, w, "MSAA", Samples, ArenaDebugConfig.MsaaLevel / 2);
                ArenaDebugConfig.SkyIblReflections = Row(ref y, w, "Sky IBL Reflections", ArenaDebugConfig.SkyIblReflections);
                ArenaDebugConfig.Phase3Streaming = Row(ref y, w, "Phase 3 Tile Streaming", ArenaDebugConfig.Phase3Streaming);
                ArenaDebugConfig.VectorRoadsEnabled = Row(ref y, w, "Vector 3D Roads & Curbs", ArenaDebugConfig.VectorRoadsEnabled);
                ArenaDebugConfig.PbrGroundTextures = Row(ref y, w, "PBR Ground Textures", ArenaDebugConfig.PbrGroundTextures);
                ArenaDebugConfig.StreetPropsEnabled = Row(ref y, w, "Street Props", ArenaDebugConfig.StreetPropsEnabled);
                ArenaDebugConfig.FoliageMode = Choices(ref y, w, "Foliage", Foliage, ArenaDebugConfig.FoliageMode);
                ArenaDebugConfig.FoliageWindAndTranslucency = Row(ref y, w, "Wind & Translucency", ArenaDebugConfig.FoliageWindAndTranslucency);
                ArenaDebugConfig.BuildingPolish = Row(ref y, w, "Building Polish", ArenaDebugConfig.BuildingPolish);
                ArenaDebugConfig.ArenaCollisions = Row(ref y, w, "Clean Arena Collisions", ArenaDebugConfig.ArenaCollisions);
                if (GUI.Button(new Rect(0, y + 4, w, 26), "Reset Defaults", _button))
                {
                    ArenaDebugConfig.ResetDefaults();
                    SyncMode();
                }
                GUI.EndScrollView();
            }
        }
    }
}
