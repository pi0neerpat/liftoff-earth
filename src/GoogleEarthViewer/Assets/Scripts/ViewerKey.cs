using System;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;

namespace LiftoffPassthru
{
    /// <summary>Optional start place and key file (viewer.json). Field names match the JSON keys.</summary>
    [Serializable]
    internal sealed class ViewerConfig
    {
        public string googleMapsKey = "";
        public string cesiumIonToken = "";
        public float cameraAngleOffset = 0f;
        public double startLatitude = 51.5007;     // Big Ben; U5 replaces the start place with search
        public double startLongitude = -0.1246;
        public double startHeight = 50.0;          // metres above the ellipsoid (the tiles use ellipsoid heights)
        // Tile detail (Cesium defaults: 16 / 64 / 512 MB / 20). Lower error = finer tiles, for what you see and for the
        // colliders, at the cost of more triangles to stream to Liftoff and to cook there. F6 finer, F7 coarser at run time.
        public float maximumScreenSpaceError = 10f;
        public float culledScreenSpaceError = 32f;   // tiles outside the camera view (behind and beside the drone) still collide
        public int maximumCachedMegabytes = 2048;
        public int maximumSimultaneousTileLoads = 24;
        public bool preloadSiblings = false;
        public bool createPhysicsMeshes = false;   // legacy config; the Viewer attaches local colliders itself
        public bool researchTileCache = false;
        public bool placeSnapshots = true;
        public float researchTileCacheMaxGb = 20f;
        public string researchTileCacheDir = "";
        public float uiScale = 2.0f;
        public bool showFps = true;
        public bool showRaceFlightTrack = true;
        public bool nativeSse = false;
        public float graphicsQuality = 1f;
        public bool postProcessing = true;
        public float exposureOffset = 0f;
        public float contrast = 1.03f;
        public float saturation = 1.04f;
        public float sharpness = 0.22f;
        /// <summary>Last preset chosen; informational only. <see cref="PresetName"/> says what the values really are.</summary>
        public string tilePreset = "Balanced";
        // Optional single-key overrides (Unity KeyCode names), e.g. "G". Empty keeps the defaults (Insert/L, Home/G, PageUp/R, End/U).
        public string keyLink = "", keyGoggles = "", keyReset = "", keyUnlink = "";

        /// <summary>The tile presets: screen-space error, culled error, cache MB, simultaneous loads, preload siblings.</summary>
        internal static readonly (string name, float sse, float culled, int cacheMb, int loads, bool siblings)[] Presets =
        {
            ("Slow connection", 16f, 48f, 1024, 24, false),
            ("Balanced", 10f, 32f, 2048, 24, false),
            ("High detail", 5f, 32f, 3072, 24, false),
        };

        internal void ApplyPreset(int index)
        {
            var p = Presets[Math.Max(0, Math.Min(Presets.Length - 1, index))];
            tilePreset = p.name; maximumScreenSpaceError = p.sse; culledScreenSpaceError = p.culled;
            maximumCachedMegabytes = p.cacheMb; maximumSimultaneousTileLoads = p.loads; preloadSiblings = p.siblings;
        }

        internal static int GraphicsQualityToTier(float quality)
        {
            if (float.IsNaN(quality) || float.IsInfinity(quality)) return 3;
            return Mathf.Clamp(Mathf.FloorToInt(Mathf.Clamp01(quality) * 3f + 0.5f), 0, 3);
        }

        internal static float TierToGraphicsQuality(int tier) => Mathf.Clamp(tier, 0, 3) / 3f;

        /// <summary>Clamps hand-edited settings to supported ranges.</summary>
        internal void Sanitize()
        {
            var d = new ViewerConfig();
            maximumScreenSpaceError = float.IsNaN(maximumScreenSpaceError) ? d.maximumScreenSpaceError : Math.Max(1f, Math.Min(64f, maximumScreenSpaceError));
            culledScreenSpaceError = float.IsNaN(culledScreenSpaceError) ? d.culledScreenSpaceError : Math.Max(1f, Math.Min(256f, culledScreenSpaceError));
            maximumCachedMegabytes = Math.Max(64, Math.Min(8192, maximumCachedMegabytes));
            maximumSimultaneousTileLoads = Math.Max(1, Math.Min(64, maximumSimultaneousTileLoads));
            uiScale = float.IsNaN(uiScale) || float.IsInfinity(uiScale) ? d.uiScale : Math.Max(1f, Math.Min(2.25f, uiScale));
            cameraAngleOffset = float.IsNaN(cameraAngleOffset) || float.IsInfinity(cameraAngleOffset) ? 0f : Math.Max(-45f, Math.Min(60f, cameraAngleOffset));
            researchTileCacheMaxGb = float.IsNaN(researchTileCacheMaxGb) || float.IsInfinity(researchTileCacheMaxGb) ? 20f : Math.Max(1f, Math.Min(500f, researchTileCacheMaxGb));
            exposureOffset = float.IsNaN(exposureOffset) || float.IsInfinity(exposureOffset) ? d.exposureOffset : Math.Max(-1.5f, Math.Min(1.5f, exposureOffset));
            contrast = float.IsNaN(contrast) || float.IsInfinity(contrast) ? d.contrast : Math.Max(0.8f, Math.Min(1.35f, contrast));
            saturation = float.IsNaN(saturation) || float.IsInfinity(saturation) ? d.saturation : Math.Max(0.5f, Math.Min(1.5f, saturation));
            graphicsQuality = float.IsNaN(graphicsQuality) || float.IsInfinity(graphicsQuality)
                ? d.graphicsQuality : TierToGraphicsQuality(GraphicsQualityToTier(graphicsQuality));
            sharpness = float.IsNaN(sharpness) || float.IsInfinity(sharpness) ? d.sharpness : Math.Max(0f, Math.Min(1f, sharpness));
        }

        /// <summary>The preset these values match, or "Custom" (a hand edit or F6/F7).</summary>
        internal string PresetName
        {
            get
            {
                foreach (var p in Presets)
                    if (Math.Abs(maximumScreenSpaceError - p.sse) < 0.01f && Math.Abs(culledScreenSpaceError - p.culled) < 0.01f &&
                        maximumCachedMegabytes == p.cacheMb && maximumSimultaneousTileLoads == p.loads && preloadSiblings == p.siblings) return p.name;
                return "Custom";
            }
        }

        /// <summary>Cache MB, loads and sibling preload of earlier releases' presets.</summary>
        internal static readonly (string name, int cacheMb, int loads, bool siblings)[] FormerPresets =
        {
            ("Slow connection", 384, 4, false), ("Slow connection", 384, 16, false),
            ("Balanced", 512, 8, false), ("Balanced", 512, 20, false), ("Balanced", 512, 24, false),
            ("High detail", 1024, 16, true), ("High detail", 1024, 20, true), ("High detail", 512, 24, true),
            ("Slow connection", 2048, 24, false), ("Balanced", 4096, 24, false), ("High detail", 4096, 24, true),
            ("Slow connection", 512, 24, false), ("Balanced", 1024, 24, false), ("High detail", 1024, 24, true),
        };

        /// <summary>Values exactly equal to a former preset become that preset now; returns the old tuple, or null (custom values untouched).</summary>
        internal string MigrateFormerPreset()
        {
            for (int i = 0; i < Presets.Length; i++)
            {
                var p = Presets[i];
                if (maximumScreenSpaceError != p.sse) continue;
                bool formerCulled = i != 0 && culledScreenSpaceError == 24f;
                if (!formerCulled && culledScreenSpaceError != p.culled) continue;
                foreach (var f in FormerPresets)
                {
                    if (f.name != p.name || f.cacheMb != maximumCachedMegabytes || f.loads != maximumSimultaneousTileLoads ||
                        f.siblings != preloadSiblings) continue;
                    string old = $"{p.sse:0.#}/{culledScreenSpaceError:0.#}/{f.cacheMb}/{f.loads}/{f.siblings}";
                    ApplyPreset(i);
                    return old;
                }
            }
            return null;
        }
    }

    /// <summary>
    /// The Google Maps Platform key (plan KTD6): from the GOOGLE_MAPS_KEY environment variable, else
    /// the per-user LiftoffPassthru\viewer.json folder. Never from the repo. Everything the viewer logs or shows goes through
    /// <see cref="Mask"/>, because Cesium puts the key in tile URLs and tile GameObject names.
    /// </summary>
    internal static class ViewerKey
    {
        public static string Key = "";
        public static string CesiumIonToken = "";
        public static ViewerConfig Config = new ViewerConfig();
        /// <summary>viewer.json exists but could not be read: never overwrite it, or the user's key and settings are lost.</summary>
        public static bool ConfigUnreadable { get; private set; }
        /// <summary>Why the last save failed, or "".</summary>
        public static string SaveError { get; private set; } = "";

        /// <summary>A text file next to the program holding just the key: the simplest way to set it.</summary>
        public static string KeyFilePath
        {
            get
            {
                if (Application.platform == RuntimePlatform.OSXPlayer) return PlatformPaths.MacKeyFile(Application.dataPath);
                if (Application.platform == RuntimePlatform.OSXEditor)
                    return Path.Combine(PlatformPaths.DataRoot(true,
                        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)), "google_maps_key.txt");
                return Path.GetFullPath(Path.Combine(Application.dataPath, "..", "google_maps_key.txt"));
            }
        }

        public static string CesiumTokenFilePath => Path.Combine(Path.GetDirectoryName(KeyFilePath), "cesium_ion_token.txt");

        public static string ConfigPath => Path.Combine(PlatformPaths.DataRoot(
            Application.platform == RuntimePlatform.OSXPlayer || Application.platform == RuntimePlatform.OSXEditor,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)), "viewer.json");

        private static readonly Regex CredentialParam = new Regex(@"([?&](?:key|session)=)[^&\s""']+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Loads the config file (if any) and the key. True when a key was found.</summary>
        public static bool Load()
        {
            ConfigUnreadable = false;
            try
            {
                // Overwrite a fresh instance, so fields missing from an older file keep their defaults.
                var c = new ViewerConfig();
                if (File.Exists(ConfigPath)) JsonUtility.FromJsonOverwrite(File.ReadAllText(ConfigPath), c);
                c.Sanitize();
                Config = c;
                _fileResearchTileCache = c.researchTileCache;
                _fileCreatePhysicsMeshes = c.createPhysicsMeshes;
                _filePlaceSnapshots = c.placeSnapshots;
                string migrated = c.MigrateFormerPreset();
                if (migrated != null && SaveConfig())
                    Debug.Log($"ViewerDiagnostics settings_migrated from={migrated} to={c.tilePreset}");
            }
            catch (Exception e)
            {
                ConfigUnreadable = true;
                Config = new ViewerConfig();
                Debug.LogWarning("viewer.json unreadable; using defaults and not overwriting it: " + Mask(e.Message));
            }

            string env = Environment.GetEnvironmentVariable("GOOGLE_MAPS_KEY");
            Key = !string.IsNullOrWhiteSpace(env) ? env.Trim() : (Config.googleMapsKey ?? "").Trim();
            if (Key.Length == 0)
            {
                try { Key = ReadCredentialFile(KeyFilePath); }
                catch (Exception e) { Debug.LogWarning("google_maps_key.txt unreadable: " + Mask(e.Message)); }
            }
            string ionEnv = Environment.GetEnvironmentVariable("CESIUM_ION_TOKEN");
            CesiumIonToken = !string.IsNullOrWhiteSpace(ionEnv) ? ionEnv.Trim() : (Config.cesiumIonToken ?? "").Trim();
            if (CesiumIonToken.Length == 0)
            {
                try { CesiumIonToken = ReadCredentialFile(CesiumTokenFilePath); }
                catch (Exception e) { Debug.LogWarning("cesium_ion_token.txt unreadable: " + Mask(e.Message)); }
            }
            ViewerSettings.ApplyConfig(Config);
            foreach (string arg in Environment.GetCommandLineArgs())
            {
                if (arg == "--research-tile-cache") Config.researchTileCache = true;
                if (arg == "--no-place-snapshots") Config.placeSnapshots = false;
                if (arg == "--no-physics-meshes") Config.createPhysicsMeshes = false;
            }
            return Key.Length > 0;
        }

        private static string ReadCredentialFile(string path)
        {
            if (File.Exists(path))
                foreach (var line in File.ReadAllLines(path))
                {
                    string value = line.Trim();
                    if (value.Length > 0 && !value.StartsWith("#")) return value;
                }
            return "";
        }

        /// <summary>Google API keys start with AIza and have no spaces.</summary>
        public static bool LooksLikeKey(string k) => k != null && k.Length >= 30 && k.Length <= 60 && k.StartsWith("AIza", StringComparison.Ordinal) && k.IndexOf(' ') < 0;

        /// <summary>
        /// Uses a pasted key and stores it in viewer.json (the other settings there are kept). False if it does not look
        /// like a key. A key that could not be stored still works for this session; <see cref="SaveError"/> says why.
        /// </summary>
        public static bool Save(string key)
        {
            key = (key ?? "").Trim();
            if (!LooksLikeKey(key)) return false;
            Key = key; Config.googleMapsKey = key;
            if (!SaveConfig()) Debug.LogWarning("The key works for this session only: " + SaveError);
            return true;
        }

        public static bool SaveCesiumToken(string token)
        {
            token = token?.Trim();
            if (string.IsNullOrEmpty(token) || token.Length < 20 || token.IndexOf(' ') >= 0 || token.IndexOf('\n') >= 0 || token.IndexOf('\r') >= 0) return false;
            CesiumIonToken = token;
            Config.cesiumIonToken = token;
            SaveConfig();
            return true;
        }

        /// <summary>Writes viewer.json. False (with <see cref="SaveError"/>) when it failed or the file was unreadable.</summary>
        private static bool _fileResearchTileCache, _fileCreatePhysicsMeshes, _filePlaceSnapshots = true;

        public static bool SaveConfig()
        {
            if (UiTourRunner.SuppressDiskWrites) return true;
            if (ConfigUnreadable) { SaveError = "viewer.json could not be read at start, so it was left untouched; fix or delete it"; return false; }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath));
                // Write the whole file first, so a failed write (disk full) leaves the old file intact.
                string tmp = ConfigPath + ".tmp";
                // Command-line switches are session-only: save the file's own values, so a measurement run never persists them.
                bool cache = Config.researchTileCache, physics = Config.createPhysicsMeshes, snapshots = Config.placeSnapshots;
                Config.researchTileCache = _fileResearchTileCache; Config.createPhysicsMeshes = _fileCreatePhysicsMeshes; Config.placeSnapshots = _filePlaceSnapshots;
                string json;
                try { json = JsonUtility.ToJson(Config, true); }
                finally { Config.researchTileCache = cache; Config.createPhysicsMeshes = physics; Config.placeSnapshots = snapshots; }
                File.WriteAllText(tmp, json);
                File.Copy(tmp, ConfigPath, true);
                File.Delete(tmp);
                SaveError = "";
                return true;
            }
            catch (Exception e) { SaveError = Mask(e.Message); Debug.LogWarning("Could not save viewer.json: " + SaveError); return false; }
        }

        /// <summary>Replaces loaded credentials and key or session URL parameter values in text with ***.</summary>
        public static string Mask(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            if (CesiumIonToken.Length > 0) text = text.Replace(CesiumIonToken, "***");
            if (Key.Length > 0) text = text.Replace(Key, "***");
            return CredentialParam.Replace(text, "$1***");
        }

        internal static void SetResearchTileCache(bool enabled)
        {
            Config.researchTileCache = enabled;
            if (!UiTourRunner.SuppressDiskWrites) _fileResearchTileCache = enabled;
            SaveConfig();
        }

        public static string TilesetUrl => "https://tile.googleapis.com/v1/3dtiles/root.json?key=" + Key;
    }
}
