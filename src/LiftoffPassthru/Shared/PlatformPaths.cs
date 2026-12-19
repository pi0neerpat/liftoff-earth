using System;
using System.IO;

namespace LiftoffPassthru
{
    /// <summary>Stable per-user paths shared by the Unity viewer and Liftoff plugin.</summary>
    internal static class PlatformPaths
    {
        public static string DataRoot(bool isMac, string home, string localAppData)
        {
            if (isMac)
            {
                if (string.IsNullOrEmpty(home)) throw new InvalidOperationException("Could not determine the macOS user home directory");
                return Path.Combine(home, "Library", "Application Support", "LiftoffPassthru");
            }
            return Path.Combine(localAppData, "LiftoffPassthru");
        }

        public static string MacKeyFile(string appDataPath)
        {
            // Unity's macOS dataPath is <name>.app/Contents. Put credentials beside the bundle.
            var bundle = Directory.GetParent(appDataPath);
            var parent = bundle?.Parent;
            if (bundle == null || parent == null || !bundle.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Expected Unity macOS dataPath inside <name>.app/Contents");
            return Path.Combine(parent.FullName, "google_maps_key.txt");
        }
    }
}
