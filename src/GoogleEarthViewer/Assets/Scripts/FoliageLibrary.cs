using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using UnityEngine;
using UnityEngine.Rendering;

namespace LiftoffPassthru
{
    internal enum FoliageBiome { CoastalCalifornia = 0, Temperate = 1, Mediterranean = 2, Desert = 3, Alpine = 4, Tropical = 5 }
    internal enum FoliageLeafType { Unknown = 0, Broadleaf = 1, Needleleaf = 2, Mixed = 3, Palm = 4 }

    internal readonly struct FoliagePlantInput
    {
        public readonly Vector3 LocalPos;
        public readonly float HeightM, CrownRadiusM, ElevationM;
        public readonly uint Seed;
        public readonly bool IsTree;
        public readonly FoliageBiome Biome;
        public readonly FoliageLeafType LeafType;
        public readonly string Species;

        public FoliagePlantInput(Vector3 localPos, float heightM, float crownRadiusM, float elevationM,
            uint seed, bool isTree, FoliageBiome biome = FoliageBiome.CoastalCalifornia,
            FoliageLeafType leafType = FoliageLeafType.Unknown, string species = null)
        {
            LocalPos = localPos;
            HeightM = heightM;
            CrownRadiusM = crownRadiusM;
            ElevationM = elevationM;
            Seed = seed;
            IsTree = isTree;
            Biome = biome;
            LeafType = leafType;
            Species = species;
        }
    }

    internal sealed class FoliageLibrary : IDisposable
    {
        private const string Root = "ArenaFoliage/";
        private const float GrassCutoffM = 95f, GrassSinkStartM = 68f;
        private const int Side = 16, BatchSize = 1023;
        private static readonly int Tint = Shader.PropertyToID("_PlantTint"),
            Params = Shader.PropertyToID("_InstanceParams"), Wind = Shader.PropertyToID("_FoliageWindFlags"),
            Sun = Shader.PropertyToID("_SunDir");
        private readonly Plane[] Planes = new Plane[6];
        private readonly Dictionary<string, Model> Models = new Dictionary<string, Model>();
        private readonly List<UnityEngine.Object> Owned = new List<UnityEngine.Object>();
        private readonly Dictionary<string, Model> Fallbacks = new Dictionary<string, Model>();
        private readonly List<Batch> Batches = new List<Batch>();
        private readonly List<Material> Cutouts = new List<Material>();
        private int _msaaLevel;
        private Cell[] _plants, _grass;
        private float _regionSize;
        private Matrix4x4 _fitted;

        public bool Ready => Models.Count > 0;
        public int LoadedSpeciesCount => Models.Count;
        public int LastTreesDrawn { get; private set; }
        public int LastShrubsDrawn { get; private set; }
        public int LastGrassDrawn { get; private set; }
        public int LastDrawCalls { get; private set; }
        public int LastLod0Drawn { get; private set; }
        public int LastLod1Drawn { get; private set; }
        public int LastLod2Drawn { get; private set; }

#pragma warning disable 0649 // JsonUtility fills these fields.
        [Serializable]
        private sealed class Manifest
        {
            public int version;
            public Spec[] species;
        }

        [Serializable]
        private sealed class Spec
        {
            public string id, source, kind, label, mesh_file, bark_diff, bark_norm, leaf_diff, leaf_norm, impostor, impostor_norm;
            public int orig_tris, lod0_tris, lod1_tris, lod2_tris;
            public float height_m, crown_radius_m, root_y, alpha_cutoff;
            public bool has_bark, has_leaves;
        }
#pragma warning restore 0649

        private sealed class Model
        {
            public float Height, Radius, RootY;
            public readonly Batch[] Lods = new Batch[3];
        }

        private static void Require(bool valid, string message)
        {
            if (!valid) throw new InvalidDataException(message);
        }

        private FoliageLibrary() { }

        internal static FoliageLibrary TryCreate(out string error)
        {
            var library = new FoliageLibrary();
            error = null;
            try
            {
                library.Load();
                return library;
            }
            catch (Exception ex)
            {
                library.Dispose();
                error = ex.Message;
                Debug.LogWarning("Foliage unavailable: " + error);
                return null;
            }
        }

        private void Load()
        {
            ArenaDebugConfig.EnsureLoaded();
            _msaaLevel = ArenaDebugConfig.MsaaLevel;
            var asset = Resources.Load<TextAsset>(Root + "foliage_manifest");
            Require(asset, "Missing foliage manifest");
            var manifest = JsonUtility.FromJson<Manifest>(asset.text);
            Require(manifest != null && manifest.version == 1 && manifest.species != null, "Invalid foliage manifest");
            var source = Resources.Load<Material>(Root + "ArenaFoliageBase");
            if (!source || !source.shader || !source.shader.isSupported)
            {
                var shader = Shader.Find("Liftoff/ArenaFoliage");
                Require(shader && shader.isSupported, "Arena foliage shader unavailable");
                source = new Material(shader);
                Owned.Add(source);
            }
            Require(SystemInfo.supportsInstancing, "Foliage requires GPU instancing");
            foreach (var spec in manifest.species)
            {
                int start = Owned.Count;
                try
                {
                    Require(spec != null && !string.IsNullOrEmpty(spec.id), "Missing species ID");
                    Require(!string.IsNullOrEmpty(spec.kind) && spec.alpha_cutoff >= 0 && spec.alpha_cutoff <= 1, "Invalid species metadata");
                    var model = LoadModel(spec, source);
                    Models.Add(spec.id, model);
                    Batches.AddRange(model.Lods);
                    string kind = spec.kind == "fern" ? "shrub" : spec.kind;
                    if (!Fallbacks.ContainsKey(kind)) Fallbacks.Add(kind, model);
                }
                catch (Exception ex)
                {
                    Release(start);
                    Debug.LogWarning($"Skipping foliage species {spec?.id}: {ex.Message}");
                }
            }
            Require(Ready, "No usable foliage species");
        }

        private static Texture2D Texture(string path)
        {
            Require(!string.IsNullOrEmpty(path), "Missing texture path");
            var texture = Resources.Load<Texture2D>(Root + Path.ChangeExtension(path, null));
            Require(texture, "Missing texture " + path);
            return texture;
        }

        private Material MakeMaterial(Material source, Spec spec, int slot)
        {
            bool bark = slot == 0, impostor = slot == 2;
            var mat = new Material(source) { enableInstancing = true };
            Owned.Add(mat);
            mat.SetTexture("_MainTex", Texture(bark ? spec.bark_diff : impostor ? spec.impostor : spec.leaf_diff));
            string normal = bark ? spec.bark_norm : impostor ? spec.impostor_norm : spec.leaf_norm;
            if (!string.IsNullOrEmpty(normal)) mat.SetTexture("_BumpMap", Texture(normal));
            mat.SetFloat("_IsBark", bark ? 1 : 0);
            // Legacy AFLG v1 uses crossed cards and has no object-space normal atlas.
            mat.SetFloat("_IsImpostor", impostor && !string.IsNullOrEmpty(spec.impostor_norm) ? 1 : 0);
            mat.SetFloat("_AlphaToMask", (!bark && ArenaDebugConfig.MsaaLevel >= 4) ? 1f : 0f);
            if (!bark) Cutouts.Add(mat);
            mat.SetFloat("_Cull", bark ? 2 : 0);
            mat.SetFloat("_Cutoff", bark ? 0 : spec.alpha_cutoff * (impostor ? .9f : 1f));
            mat.SetFloat("_BumpScale", bark ? 1.35f : impostor ? 1f : .55f);
            mat.SetFloat("_Roughness", bark ? .86f : impostor ? .72f : .66f);
            return mat;
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static float ReadFloat(BinaryReader reader)
        {
            float value = reader.ReadSingle();
            Require(Finite(value), "Non-finite mesh data");
            return value;
        }

        private Model LoadModel(Spec spec, Material source)
        {
            var asset = Resources.Load<TextAsset>(Root + "Meshes/" + spec.id);
            Require(asset, "Missing mesh");
            using var reader = new BinaryReader(new MemoryStream(asset.bytes, false));
            Require(reader.ReadUInt32() == 0x474C4641 && reader.ReadUInt32() == 1, "Invalid AFLG header");
            int flags = reader.ReadInt32();
            Require(flags == (4 | (spec.has_bark ? 1 : 0) | (spec.has_leaves ? 2 : 0)), "Invalid material flags");
            var model = new Model { Height = ReadFloat(reader), Radius = ReadFloat(reader), RootY = ReadFloat(reader) };
            Require(model.Height > 0 && model.Radius > 0 && reader.ReadUInt32() == 3, "Invalid dimensions or LOD count");
            var materials = new Material[3];
            for (int i = 0; i < 3; i++)
                if ((flags & (1 << i)) != 0) materials[i] = MakeMaterial(source, spec, i);
            for (int i = 0; i < 3; i++)
                model.Lods[i] = ReadLod(reader, materials, i == 2);
            Require(reader.BaseStream.Position == reader.BaseStream.Length, "Trailing mesh data");
            return model;
        }

        private Batch ReadLod(BinaryReader file, Material[] materials, bool impostor)
        {
            int count = file.ReadInt32(), vertices = file.ReadInt32();
            int compressed = file.ReadInt32(), size = file.ReadInt32();
            Require(count > 0 && count <= 3 && vertices > 0 && size >= 52L * vertices + 12 * count &&
                size <= 64 * 1024 * 1024 && compressed > 0 && compressed <= file.BaseStream.Length - file.BaseStream.Position,
                "Invalid LOD sizes");
            var bytes = new byte[size];
            using (var stream = new DeflateStream(new MemoryStream(file.ReadBytes(compressed)), CompressionMode.Decompress))
            {
                for (int offset = 0; offset < size;)
                {
                    int read = stream.Read(bytes, offset, size - offset);
                    Require(read > 0, "Truncated LOD");
                    offset += read;
                }
                Require(stream.ReadByte() == -1, "Oversized LOD");
            }

            using var r = new BinaryReader(new MemoryStream(bytes, false));
            var positions = new Vector3[vertices];
            var normals = new Vector3[vertices];
            var tangents = new Vector4[vertices];
            var uv = new Vector2[vertices];
            var colors = new Color32[vertices];
            for (int i = 0; i < vertices; i++) positions[i] = new Vector3(ReadFloat(r), ReadFloat(r), ReadFloat(r));
            for (int i = 0; i < vertices; i++) normals[i] = new Vector3(ReadFloat(r), ReadFloat(r), ReadFloat(r));
            for (int i = 0; i < vertices; i++) tangents[i] = new Vector4(ReadFloat(r), ReadFloat(r), ReadFloat(r), ReadFloat(r));
            for (int i = 0; i < vertices; i++) uv[i] = new Vector2(ReadFloat(r), ReadFloat(r));
            for (int i = 0; i < vertices; i++) colors[i] = new Color32(r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte());

            var indices = new int[count][];
            var slots = new Material[count];
            bool wide = false;
            int used = 0;
            for (int i = 0; i < count; i++)
            {
                int slot = r.ReadByte(), type = r.ReadByte(), n = r.ReadInt32();
                Require(slot < 3 && materials[slot] && (slot == 2) == impostor && (used & (1 << slot)) == 0,
                    "Invalid material slot");
                used |= 1 << slot;
                Require(type <= 1 && n > 0 && n % 3 == 0 && n <= (size - r.BaseStream.Position) / (type == 0 ? 2 : 4),
                    "Invalid index buffer");
                slots[i] = materials[slot];
                wide |= type == 1;
                indices[i] = new int[n];
                for (int j = 0; j < n; j++)
                {
                    int index = type == 0 ? r.ReadUInt16() : r.ReadInt32();
                    Require((uint)index < vertices, "Mesh index out of range");
                    indices[i][j] = index;
                }
            }
            Require(r.BaseStream.Position == size, "Trailing LOD data");
            Require(wide || vertices <= ushort.MaxValue, "Too many vertices for 16-bit indices");
            var mesh = new Mesh();
            Owned.Add(mesh);
            mesh.indexFormat = wide ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.vertices = positions;
            mesh.normals = normals;
            mesh.tangents = tangents;
            mesh.uv = uv;
            mesh.colors32 = colors;
            mesh.subMeshCount = count;
            for (int i = 0; i < count; i++) mesh.SetTriangles(indices[i], i, false);
            // The shader rotates a square with half-width tangent.w around the stored center.
            bool billboard = impostor && materials[2].GetFloat("_IsImpostor") > .5f;
            if (billboard)
            {
                Require(vertices == 4 && tangents[0].w > 0, "Invalid impostor radius");
                mesh.bounds = new Bounds(normals[0], Vector3.one * (2 * Mathf.Sqrt(2) * tangents[0].w));
            }
            else mesh.RecalculateBounds();
            mesh.UploadMeshData(true);
            return new Batch(mesh, slots) { BillboardBounds = billboard ? mesh.bounds : (Bounds?)null };
        }

        private static bool ContainsAny(string text, params string[] words)
        {
            foreach (var word in words)
                if (text.Contains(word)) return true;
            return false;
        }

        public string SelectSpeciesId(bool isTree, FoliageBiome biome, FoliageLeafType leafType,
            string species, float heightM, float crownRadiusM, float elevationM, uint seed)
        {
            string conifer = heightM >= 16 ? "conifer_fir" : "conifer_pine";
            bool wide = crownRadiusM >= .45f * heightM;
            string broadleaf = wide || heightM >= 10 ? "broadleaf_coast" : "broadleaf_street";
            if (!string.IsNullOrEmpty(species))
            {
                string name = species.ToLowerInvariant();
                if (ContainsAny(name, "eucalyptus", "gum", "blue gum")) return "eucalyptus_coast";
                if (ContainsAny(name, "cypress", "cupressus", "hesperocyparis")) return "cypress_coast";
                if (ContainsAny(name, "fir", "abies", "spruce", "picea", "douglas")) return "conifer_fir";
                if (ContainsAny(name, "pine", "pinus", "redwood", "sequoia")) return conifer;
                if (ContainsAny(name, "oak", "quercus", "platanus", "maple", "acer", "elm", "ulmus", "ficus", "magnolia")) return broadleaf;
                if (ContainsAny(name, "fern", "polystichum")) return "fern_coast";
                if (ContainsAny(name, "agave", "yucca", "aloe", "quiver")) return "desert_quiver";
                if (ContainsAny(name, "sage", "artemisia", "chaparral", "baccharis", "rooibos")) return "shrub_arid";
                if (ContainsAny(name, "palm", "anthurium", "banana", "monstera")) return "tropical_broadleaf";
            }
            if (leafType == FoliageLeafType.Palm) return "tropical_broadleaf";
            uint pick = seed % 100;
            if (!isTree)
            {
                if (heightM <= .25f) return heightM <= .15f ? "grass_lawn" : "grass_wild";
                switch (biome)
                {
                    case FoliageBiome.Desert: return "shrub_arid";
                    case FoliageBiome.Mediterranean: if (pick < 65) return "shrub_arid"; break;
                    case FoliageBiome.Tropical: return pick < 75 ? "tropical_broadleaf" : "fern_coast";
                    case FoliageBiome.Alpine: return pick < 70 ? "shrub_coast_b" : "shrub_arid";
                    case FoliageBiome.Temperate: if (pick < 35) return "fern_coast"; break;
                    default: if (heightM < .65f && pick < 18) return "fern_coast"; break;
                }
                return heightM < .7f ? "shrub_coast_b" : "shrub_coast_a";
            }
            if (leafType == FoliageLeafType.Needleleaf) return conifer;
            if (biome == FoliageBiome.CoastalCalifornia && heightM >= 14f)
                return pick < 33 ? "eucalyptus_coast" : pick < 66 ? "cypress_coast" : "broadleaf_coast";
            if (leafType == FoliageLeafType.Broadleaf)
                return wide && heightM >= 6 && biome == FoliageBiome.CoastalCalifornia && pick < 35 ? "cypress_coast" : broadleaf;
            if (biome == FoliageBiome.Desert) return "desert_quiver";
            if (biome == FoliageBiome.Tropical) return pick < 65 ? "tropical_broadleaf" : broadleaf;
            if (heightM >= 12 && crownRadiusM < .22f * heightM) return conifer;
            if (biome != FoliageBiome.Mediterranean && elevationM > 900 && pick < 85) return conifer;
            switch (biome)
            {
                case FoliageBiome.Alpine: return pick < 75 ? conifer : broadleaf;
                case FoliageBiome.Temperate: return pick < 25 && heightM > 8 ? conifer : broadleaf;
                case FoliageBiome.Mediterranean: return pick < 45 ? "cypress_coast" : broadleaf;
                default: return wide && pick < 55 ? "cypress_coast" : broadleaf;
            }
        }

        private sealed class Batch
        {
            private readonly Mesh _mesh;
            public Bounds? BillboardBounds;
            private readonly Material[] _materials;
            private readonly Matrix4x4[] _matrices = new Matrix4x4[BatchSize];
            private readonly Vector4[] _tints = new Vector4[BatchSize], _params = new Vector4[BatchSize];
            private readonly MaterialPropertyBlock _properties = new MaterialPropertyBlock();
            private int _count;
            private ShadowCastingMode _shadows;

            public Batch(Mesh mesh, Material[] materials)
            {
                _mesh = mesh;
                _materials = materials;
            }

            public void Add(FoliageLibrary owner, Camera camera, Plant plant, float coverage, bool cast, float farFade, float sink)
            {
                var shadows = cast ? ShadowCastingMode.On : ShadowCastingMode.Off;
                if (_shadows != shadows) Flush(owner, camera);
                _shadows = shadows;
                var matrix = plant.World;
                if (plant.Grass && sink > 0f)
                {
                    Vector4 up = matrix.GetColumn(1);
                    matrix.SetColumn(1, up * Mathf.Lerp(1f, 0.18f, sink));
                    matrix.SetColumn(3, matrix.GetColumn(3) - up.normalized * (sink * (plant.Height * 0.95f + 0.08f)));
                }
                _matrices[_count] = matrix;
                float value = plant.Value;
                _tints[_count] = new Vector4(value, farFade, value, coverage);
                _params[_count++] = plant.Parameters;
                if (_count == BatchSize) Flush(owner, camera);
            }

            public void Flush(FoliageLibrary owner, Camera camera)
            {
                if (_count == 0) return;
                _properties.SetVectorArray(Tint, _tints);
                _properties.SetVectorArray(Params, _params);
                for (int i = 0; i < _materials.Length; i++)
                {
                    Graphics.DrawMeshInstanced(_mesh, i, _materials[i], _matrices, _count, _properties,
                        _shadows, true, 0, camera, LightProbeUsage.Off);
                    owner.LastDrawCalls++;
                }
                _count = 0;
            }
        }

        private sealed class Plant
        {
            public Model Model;
            public Matrix4x4 Local, World;
            public Vector4 Parameters;
            public float Value, Height;
            public bool Tree, Grass;
        }

        private sealed class Cell
        {
            public readonly List<Plant> Plants = new List<Plant>();
            public Bounds Local, World;
        }

        private static float Random01(ref uint state)
        {
            state = unchecked(state * 1664525u + 1013904223u);
            return (state >> 8) / 16777216f;
        }

        internal static FoliagePlantInput[] GenerateParkGrass(byte[] mask, byte[] arenaMask, float[] dem,
            int maskRes, int demRes, float sizeM, bool isArenaPack, int maxTufts = 24000, byte[] arenaExtra = null)
        {
            bool arena = isArenaPack && arenaMask != null;
            if (mask == null || dem == null || maskRes < 1 || demRes < 2 || !Finite(sizeM) || sizeM <= 0 ||
                maxTufts <= 0 || (long)maskRes * maskRes > mask.Length / 4 ||
                (arena && (long)maskRes * maskRes > arenaMask.Length / 4) || (long)demRes * demRes > dem.Length)
                return Array.Empty<FoliagePlantInput>();

            if (arenaExtra != null && (long)maskRes * maskRes > arenaExtra.Length / 4)
                return Array.Empty<FoliagePlantInput>();

            const int grid = 240;
            var result = new List<FoliagePlantInput>(Mathf.Min(maxTufts, grid * grid));
            uint state = 1;
            for (int i = 0; i < grid * grid && result.Count < maxTufts; i++)
            {
                // A coprime stride keeps capped results spread across the entire pack.
                int cell = (i * 7919) % (grid * grid);
                float u = (cell % grid + Random01(ref state)) / grid;
                float v = (cell / grid + Random01(ref state)) / grid;
                int idx = Mathf.FloorToInt(v * (maskRes - 1) + .5f) * maskRes + Mathf.FloorToInt(u * (maskRes - 1) + .5f);
                int pixel = 4 * idx;
                bool isPark = arenaExtra != null ? arenaExtra[pixel + 3] > 127 : mask[pixel + 2] > 127;
                if (!isPark || mask[pixel + 1] == 128) continue;
                if (arena && (arenaMask[pixel] >= 128 || arenaMask[pixel + 1] < 134)) continue;
                float patch = Mathf.PerlinNoise(u * sizeM / 30f, v * sizeM / 30f);
                bool canopy = mask[pixel] > 127 || (arena && (arenaMask[pixel] >= 32 || arenaMask[pixel + 3] >= 16));
                float pick = Random01(ref state);
                string species;
                float h, r;
                if (canopy && pick < 0.42f)
                {
                    species = "fern_coast";
                    h = 0.40f + 0.32f * Random01(ref state);
                    r = 0.58f + 0.32f * Random01(ref state);
                }
                else if (canopy ? pick < 0.88f : pick >= Mathf.Lerp(0.45f, 0.72f, patch))
                {
                    species = "grass_wild";
                    h = (canopy ? 0.30f : 0.26f) + (canopy ? 0.24f : 0.20f) * Random01(ref state);
                    r = 0.55f + 0.30f * Random01(ref state);
                }
                else
                {
                    species = "grass_lawn";
                    h = 0.16f + 0.14f * Random01(ref state);
                    r = 0.60f + 0.28f * Random01(ref state);
                }

                float x = u * (demRes - 1), z = v * (demRes - 1);
                int ix = Mathf.Min((int)x, demRes - 2), iz = Mathf.Min((int)z, demRes - 2), a = iz * demRes + ix;
                float y = Mathf.Lerp(Mathf.Lerp(dem[a], dem[a + 1], x - ix),
                    Mathf.Lerp(dem[a + demRes], dem[a + demRes + 1], x - ix), z - iz);
                if (!Finite(y)) continue;
                var p = new Vector3((u - .5f) * sizeM, y, (v - .5f) * sizeM);
                result.Add(new FoliagePlantInput(p, h, r, y, state, false, species: species));
            }
            return result.ToArray();
        }

        private Cell[] BuildCells(FoliagePlantInput[] inputs, bool tufts)
        {
            if (inputs == null || inputs.Length == 0) return null;
            float size = _regionSize;
            if (size <= 0)
            {
                // Grass may arrive before SetPlants supplies the region size.
                size = 1;
                foreach (var input in inputs)
                {
                    float extent = Mathf.Max(Mathf.Abs(input.LocalPos.x), Mathf.Abs(input.LocalPos.z));
                    if (Finite(extent)) size = Mathf.Max(size, 2 * extent);
                }
            }
            var cells = new Cell[Side * Side];
            foreach (var input in inputs)
            {
                float h = input.HeightM, r = input.CrownRadiusM;
                Vector3 p = input.LocalPos;
                if (!Finite(h) || !Finite(r) || h <= 0 || r <= 0 || !Finite(p.x) || !Finite(p.y) || !Finite(p.z)) continue;
                uint seed = input.Seed;
                string id = tufts ? (!string.IsNullOrEmpty(input.Species) ? input.Species : (h <= .18f ? "grass_lawn" : "grass_wild")) :
                    SelectSpeciesId(input.IsTree, input.Biome, input.LeafType, input.Species, h, r, input.ElevationM, seed);
                bool grass = id == "grass_lawn" || id == "grass_wild";
                if (!Models.TryGetValue(id, out var model) &&
                    !Fallbacks.TryGetValue(grass ? "grass" : input.IsTree ? "tree" : "shrub", out model)) continue;
                int x = Mathf.Clamp(Mathf.FloorToInt((p.x / size + .5f) * Side), 0, Side - 1);
                int z = Mathf.Clamp(Mathf.FloorToInt((p.z / size + .5f) * Side), 0, Side - 1);
                var cell = cells[z * Side + x] ??= new Cell { Local = new Bounds(p, Vector3.zero) };
                float horizontal = r / model.Radius, vertical = h / model.Height;
                var local = Matrix4x4.TRS(p - Vector3.up * (model.RootY * vertical),
                    Quaternion.Euler(0, seed % 360, 0), new Vector3(horizontal, vertical, horizontal));
                bool isGrass = tufts || grass;
                float hueRange = isGrass ? 11f : 6f;
                cell.Plants.Add(new Plant
                {
                    Model = model, Tree = !isGrass && input.IsTree, Grass = isGrass, Local = local, Height = h,
                    Value = isGrass ? 0.80f + 0.34f * Random01(ref seed) : .88f + .24f * Random01(ref seed),
                    Parameters = new Vector4(2 * Mathf.PI * Random01(ref seed), -.08f + .18f * Random01(ref seed),
                        .72f + .60f * Random01(ref seed), Mathf.Lerp(-hueRange, hueRange, Random01(ref seed)) * Mathf.Deg2Rad)
                });
                if (model.Lods[2].BillboardBounds is Bounds bounds)
                {
                    var center = local.MultiplyPoint3x4(bounds.center);
                    var extent = new Vector3(horizontal, vertical, horizontal) * bounds.extents.x;
                    cell.Local.Encapsulate(center - extent);
                    cell.Local.Encapsulate(center + extent);
                }
                else
                {
                    cell.Local.Encapsulate(p + new Vector3(-r, 0, -r));
                    cell.Local.Encapsulate(p + new Vector3(r, h, r));
                }
            }
            return cells;
        }

        public void SetPlants(FoliagePlantInput[] plants, float regionSizeM, Matrix4x4 fittedToWorld)
        {
            _regionSize = Finite(regionSizeM) ? Mathf.Max(0, regionSizeM) : 0;
            _plants = BuildCells(plants, false);
            Reproject(fittedToWorld);
        }

        public void SetGrassTufts(FoliagePlantInput[] grass, Matrix4x4 fittedToWorld)
        {
            _grass = BuildCells(grass, true);
            if (!_fitted.Equals(fittedToWorld)) Reproject(fittedToWorld);
            else Project(_grass);
        }

        public void Reproject(Matrix4x4 fittedToWorld)
        {
            _fitted = fittedToWorld;
            Project(_plants);
            Project(_grass);
        }

        private void Project(Cell[] cells)
        {
            if (cells == null) return;
            foreach (var cell in cells)
            {
                if (cell == null) continue;
                var e = cell.Local.extents;
                var m = _fitted;
                var extent = new Vector3(
                    Mathf.Abs(m.m00) * e.x + Mathf.Abs(m.m01) * e.y + Mathf.Abs(m.m02) * e.z,
                    Mathf.Abs(m.m10) * e.x + Mathf.Abs(m.m11) * e.y + Mathf.Abs(m.m12) * e.z,
                    Mathf.Abs(m.m20) * e.x + Mathf.Abs(m.m21) * e.y + Mathf.Abs(m.m22) * e.z);
                cell.World = new Bounds(m.MultiplyPoint3x4(cell.Local.center), 2 * extent + Vector3.one);
                foreach (var plant in cell.Plants) plant.World = m * plant.Local;
            }
        }

        public int Draw(Camera camera, float treeCutoffM, float shrubCutoffM, Matrix4x4 fittedToWorld)
        {
            ResetStats();
            if (ArenaDebugConfig.FoliageMode != 0 || !Ready || !camera) return 0;
            if (!_fitted.Equals(fittedToWorld)) Reproject(fittedToWorld);
            if (_msaaLevel != ArenaDebugConfig.MsaaLevel)
            {
                _msaaLevel = ArenaDebugConfig.MsaaLevel;
                foreach (var mat in Cutouts) mat.SetFloat("_AlphaToMask", _msaaLevel >= 4 ? 1f : 0f);
            }
            float windOn = ArenaDebugConfig.FoliageWindAndTranslucency ? 1f : 0f;
            Shader.SetGlobalVector(Wind, new Vector4(windOn, windOn, 1f, 0f));
            var sun = RenderSettings.sun;
            Shader.SetGlobalVector(Sun, sun && sun.isActiveAndEnabled ? -sun.transform.forward : Vector3.up);
            GeometryUtility.CalculateFrustumPlanes(camera, Planes);
            Vector3 eye = camera.transform.position;
            int quality = ArenaDebugConfig.ShadowQualityLevel;
            if (!Finite(treeCutoffM) || treeCutoffM < 0) treeCutoffM = 0;
            if (!Finite(shrubCutoffM) || shrubCutoffM < 0) shrubCutoffM = 0;
            DrawCells(_plants, camera, eye, treeCutoffM, shrubCutoffM, quality);
            DrawCells(_grass, camera, eye, 0, 0, quality);
            foreach (var batch in Batches) batch.Flush(this, camera);
            return LastDrawCalls;
        }

        private void DrawCells(Cell[] cells, Camera camera, Vector3 eye, float treeRange, float shrubRange, int quality)
        {
            if (cells == null) return;
            float range = Mathf.Max(GrassCutoffM, Mathf.Max(treeRange, shrubRange));
            foreach (var cell in cells)
            {
                if (cell == null || cell.World.SqrDistance(eye) > range * range ||
                    !GeometryUtility.TestPlanesAABB(Planes, cell.World)) continue;
                foreach (var plant in cell.Plants)
                {
                    float cutoff = plant.Tree ? treeRange : plant.Grass ? GrassCutoffM : shrubRange;
                    Vector3 position = plant.World.GetColumn(3);
                    float distance = Vector3.Distance(eye, position);
                    if (distance >= cutoff) continue;
                    float start01 = plant.Tree ? 95 : plant.Grass ? 26 : 52;
                    float end01 = plant.Tree ? 108 : plant.Grass ? 36 : 62;
                    float start12 = plant.Tree ? 158 : plant.Grass ? 54 : 90;
                    float end12 = plant.Tree ? 182 : plant.Grass ? 66 : 110;
                    float sink = plant.Grass ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(GrassSinkStartM, cutoff, distance)) : 0f;
                    float fadeStart = cutoff - (plant.Tree ? 110 : 45);
                    float farFade = plant.Grass ? 1f : 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(fadeStart, cutoff, distance));
                    if (farFade < 1e-4f) continue;
                    if (farFade >= .999f) farFade = 1f;
                    bool cast0 = plant.Tree ? (quality > 0 && distance < 68f)
                                            : (!plant.Grass && quality >= 2 && distance < start01);
                    int lod = distance < end01 ? 0 : distance < end12 ? 1 : 2;
                    float a = lod == 0 ? start01 : start12, b = lod == 0 ? end01 : end12;
                    if (lod < 2 && distance > a)
                    {
                        float t = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(a, b, distance));
                        float outgoing = (1f - t) * farFade;
                        AddLod(camera, plant, lod, outgoing, lod == 0 && cast0, sink);
                        // Incoming pixels occupy [outgoing, farFade] in the same screen dither.
                        float incoming = farFade >= .999f ? -t : -(1f - outgoing);
                        if (t > 0f) AddLod(camera, plant, lod + 1, incoming, false, sink, farFade);
                    }
                    else AddLod(camera, plant, lod, farFade, lod == 0 && cast0, sink);
                    if (plant.Tree) LastTreesDrawn++;
                    else if (plant.Grass) LastGrassDrawn++;
                    else LastShrubsDrawn++;
                }
            }
        }

        private void AddLod(Camera camera, Plant plant, int lod, float coverage, bool cast, float sink, float farFade = 1f)
        {
            if (Mathf.Abs(coverage) < 1e-4f) return;
            plant.Model.Lods[lod].Add(this, camera, plant, coverage, cast, farFade, sink);
            if (lod == 0) LastLod0Drawn++;
            else if (lod == 1) LastLod1Drawn++;
            else LastLod2Drawn++;
        }

        private void ResetStats()
        {
            LastTreesDrawn = LastShrubsDrawn = LastGrassDrawn = LastDrawCalls = 0;
            LastLod0Drawn = LastLod1Drawn = LastLod2Drawn = 0;
        }

        private void Release(int start)
        {
            for (int i = Owned.Count - 1; i >= start; i--)
            {
                if (Owned[i] is Material mat) Cutouts.Remove(mat);
                UnityEngine.Object.Destroy(Owned[i]);
            }
            Owned.RemoveRange(start, Owned.Count - start);
        }

        public void Dispose()
        {
            _plants = _grass = null;
            Models.Clear();
            Fallbacks.Clear();
            Batches.Clear();
            Release(0);
            ResetStats();
        }
    }
}
