using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace LiftoffPassthru
{
    /// <summary>
    /// The drone as the viewer sees it: the model Liftoff exported from the live drone, posed from Liftoff every frame.
    /// No colliders: Liftoff owns all of its physics.
    /// </summary>
    [DefaultExecutionOrder(100)]
    internal sealed class DroneProxy : MonoBehaviour
    {
        private Transform[] _nodes;
        private ModelFile _file;
        private static readonly Regex CameraOptics = new Regex(
            @"^(?:fpv[ _-]*)?(?:camera|cam|lens|rotorriotcam)(?:[ _-]*(?:lens|housing|body|glass))?[ _-]*[0-9]*(?:\(clone\))?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex FrameHardware = new Regex(
            "mount|plate|bracket|frame|arm|guard|standoff|holder|support",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private bool[] _cameraOptics;
        private Renderer[] _nodeRenderers;
        private bool[] _rendererEnabled;          // what Liftoff says (bind state, then dyn bits)
        private float[] _propAngle;
        private bool _visible;
        private bool[] _isProp;
        private bool[] _underProp;
        private bool[] _isBlur;
        private readonly List<(int prop, Renderer r, Color baseColor)> _blur = new List<(int, Renderer, Color)>();
        private HashSet<int> _dyn = new HashSet<int>(), _dynNext = new HashSet<int>();
        private readonly List<UnityEngine.Object> _owned = new List<UnityEngine.Object>();
        private Vector3 _lastAppliedPos;
        private bool _hasAppliedPos;
        private bool _trailActive, _skipTrailEmission;

        internal bool HasAppliedPose => _hasAppliedPos;

        public static bool HidePropellers { get; set; }
        internal DroneTrail Trail { get; set; }

        public static void ToggleHidePropellers() => HidePropellers = !HidePropellers;

        internal static DroneProxy Create(ModelFile file, string dir, uint hash, DroneTrail sharedTrail = null)
        {
            var root = new GameObject("LiftoffPassthru_Drone_" + hash.ToString("X8"));
            DontDestroyOnLoad(root);
            var proxy = root.AddComponent<DroneProxy>();
            proxy._file = file;
            proxy.Trail = sharedTrail ? sharedTrail : new GameObject("DroneContrail").AddComponent<DroneTrail>();
            if (!sharedTrail)
            {
                proxy.Trail.transform.SetParent(root.transform, false);
                proxy.Trail.transform.localPosition = new Vector3(0f, 0.01f, -0.1f);
            }
            try { proxy.Build(dir, hash); }
            catch { Destroy(root); throw; }
            root.SetActive(false);
            return proxy;
        }

        private void Build(string dir, uint hash)
        {
            var f = _file;
            _nodes = new Transform[f.Nodes.Count];
            for (int i = 0; i < f.Nodes.Count; i++)
            {
                var n = f.Nodes[i];
                var t = i == 0 ? transform : new GameObject(n.Name).transform;
                if (i > 0) t.SetParent(_nodes[n.Parent >= 0 && n.Parent < i ? n.Parent : 0], false);
                t.localPosition = n.Pos; t.localRotation = n.Rot; t.localScale = n.Scale;
                if (i > 0) t.gameObject.SetActive(n.Active);
                _nodes[i] = t;
            }

            var meshes = new Mesh[f.Meshes.Count];
            for (int i = 0; i < meshes.Length; i++)
            {
                var md = f.Meshes[i];
                var m = new Mesh { name = md.Name };
                _owned.Add(m);
                if (md.Vertices.Length > 65535) m.indexFormat = IndexFormat.UInt32;
                m.vertices = md.Vertices;
                if (md.Uv != null) m.uv = md.Uv;
                m.subMeshCount = md.Submeshes.Count;
                for (int s = 0; s < md.Submeshes.Count; s++) m.SetTriangles(md.Submeshes[s], s);
                if (md.Normals != null) m.normals = md.Normals; else m.RecalculateNormals();
                m.RecalculateBounds();
                meshes[i] = m;
            }

            var mats = new Material[f.Materials.Count];
            var textures = new Dictionary<string, Texture2D>();
            var log = new StringBuilder();
            int vertices = 0, triangles = 0;
            for (int i = 0; i < mats.Length; i++)
            {
                mats[i] = MakeMaterial(f.Materials[i], dir, textures, log);
                _owned.Add(mats[i]);
            }
            foreach (var tex in textures.Values) if (tex) _owned.Add(tex);
            Material neutral = null;

            _nodeRenderers = new Renderer[_nodes.Length];
            _rendererEnabled = new bool[_nodes.Length];
            _isBlur = new bool[_nodes.Length];
            _cameraOptics = new bool[_nodes.Length];
            int layer = LayerMask.NameToLayer("Default");
            foreach (var rd in f.Renderers)
            {
                var go = _nodes[rd.Node].gameObject;
                go.AddComponent<MeshFilter>().sharedMesh = meshes[rd.Mesh];
                var mr = go.AddComponent<MeshRenderer>();
                var geometry = f.Meshes[rd.Mesh];
                var list = new Material[Math.Max(rd.Materials.Length, geometry.Submeshes.Count)];
                var node = f.Nodes[rd.Node];
                bool optics = CameraOptics.IsMatch(node.Name) || CameraOptics.IsMatch(geometry.Name);
                bool frameHardware = FrameHardware.IsMatch(node.Name) || FrameHardware.IsMatch(geometry.Name);
                log.Append($"  node={node.Name} parent={(node.Parent >= 0 ? f.Nodes[node.Parent].Name : "-")} mesh={geometry.Name} " +
                    $"vertices={geometry.Vertices.Length} triangles={geometry.TriangleCount} active={go.activeInHierarchy} enabled={rd.Enabled} " +
                    $"layer={node.Layer} scale={go.transform.lossyScale.ToString("F3")} materials=");
                for (int k = 0; k < list.Length; k++)
                {
                    int id = rd.Materials.Length == 0 ? -1 : rd.Materials[Math.Min(k, rd.Materials.Length - 1)];
                    if (id < 0 || id >= mats.Length)
                    {
                        if (!neutral)
                        {
                            neutral = MakeMaterial(new ModelFile.Mat { Name = "Neutral" }, dir, textures, log);
                            _owned.Add(neutral);
                        }
                        list[k] = neutral;
                        log.Append(" [fallback=missing material]");
                        continue;
                    }
                    list[k] = mats[id];
                    var material = f.Materials[id];
                    frameHardware |= FrameHardware.IsMatch(material.Name);
                    log.Append($" [{material.Name} {material.Color.ToString("F3")} blend={material.Blend} shader={list[k].shader.name}]");
                }
                // A shared camera material cannot make frame geometry an optical part.
                _cameraOptics[rd.Node] = optics && !frameHardware;
                log.AppendLine($" optics={_cameraOptics[rd.Node]}");
                vertices += geometry.Vertices.Length;
                triangles += geometry.TriangleCount;
                mr.sharedMaterials = list;
                mr.shadowCastingMode = ViewerSettings.CastShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
                mr.enabled = rd.Enabled;
                go.layer = layer;
                _nodeRenderers[rd.Node] = mr;
                _rendererEnabled[rd.Node] = rd.Enabled;
                _isBlur[rd.Node] = f.Nodes[rd.Node].Name.StartsWith("PropellerBlur", System.StringComparison.Ordinal);

            }
            _propAngle = new float[f.Props.Count];
            _isProp = new bool[_nodes.Length];
            _underProp = new bool[_nodes.Length];
            foreach (var p in f.Props)
                if (p.Node >= 0 && p.Node < _nodes.Length) _underProp[p.Node] = _isProp[p.Node] = true;
            // Liftoff exports each parent before its children.
            for (int n = 1; n < _nodes.Length; n++)
            {
                int parent = f.Nodes[n].Parent;
                if (parent >= 0 && parent < n) _underProp[n] |= _underProp[parent];
            }
            // Blur discs (Liftoff's "PropellerBlur" child of each prop) get their own material so each can fade with its rpm.
            for (int k = 0; k < f.Props.Count; k++)
                for (int n = 1; n < _nodes.Length; n++)
                    if (_isBlur[n] && f.Nodes[n].Parent == f.Props[k].Node)
                    {
                        var r = _nodeRenderers[n];
                        if (!r.sharedMaterial) continue;
                        var blur = new Material(r.sharedMaterial);
                        r.sharedMaterial = blur;
                        _owned.Add(blur);
                        _blur.Add((k, r, r.sharedMaterial.HasProperty("_Color") ? r.sharedMaterial.color : Color.white));
                    }
            Debug.Log($"Drone model {hash:X8} '{f.DroneName}' loaded: {f.Nodes.Count} nodes, {f.Meshes.Count} meshes, {f.Props.Count} props, " +
                $"{f.Renderers.Count} renderers, {vertices} vertices, {triangles} triangles, {f.Materials.Count} materials\n" + log);
        }

        private void OnDestroy()
        {
            if (Trail && Link.Instance && Trail == Link.Instance.Trail && Trail.transform.parent == transform)
            {
                Trail.transform.SetParent(Link.Instance.transform, false);
                if (Trail.Renderer) Trail.Renderer.enabled = false;
                Trail.ClearTrail();
            }
            foreach (var asset in _owned) if (asset) Destroy(asset);
            _owned.Clear();
        }

        private static Material _base;

        // Unity 6 also has a ReadOnlySpan overload that net48 can't name, so the byte[] one is picked explicitly.
        private static readonly System.Reflection.MethodInfo LoadImage = typeof(ImageConversion).GetMethod("LoadImage",
            new[] { typeof(Texture2D), typeof(byte[]), typeof(bool) });

        /// <summary>
        /// Opaque parts use the project's lit shader (Standard, or URP Lit when a scriptable pipeline is active);
        /// prop blur discs and other see-through parts use Sprites/Default.
        /// </summary>
        private static Material MakeMaterial(ModelFile.Mat m, string dir, Dictionary<string, Texture2D> textures, StringBuilder log)
        {
            if (_base == null)
            {
                Shader lit = null;
                if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null) lit = Shader.Find("Universal Render Pipeline/Lit");
                if (!lit || !lit.isSupported) lit = Shader.Find("Standard");
                // A player build only has the shaders it was told to include: fall back rather than fail to draw the drone.
                if (!lit || !lit.isSupported) lit = Shader.Find("Sprites/Default");
                if (!lit || !lit.isSupported) lit = Shader.Find("Unlit/Texture");
                if (!lit || !lit.isSupported) throw new System.InvalidOperationException("No usable shader in this build (Standard, Sprites/Default and Unlit/Texture are all missing)");
                _base = new Material(lit);
            }
            Texture2D tex = null;
            if (!string.IsNullOrEmpty(m.Texture) && !textures.TryGetValue(m.Texture, out tex))
            {
                string path = Path.Combine(dir, m.Texture);
                if (File.Exists(path))
                {
                    tex = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = m.Name + "_tex", wrapMode = TextureWrapMode.Repeat };
                    try
                    {
                        if (!(bool)LoadImage.Invoke(null, new object[] { tex, File.ReadAllBytes(path), false }))
                            throw new InvalidDataException("PNG decoder rejected the file");
                    }
                    catch (Exception e)
                    {
                        Destroy(tex);
                        tex = null;
                        log.AppendLine($"  material={m.Name} fallback=white texture ({m.Texture}: {e.GetBaseException().Message})");
                    }
                }
                else log.AppendLine($"  material={m.Name} fallback=white texture (missing {m.Texture})");
                textures[m.Texture] = tex;
            }

            Material mat;
            var sprite = m.Blend == 2 ? Shader.Find("Sprites/Default") : null;
            if (sprite && sprite.isSupported)
            {
                mat = new Material(sprite);
            }
            else
            {
                mat = new Material(_base);
                foreach (var prop in mat.GetTexturePropertyNames()) mat.SetTexture(prop, null);
                MakeMatte(mat);
                if (m.Blend == 1 && mat.HasProperty("_Cutoff"))
                {
                    mat.SetFloat("_Cutoff", 0.5f);
                    mat.EnableKeyword("_ALPHATEST_ON");
                    mat.SetOverrideTag("RenderType", "TransparentCutout");
                    mat.renderQueue = (int)RenderQueue.AlphaTest;
                }
                if (m.Blend == 2) log.AppendLine($"  material={m.Name} fallback=opaque (Sprites/Default unavailable)");
            }
            mat.name = "LiftoffDrone_" + m.Name;
            mat.mainTexture = tex ? tex : Texture2D.whiteTexture;
            mat.mainTextureScale = m.Tiling;
            mat.mainTextureOffset = m.Offset;
            var color = m.Color;
            // Keep a low source tint alpha from clipping every pixel of a textured cutout.
            if (m.Blend == 0 || (m.Blend == 1 && tex && color.a < 0.5f)) color.a = 1f;
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            else if (mat.HasProperty("_Color")) mat.color = color;
            if (m.Emission.maxColorComponent > 0.01f && mat.HasProperty("_EmissionColor"))
            {
                mat.EnableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", m.Emission);
            }
            return mat;
        }

        // The Cart material is wet wood; drone parts are plastic and carbon.
        private static void MakeMatte(Material mat)
        {
            var shader = mat.shader;
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                string n = shader.GetPropertyName(i), lower = n.ToLowerInvariant();
                var type = shader.GetPropertyType(i);
                bool metal = lower.Contains("metal") || lower.Contains("reflect");
                bool gloss = lower.Contains("gloss") || lower.Contains("smooth") || lower.Contains("spec");
                if (type == ShaderPropertyType.Float || type == ShaderPropertyType.Range)
                {
                    if (metal) mat.SetFloat(n, 0f);
                    else if (gloss) mat.SetFloat(n, 0.35f);
                }
            }
            if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", Color.black);
            mat.DisableKeyword("_EMISSION");
        }

        internal void SetVisible(bool on)
        {
            if (_visible == on) return;
            if (!on) ResetTrailTracking();
            if (Trail)
            {
                if (on)
                {
                    Trail.transform.SetParent(transform, false);
                    Trail.transform.localPosition = new Vector3(0f, 0.01f, -0.1f);
                    if (Trail.Renderer) Trail.Renderer.enabled = true;
                }
                else
                {
                    Trail.ClearTrail();
                    if (Trail.Renderer) Trail.Renderer.enabled = false;
                    if (Link.Instance && Trail == Link.Instance.Trail) Trail.transform.SetParent(Link.Instance.transform, false);
                }
            }
            _visible = on;
            gameObject.SetActive(on);
        }

        internal void Apply(Vector3 pos, Quaternion rot, Link.Snapshot s, float dt)
        {
            if (HomeMenu.Paused && _hasAppliedPos)
            {
                return;
            }
            bool firstPose = !_hasAppliedPos;
            if (_hasAppliedPos && (pos - _lastAppliedPos).sqrMagnitude > 12f * 12f)
            { Trail?.ClearTrail(); firstPose = true; }
            _lastAppliedPos = pos; _hasAppliedPos = true;
            transform.SetPositionAndRotation(pos, rot);

            // Nodes Liftoff reports as moved/switched (newest snapshot; they change rarely). Nodes no longer listed are
            // back in their exported state.
            _dynNext.Clear();
            for (int i = 0; i < s.DynCount; i++)
            {
                int n = s.DynNode[i];
                if (n <= 0 || n >= _nodes.Length) continue;
                _dynNext.Add(n);
                var t = _nodes[n];
                if (!_isProp[n]) { t.localPosition = s.DynPos[i]; t.localRotation = s.DynRot[i]; }
                bool active = (s.DynBits[i] & 1) != 0;
                if (t.gameObject.activeSelf != active) t.gameObject.SetActive(active);
                if (_nodeRenderers[n]) _rendererEnabled[n] = (s.DynBits[i] & 2) != 0;
            }
            foreach (int n in _dyn) if (!_dynNext.Contains(n)) ResetNode(n);
            var swap = _dyn; _dyn = _dynNext; _dynNext = swap;

            // Props: Liftoff's real rpm, capped to what reads as spin on screen; Liftoff's blur discs carry the speed.
            float cap = ViewerSettings.PropRpmCap;
            for (int i = 0; i < _file.Props.Count && i < s.Rpm.Length; i++)
            {
                var p = _file.Props[i];
                float rpm = Mathf.Min(s.Rpm[i], cap);
                _propAngle[i] = (_propAngle[i] + rpm * 6f * dt * (p.Clockwise ? 1f : -1f)) % 360f;
                var bind = _file.Nodes[p.Node];
                _nodes[p.Node].localRotation = bind.Rot * Quaternion.AngleAxis(_propAngle[i], Vector3.up);
            }
            // Disc opacity follows the real rpm (inferred look: invisible at idle, solid-ish at full throttle).
            foreach (var (k, r, c) in _blur)
            {
                if (k >= s.Rpm.Length || !r.sharedMaterial.HasProperty("_Color")) continue;
                float a = Mathf.Clamp01((s.Rpm[k] - 2000f) / 14000f) * 0.75f;
                r.sharedMaterial.color = new Color(c.r, c.g, c.b, c.a * a);
            }
            if (firstPose) _skipTrailEmission = true;
        }

        private void LateUpdate()
        {
            var camera = FlightCamera.Instance;
            bool fpv = camera && camera.UseFpvCamera && !camera.IsExternalLiftoffCamera;
            ApplyCulling(fpv && ViewerSettings.UseLiftoffCulling && camera.HasGogglesPose, camera);
            if (!Trail || !Trail.Renderer) return;
            bool sharedTrail = Link.Instance && Trail == Link.Instance.Trail;
            bool activeFlight = !HomeMenu.Open && (!sharedTrail || Link.Instance.Spawned);
            if (!activeFlight && _trailActive) Trail.ClearTrail();
            Trail.Renderer.enabled = activeFlight && !fpv;
            Trail.Renderer.emitting = activeFlight && _hasAppliedPos && !HomeMenu.Paused && !_skipTrailEmission;
            Trail.SetPaused(HomeMenu.Paused && activeFlight);
            _trailActive = activeFlight;
            _skipTrailEmission = false;
        }

        private void ResetNode(int n)
        {
            var b = _file.Nodes[n];
            if (!_isProp[n]) { _nodes[n].localPosition = b.Pos; _nodes[n].localRotation = b.Rot; }
            if (_nodes[n].gameObject.activeSelf != b.Active) _nodes[n].gameObject.SetActive(b.Active);
            foreach (var rd in _file.Renderers) if (rd.Node == n) _rendererEnabled[n] = rd.Enabled;
        }

        private void ApplyCulling(bool cullOptics, FlightCamera camera)
        {
            for (int i = 0; i < _nodeRenderers.Length; i++)
            {
                var r = _nodeRenderers[i];
                if (!r) continue;
                bool hide = cullOptics && _cameraOptics[i] && camera.IntersectsGoggles(r.bounds);
                bool on = _rendererEnabled[i] && !hide && !(HidePropellers && (_underProp[i] || _isBlur[i]));
                if (r.enabled != on) r.enabled = on;
            }
        }

        internal void ResetTrailTracking()
        {
            _hasAppliedPos = false;
            _skipTrailEmission = true;
        }
    }
}
