using UnityEngine;

namespace LiftoffPassthru
{
    /// <summary>
    /// First-run help: until a Google Maps API key is known, shows a box to paste it. The key is saved to
    /// %LOCALAPPDATA%\LiftoffPassthru\viewer.json (outside the program folder), then the 3D tiles start.
    /// </summary>
    internal sealed class KeyPrompt : MonoBehaviour
    {
        /// <summary>True while the box is up, so letter hotkeys do not fire while a key is typed.</summary>
        internal static bool Active { get; private set; }

        private string _text = "";
        private string _msg = "";

        private void OnGUI()
        {
            using (ViewerUi.Begin())
            {
            var wt = WorldTiles.Instance;
            Active = wt != null && wt.Tileset == null && ViewerKey.Key.Length == 0;
            if (!Active) return;

            float w = Mathf.Min(640f, ViewerUi.Width - 48f), h = 248f;
            var box = new Rect((ViewerUi.Width - w) / 2f, (ViewerUi.Height - h) / 2f, w, h);
            GUI.Box(box, "Google Maps API key needed");
            var body = new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = 17 };
            GUI.Label(new Rect(box.x + 14, box.y + 34, w - 28, 90),
                "The 3D map comes from Google, and each person uses their own key. Paste yours below and press Enter. " +
                "The README explains how to get one (Map Tiles API and Geocoding API, billing enabled). " +
                "It is saved on this PC only.", body);

            var e = Event.current;
            bool enter = e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter);
            GUI.SetNextControlName("keybox");
            _text = GUI.TextField(new Rect(box.x + 14, box.y + 130, w - 28, 36), _text);
            GUI.FocusControl("keybox");
            bool click = GUI.Button(new Rect(box.x + 14, box.y + 174, 150, 38), "Save key");
            if (_msg.Length > 0) GUI.Label(new Rect(box.x + 14, box.y + 216, w - 28, 28), _msg, body);

            if (enter || click)
            {
                if (ViewerKey.Save(_text) && wt.TryStart())
                {
                    _text = ""; _msg = ""; Active = false;
                    if (ViewerKey.SaveError.Length > 0) PlaceController.Status = "Key in use for this session, but not saved: " + ViewerKey.SaveError;
                }
                else _msg = "That doesn't look like a Google API key. Keys start with AIza and have no spaces.";
                if (enter) e.Use();
            }
            }
        }
    }
}
