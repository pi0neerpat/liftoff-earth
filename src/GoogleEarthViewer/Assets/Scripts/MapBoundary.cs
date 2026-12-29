using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace LiftoffPassthru
{
    [DefaultExecutionOrder(100)]
    internal sealed class MapBoundary : MonoBehaviour
    {
        internal const float HalfExtent = 1500f;
        internal const float WarnDistance = 120f;
        internal const float ShowDistance = 300f;
        internal const float TeleportMargin = 15f;
        internal const float WallThickness = 10f;
        internal const float WallHeight = 400f;
        internal const float WallSpan = 240f;
        internal const float WallQuantize = 60f;
        internal static readonly Vector3[] Normals = { Vector3.right, Vector3.left, Vector3.forward, Vector3.back };

        internal static bool IsActive => WorldTiles.Instance != null && !WorldTiles.Instance.IsMoon;
        internal static bool IsInside(Vector3 pos, float margin = 0f) =>
            Mathf.Abs(pos.x) <= HalfExtent - margin && Mathf.Abs(pos.z) <= HalfExtent - margin;
        internal static float DistanceToEdge(Vector3 pos) => HalfExtent - Mathf.Max(Mathf.Abs(pos.x), Mathf.Abs(pos.z));

        internal static Vector3 ClampInside(Vector3 pos, float margin = 0f)
        {
            float limit = Mathf.Max(0f, HalfExtent - margin);
            pos.x = Mathf.Clamp(pos.x, -limit, limit);
            pos.z = Mathf.Clamp(pos.z, -limit, limit);
            return pos;
        }

        private readonly (MeshRenderer Fill, MeshRenderer Grid, Material Material)[] _walls =
            new (MeshRenderer, MeshRenderer, Material)[Normals.Length];
        private Mesh _fillMesh, _gridMesh;

        private void Awake()
        {
            var shader = Shader.Find("Liftoff/VertexColorTransparent");
            if (!shader) { enabled = false; return; }

            var width = Vector3.right * HalfExtent;
            var height = Vector3.up * WallHeight;
            var fill = new Color(1f, 1f, 1f, 0.14f);
            _fillMesh = new Mesh
            {
                vertices = new[] { -width - height, width - height, width + height, -width + height },
                colors = new[] { fill, fill, fill, fill },
                triangles = new[] { 0, 1, 2, 0, 2, 3 }
            };
            var lines = new List<Vector3>();
            AddGridLines(lines, width, height);
            AddGridLines(lines, height, width);
            var indices = new int[lines.Count];
            var colors = new Color[lines.Count];
            for (int index = 0; index < lines.Count; index++)
            {
                indices[index] = index;
                colors[index] = new Color(1f, 1f, 1f, 0.55f);
            }
            _gridMesh = new Mesh { vertices = lines.ToArray(), colors = colors };
            _gridMesh.SetIndices(indices, MeshTopology.Lines, 0);

            for (int index = 0; index < Normals.Length; index++)
            {
                var material = new Material(shader);
                var panel = CreateRenderer("Map boundary", transform, _fillMesh, material);
                panel.transform.rotation = Quaternion.LookRotation(Normals[index]);
                var grid = CreateRenderer("Grid", panel.transform, _gridMesh, material);
                _walls[index] = (panel, grid, material);
            }
        }

        private static void AddGridLines(List<Vector3> lines, Vector3 across, Vector3 along)
        {
            int steps = Mathf.CeilToInt(2f * across.magnitude / 25f);
            for (int index = 0; index <= steps; index++)
            {
                var point = Vector3.Lerp(-across, across, (float)index / steps);
                lines.Add(point - along);
                lines.Add(point + along);
            }
        }

        private static MeshRenderer CreateRenderer(string name, Transform parent, Mesh mesh, Material material)
        {
            var panel = new GameObject(name);
            panel.transform.SetParent(parent, false);
            panel.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = panel.AddComponent<MeshRenderer>();
            renderer.enabled = false;
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return renderer;
        }

        private void LateUpdate()
        {
            var camera = IsActive && !HomeMenu.Open ? Camera.main : null;
            var pos = camera ? camera.transform.position : Vector3.zero;
            float centerY = Mathf.Round(pos.y / 100f) * 100f;
            for (int index = 0; index < _walls.Length; index++)
            {
                var wall = _walls[index];
                var normal = Normals[index];
                var tangent = Vector3.Cross(Vector3.up, normal);
                float across = Mathf.Abs(HalfExtent - Vector3.Dot(pos, normal));
                float outsideAlong = Mathf.Max(0f, Mathf.Abs(Vector3.Dot(pos, tangent)) - HalfExtent);
                float distance = Mathf.Sqrt(across * across + outsideAlong * outsideAlong);
                bool visible = camera && distance < ShowDistance;
                wall.Fill.enabled = wall.Grid.enabled = visible;
                if (!visible) continue;
                wall.Fill.transform.position = normal * HalfExtent + Vector3.up * centerY;
                float alpha = Mathf.SmoothStep(0f, 1f, 1f - distance / ShowDistance);
                wall.Material.SetColor("_BaseColor", new Color(1f, 0.52f, 0.12f, alpha));
            }
        }

        private void OnDestroy()
        {
            foreach (var wall in _walls)
            {
                if (wall.Fill) Destroy(wall.Fill.gameObject);
                Destroy(wall.Material);
            }
            Destroy(_fillMesh);
            Destroy(_gridMesh);
        }
    }
}
