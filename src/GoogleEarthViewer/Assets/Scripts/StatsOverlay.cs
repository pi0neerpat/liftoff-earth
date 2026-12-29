using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace LiftoffPassthru
{
    /// <summary>Shared Viewer frame statistics and the diagnostics panel.</summary>
    internal sealed class StatsOverlay : MonoBehaviour
    {
        private const int FrameWindow = 300;
        private readonly float[] _frameMs = new float[FrameWindow];
        private readonly float[] _sortBuf = new float[FrameWindow];
        private readonly StringBuilder _sb = new StringBuilder(1024);
        private readonly GUIContent _content = new GUIContent();
        private Camera _camera;
        private GUIStyle _style;
        private int _write, _count, _gen0Count, _gen0Delta;
        private float _nextMetrics, _nextGc, _panelWidth, _panelHeight;
        private bool _on, _measurePanel;

        private static readonly string ProcessArchitecture = RuntimeInformation.ProcessArchitecture.ToString();
        private static float _latestFps, _latestWorstMs;
        private static StatsOverlay _instance;
        private static bool _desiredVisible;
        internal static string CompactFpsText { get; private set; }
        internal static string PerformanceLogFields => string.Format(CultureInfo.InvariantCulture,
            "fps={0:0} worst_frame_ms={1:0}", _latestFps, _latestWorstMs);

        internal static float PanelHeight => Visible ? _instance._panelHeight : 0f;

        public static bool Visible
        {
            get => _instance && _instance._on;
            set
            {
                if (_instance) _instance._on = value;
                _desiredVisible = value;
            }
        }

        private void Awake()
        {
            _instance = this;
            _on = _desiredVisible;
            _style = new GUIStyle
            {
                fontSize = 8,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0),
                richText = false,
                wordWrap = true
            };
            _style.normal.textColor = Color.white;
        }

        private void Start()
        {
            _camera = Camera.main;
            _gen0Count = GC.CollectionCount(0);
            _nextGc = Time.unscaledTime + 1f;
        }

        private void Update()
        {
            bool inFlight = !HomeMenu.Open;

            float currentMs = Time.unscaledDeltaTime * 1000f;
            _frameMs[_write] = currentMs;
            _write = (_write + 1) % FrameWindow;
            if (_count < FrameWindow) _count++;

            float now = Time.unscaledTime;
            if (now >= _nextGc)
            {
                _nextGc = now + 1f;
                int count = GC.CollectionCount(0);
                _gen0Delta = count - _gen0Count;
                _gen0Count = count;
            }
            if (now < _nextMetrics) return;
            _nextMetrics = now + 0.25f;

            float sum = 0f;
            for (int i = 0; i < _count; i++) sum += _frameMs[i];
            float averageMs = sum / _count;
            _latestFps = averageMs > 0f ? 1000f / averageMs : 0f;

            Array.Copy(_frameMs, _sortBuf, _count);
            Array.Sort(_sortBuf, 0, _count);
            _latestWorstMs = _sortBuf[_count - 1];
            int slowCount = Mathf.Max(1, _count / 100);
            float slowSum = 0f;
            for (int i = _count - slowCount; i < _count; i++) slowSum += _sortBuf[i];
            float slowMs = slowSum / slowCount;
            float lowFps = slowMs > 0f ? 1000f / slowMs : 0f;
            CompactFpsText = string.Format(CultureInfo.InvariantCulture, "{0:0} FPS  1% {1:0}  {2:0.0}ms", _latestFps, lowFps, averageMs);

            if (_on && inFlight) RefreshPanel(now, currentMs, averageMs, slowMs, lowFps);
        }

        private void RefreshPanel(float now, float currentMs, float averageMs, float slowMs, float lowFps)
        {
            var config = ViewerKey.Config;
            var wt = WorldTiles.Instance;
            var ws = WorldStream.Instance;
            var link = Link.Instance;

            _sb.Clear();
            _sb.AppendFormat(CultureInfo.InvariantCulture,
                "{0:0} FPS · avg {1:0.0} ms · now {2:0.0} ms · 1% low {3:0} FPS ({4:0.0} ms) · worst {5:0.0} ms · {6} frames\n",
                _latestFps, averageMs, currentMs, lowFps, slowMs, _latestWorstMs, _count);
            _sb.AppendFormat(CultureInfo.InvariantCulture, "Managed heap {0:0.0} MB · Gen0 {1} (+{2} last sample) · ",
                GC.GetTotalMemory(false) / 1048576.0, _gen0Count, _gen0Delta);
            _sb.AppendFormat(CultureInfo.InvariantCulture, "{0} · VSync {1} · target {2} FPS · MSAA {3} · shadows {4}\n",
                ProcessArchitecture, QualitySettings.vSyncCount, Application.targetFrameRate,
                QualitySettings.antiAliasing, QualitySettings.shadows);
            if (wt && wt.Tileset)
            {
                _sb.AppendFormat(CultureInfo.InvariantCulture,
                    "Cesium {0} active · {1} raycast (0 PhysX) · {2} tiles/s · view {3:0}% · frustum {4}",
                    wt.ActiveTileCount, wt.TrackedColliderCount, wt.TilesCreatedLastSecond,
                    wt.LoadDoneAt < 0f ? wt.LoadProgress : 100f, wt.Tileset.enableFrustumCulling ? "on" : "off");
                _sb.Append("\nFirst tile ");
                AppendElapsed(wt.FirstTileSeconds);
                _sb.Append(" · origin ground ");
                AppendElapsed(wt.FirstLocalGroundSeconds);
                _sb.Append(wt.LoadDoneAt >= 0f ? " · full view " : " · loading ");
                AppendElapsed(wt.LoadDoneAt >= 0f ? wt.LoadDoneAt - wt.LoadStartedAt : Mathf.Max(0f, now - wt.LoadStartedAt));
                _sb.AppendLine();
            }
            if (ws)
            {
                _sb.AppendFormat(CultureInfo.InvariantCulture,
                    "Collision stream {0:0.0} ms/s · {1} listed · {2} pending meshes · sent {3} entries / {4} meshes · ground {5}\n",
                    ws.LastWindowMs, ws.StreamedObjectCount, ws.PendingMeshCount, ws.ObjectsSent, ws.MeshesSent, ws.GroundWhy);
            }
            _sb.AppendFormat(CultureInfo.InvariantCulture, "Preset {0} · {1:0.#} px error", config.PresetName, config.maximumScreenSpaceError);
            if (_camera && _camera.isActiveAndEnabled)
                _sb.AppendFormat(CultureInfo.InvariantCulture, " · camera far {0:0} m", _camera.farClipPlane);
            var cache = ResearchTileCacheHost.Cache;
            if (cache != null) _sb.AppendFormat(CultureInfo.InvariantCulture, " · research cache {0} entries", cache.IndexEntries);
            if (link) _sb.Append(" · Liftoff ").Append(link.LiftoffAlive ? link.LiftoffStatus : "not answering");
            _content.text = _sb.ToString();
            _measurePanel = true;
        }

        private void AppendElapsed(float seconds)
        {
            if (seconds < 0f) _sb.Append("pending");
            else _sb.AppendFormat(CultureInfo.InvariantCulture, "{0:0.0} s", seconds);
        }

        internal static Rect ComputePanelRect(float viewW, float viewH, float contentHeight)
        {
            const float margin = 12f, maxPanelW = 480f;
            var race = RaceController.Instance;
            bool racing = race && race.IsRacing;
            float y = racing ? 76f : 6f, left = 200f, right = viewW - margin;
            var hud = FlightCamera.ComputeHudLayout(viewW, viewH);
            float bottom = hud.LinkLost.yMin - margin;
            if (HomeMenu.Paused)
            {
                var pause = HomeMenu.ArrangePause(viewW, viewH);
                left = Mathf.Max(left, pause.Drawer.xMax + margin);
                bottom = viewH - 128f;
                if (viewW < 440f) return Rect.zero;
            }
            else if (HomeMenu.GraphicsDebugVisible)
            {
                // Reserve the compact dock and a gutter before fitting the stats column.
                left = margin + 240f + margin;
                right = hud.Speed.xMin - margin;
            }
            else if (viewW < 440f)
            {
                left = margin;
                if (!racing && FpsCounter.Visible) y = 34f;
                if (y + contentHeight > hud.Speed.yMin - margin) right = hud.Speed.xMin - margin;
            }
            else right = hud.Speed.xMin - margin;

            float width = Mathf.Min(maxPanelW, right - left);
            if (width <= 2f * margin || bottom <= y) return Rect.zero;
            float x = Mathf.Clamp((viewW - width) * 0.5f, left, right - width);
            return new Rect(x, y, width, Mathf.Min(contentHeight, bottom - y));
        }

        private void OnGUI()
        {
            if (!_on || HomeMenu.Open || Event.current.type != EventType.Repaint) return;
            var race = RaceController.Instance;
            if (race && race.IsBuilderActive) return;
            using (ViewerUi.Begin())
            {
                float w = ViewerUi.Width, h = ViewerUi.Height;
                var r = ComputePanelRect(w, h, _panelHeight);
                if (r.width <= 0f) return;
                if (_measurePanel || r.width != _panelWidth)
                {
                    float fullWidth = ComputePanelRect(w, h, 0f).width;
                    _panelHeight = _style.CalcHeight(_content, fullWidth - 12f) + 8f;
                    r = ComputePanelRect(w, h, _panelHeight);
                    _panelWidth = r.width;
                    if (r.width != fullWidth)
                    {
                        _panelHeight = _style.CalcHeight(_content, r.width - 12f) + 8f;
                        r = ComputePanelRect(w, h, _panelHeight);
                    }
                    _measurePanel = false;
                }
                if (r.height <= 8f) return;
                UiTourRunner.RecordControl("hud.perf_overlay", r);
                var c = GUI.color;
                GUI.color = new Color(0f, 0f, 0f, 0.58f);
                GUI.DrawTexture(r, Texture2D.whiteTexture);
                GUI.color = Color.white;
                GUI.Label(new Rect(r.x + 6f, r.y + 4f, r.width - 12f, r.height - 8f), _content, _style);
                GUI.color = c;
            }
        }
    }
}
