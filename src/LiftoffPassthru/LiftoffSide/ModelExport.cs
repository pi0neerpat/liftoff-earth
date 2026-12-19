using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace LiftoffPassthru
{
    /// <summary>
    /// Writes the live drone (the exact build being flown: frame, motors, props, camera, battery, colours) to a model
    /// folder the Viewer loads. Meshes without a CPU copy are read from their graphics buffers. Textures are copied
    /// through a RenderTexture and Liftoff's materials are reduced to base colour, texture and blend mode.
    /// </summary>
    internal static class ModelExport
    {
        public sealed class Result
        {
            public uint Hash;
            public string Dir;
            public ModelFile Model;
            public List<Transform> Nodes = new List<Transform>();
            public List<Renderer> NodeRenderers = new List<Renderer>();
            public bool[] UnderProp;           // node is a propeller or below one: the viewer spins it
            public bool[] BindShown;           // renderer enabled when exported (or no renderer)
            public PropellerPart[] PropParts;
            public Propeller[] Props;          // same order; null entries outside a flight
        }

        public static string Root => Path.Combine(PlatformPaths.DataRoot(
            Application.platform == RuntimePlatform.OSXPlayer,
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile),
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData)), "models");

        public static Result Export(Transform root, int maxTexture)
        {
            var res = new Result { Model = new ModelFile { DroneName = root.name } };
            var model = res.Model;
            var index = new Dictionary<Transform, int>();
            Walk(root, -1, true, res, index);

            var meshIndex = new Dictionary<Mesh, int>();
            var matIndex = new Dictionary<string, int>();
            var texFiles = new Dictionary<string, string>();
            var pngs = new Dictionary<string, byte[]>();
            var mpb = new MaterialPropertyBlock();
            int skipped = 0, readbacks = 0, vertices = 0, triangles = 0;
            var partsLog = new StringBuilder();
            var shaderLog = new StringBuilder();
            var lowerLods = LowerLodRenderers(root);
            LogSiblingMeshes(root, partsLog);

            for (int ni = 0; ni < res.Nodes.Count; ni++)
            {
                var t = res.Nodes[ni];
                var filter = t.GetComponent<MeshFilter>();
                var skinned = t.GetComponent<SkinnedMeshRenderer>();
                Renderer rend = t.GetComponent<MeshRenderer>();
                if (!rend) rend = skinned;
                res.NodeRenderers.Add(rend);
                if (!rend && !filter) continue;
                Mesh mesh = rend == skinned && skinned ? skinned.sharedMesh : filter ? filter.sharedMesh : null;
                string label = $"  node={t.name} parent={(t.parent ? t.parent.name : "-")} mesh={(mesh ? mesh.name : "-")} " +
                    $"active={t.gameObject.activeInHierarchy} enabled={(rend && rend.enabled)} layer={t.gameObject.layer} " +
                    $"scale={t.lossyScale.ToString("F3")} staticBatch={(rend && rend.isPartOfStaticBatch)} " +
                    $"forceOff={(rend && rend.forceRenderingOff)}";
                if (!rend || !mesh)
                {
                    partsLog.AppendLine(label + (rend ? " skip=no shared mesh" : " skip=MeshFilter without MeshRenderer"));
                    skipped++;
                    continue;
                }

                if (lowerLods.Contains(rend))
                {
                    partsLog.AppendLine(label + " skip=alternate LOD");
                    skipped++;
                    continue;
                }

                Mesh baked = null;
                string source = mesh.isReadable ? "CPU" : "GPU readback";
                int mi;
                try
                {
                    if (!meshIndex.TryGetValue(mesh, out mi) || skinned)
                    {
                        Mesh geometry = mesh;
                        if (skinned && rend == skinned)
                        {
                            baked = new Mesh { name = mesh.name + "_baked" };
                            try
                            {
                                skinned.BakeMesh(baked, false);
                                if (baked.vertexCount > 0 && baked.subMeshCount > 0)
                                {
                                    geometry = baked;
                                    source = "skinned bake";
                                }
                                else partsLog.AppendLine(label + " fallback=bind mesh after empty skinned bake");
                            }
                            catch (Exception e)
                            {
                                partsLog.AppendLine(label + " fallback=bind mesh after skinned bake failed: " + e.Message);
                            }
                        }
                        var md = ReadMesh(geometry, partsLog, label);
                        int count = md.TriangleCount;
                        if (count == 0) throw new InvalidDataException("mesh has no triangle geometry");
                        mi = model.Meshes.Count;
                        model.Meshes.Add(md);
                        if (!skinned) meshIndex[mesh] = mi;
                        if (!geometry.isReadable) readbacks++;
                    }
                }
                catch (Exception e)
                {
                    partsLog.AppendLine(label + $" skip={source}: {e.GetType().Name}: {e.Message}");
                    skipped++;
                    continue;
                }
                finally
                {
                    if (baked) UnityEngine.Object.Destroy(baked);
                }

                bool hasBlock = rend.HasPropertyBlock();
                bool propBlur = t.name.StartsWith("PropellerBlur", StringComparison.Ordinal)
                    && t.parent && t.parent.GetComponent<PropellerPart>();
                var mats = rend.sharedMaterials;
                var mdOut = model.Meshes[mi];
                var ids = new int[Math.Max(mats.Length, mdOut.Submeshes.Count)];
                partsLog.Append(label).Append($" source={source} vertices={mdOut.Vertices.Length} triangles={mdOut.TriangleCount} indexFormat={mesh.indexFormat} submeshes={mdOut.Submeshes.Count} vertexColors={mesh.HasVertexAttribute(VertexAttribute.Color)} materials=");
                vertices += mdOut.Vertices.Length;
                triangles += mdOut.TriangleCount;
                for (int k = 0; k < ids.Length; k++)
                {
                    var m = mats.Length == 0 ? null : mats[Math.Min(k, mats.Length - 1)];
                    if (!m) { ids[k] = -1; partsLog.Append(" <missing: neutral material>"); continue; }
                    if (hasBlock)
                    {
                        rend.GetPropertyBlock(mpb, Math.Min(k, mats.Length - 1));
                        if (mpb.isEmpty) rend.GetPropertyBlock(mpb);
                    }
                    var mat = Describe(m, hasBlock ? mpb : null, texFiles, pngs, maxTexture, propBlur);
                    string key = mat.Name + "|" + mat.Color.ToString("F6") + "|" + mat.Texture + "|" + mat.Blend +
                        "|" + mat.Emission.ToString("F6") + "|" + mat.Tiling.ToString("F6") + "|" + mat.Offset.ToString("F6");
                    if (!matIndex.TryGetValue(key, out int id))
                    {
                        id = model.Materials.Count;
                        model.Materials.Add(mat);
                        matIndex[key] = id;
                        shaderLog.Append("\n  ").Append(m.name).Append(" [").Append(m.shader ? m.shader.name : "?").Append("] ").Append(ColorProps(m, hasBlock ? mpb : null));
                    }
                    ids[k] = id;
                    partsLog.Append($" [{mat.Name} {mat.Color.ToString("F3")} blend={mat.Blend} texture={mat.Texture}]");
                }
                partsLog.AppendLine();
                model.Renderers.Add(new ModelFile.Rend { Node = ni, Mesh = mi, Materials = ids, Enabled = rend.enabled });
            }

            res.BindShown = new bool[res.Nodes.Count];
            for (int i = 0; i < res.Nodes.Count; i++) res.BindShown[i] = !res.NodeRenderers[i] || res.NodeRenderers[i].enabled;

            // Props: PropellerPart is on every build (menu and flight); the Propeller physics module on the same
            // object exists only in a flight and gives the rpm.
            var parts = new List<PropellerPart>();
            foreach (var pp in root.GetComponentsInChildren<PropellerPart>(true))
                if (index.ContainsKey(pp.transform)) parts.Add(pp);
            res.PropParts = parts.ToArray();
            res.Props = new Propeller[parts.Count];
            res.UnderProp = new bool[res.Nodes.Count];
            for (int k = 0; k < parts.Count; k++)
            {
                var pp = parts[k];
                res.Props[k] = pp.GetComponent<Propeller>();
                model.Props.Add(new ModelFile.Prop { Node = index[pp.transform], Clockwise = res.Props[k] ? res.Props[k].IsClockwise : pp.clockwise });
                for (int i = 0; i < res.Nodes.Count; i++)
                    if (res.Nodes[i].IsChildOf(pp.transform)) res.UnderProp[i] = true;
            }

            byte[] data;
            using (var stream = new MemoryStream())
            {
                model.Save(stream);
                data = stream.ToArray();
            }
            res.Hash = Hash(data, pngs);
            res.Dir = Path.Combine(Root, res.Hash.ToString("X8"));
            if (!File.Exists(Path.Combine(res.Dir, "model.bin")))
            {
                Directory.CreateDirectory(res.Dir);
                foreach (var kv in pngs) File.WriteAllBytes(Path.Combine(res.Dir, kv.Key), kv.Value);
                string tmp = Path.Combine(res.Dir, "model.bin.tmp");
                File.WriteAllBytes(tmp, data);
                File.Move(tmp, Path.Combine(res.Dir, "model.bin"));   // the viewer only ever sees a complete file
            }
            LPlugin.Log.LogInfo($"Drone model {res.Hash:X8} '{model.DroneName}': {model.Nodes.Count} nodes, {model.Meshes.Count} meshes, " +
                                $"{model.Renderers.Count} renderers, {vertices} vertices, {triangles} triangles, {model.Materials.Count} materials, " +
                                $"{pngs.Count} textures, {model.Props.Count} props, {readbacks} GPU meshes, {skipped} skipped -> {res.Dir}\n" +
                                "Drone renderers:\n" + partsLog + "Drone materials:" + shaderLog);
            return res;
        }

        private static HashSet<Renderer> LowerLodRenderers(Transform root)
        {
            var excluded = new HashSet<Renderer>();
            foreach (var group in root.GetComponentsInChildren<LODGroup>(true))
            {
                if (!group.enabled) continue;
                var levels = group.GetLODs();
                int chosen = Array.FindIndex(levels, level => Array.Exists(level.renderers,
                    r => r && r.enabled && r.gameObject.activeInHierarchy));
                if (chosen < 0) continue;
                for (int i = 0; i < levels.Length; i++)
                {
                    if (i == chosen) continue;
                    foreach (var renderer in levels[i].renderers)
                        if (renderer && Array.IndexOf(levels[chosen].renderers, renderer) < 0)
                            excluded.Add(renderer);
                }
            }
            return excluded;
        }

        private static void LogSiblingMeshes(Transform root, StringBuilder log)
        {
            if (!root.parent) return;
            for (int i = 0; i < root.parent.childCount; i++)
            {
                var sibling = root.parent.GetChild(i);
                if (sibling == root) continue;
                var renderer = sibling.GetComponentInChildren<Renderer>(true);
                if (renderer)
                    log.AppendLine($"  sibling={sibling.name} renderer={renderer.name} skip=outside exported rigidbody");
            }
        }

        private static ModelFile.MeshData ReadMesh(Mesh mesh, StringBuilder log, string label)
        {
            var md = new ModelFile.MeshData { Name = mesh.name };
            if (mesh.vertexCount == 0) throw new InvalidDataException("mesh has no vertices");
            byte[] indices = null;
            if (mesh.isReadable)
            {
                md.Vertices = mesh.vertices;
                md.Normals = mesh.normals;
                md.Uv = mesh.uv;
            }
            else
            {
                if (!SystemInfo.supportsAsyncGPUReadback)
                    throw new NotSupportedException($"GPU mesh readback unavailable on {SystemInfo.graphicsDeviceType}");
                var streams = new Dictionary<int, byte[]>();
                md.Vertices = ReadAttribute(mesh, VertexAttribute.Position, 3, streams, log, label, true);
                md.Normals = ReadAttribute(mesh, VertexAttribute.Normal, 3, streams, log, label);
                var uv = ReadAttribute(mesh, VertexAttribute.TexCoord0, 2, streams, log, label);
                if (uv != null) md.Uv = Array.ConvertAll(uv, v => new Vector2(v.x, v.y));
                using (var buffer = mesh.GetIndexBuffer()) indices = ReadBuffer(buffer, "index");
            }
            if (md.Normals?.Length == 0) md.Normals = null;
            if (md.Uv?.Length == 0) md.Uv = null;
            for (int i = 0; i < mesh.subMeshCount; i++)
            {
                var sub = mesh.GetSubMesh(i);
                if (sub.topology != MeshTopology.Triangles && sub.topology != MeshTopology.Quads)
                {
                    log.AppendLine(label + $" skip=submesh {i} topology {sub.topology}");
                    md.Submeshes.Add(Array.Empty<int>());
                    continue;
                }
                int[] part;
                if (indices == null) part = mesh.GetIndices(i, true);
                else
                {
                    bool wide = mesh.indexFormat == IndexFormat.UInt32;
                    int stride = wide ? 4 : 2;
                    if (sub.indexStart < 0 || sub.indexCount < 0 ||
                        ((long)sub.indexStart + sub.indexCount) * stride > indices.Length)
                        throw new InvalidDataException($"submesh {i} exceeds the index buffer");
                    part = new int[sub.indexCount];
                    for (int j = 0; j < part.Length; j++)
                    {
                        int offset = (sub.indexStart + j) * stride;
                        long index = (wide ? BitConverter.ToUInt32(indices, offset) : BitConverter.ToUInt16(indices, offset)) + (long)sub.baseVertex;
                        if (index < 0 || index >= md.Vertices.Length)
                            throw new InvalidDataException($"submesh {i} vertex index {index} is out of range");
                        part[j] = (int)index;
                    }
                }
                foreach (int index in part)
                    if ((uint)index >= (uint)md.Vertices.Length)
                        throw new InvalidDataException($"submesh {i} vertex index {index} is out of range");
                int faceSize = sub.topology == MeshTopology.Quads ? 4 : 3;
                if (part.Length % faceSize != 0)
                    throw new InvalidDataException($"submesh {i} has an incomplete face");
                if (faceSize == 4)
                {
                    var triangles = new int[part.Length / 4 * 6];
                    for (int j = 0, k = 0; j < part.Length; j += 4, k += 6)
                    {
                        triangles[k] = triangles[k + 3] = part[j];
                        triangles[k + 1] = part[j + 1];
                        triangles[k + 2] = triangles[k + 4] = part[j + 2];
                        triangles[k + 5] = part[j + 3];
                    }
                    part = triangles;
                }
                md.Submeshes.Add(part);
            }
            return md;
        }

        private static Vector3[] ReadAttribute(Mesh mesh, VertexAttribute attr, int dimensions,
                                               Dictionary<int, byte[]> streams, StringBuilder log, string label, bool required = false)
        {
            if (!mesh.HasVertexAttribute(attr))
            {
                if (required) throw new InvalidDataException($"missing vertex attribute {attr}");
                return null;
            }
            var format = mesh.GetVertexAttributeFormat(attr);
            if (mesh.GetVertexAttributeDimension(attr) < dimensions || !TryComponentSize(format, out int size))
            {
                string reason = $"unsupported vertex attribute {attr} ({format} x{mesh.GetVertexAttributeDimension(attr)})";
                if (required) throw new NotSupportedException(reason);
                log.AppendLine(label + " fallback=" + reason);
                return null;
            }
            int stream = mesh.GetVertexAttributeStream(attr);
            if (!streams.TryGetValue(stream, out var bytes))
            {
                using (var buffer = mesh.GetVertexBuffer(stream)) bytes = ReadBuffer(buffer, $"vertex stream {stream}");
                streams.Add(stream, bytes);
            }
            int stride = mesh.GetVertexBufferStride(stream);
            int offset = mesh.GetVertexAttributeOffset(attr);
            if (stride <= 0 || offset < 0 || offset + size * dimensions > stride ||
                (long)(mesh.vertexCount - 1) * stride + offset + size * dimensions > bytes.Length)
                throw new InvalidDataException($"{attr} exceeds vertex stream {stream}");
            var values = new Vector3[mesh.vertexCount];
            for (int i = 0; i < values.Length; i++, offset += stride)
                values[i] = new Vector3(ReadComponent(bytes, offset, format), ReadComponent(bytes, offset + size, format),
                    dimensions == 3 ? ReadComponent(bytes, offset + 2 * size, format) : 0f);
            return values;
        }

        private static bool TryComponentSize(VertexAttributeFormat format, out int size)
        {
            switch (format)
            {
                case VertexAttributeFormat.Float32: size = 4; return true;
                case VertexAttributeFormat.Float16:
                case VertexAttributeFormat.UNorm16:
                case VertexAttributeFormat.SNorm16: size = 2; return true;
                case VertexAttributeFormat.UNorm8:
                case VertexAttributeFormat.SNorm8: size = 1; return true;
                default: size = 0; return false;
            }
        }

        private static float ReadComponent(byte[] bytes, int offset, VertexAttributeFormat format)
        {
            switch (format)
            {
                case VertexAttributeFormat.Float32: return BitConverter.ToSingle(bytes, offset);
                case VertexAttributeFormat.Float16: return Mathf.HalfToFloat(BitConverter.ToUInt16(bytes, offset));
                case VertexAttributeFormat.UNorm16: return BitConverter.ToUInt16(bytes, offset) / 65535f;
                case VertexAttributeFormat.SNorm16: return Mathf.Max(-1f, BitConverter.ToInt16(bytes, offset) / 32767f);
                case VertexAttributeFormat.UNorm8: return bytes[offset] / 255f;
                default: return Mathf.Max(-1f, unchecked((sbyte)bytes[offset]) / 127f);
            }
        }

        private static byte[] ReadBuffer(GraphicsBuffer buffer, string label)
        {
            if (buffer == null || !buffer.IsValid())
                throw new InvalidDataException($"no graphics buffer for {label}");
            var request = AsyncGPUReadback.Request(buffer);
            request.WaitForCompletion(); // Once per unique unreadable mesh during export.
            if (request.hasError) throw new IOException($"GPU readback failed for {label} on {SystemInfo.graphicsDeviceType}");
            return request.GetData<byte>().ToArray();
        }

        private static void Walk(Transform t, int parent, bool isRoot, Result res, Dictionary<Transform, int> index)
        {
            int i = res.Nodes.Count;
            index[t] = i;
            res.Nodes.Add(t);
            res.Model.Nodes.Add(new ModelFile.Node
            {
                Name = t.name, Parent = parent,
                Pos = isRoot ? Vector3.zero : t.localPosition,
                Rot = isRoot ? Quaternion.identity : t.localRotation,
                Scale = isRoot ? t.lossyScale : t.localScale,
                Active = t.gameObject.activeSelf,
                Layer = (byte)t.gameObject.layer,
            });
            for (int c = 0; c < t.childCount; c++) Walk(t.GetChild(c), i, false, res, index);
        }

        private static readonly string[] ColorNames = { "_Color", "_BaseColor", "_MainColor", "_TintColor", "_Albedo" };
        private static readonly string[] TexNames = { "_MainTex", "_BaseMap", "_BaseColorMap", "_AlbedoMap", "_Albedo" };

        private static ModelFile.Mat Describe(Material m, MaterialPropertyBlock block, Dictionary<string, string> texFiles,
                                              Dictionary<string, byte[]> pngs, int maxTexture, bool propBlur)
        {
            var mat = new ModelFile.Mat { Name = m.name };
            // This shader takes its tint from the recolour mask and custom colours.
            bool recolourable = m.shader && m.shader.name == "Amplify/DroneRecolorableNew";
            if (!recolourable)
            {
                foreach (var n in ColorNames)
                {
                    if (!m.HasProperty(n)) continue;
                    mat.Color = block != null && block.HasColor(n) ? block.GetColor(n) : m.GetColor(n);
                    break;
                }
            }
            Texture tex = null;
            foreach (var n in TexNames)
            {
                if (!m.HasProperty(n)) continue;
                tex = block != null && block.HasTexture(n) ? block.GetTexture(n) : m.GetTexture(n);
                if (tex) { mat.Tiling = m.GetTextureScale(n); mat.Offset = m.GetTextureOffset(n); break; }
            }
            // Liftoff's recolourable parts (Amplify/DroneRecolorable*): the editor's three colours tint the main texture
            // through the R/G/B channels of _ColorMask. Baked here because the viewer has no such shader.
            Texture mask = m.HasProperty("_ColorMask")
                ? block != null && block.HasTexture("_ColorMask") ? block.GetTexture("_ColorMask") : m.GetTexture("_ColorMask")
                : null;
            Color[] custom = null;
            if (tex && mask && m.HasProperty("_CustomColor1"))
            {
                custom = new Color[3];
                for (int i = 0; i < 3; i++)
                {
                    string n = "_CustomColor" + (i + 1);
                    custom[i] = m.HasProperty(n) ? (block != null && block.HasColor(n) ? block.GetColor(n) : m.GetColor(n)) : Color.white;
                }
            }
            if (tex)
            {
                string key = tex.GetInstanceID() + (custom == null ? "" : "|" + mask.GetInstanceID() + "|" + ColorKey(custom[0]) + "|" + ColorKey(custom[1]) + "|" + ColorKey(custom[2]));
                if (!texFiles.TryGetValue(key, out string file))
                {
                    file = "";
                    byte[] png = null;
                    Texture2D copy = null, maskCopy = null;
                    try
                    {
                        copy = Readable(tex, maxTexture);
                        if (custom != null)
                        {
                            maskCopy = Readable(mask, Mathf.Max(copy.width, copy.height));
                            float cutMin = m.HasProperty("_ColorMaskCutoffMin")
                                ? block != null && block.HasFloat("_ColorMaskCutoffMin") ? block.GetFloat("_ColorMaskCutoffMin") : m.GetFloat("_ColorMaskCutoffMin") : 0f;
                            float cutMax = m.HasProperty("_ColorMaskCutoffMax")
                                ? block != null && block.HasFloat("_ColorMaskCutoffMax") ? block.GetFloat("_ColorMaskCutoffMax") : m.GetFloat("_ColorMaskCutoffMax") : 0.05f;
                            Recolour(copy, maskCopy, custom, cutMin, cutMax);
                        }
                        png = copy.EncodeToPNG();
                    }
                    catch (Exception e) { LPlugin.Log.LogWarning($"Texture {tex.name} not exported: {e.Message}"); }
                    finally
                    {
                        if (maskCopy) UnityEngine.Object.Destroy(maskCopy);
                        if (copy) UnityEngine.Object.Destroy(copy);
                    }
                    if (png != null)
                    {
                        file = "tex" + texFiles.Count + ".png";
                        pngs[file] = png;
                    }
                    texFiles[key] = file;
                }
                mat.Texture = file;
            }
            int queue = m.renderQueue;
            string renderType = m.GetTag("RenderType", false);
            if (propBlur)
            {
                mat.Blend = 2;
                // Liftoff's current blur opacity can be zero at export. The host drives it from prop rpm.
                mat.Color.a = 1f;
            }
            else if (renderType == "TransparentCutout" || m.IsKeywordEnabled("_ALPHATEST_ON")) mat.Blend = 1;
            else if (renderType == "Transparent" || m.IsKeywordEnabled("_ALPHABLEND_ON") ||
                m.IsKeywordEnabled("_ALPHAPREMULTIPLY_ON") || (renderType.Length == 0 && queue >= 2900)) mat.Blend = 2;
            if (m.IsKeywordEnabled("_EMISSION") && m.HasProperty("_EmissionColor")) mat.Emission = m.GetColor("_EmissionColor");
            return mat;
        }

        private static string ColorProps(Material m, MaterialPropertyBlock block)
        {
            var sb = new StringBuilder();
            var sh = m.shader;
            if (!sh) return "";
            for (int i = 0; i < sh.GetPropertyCount(); i++)
            {
                var type = sh.GetPropertyType(i);
                string n = sh.GetPropertyName(i);
                if (type == UnityEngine.Rendering.ShaderPropertyType.Color)
                    sb.Append(n).Append('=').Append(block != null && block.HasColor(n) ? block.GetColor(n) : m.GetColor(n)).Append(' ');
                else if (type == UnityEngine.Rendering.ShaderPropertyType.Texture && m.GetTexture(n))
                    sb.Append(n).Append("=tex ");
            }
            return sb.ToString();
        }

        private static string ColorKey(Color color) => string.Format(CultureInfo.InvariantCulture,
            "{0:R},{1:R},{2:R},{3:R}", color.r, color.g, color.b, color.a);

        /// <summary>A readable copy of any texture (readable or not), through the GPU, at most maxSize px.</summary>
        private static Texture2D Readable(Texture tex, int maxSize)
        {
            maxSize = Mathf.Max(1, maxSize);
            int w = tex.width, h = tex.height;
            while (w > maxSize || h > maxSize) { w = Mathf.Max(1, w / 2); h = Mathf.Max(1, h / 2); }
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var prev = RenderTexture.active;
            Texture2D copy = null;
            try
            {
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                copy = new Texture2D(w, h, TextureFormat.RGBA32, false);
                copy.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                copy.Apply();
                return copy;
            }
            catch
            {
                if (copy) UnityEngine.Object.Destroy(copy);
                throw;
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        /// <summary>
        /// Inferred, not read from the shader (its source isn't in the build): each mask channel above the cutoff tints
        /// toward its colour, keeping the texture's shading where it is light and taking the colour where it is dark.
        /// </summary>
        private static void Recolour(Texture2D albedo, Texture2D mask, Color[] custom, float cutMin, float cutMax)
        {
            var px = albedo.GetPixels();
            var mk = mask.width == albedo.width && mask.height == albedo.height ? mask.GetPixels() : null;
            float range = Mathf.Max(cutMax - cutMin, 1e-4f);
            for (int i = 0; i < px.Length; i++)
            {
                Color c = px[i];
                Color m = mk != null ? mk[i] : mask.GetPixelBilinear((i % albedo.width + 0.5f) / albedo.width, (i / albedo.width + 0.5f) / albedo.height);
                for (int k = 0; k < 3; k++)
                {
                    float w = Mathf.Clamp01((m[k] - cutMin) / range);
                    if (w <= 0f) continue;
                    float lum = c.r * 0.3f + c.g * 0.59f + c.b * 0.11f;
                    Color tinted = Color.Lerp(custom[k], c * custom[k], lum);
                    c = Color.Lerp(c, tinted, w);
                }
                c.a = px[i].a;
                px[i] = c;
            }
            albedo.SetPixels(px);
            albedo.Apply();
        }

        private static uint Hash(byte[] model, Dictionary<string, byte[]> textures)
        {
            uint h = Wire.Fnv(model, 0, model.Length);
            var names = new List<string>(textures.Keys);
            names.Sort(StringComparer.Ordinal);
            foreach (var name in names)
            {
                var png = textures[name];
                h = Wire.Fnv(png, 0, png.Length, Wire.Fnv(name, h));
            }
            return h;
        }
    }
}
