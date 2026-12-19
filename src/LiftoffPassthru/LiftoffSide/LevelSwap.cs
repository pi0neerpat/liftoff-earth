using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LiftoffPassthru
{
    /// <summary>Key/value settings sent by the host.</summary>
    internal sealed class Settings
    {
        private readonly Dictionary<string, string> _values = new Dictionary<string, string>();
        public int Version { get; private set; }

        public void Read(BinaryReader r)
        {
            int n = r.ReadInt32();
            bool changed = false;
            for (int i = 0; i < n; i++)
            {
                string k = r.ReadString(), v = r.ReadString();
                if (_values.TryGetValue(k, out var old) && old == v) continue;
                _values[k] = v; changed = true;
            }
            if (changed) Version++;
        }

        public void Set(string key, string value)
        {
            if (_values.TryGetValue(key, out var old) && old == value) return;
            _values[key] = value;
            Version++;
        }

        public string Str(string key, string def) => _values.TryGetValue(key, out var v) ? v : def;
        public float Float(string key, float def) =>
            _values.TryGetValue(key, out var v) && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : def;
        public bool Bool(string key, bool def) => _values.TryGetValue(key, out var v) ? v == "1" || v == "true" : def;
    }

    /// <summary>
    /// Takes Liftoff's own level out of the way while linked, and puts it back exactly on unlink: colliders, renderers,
    /// terrains and level audio are switched off (components only, so the game's scripts keep their references), spawn
    /// points move to the launch pad. Also owns the Liftoff-window extras (view culling, frame-rate cap, gravity).
    /// </summary>
    internal sealed class LevelSwap
    {
        private readonly List<Behaviour> _behaviours = new List<Behaviour>();
        private readonly List<Renderer> _renderers = new List<Renderer>();
        private readonly HashSet<Collider> _colliders = new HashSet<Collider>();
        private readonly List<AudioSource> _audio = new List<AudioSource>();
        private readonly List<GameObject> _levelRoots = new List<GameObject>();
        private readonly List<(Transform t, Vector3 p, Quaternion r)> _spawns = new List<(Transform, Vector3, Quaternion)>();
        private readonly Dictionary<Camera, int> _cullMasks = new Dictionary<Camera, int>();
        private int _targetFps, _vSync;
        private Vector3 _gravity;
        public Vector3 PadL;
        public int Hidden;

        // Subtrees that must keep working while linked: the drone, the cameras and the spawn points themselves.
        private readonly List<Transform> _protect = new List<Transform>();

        private bool Protected(Component c)
        {
            var t = c.transform;
            foreach (var p in _protect) if (p && t.IsChildOf(p)) return true;
            return false;
        }

        /// <summary>
        /// Switches off colliders that appeared or stayed on since Hide: a root that holds a camera or spawn point is kept
        /// whole by Hide, so level colliders in it (boundary walls) would still be solid. Returns how many were switched off.
        /// </summary>
        public int SweepColliders(Rigidbody drone)
        {
            _protect.RemoveAll(t => !t);
            if (drone && !_protect.Contains(drone.transform.root)) _protect.Add(drone.transform.root);
            int n = 0;
            for (int s = 0; s < SceneManager.sceneCount; s++)
            {
                var scene = SceneManager.GetSceneAt(s);
                if (!scene.isLoaded) continue;
                foreach (var go in scene.GetRootGameObjects())
                {
                    if (go.name.StartsWith("LiftoffPassthru")) continue;
                    foreach (var c in go.GetComponentsInChildren<Collider>(false))
                        if (c.enabled && !Protected(c)) { c.enabled = false; _colliders.Add(c); n++; }
                }
            }
            foreach (var c in Object.FindObjectsOfType<Collider>())
                if (c.enabled && !c.transform.root.name.StartsWith("LiftoffPassthru") && !Protected(c))
                { c.enabled = false; _colliders.Add(c); n++; }
            return n;
        }

        public void Hide(Rigidbody drone, DroneSpawnPoint[] spawns)
        {
            var keep = new HashSet<Transform>();
            if (drone) keep.Add(drone.transform.root);
            foreach (var c in Camera.allCameras) keep.Add(c.transform.root);
            foreach (var sp in spawns) keep.Add(sp.transform.root);
            if (drone) _protect.Add(drone.transform.root);
            foreach (var c in Camera.allCameras) _protect.Add(c.transform);
            foreach (var sp in spawns) _protect.Add(sp.transform);

            for (int s = 0; s < SceneManager.sceneCount; s++)
            {
                var scene = SceneManager.GetSceneAt(s);
                if (!scene.isLoaded) continue;
                foreach (var go in scene.GetRootGameObjects())
                {
                    if (go.name.StartsWith("LiftoffPassthru")) continue;
                    if (keep.Contains(go.transform))
                    {
                        // Kept whole (renderers, terrain, scripts), except its level colliders: those would still be solid.
                        if (drone && go.transform == drone.transform.root) continue;
                        foreach (var c in go.GetComponentsInChildren<Collider>(true))
                            if (c.enabled && !Protected(c)) { c.enabled = false; _colliders.Add(c); }
                        continue;
                    }
                    _levelRoots.Add(go);
                    foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                        if (r.enabled) { r.enabled = false; _renderers.Add(r); }
                    foreach (var c in go.GetComponentsInChildren<Collider>(true))
                        if (c.enabled) { c.enabled = false; _colliders.Add(c); }
                    foreach (var t in go.GetComponentsInChildren<Terrain>(true))
                        if (t.enabled) { t.enabled = false; _behaviours.Add(t); }
                }
            }
            SweepColliders(drone);
            Hidden = _renderers.Count + _colliders.Count + _behaviours.Count;

            PadL = spawns.Length > 0 ? spawns[0].transform.position : Vector3.zero;
            foreach (var sp in spawns) _spawns.Add((sp.transform, sp.transform.position, sp.transform.rotation));
            _targetFps = Application.targetFrameRate;
            _vSync = QualitySettings.vSyncCount;
            _gravity = Physics.gravity;
        }

        /// <summary>Every spawn point onto the pad (Liftoff's own reset then lands on the host's ground too).</summary>
        public void PlaceSpawns(Vector3 padL, Quaternion rot)
        {
            foreach (var (t, _, _) in _spawns)
                if (t) t.SetPositionAndRotation(padL, rot);
        }

        public void ApplySettings(Settings s)
        {
            // Liftoff runs unseen behind the viewer: no vsync, so input and the 100 Hz physics aren't held to the monitor rate.
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = Mathf.RoundToInt(s.Float("LiftoffMaxFps", 240f));
            Physics.gravity = _gravity * s.Float("GravityScale", 1f);
            MuteLevelAudio(s.Bool("MuteLiftoffLevelAudio", true));
        }

        private static readonly string[] DroneSounds = { "drone", "motor", "prop", "esc", "music", "ui" };

        private void MuteLevelAudio(bool mute)
        {
            if (!mute)
            {
                foreach (var a in _audio) if (a) a.mute = false;
                _audio.Clear();
                return;
            }
            if (_audio.Count > 0) return;
            var names = new List<string>();
            foreach (var root in _levelRoots)
            {
                if (!root) continue;
                foreach (var a in root.GetComponentsInChildren<AudioSource>(true))
                {
                    string n = (a.name + " " + (a.clip ? a.clip.name : "")).ToLowerInvariant();
                    bool droneSound = false;
                    foreach (var k in DroneSounds) if (n.Contains(k)) { droneSound = true; break; }
                    if (droneSound || a.mute) continue;
                    a.mute = true; _audio.Add(a);
                    if (names.Count < 40) names.Add(a.name + (a.clip ? "/" + a.clip.name : ""));
                }
            }
            LPlugin.Log.LogInfo($"Muted {_audio.Count} Liftoff level sounds: {string.Join(", ", names)}");
        }

        /// <summary>While the goggles are on nobody looks at Liftoff's window: its cameras draw nothing (saves the GPU).</summary>
        public void SetViewHidden(bool hidden)
        {
            if (hidden)
            {
                foreach (var c in Camera.allCameras)
                    if (!_cullMasks.ContainsKey(c)) { _cullMasks[c] = c.cullingMask; c.cullingMask = 0; }
            }
            else
            {
                foreach (var kv in _cullMasks) if (kv.Key) kv.Key.cullingMask = kv.Value;
                _cullMasks.Clear();
            }
        }

        /// <summary>The culling mask the camera had before we blanked it.</summary>
        public int RealMask(Camera c) => c && _cullMasks.TryGetValue(c, out int m) ? m : c ? c.cullingMask : ~0;

        public void Restore()
        {
            SetViewHidden(false);
            MuteLevelAudio(false);
            foreach (var r in _renderers) if (r) r.enabled = true;
            foreach (var c in _colliders) if (c) c.enabled = true;
            foreach (var b in _behaviours) if (b) b.enabled = true;
            foreach (var (t, p, r) in _spawns) if (t) t.SetPositionAndRotation(p, r);
            _renderers.Clear(); _colliders.Clear(); _behaviours.Clear(); _spawns.Clear(); _levelRoots.Clear(); _protect.Clear();
            Application.targetFrameRate = _targetFps;
            QualitySettings.vSyncCount = _vSync;
            if (_gravity != Vector3.zero) Physics.gravity = _gravity;
        }
    }
}
