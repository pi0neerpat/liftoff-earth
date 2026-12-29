using UnityEngine;

namespace LiftoffPassthru
{
    /// <summary>One Retina-friendly IMGUI scale shared by every viewer overlay.</summary>
    internal static class ViewerUi
    {
        public static float AutoScale()
        {
            float widthScale = Mathf.Max(Mathf.Min(Screen.width / 1280f, 1f), Screen.width / 1344f);
            return Mathf.Clamp(Mathf.Min(widthScale, Screen.height / 760f), 0.75f, 2.5f);
        }
        internal static float Scale => AutoScale();
        internal static float Width => Screen.width / Scale;
        internal static float Height => Screen.height / Scale;

        internal struct Scope : System.IDisposable
        {
            private readonly Matrix4x4 _matrix;
            internal Scope(bool begin)
            {
                _matrix = GUI.matrix;
                float s = Scale;
                GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f)) * _matrix;
            }
            public void Dispose() { GUI.matrix = _matrix; }
        }

        internal static Scope Begin() => new Scope(true);
    }

    internal static class ViewerVersion
    {
        public const string Current = "v0.2.3";
    }

    internal sealed class VersionOverlay : MonoBehaviour
    {
        private GUIStyle _style;

        internal const float PausedBadgeSpace = 24f;

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            using (ViewerUi.Begin())
            {
                if (_style == null)
                {
                    _style = new GUIStyle(GUI.skin.label)
                    {
                        fontSize = 12, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter
                    };
                    _style.normal.textColor = Color.white;
                }

                const float w = 56f, h = 20f;
                float x = ViewerUi.Width - w - 10f, y = ViewerUi.Height - h - 6f;
                if (HomeMenu.Paused)
                {
                    var hotkeys = HomeMenu.ArrangePause(ViewerUi.Width, ViewerUi.Height).Hotkeys;
                    x = hotkeys.xMax - w;
                    y = hotkeys.yMin - PausedBadgeSpace;
                }

                var rect = new Rect(x, y, w, h);
                int depth = GUI.depth;
                Color color = GUI.color;
                GUI.depth = -2;
                GUI.color = new Color(0f, 0f, 0f, 0.8f);
                GUI.DrawTexture(rect, Texture2D.whiteTexture);
                GUI.color = Color.white;
                GUI.Label(rect, ViewerVersion.Current, _style);
                GUI.color = color;
                GUI.depth = depth;
            }
        }
    }

    /// <summary>Flight-view frame rate, hidden on Home.</summary>
    internal sealed class FpsCounter : MonoBehaviour
    {
        private GUIStyle _style;
        private readonly GUIContent _content = new GUIContent();

        public static bool Visible
        {
            get => ViewerKey.Config.showFps;
            set
            {
                if (ViewerKey.Config.showFps == value) return;
                ViewerKey.Config.showFps = value;
                ViewerKey.SaveConfig();
            }
        }

        private void OnGUI()
        {
            if (HomeMenu.Open || !Visible) return;
            if (Event.current.type != EventType.Repaint) return;
            using (ViewerUi.Begin())
            {
                if (_style == null)
                {
                    _style = new GUIStyle(GUI.skin.label) { fontSize = 12, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, richText = false };
                    _style.normal.textColor = Color.white; // GUI.color tints this, so the green stays exact
                }
                const float w = 180f, h = 20f;
                float x = 12f, y = 10f;
                if (KeyPrompt.Active)
                {
                    float promptW = Mathf.Min(640f, ViewerUi.Width - 48f), promptH = 248f;
                    var prompt = new Rect((ViewerUi.Width - promptW) / 2f, (ViewerUi.Height - promptH) / 2f, promptW, promptH);
                    var counter = new Rect(x, y, w, h);
                    if (prompt.Overlaps(counter)) y = prompt.yMax + 4f <= ViewerUi.Height - h ? prompt.yMax + 4f : prompt.y - h - 4f;
                }
                var r = new Rect(x, y, w, h);
                var old = GUI.color;
                GUI.color = new Color(0f, 0f, 0f, 0.9f);
                GUI.DrawTexture(r, Texture2D.whiteTexture);
                GUI.color = new Color(0.2f, 1f, 0.2f, 1f);
                _content.text = StatsOverlay.CompactFpsText ?? "— FPS";
                GUI.Label(r, _content, _style);
                GUI.color = old;
            }
        }
    }
}
