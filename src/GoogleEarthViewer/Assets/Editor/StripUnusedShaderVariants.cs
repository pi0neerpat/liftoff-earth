using System.Collections.Generic;
using UnityEditor.Build;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace LiftoffPassthru
{
    public sealed class StripUnusedShaderVariants : IPreprocessShaders
    {
        private static readonly string[] CommonKeywords =
        {
            "LIGHTMAP_ON", "DIRLIGHTMAP_COMBINED", "DYNAMICLIGHTMAP_ON", "LIGHTMAP_SHADOW_MIXING",
            "SHADOWS_SHADOWMASK", "STEREO_INSTANCING_ON", "STEREO_MULTIVIEW_ON",
            "STEREO_CUBEMAP_RENDER_ON", "UNITY_SINGLE_PASS_STEREO", "FOG_EXP", "FOG_EXP2",
            "EDITOR_VISUALIZATION"
        };

        private static readonly string[] SunOnlyKeywords =
        {
            "VERTEXLIGHT_ON", "POINT", "POINT_COOKIE", "SPOT", "DIRECTIONAL_COOKIE",
            "SHADOWS_CUBE", "SHADOWS_DEPTH", "_PARALLAXMAP", "_DETAIL_MULX2", "_EMISSION",
            "_NORMALMAP", "_METALLICGLOSSMAP", "_ALPHATEST_ON", "_ALPHABLEND_ON",
            "_ALPHAPREMULTIPLY_ON", "_SPECULARHIGHLIGHTS_OFF", "_GLOSSYREFLECTIONS_OFF",
            "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "LOD_FADE_CROSSFADE", "FOG_LINEAR"
        };

        public int callbackOrder => 0;

        public void OnProcessShader(Shader shader, ShaderSnippetData snippet, IList<ShaderCompilerData> data)
        {
            int total = data.Count;
            if (total == 0) return;

            string name = shader.name;
            bool sunOnly = name == "Standard" || name == "Cesium/CesiumDefaultTilesetShader";
            var pass = snippet.passType;
            if (pass == PassType.Deferred || pass == PassType.Meta ||
                (sunOnly && pass == PassType.ForwardAdd))
            {
                data.Clear();
            }
            else if (!name.StartsWith("Liftoff/", System.StringComparison.Ordinal))
            {
                var keywords = new List<ShaderKeyword>();
                AddKeywords(shader, CommonKeywords, keywords);
                if (sunOnly) AddKeywords(shader, SunOnlyKeywords, keywords);

                int kept = 0;
                for (int i = 0; i < total; i++)
                {
                    var variant = data[i];
                    bool strip = false;
                    foreach (var kw in keywords)
                    {
                        if (!variant.shaderKeywordSet.IsEnabled(kw)) continue;
                        strip = true;
                        break;
                    }
                    if (strip) continue;
                    if (kept != i) data[kept] = variant;
                    kept++;
                }
                for (int i = total - 1; i >= kept; i--) data.RemoveAt(i);
            }

            if (sunOnly && data.Count < total)
                Debug.Log($"[StripUnusedShaderVariants] {name} {pass} {snippet.shaderType}: stripped {total - data.Count}/{total}");
        }

        private static void AddKeywords(Shader shader, string[] names, List<ShaderKeyword> keywords)
        {
            foreach (var name in names)
            {
                var globalKw = new ShaderKeyword(name);
                if (globalKw.IsValid()) keywords.Add(globalKw);
                var localKw = new ShaderKeyword(shader, name);
                if (localKw.IsValid(shader)) keywords.Add(localKw);
            }
        }
    }
}
