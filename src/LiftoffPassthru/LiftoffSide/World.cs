using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LiftoffPassthru
{
    /// <summary>
    /// The host's world around the drone, rebuilt in Liftoff (CONTRACT §3 Tile/Objects/MeshBlob):
    /// - ground tiles become real Terrains carrying a copy of the level's DroneTerrainCollider, so ground hits, sounds
    ///   and damage are Liftoff's own;
    /// - host colliders become colliders with a DroneObjectCollider and a Liftoff DroneCollisionMaterial picked by
    ///   category (tree, rock, wood, ...), cloned so the crash-damage setting can scale it.
    /// Everything lives under one root in Liftoff space: L = V + Offset.
    /// </summary>
    internal sealed class World
    {
        private const string RootName = "LiftoffPassthru_HostWorld";
        private readonly GameObject _root;
        public Vector3 Offset;               // L - V

        // Templates captured from the level before it is hidden
        private readonly int _groundLayer, _objectLayer;
        private readonly string _groundTag;
        private readonly PhysicMaterial _groundPhysics;
        private readonly DroneTerrainCollider _terrainTemplate;
        private readonly TerrainLayer _groundLayerTex;
        private static readonly float[,,] FullAlpha = MakeAlpha();
        private readonly DroneCollisionMaterial[] _allMaterials;
        private readonly DroneCollisionMaterial[] _byCategory = new DroneCollisionMaterial[Wire.CategoryCount];
        private float _damageScale = -1f;
        private string _materialKey = "";

        private sealed class Tile { public GameObject Go; public uint Hash; public bool Exact; public float LastSeen, Size; }
        private readonly Dictionary<long, Tile> _tiles = new Dictionary<long, Tile>();

        private sealed class Obj
        {
            public GameObject Go; public Collider Col; public Rigidbody Body; public DroneObjectCollider Drone;
            public byte Shape, Category; public uint MeshKey; public Vector3 PosV; public float LastSeen;
            public uint Frame;
            public Obj Previous;
            public float ReplaceBy, RetireBy;
        }
        private readonly Dictionary<int, Obj> _objs = new Dictionary<int, Obj>();
        private readonly Dictionary<uint, List<Obj>> _waitingByMesh = new Dictionary<uint, List<Obj>>();
        private readonly HashSet<uint> _missingMeshes = new HashSet<uint>();
        private readonly Dictionary<uint, Mesh> _convexMeshes = new Dictionary<uint, Mesh>();
        private readonly Dictionary<uint, Mesh> _meshes = new Dictionary<uint, Mesh>();
        private readonly Dictionary<uint, byte[]> _partialMeshes = new Dictionary<uint, byte[]>();
        private readonly Dictionary<uint, Dictionary<int, int>> _partialParts = new Dictionary<uint, Dictionary<int, int>>();

        // Big collider meshes are baked (cooked) on a worker thread so the main thread does not hitch when a dense tile arrives;
        // the colliders get their mesh once the bake is done. Physics.BakeMesh is documented thread-safe.
        private const int AsyncBakeTriangles = 256;
        private readonly Dictionary<(uint key, bool convex), System.Threading.Tasks.Task> _baking =
            new Dictionary<(uint key, bool convex), System.Threading.Tasks.Task>();
        private readonly Queue<(uint key, bool convex)> _bakeQueue = new Queue<(uint key, bool convex)>();
        private readonly HashSet<uint> _largeMeshes = new HashSet<uint>();

        // Objects frames arrive in parts; removal waits for a whole frame.
        private uint _frame;
        private int _frameParts;
        private readonly HashSet<int> _frameSeen = new HashSet<int>();
        private const float StaleObjectAge = 2.5f, PendingRetireGrace = 2f, ReplacementGrace = 3f;
        private float _nextStaleSweep, _nextReplacement = float.PositiveInfinity, _nextRetire = float.PositiveInfinity;
        private readonly List<int> _dropObjects = new List<int>();
        private readonly List<uint> _dropMeshes = new List<uint>();
        private readonly HashSet<uint> _liveMeshKeys = new HashSet<uint>();
        private readonly List<long> _dropTiles = new List<long>();

        public int TileCount => _tiles.Count;
        public int ObjectCount => _objs.Count;
        public int MeshCount => _meshes.Count;
        public IReadOnlyCollection<uint> MissingMeshes => _missingMeshes;
        public bool HasTileAt(Vector3 v) => _tiles.ContainsKey(TileKey(Mathf.FloorToInt(v.x / 32f), Mathf.FloorToInt(v.z / 32f)));

        public World(Scene scene)
        {
            _root = new GameObject(RootName);
            SceneManager.MoveGameObjectToScene(_root, scene);

            var terrain = Terrain.activeTerrains.Where(t => t.transform.root.name != RootName)
                .OrderByDescending(t => t.GetComponent<DroneTerrainCollider>() != null).FirstOrDefault();
            _terrainTemplate = terrain ? terrain.GetComponent<DroneTerrainCollider>() : null;
            _groundLayer = terrain ? terrain.gameObject.layer : 0;
            _groundTag = terrain ? terrain.gameObject.tag : "Untagged";
            var tc = terrain ? terrain.GetComponent<TerrainCollider>() : null;
            _groundPhysics = tc ? tc.sharedMaterial : null;
            var layers = terrain ? terrain.terrainData.terrainLayers : null;
            _groundLayerTex = layers != null && layers.Length > 0 ? layers[0] : new TerrainLayer();
            var objTemplate = Object.FindObjectsOfType<DroneObjectCollider>()
                .FirstOrDefault(o => o.transform.root.name != RootName && o.GetComponent<Collider>());
            _objectLayer = objTemplate ? objTemplate.gameObject.layer : _groundLayer;
            _allMaterials = Resources.FindObjectsOfTypeAll<DroneCollisionMaterial>()
                .Where(m => m && m.hideFlags != HideFlags.HideAndDontSave)
                .GroupBy(m => m.name).Select(group => group.First()).OrderBy(m => m.name).ToArray();
            LPlugin.Log.LogInfo($"World templates: terrain '{(terrain ? terrain.name : "none")}' layer {LayerMask.LayerToName(_groundLayer)} " +
                                $"droneTerrainCollider={(_terrainTemplate != null)}; objects layer {LayerMask.LayerToName(_objectLayer)}; " +
                                $"collision materials: {string.Join(", ", _allMaterials.Select(m => $"{m.name}(hard {m.hardCollImmediateDamage:0.##}, soft {m.softCollDamagePerSecond:0.##}/s, block {m.signalBlock:0.##})"))}");
        }

        private static float[,,] MakeAlpha()
        {
            var a = new float[16, 16, 1];
            for (int i = 0; i < 16; i++) for (int j = 0; j < 16; j++) a[i, j, 0] = 1f;
            return a;
        }

        public void Dispose()
        {
            if (_root)
            {
                _root.SetActive(false);
                Object.Destroy(_root);
            }
            // A bake must not outlive its mesh.
            foreach (var t in _baking.Values) { try { t?.Wait(3000); } catch { } }
            _baking.Clear();
            _bakeQueue.Clear();
            _waitingByMesh.Clear();
            _missingMeshes.Clear();
            foreach (var m in _meshes.Values) if (m) Object.Destroy(m);
            foreach (var m in _convexMeshes.Values) if (m) Object.Destroy(m);
            foreach (var m in _byCategory) if (m) Object.Destroy(m);
        }

        // ---------- collision materials ----------

        private static readonly string[][] Keywords =
        {
            new[] { "default", "concrete", "plastic", "ground" },          // other
            new[] { "tree", "bark", "wood", "leaf", "foliage" },            // tree
            new[] { "rock", "stone", "cliff", "concrete" },                 // rock
            new[] { "wood", "plank", "tree" },                              // wood
            new[] { "stone", "brick", "concrete", "rock" },                 // stone
            new[] { "metal", "steel", "iron" },                             // metal
            new[] { "flesh", "soft", "cloth", "grass", "default" },         // creature
            new[] { "wood", "metal", "plastic" },                           // vehicle
        };

        /// <summary>Re-picks (and re-clones) the material per category when the settings changed.</summary>
        public void ApplyMaterialSettings(Settings s)
        {
            float scale = s.Float("CrashDamage", 1f);
            string key = string.Join("|", Enumerable.Range(0, Wire.CategoryCount).Select(i => s.Str("Mat." + Wire.CategoryNames[i], "auto")));
            if (Mathf.Approximately(scale, _damageScale) && key == _materialKey) return;
            _damageScale = scale; _materialKey = key;
            for (int c = 0; c < Wire.CategoryCount; c++)
            {
                if (_byCategory[c]) Object.Destroy(_byCategory[c]);
                _byCategory[c] = null;
                var src = Pick(s.Str("Mat." + Wire.CategoryNames[c], "auto"), Keywords[c]);
                if (!src) continue;
                var clone = Object.Instantiate(src);
                clone.name = src.name;
                // Resources can still see a runtime copy until Unity processes its deferred destruction.
                clone.hideFlags = HideFlags.HideAndDontSave;
                clone.hardCollImmediateDamage = src.hardCollImmediateDamage * scale;
                clone.softCollDamagePerSecond = src.softCollDamagePerSecond * scale;
                _byCategory[c] = clone;
            }
            LPlugin.Log.LogInfo("Collision materials: " + string.Join(", ",
                Enumerable.Range(0, Wire.CategoryCount).Select(i => Wire.CategoryNames[i] + "=" + (_byCategory[i] ? _byCategory[i].name : "none"))) + $" (damage x{scale:0.##})");
            foreach (var o in _objs.Values) if (o.Drone) o.Drone.collisionMaterial = _byCategory[o.Category];
        }

        private DroneCollisionMaterial Pick(string wanted, string[] keywords)
        {
            if (_allMaterials.Length == 0) return null;
            if (!string.IsNullOrEmpty(wanted) && wanted != "auto")
            {
                var exact = _allMaterials.FirstOrDefault(m => m.name.ToLowerInvariant().Contains(wanted.ToLowerInvariant()));
                if (exact) return exact;
            }
            foreach (var k in keywords)
            {
                var m = _allMaterials.FirstOrDefault(x => x.name.ToLowerInvariant().Contains(k));
                if (m) return m;
            }
            return _allMaterials[0];
        }

        // ---------- ground tiles ----------

        private static long TileKey(int tx, int tz) => ((long)tx << 32) ^ (uint)tz;

        public void SetTile(BinaryReader r)
        {
            int tx = r.ReadInt32(), tz = r.ReadInt32();
            float size = r.ReadSingle();
            int n = r.ReadInt32();
            bool exact = r.ReadByte() != 0;
            r.ReadSingle(); // water level (already folded into the heights by the host)
            if (n < 2 || n > 129) return;
            var h = new float[n * n];
            float min = float.MaxValue, max = float.MinValue;
            for (int i = 0; i < h.Length; i++)
            {
                h[i] = r.ReadSingle();
                if (float.IsNaN(h[i])) continue;
                min = Mathf.Min(min, h[i]); max = Mathf.Max(max, h[i]);
            }
            if (min > max) return;
            uint hash = 2166136261;
            foreach (float f in h) hash = (hash ^ (uint)f.GetHashCode()) * 16777619;

            long key = TileKey(tx, tz);
            float now = Time.unscaledTime;
            if (_tiles.TryGetValue(key, out var old))
            {
                if (old.Hash == hash && old.Size == size) { old.Exact = exact; old.LastSeen = now; return; }
                Object.Destroy(old.Go);
            }

            float span = Mathf.Max(max - min, 0.01f);
            var heights = new float[n, n];
            for (int z = 0; z < n; z++)
                for (int x = 0; x < n; x++)
                {
                    float v = h[z * n + x];
                    heights[z, x] = float.IsNaN(v) ? 0f : (v - min) / span;
                }
            var td = new TerrainData { heightmapResolution = n };
            td.size = new Vector3(size, span, size);
            td.SetHeights(0, 0, heights);
            // One splat layer everywhere, as on the level's own terrain: DroneTerrainCollider looks surfaces up by splat.
            td.terrainLayers = new[] { _groundLayerTex };
            td.alphamapResolution = 16;
            td.SetAlphamaps(0, 0, FullAlpha);

            var go = new GameObject($"HostTile_{tx}_{tz}") { layer = _groundLayer, tag = _groundTag };
            go.SetActive(false);
            go.transform.SetParent(_root.transform, false);
            go.transform.position = new Vector3(tx * size, min, tz * size) + Offset;
            var terrain = go.AddComponent<Terrain>();
            terrain.terrainData = td;
            terrain.drawHeightmap = false;          // nobody looks at Liftoff's window while linked
            terrain.drawTreesAndFoliage = false;
            var col = go.AddComponent<TerrainCollider>();
            col.terrainData = td;
            if (_groundPhysics) col.sharedMaterial = _groundPhysics;
            if (_terrainTemplate)
            {
                var dc = go.AddComponent<DroneTerrainCollider>();
                dc.generateDetailedTreeColliders = false;
                dc.groundCollisionData = _terrainTemplate.groundCollisionData;
            }
            go.SetActive(true);
            _tiles[key] = new Tile { Go = go, Hash = hash, Exact = exact, LastSeen = now, Size = size };
        }

        /// <summary>Drops stale or distant legacy height tiles.</summary>
        public void TrimTiles(Vector3 droneV, float keepRadius)
        {
            if (_tiles.Count == 0) return;
            float now = Time.unscaledTime;
            _dropTiles.Clear();
            foreach (var kv in _tiles)
            {
                var tile = kv.Value;
                var c = tile.Go.transform.position - Offset;
                float dx = c.x + tile.Size * 0.5f - droneV.x, dz = c.z + tile.Size * 0.5f - droneV.z;
                if (now - tile.LastSeen > 15f || dx * dx + dz * dz > keepRadius * keepRadius) _dropTiles.Add(kv.Key);
            }
            foreach (var key in _dropTiles)
            {
                var go = _tiles[key].Go;
                go.SetActive(false);
                Object.Destroy(go);
                _tiles.Remove(key);
            }
        }

        // ---------- objects ----------

        public void SetObjects(BinaryReader r)
        {
            uint frame = r.ReadUInt32();
            int part = r.ReadInt32(), parts = r.ReadInt32();
            r.ReadD3(); // frame center
            r.ReadSingle(); // frame radius
            int n = r.ReadInt32();
            if (parts <= 0 || part < 0 || part >= parts || n < 0) return;
            if (_frameParts != 0 && (int)(frame - _frame) < 0) return; // reject delayed UDP frames, including across uint wrap
            if (_frameParts == 0 || frame != _frame)
            {
                _frame = frame; _frameParts = parts; _frameSeen.Clear();
            }
            else if (_frameParts != parts || _frameSeen.Contains(part)) return;   // inconsistent or duplicate part
            float now = Time.unscaledTime;
            for (int i = 0; i < n; i++) ReadObject(r, frame, now);
            // Only a fully read part counts toward a complete frame. The time-based sweep also works with missing parts.
            _frameSeen.Add(part);

            if (_frameSeen.Count == _frameParts || now >= _nextStaleSweep) RemoveUnlisted(now);
        }

        private void ReadObject(BinaryReader r, uint frame, float now)
        {
            int id = r.ReadInt32();
            byte shape = r.ReadByte(), cat = r.ReadByte(), flags = r.ReadByte();
            var posV = r.ReadD3();
            var rot = r.ReadQ();
            var scale = r.ReadV3();
            var center = r.ReadV3();
            var size = r.ReadV3();
            uint meshKey = r.ReadUInt32();
            if (cat >= Wire.CategoryCount) cat = 0;
            bool dynamic = (flags & Wire.ObjDynamic) != 0;

            bool convex = (flags & Wire.ObjConvex) != 0 || dynamic;
            Obj previous = null;
            float replaceBy = now + ReplacementGrace;
            if (_objs.TryGetValue(id, out var o) &&
                (o.Shape != shape || o.MeshKey != meshKey || o.Category != cat || (o.Body != null) != dynamic ||
                 (o.Col is MeshCollider oldCollider && oldCollider.convex != convex)))
            {
                if (shape == Wire.ShapeMesh && o.Shape == Wire.ShapeMesh)
                {
                    if (o.Previous != null)
                    {
                        previous = o.Previous;
                        replaceBy = o.ReplaceBy;
                        o.Previous = null;
                    }
                    else if (o.Col is MeshCollider mc && mc.sharedMesh && o.MeshKey != meshKey)
                        previous = o;
                }
                if (previous != o) DestroyObject(o);
                _objs.Remove(id);
                o = null;
            }
            bool created = o == null;
            if (created)
            {
                var go = new GameObject("HostObj_" + id) { layer = _objectLayer };
                go.SetActive(false);
                go.transform.SetParent(_root.transform, false);
                o = new Obj { Go = go, Shape = shape, Category = cat, MeshKey = meshKey };
                if (previous != null)
                {
                    o.Previous = previous;
                    o.ReplaceBy = replaceBy;
                    _nextReplacement = Mathf.Min(_nextReplacement, replaceBy);
                }
                switch (shape)
                {
                    case Wire.ShapeBox: o.Col = go.AddComponent<BoxCollider>(); break;
                    case Wire.ShapeSphere: o.Col = go.AddComponent<SphereCollider>(); break;
                    case Wire.ShapeCapsule: o.Col = go.AddComponent<CapsuleCollider>(); break;
                    default:
                        var mc = go.AddComponent<MeshCollider>();
                        mc.convex = convex;
                        o.Col = mc;
                        bool received = _meshes.TryGetValue(meshKey, out var mesh);
                        if ((!received || !TryAssignMesh(o, mesh)) && shape == Wire.ShapeMesh && meshKey != 0)
                        {
                            if (!_waitingByMesh.TryGetValue(meshKey, out var waiting))
                                _waitingByMesh[meshKey] = waiting = new List<Obj>();
                            waiting.Add(o);
                            if (!received) _missingMeshes.Add(meshKey);
                        }
                        break;
                }
                if (dynamic)
                {
                    o.Body = go.AddComponent<Rigidbody>();
                    o.Body.isKinematic = true;
                    o.Body.interpolation = RigidbodyInterpolation.Interpolate;
                }
                o.Drone = go.AddComponent<DroneObjectCollider>();
                o.Drone.collisionMaterial = _byCategory[cat];
                if (_byCategory[cat] && _byCategory[cat].physicsMaterial) o.Col.sharedMaterial = _byCategory[cat].physicsMaterial;
                _objs[id] = o;
                Place(o, posV, rot, scale, true);
            }
            else if ((posV - o.PosV).sqrMagnitude > 1e-6f || o.Go.transform.rotation != rot || (o.Go.transform.localScale - scale).sqrMagnitude > 1e-8f)
            {
                Place(o, posV, rot, scale, false);
            }
            switch (o.Col)
            {
                case BoxCollider b: b.center = center; b.size = size; break;
                case SphereCollider s: s.center = center; s.radius = size.x; break;
                case CapsuleCollider c: c.center = center; c.radius = size.x; c.height = size.y; c.direction = (int)size.z; break;
            }
            if (created) o.Go.SetActive(true);
            o.RetireBy = 0f;
            o.PosV = posV;
            o.LastSeen = now;
            o.Frame = frame;
        }

        private void Place(Obj o, Vector3 posV, Quaternion rot, Vector3 scale, bool first)
        {
            var p = posV + Offset;
            if (o.Body && !first) { o.Body.MovePosition(p); o.Body.MoveRotation(rot); }
            else o.Go.transform.SetPositionAndRotation(p, rot);
            o.Go.transform.localScale = scale;
        }

        private bool HasPendingMeshObjects(float now)
        {
            foreach (var waiting in _waitingByMesh.Values)
                foreach (var o in waiting)
                    if (o.RetireBy == 0f && now - o.LastSeen < StaleObjectAge) return true;
            return false;
        }

        private void RemoveUnlisted(float now)
        {
            _nextStaleSweep = now + 1f;
            bool complete = _frameParts != 0 && _frameSeen.Count == _frameParts;
            if (complete)
                foreach (var o in _objs.Values)
                    if (o.Frame != _frame && o.RetireBy == 0f) o.RetireBy = now + PendingRetireGrace;

            bool pending = HasPendingMeshObjects(now);
            _nextRetire = _nextReplacement = float.PositiveInfinity;
            _dropObjects.Clear();
            _liveMeshKeys.Clear();
            foreach (var kv in _objs)
            {
                var o = kv.Value;
                if (o.RetireBy != 0f ?
                    o.Shape != Wire.ShapeMesh || !pending || now >= o.RetireBy :
                    now - o.LastSeen >= StaleObjectAge)
                {
                    _dropObjects.Add(kv.Key);
                    continue;
                }
                if (o.RetireBy != 0f) _nextRetire = Mathf.Min(_nextRetire, o.RetireBy);
                else _nextStaleSweep = Mathf.Min(_nextStaleSweep, o.LastSeen + StaleObjectAge);
                if (o.Shape == Wire.ShapeMesh) _liveMeshKeys.Add(o.MeshKey);
                if (o.Previous == null) continue;
                if (now >= o.ReplaceBy) RetirePrevious(o);
                else
                {
                    _nextReplacement = Mathf.Min(_nextReplacement, o.ReplaceBy);
                    _liveMeshKeys.Add(o.Previous.MeshKey);
                }
            }
            foreach (int id in _dropObjects) { DestroyObject(_objs[id]); _objs.Remove(id); }
            _dropMeshes.Clear();
            foreach (uint key in _partialMeshes.Keys)
                if (!_liveMeshKeys.Contains(key)) _dropMeshes.Add(key);
            foreach (uint key in _dropMeshes) { _partialMeshes.Remove(key); _partialParts.Remove(key); }
            _dropMeshes.Clear();
            foreach (uint key in _meshes.Keys)
            {
                if (_liveMeshKeys.Contains(key)) continue;
                if ((_baking.TryGetValue((key, false), out var solid) && solid != null) ||
                    (_baking.TryGetValue((key, true), out var convex) && convex != null)) continue;
                _dropMeshes.Add(key);
            }
            foreach (uint key in _dropMeshes)
            {
                Object.Destroy(_meshes[key]);
                _meshes.Remove(key);
                if (_convexMeshes.TryGetValue(key, out var mesh)) Object.Destroy(mesh);
                _convexMeshes.Remove(key);
                _largeMeshes.Remove(key);
                _baking.Remove((key, false));
                _baking.Remove((key, true));
            }
        }

        private void RetirePrevious(Obj o)
        {
            if (o.Previous == null) return;
            DestroyObject(o.Previous);
            o.Previous = null;
        }

        private void DestroyObject(Obj o)
        {
            RetirePrevious(o);
            if (o.Shape == Wire.ShapeMesh && _waitingByMesh.TryGetValue(o.MeshKey, out var waiting))
            {
                waiting.Remove(o);
                if (waiting.Count == 0)
                {
                    _waitingByMesh.Remove(o.MeshKey);
                    _missingMeshes.Remove(o.MeshKey);
                }
            }
            if (o.Col) o.Col.enabled = false;
            if (o.Go) o.Go.SetActive(false);
            Object.Destroy(o.Go);
        }

        // ---------- meshes for MeshColliders ----------

        public void SetMeshBlob(BinaryReader r)
        {
            uint key = r.ReadUInt32();
            int total = r.ReadInt32(), offset = r.ReadInt32();
            int len = (int)(r.BaseStream.Length - r.BaseStream.Position);
            if (_meshes.ContainsKey(key) || total <= 0 || total > 64 << 20 || offset < 0 || offset + len > total) return;
            if (!_partialMeshes.TryGetValue(key, out var buf) || buf.Length != total)
            {
                buf = new byte[total];
                _partialMeshes[key] = buf;
                _partialParts[key] = new Dictionary<int, int>();
            }
            r.Read(buf, offset, len);
            var parts = _partialParts[key];
            parts[offset] = len;              // a resent chunk counts once
            int have = 0;
            foreach (int l in parts.Values) have += l;
            if (have < total) return;
            _partialMeshes.Remove(key); _partialParts.Remove(key);

            var br = new BinaryReader(new MemoryStream(buf));
            int vc = br.ReadInt32();
            var verts = new Vector3[vc];
            for (int i = 0; i < vc; i++) verts[i] = br.ReadV3();
            int ic = br.ReadInt32();
            var tris = new int[ic];
            for (int i = 0; i < ic; i++) tris[i] = br.ReadInt32();
            var mesh = new Mesh { name = "HostMesh_" + key.ToString("X8") };
            if (vc > 65535) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.vertices = verts;
            mesh.triangles = tris;
            mesh.RecalculateBounds();
            _meshes[key] = mesh;
            _missingMeshes.Remove(key);
            if (ic / 3 >= AsyncBakeTriangles) _largeMeshes.Add(key);
            AssignMesh(key, mesh);
        }

        // Convex and non-convex cooking require separate mesh instances when a key is used both ways.
        private bool TryAssignMesh(Obj o, Mesh mesh)
        {
            if (!(o.Col is MeshCollider mc) || !mc) return false;
            if (_largeMeshes.Contains(o.MeshKey))
            {
                var variant = (o.MeshKey, mc.convex);
                if (mc.convex)
                {
                    if (!_convexMeshes.TryGetValue(o.MeshKey, out var convexMesh))
                    {
                        // Wait until the source is idle before cloning it for the other cooking mode.
                        if (_baking.TryGetValue((o.MeshKey, false), out var solidTask) && solidTask != null) return false;
                        _convexMeshes[o.MeshKey] = convexMesh = Object.Instantiate(mesh);
                    }
                    mesh = convexMesh;
                }
                if (!_baking.TryGetValue(variant, out var task))
                {
                    int id = mesh.GetInstanceID();
                    bool convex = mc.convex;
                    _baking[variant] = System.Threading.Tasks.Task.Run(() => Physics.BakeMesh(id, convex));
                    _bakeQueue.Enqueue(variant);
                    return false;
                }
                if (task != null) return false;
            }
            mc.sharedMesh = mesh;
            RetirePrevious(o);
            return true;
        }

        /// <summary>Hands ready mesh variants to waiting colliders.</summary>
        private void AssignMesh(uint key, Mesh mesh)
        {
            if (!_waitingByMesh.TryGetValue(key, out var waiting)) return;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            int assigned = 0;
            for (int i = waiting.Count - 1; i >= 0; i--)
            {
                if (!TryAssignMesh(waiting[i], mesh)) continue;
                waiting.RemoveAt(i);
                assigned++;
            }
            if (waiting.Count == 0) _waitingByMesh.Remove(key);
            double elapsed = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (elapsed >= 20)
                LPlugin.Log.LogWarning($"Mesh {key:X8}: {mesh.triangles.Length / 3} triangles cooked on the main thread in {elapsed:0} ms for {assigned} collider(s)");
        }

        /// <summary>Hands finished bakes to their colliders, checking the frame budget between variants.</summary>
        public void PumpBakes()
        {
            double started = Wire.Now();
            int completed = 0;
            for (int remaining = _bakeQueue.Count; remaining > 0 && completed < 3 && Wire.Now() - started < 0.002; remaining--)
            {
                var variant = _bakeQueue.Dequeue();
                var task = _baking[variant];
                if (!task.IsCompleted)
                {
                    _bakeQueue.Enqueue(variant);
                    continue;
                }
                _baking[variant] = null;
                completed++;
                if (task.IsFaulted) LPlugin.Log.LogWarning($"Background bake of mesh {variant.key:X8} failed ({task.Exception?.GetBaseException().Message}); cooking on the main thread");
                if (_meshes.TryGetValue(variant.key, out var mesh) && mesh) AssignMesh(variant.key, mesh);
            }
            float now = Time.unscaledTime;
            if (now >= _nextStaleSweep || now >= _nextReplacement || now >= _nextRetire ||
                (_nextRetire < float.PositiveInfinity && !HasPendingMeshObjects(now)))
                RemoveUnlisted(now);
        }
    }
}
