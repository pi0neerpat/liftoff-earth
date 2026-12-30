using UnityEngine;
using UnityEngine.Rendering;

namespace LiftoffPassthru
{
    public sealed class DroneTrail : MonoBehaviour
    {
        private const float Lifetime = 1.6f;

        public static readonly Color[] PlayerPalette =
        {
            new Color(1f, 1f, 1f, 1f),
            new Color(.24f, .66f, 1f, 1f),
            new Color(.22f, .92f, .46f, 1f),
            new Color(1f, .28f, .28f, 1f),
            new Color(1f, .60f, .16f, 1f),
            new Color(1f, .38f, .78f, 1f),
            new Color(.68f, .38f, 1f, 1f)
        };

        private TrailRenderer _trail;
        private Material _material;
        private float _pausedAt = -1f;

        public int PlayerIndex { get; private set; }
        public Color TrailColor { get; private set; } = PlayerPalette[0];
        public TrailRenderer Renderer => _trail;

        public static Color ColorForPlayer(int playerIndex) =>
            PlayerPalette[(playerIndex % PlayerPalette.Length + PlayerPalette.Length) % PlayerPalette.Length];

        private void Awake()
        {
            _trail = gameObject.AddComponent<TrailRenderer>();
            _trail.enabled = false;
            _trail.emitting = false;
            _trail.time = Lifetime;
            _trail.minVertexDistance = .15f;
            _trail.widthCurve = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(.45f, .62f), new Keyframe(1f, 0f));
            _trail.widthMultiplier = .15f;
            _trail.numCapVertices = 3;
            _trail.numCornerVertices = 2;
            _trail.alignment = LineAlignment.View;
            _trail.textureMode = LineTextureMode.Stretch;
            _trail.shadowCastingMode = ShadowCastingMode.Off;
            _trail.receiveShadows = false;
            _trail.lightProbeUsage = LightProbeUsage.Off;
            _trail.reflectionProbeUsage = ReflectionProbeUsage.Off;
            _trail.autodestruct = false;

            var shader = Shader.Find("Sprites/Default");
            if (!shader) shader = Shader.Find("Unlit/Color");
            if (!shader) shader = Shader.Find("Standard");
            if (shader)
            {
                _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, color = Color.white };
                _trail.sharedMaterial = _material;
            }
            SetPlayerIndex(PlayerIndex);
        }

        public void SetPlayerIndex(int playerIndex)
        {
            PlayerIndex = playerIndex;
            TrailColor = ColorForPlayer(playerIndex);
            if (!_trail) return;
            var gradient = new Gradient();
            gradient.SetKeys(
                new[] { new GradientColorKey(TrailColor, 0f), new GradientColorKey(TrailColor, 1f) },
                new[] { new GradientAlphaKey(.82f, 0f), new GradientAlphaKey(.45f, .5f), new GradientAlphaKey(0f, 1f) });
            _trail.colorGradient = gradient;
        }

        public void ClearTrail()
        {
            if (!_trail) return;
            _trail.emitting = false;
            _trail.Clear();
            SetPaused(false);
        }

        internal void SetPaused(bool paused)
        {
            if (paused)
            {
                // The pause menu leaves Unity time running, so offset the lifetime to keep the ribbon.
                if (_pausedAt < 0f) _pausedAt = Time.time;
                _trail.time = Lifetime + (Time.time - _pausedAt);
            }
            else if (_pausedAt >= 0f)
            {
                _pausedAt = -1f;
                _trail.time = Lifetime;
            }
        }

        private void OnDestroy()
        {
            if (_material) Destroy(_material);
        }
    }
}
