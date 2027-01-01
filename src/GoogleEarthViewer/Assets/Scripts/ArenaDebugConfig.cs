using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace LiftoffPassthru
{
    internal enum ArenaMode { Off = 0, Greenery = 1, ArenaModular = 2, ArenaHybrid = 3 }

    internal static class ArenaDebugConfig
    {
        private const string PrefsKey = "LiftoffEarth.ArenaDebugConfig";
        private static string ConfigPath => Path.Combine(PlatformPaths.DataRoot(
            Application.platform == RuntimePlatform.OSXPlayer || Application.platform == RuntimePlatform.OSXEditor,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)), "arena_debug.json");

        [Serializable]
        private sealed class Snapshot
        {
            public ArenaMode Mode = ArenaMode.Off;
            public bool LinearFilmicLighting = true;
            public bool PostProcessSsaoBloom = true;
            public bool Phase3Streaming = true;
            public int ShadowQualityLevel = 2;
            public int MsaaLevel = 2;
            public bool SkyIblReflections = true;
            public bool VectorRoadsEnabled = true;
            public bool PbrGroundTextures = true;
            public bool StreetPropsEnabled = true;
            public int FoliageMode = 0;
            public bool FoliageWindAndTranslucency = true;
            public bool BuildingPolish = true;
            public bool ArenaCollisions = true;
        }

        private static Snapshot _state;
        private static int _batchDepth;
        private static bool _changed;
        private static Snapshot Current { get { EnsureLoaded(); return _state; } }
        public static event Action OnChanged;

        // Stored independently of GreeneryMode: 0 Off, 1 Greenery, 2 Arena Modular, 3 Arena Hybrid.
        public static ArenaMode Mode
        {
            get => Current.Mode;
            set => Set(ref Current.Mode, NormalizeMode(value));
        }
        public static bool LinearFilmicLighting
        {
            get => Current.LinearFilmicLighting;
            set => Set(ref Current.LinearFilmicLighting, value);
        }
        public static bool PostProcessSsaoBloom
        {
            get => Current.PostProcessSsaoBloom;
            set => Set(ref Current.PostProcessSsaoBloom, value);
        }
        public static bool Phase3Streaming
        {
            get => Current.Phase3Streaming;
            set => Set(ref Current.Phase3Streaming, value);
        }
        public static int ShadowQualityLevel
        {
            get => Current.ShadowQualityLevel;
            set => Set(ref Current.ShadowQualityLevel, NormalizeShadowQualityLevel(value));
        }
        public static int MsaaLevel
        {
            get => Current.MsaaLevel;
            set => Set(ref Current.MsaaLevel, NormalizeMsaaLevel(value));
        }
        public static bool SkyIblReflections
        {
            get => Current.SkyIblReflections;
            set => Set(ref Current.SkyIblReflections, value);
        }
        public static bool VectorRoadsEnabled
        {
            get => Current.VectorRoadsEnabled;
            set => Set(ref Current.VectorRoadsEnabled, value);
        }
        public static bool PbrGroundTextures
        {
            get => Current.PbrGroundTextures;
            set => Set(ref Current.PbrGroundTextures, value);
        }
        public static bool StreetPropsEnabled
        {
            get => Current.StreetPropsEnabled;
            set => Set(ref Current.StreetPropsEnabled, value);
        }
        // 2 disables foliage.
        public static int FoliageMode
        {
            get => Current.FoliageMode;
            set => Set(ref Current.FoliageMode, NormalizeFoliageMode(value));
        }
        public static bool FoliageWindAndTranslucency
        {
            get => Current.FoliageWindAndTranslucency;
            set => Set(ref Current.FoliageWindAndTranslucency, value);
        }
        public static bool BuildingPolish
        {
            get => Current.BuildingPolish;
            set => Set(ref Current.BuildingPolish, value);
        }
        public static bool ArenaCollisions
        {
            get => Current.ArenaCollisions;
            set => Set(ref Current.ArenaCollisions, value);
        }

        private static ArenaMode NormalizeMode(ArenaMode value) => (ArenaMode)Mathf.Clamp((int)value, 0, 3);

        private static int NormalizeShadowQualityLevel(int value) => Mathf.Clamp(value, 0, 3);

        private static int NormalizeMsaaLevel(int value) => value >= 4 ? 4 : value >= 2 ? 2 : 0;

        private static int NormalizeFoliageMode(int value) => Mathf.Clamp(value, 0, 2);

        private static void Set<T>(ref T field, T value)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value;
            _changed = true;
            NotifyChanged();
        }

        public static void BeginBatch() => _batchDepth++;

        public static void EndBatch()
        {
            if (_batchDepth == 0) throw new InvalidOperationException("No arena batch in progress.");
            _batchDepth--;
            NotifyChanged();
        }

        private static void NotifyChanged()
        {
            if (!_changed || _batchDepth > 0) return;
            _changed = false;
            Save();
            OnChanged?.Invoke();
        }

        public static void EnsureLoaded()
        {
            if (_state != null) return;
            _state = new Snapshot();
            try
            {
                if (TryRead(PlayerPrefs.GetString(PrefsKey, ""), out var prefs))
                {
                    _state = prefs;
                    return;
                }
            }
            catch (Exception e) { Warn("read preferences", e); }
            try
            {
                string path = ConfigPath;
                if (File.Exists(path) && TryRead(File.ReadAllText(path), out var file)) _state = file;
            }
            catch (Exception e) { Warn("read file", e); }
        }

        private static bool TryRead(string json, out Snapshot state)
        {
            state = new Snapshot();
            if (string.IsNullOrWhiteSpace(json)) return false;
            json = json.Trim();
            if (json[0] != '{' || json[json.Length - 1] != '}') return false;
            try { JsonUtility.FromJsonOverwrite(json, state); }
            catch (ArgumentException) { return false; }
            state.FoliageMode = NormalizeFoliageMode(state.FoliageMode);
            state.MsaaLevel = NormalizeMsaaLevel(state.MsaaLevel);
            state.ShadowQualityLevel = NormalizeShadowQualityLevel(state.ShadowQualityLevel);
            state.Mode = NormalizeMode(state.Mode);
            return true;
        }

        public static void Save()
        {
            if (UiTourRunner.SuppressDiskWrites || _batchDepth > 0) return;
            string json = ToJson();
            try
            {
                PlayerPrefs.SetString(PrefsKey, json);
                PlayerPrefs.Save();
            }
            catch (Exception e) { Warn("save preferences", e); }
            string temp = null;
            try
            {
                string path = ConfigPath;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(temp, json);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            catch (Exception e)
            {
                Warn("save file", e);
                try { if (temp != null) File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static void Warn(string action, Exception e) =>
            Debug.LogWarning("Arena settings: could not " + action + " (" + e.GetType().Name + ").");

        public static string ToJson() => JsonUtility.ToJson(Current, true);
        public static string CaptureState() => ToJson();
        public static void RestoreState(string json)
        {
            if (!TryApplyJson(json)) throw new ArgumentException("Invalid arena snapshot.", nameof(json));
        }

        public static bool TryApplyJson(string json)
        {
            if (!TryRead(json, out var state)) return false;
            Apply(state);
            return true;
        }

        public static void ResetDefaults() => Apply(new Snapshot());

        private static void Apply(Snapshot state)
        {
            BeginBatch();
            try
            {
                Mode = state.Mode;
                LinearFilmicLighting = state.LinearFilmicLighting;
                PostProcessSsaoBloom = state.PostProcessSsaoBloom;
                Phase3Streaming = state.Phase3Streaming;
                ShadowQualityLevel = state.ShadowQualityLevel;
                MsaaLevel = state.MsaaLevel;
                SkyIblReflections = state.SkyIblReflections;
                VectorRoadsEnabled = state.VectorRoadsEnabled;
                PbrGroundTextures = state.PbrGroundTextures;
                StreetPropsEnabled = state.StreetPropsEnabled;
                FoliageMode = state.FoliageMode;
                FoliageWindAndTranslucency = state.FoliageWindAndTranslucency;
                BuildingPolish = state.BuildingPolish;
                ArenaCollisions = state.ArenaCollisions;
            }
            finally { EndBatch(); }
        }

        public static GreeneryMode ToGreeneryMode(ArenaMode mode) => mode switch
        {
            ArenaMode.Greenery => GreeneryMode.ClipExG,
            ArenaMode.ArenaModular => GreeneryMode.ArenaModular,
            ArenaMode.ArenaHybrid => GreeneryMode.ArenaHybrid,
            _ => GreeneryMode.Original
        };

        public static ArenaMode FromGreeneryMode(GreeneryMode mode) => mode switch
        {
            GreeneryMode.ArenaModular => ArenaMode.ArenaModular,
            GreeneryMode.ArenaHybrid => ArenaMode.ArenaHybrid,
            GreeneryMode.Original => ArenaMode.Off,
            _ => ArenaMode.Greenery
        };
    }
}
