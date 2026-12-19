using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace LiftoffPassthru
{
    /// <summary>
    /// Liftoff side of the Skyeliner passthrough: Liftoff flies the drone, the viewer shows it. Settings come from the host
    /// over the link, so this side has no config of its own.
    /// </summary>
    [BepInPlugin(Guid, "Liftoff Passthru (Liftoff side)", Version)]
    public class LPlugin : BaseUnityPlugin
    {
        public const string Guid = "liftoffpassthru.liftoff";
        public const string Version = "0.2.0";

        internal static ManualLogSource Log;
        internal static string Dir;

        /// <summary>Test switches: files in the plugin's autotest folder.</summary>
        internal static bool TestFlag(string name) => System.IO.File.Exists(System.IO.Path.Combine(Dir, "autotest", name));

        private void Awake()
        {
            Log = Logger;
            Dir = System.IO.Path.GetDirectoryName(Info.Location);
            // Liftoff keeps simulating while the viewer has focus.
            Application.runInBackground = true;
            FocusPatch.Install(new Harmony(Guid));
            var host = new GameObject("LiftoffPassthru_Bridge") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(host);
            host.AddComponent<Bridge>();
            Log.LogInfo($"Liftoff Passthru {Version}: listening on 127.0.0.1:{Wire.PortLiftoff}, sending to {Wire.PortHost}; models in {ModelExport.Root}");
        }
    }
}
