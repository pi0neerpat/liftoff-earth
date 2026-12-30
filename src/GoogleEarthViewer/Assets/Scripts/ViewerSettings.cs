using UnityEngine;

namespace LiftoffPassthru
{
    /// <summary>
    /// Viewer settings: plain fields (there is no settings UI yet). The default keys suit most keyboards, and
    /// viewer.json can override each binding.
    /// </summary>
    internal static class ViewerSettings
    {
        // Each action takes any of its keys. The second key of each is a plain letter for compact keyboards where Insert, Home,
        // PageUp and End are Fn or NumLock combinations. Letters are ignored while Home text fields are active. viewer.json can
        // replace a binding with one key (keyLink, keyGoggles, keyReset, keyUnlink: a Unity KeyCode name such as "G" or "F3").
        public static KeyCode[] LinkKeys = { KeyCode.Insert, KeyCode.L };
        public static KeyCode[] GogglesKeys = { KeyCode.Home, KeyCode.G };
        public static KeyCode[] ResetKeys = { KeyCode.PageUp, KeyCode.R };
        public static KeyCode[] UnlinkKeys = { KeyCode.End, KeyCode.U };

        public static KeyCode KeyTurtle { get; set; } = KeyCode.T;
        public static KeyCode KeyHideProps { get; set; } = KeyCode.P;
        public static KeyCode KeyRaceBuilder { get; set; } = KeyCode.B;
        public static KeyCode KeyMultiplayer { get; set; } = KeyCode.M;

        public static bool Pressed(KeyCode[] keys)
        {
            if (KeyPrompt.Active || HomeMenu.Typing || HomeMenu.Paused) return false;
            foreach (var k in keys) if (Input.GetKeyDown(k)) return true;
            return false;
        }

        public static string Label(KeyCode[] keys)
        {
            var parts = new string[keys.Length];
            for (int i = 0; i < keys.Length; i++) parts[i] = keys[i].ToString();
            return string.Join("/", parts);
        }

        /// <summary>Applies the optional key overrides from viewer.json.</summary>
        public static void ApplyConfig(ViewerConfig c)
        {
            Override(ref LinkKeys, c.keyLink); Override(ref GogglesKeys, c.keyGoggles);
            Override(ref ResetKeys, c.keyReset); Override(ref UnlinkKeys, c.keyUnlink);
            ExtraUptilt = Mathf.Clamp(c.cameraAngleOffset, -45f, 60f);
        }

        private static void Override(ref KeyCode[] keys, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            if (System.Enum.TryParse(name.Trim(), true, out KeyCode k)) keys = new[] { k };
            else Debug.LogWarning($"viewer.json: '{name}' is not a Unity KeyCode name; keeping {Label(keys)}");
        }

        /// <summary>Seconds the drone is drawn behind Liftoff's latest physics step.</summary>
        public static float ViewDelay = 0.02f;
        public static float FovScale = 1f, FovOverride = 0f, ExtraUptilt = 0f, NearClip = 0f;
        public static bool UseLiftoffCulling = true, ShowOsd = true, CastShadows = true;
        /// <summary>Highest visible prop spin in rpm (real props strobe on screen; Liftoff's blur discs show the speed).</summary>
        public static float PropRpmCap = 900f;
    }
}
