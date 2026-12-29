using UnityEngine;

namespace LiftoffPassthru
{
    /// <summary>
    /// Built-in RP post-processing pass attached to the main flight camera:
    /// edge-directed FXAA, FidelityFX CAS sharpening, exposure EV, hue-preserving filmic rolloff, and color polish.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Camera))]
    internal sealed class FlightPostProcess : MonoBehaviour
    {
        internal static FlightPostProcess Instance { get; private set; }

        private static readonly int SharpnessId = Shader.PropertyToID("_Sharpness");
        private static readonly int AaStrengthId = Shader.PropertyToID("_AaStrength");
        private static readonly int PostExposureId = Shader.PropertyToID("_PostExposure");
        private static readonly int ContrastId = Shader.PropertyToID("_Contrast");
        private static readonly int SaturationId = Shader.PropertyToID("_Saturation");
        private static readonly int TonemapAmountId = Shader.PropertyToID("_TonemapAmount");

        internal const float DefaultExposureEv = 0f;
        internal const float DefaultContrast = 1.03f;
        internal const float DefaultSaturation = 1.04f;
        internal const float DefaultSharpness = 0.22f;

        private Material _material;
        private bool _configDirty;
        private float _saveConfigAt;

        public bool Enabled { get; set; } = true;
        public bool FxaaEnabled { get; set; } = true;
        public bool CasEnabled { get; set; } = true;
        public bool FilmicEnabled { get; set; } = true;
        public float GraphicsQuality { get; private set; } = 1f;
        public float ExposureEv { get; set; } = DefaultExposureEv;
        public float Contrast { get; set; } = DefaultContrast;
        public float Saturation { get; set; } = DefaultSaturation;
        public float Sharpness { get; set; } = DefaultSharpness;
        public float AaStrength { get; set; } = 1f;
        public float TonemapAmount { get; set; } = 1f;

        private void Awake()
        {
            if (Instance && Instance != this)
            {
                Destroy(this);
                return;
            }

            Instance = this;
            var shader = Shader.Find("Liftoff/FlightPostProcess");
            if (shader && shader.isSupported)
                _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            ApplyConfig(ViewerKey.Config);
        }

        internal void ApplyConfig(ViewerConfig config)
        {
            if (config == null) return;
            Enabled = config.postProcessing;
            GraphicsQuality = Mathf.Clamp01(config.graphicsQuality);
            ExposureEv = Mathf.Clamp(config.exposureOffset, -1.5f, 1.5f);
            Contrast = Mathf.Clamp(config.contrast, 0.8f, 1.35f);
            Saturation = Mathf.Clamp(config.saturation, 0.5f, 1.5f);
            Sharpness = Mathf.Clamp01(config.sharpness);
        }

        internal void SetGraphicsQuality(float quality)
        {
            GraphicsQuality = Mathf.Clamp01(quality);
            ViewerKey.Config.graphicsQuality = GraphicsQuality;
            EnvironmentController.Instance?.ApplyTerrainEnhancements();
            ScheduleConfigSave();
        }

        internal void ApplyClassicOff()
        {
            SetGraphicsQuality(0f);
            FlushConfigSave();
        }

        internal void ApplyEnhancedAll()
        {
            ViewerKey.Config.postProcessing = Enabled = true;
            FxaaEnabled = CasEnabled = FilmicEnabled = true;
            var env = EnvironmentController.Instance;
            if (env)
            {
                env.TerrainClarityEnabled = env.TriplanarDetailEnabled = true;
                env.WaterReflectionsEnabled = env.HeightFogEnabled = true;
            }
            SetGraphicsQuality(1f);
            FlushConfigSave();
        }

        internal void SetEnabled(bool enabled)
        {
            Enabled = enabled;
            ViewerKey.Config.postProcessing = enabled;
            FlushConfigSave();
        }

        internal void SetExposureEv(float ev)
        {
            ExposureEv = Mathf.Clamp(ev, -1.5f, 1.5f);
            ViewerKey.Config.exposureOffset = ExposureEv;
            ScheduleConfigSave();
        }

        internal void SetSharpness(float value)
        {
            Sharpness = Mathf.Clamp01(value);
            ViewerKey.Config.sharpness = Sharpness;
            ScheduleConfigSave();
        }

        internal void SetSaturation(float value)
        {
            Saturation = Mathf.Clamp(value, 0.5f, 1.5f);
            ViewerKey.Config.saturation = Saturation;
            ScheduleConfigSave();
        }

        internal void SetContrast(float value)
        {
            Contrast = Mathf.Clamp(value, 0.8f, 1.35f);
            ViewerKey.Config.contrast = Contrast;
            ScheduleConfigSave();
        }

        internal void ResetAdjustments()
        {
            ExposureEv = DefaultExposureEv;
            Contrast = DefaultContrast;
            Saturation = DefaultSaturation;
            Sharpness = DefaultSharpness;
            var config = ViewerKey.Config;
            config.exposureOffset = ExposureEv;
            config.contrast = Contrast;
            config.saturation = Saturation;
            config.sharpness = Sharpness;
            ApplyEnhancedAll();
        }

        private void ScheduleConfigSave()
        {
            _configDirty = true;
            _saveConfigAt = Time.unscaledTime + 0.4f;
        }

        private void FlushConfigSave()
        {
            _configDirty = false;
            ViewerKey.SaveConfig();
        }

        private void Update()
        {
            if (_configDirty && Time.unscaledTime >= _saveConfigAt) FlushConfigSave();
        }

        private void OnRenderImage(RenderTexture src, RenderTexture dst)
        {
            if (!Enabled || GraphicsQuality <= 0.001f || HomeMenu.Open || !_material || ViewerBoot.IsQuitting)
            {
                Graphics.Blit(src, dst);
                return;
            }

            bool isMoon = WorldTiles.Instance && WorldTiles.Instance.IsMoon;
            float q = GraphicsQuality;
            _material.SetFloat(SharpnessId, CasEnabled ? Sharpness * q : 0f);
            _material.SetFloat(AaStrengthId, FxaaEnabled ? AaStrength * q : 0f);
            _material.SetFloat(PostExposureId, FilmicEnabled ? ExposureEv * q : 0f);
            _material.SetFloat(ContrastId, (!isMoon && FilmicEnabled) ? Mathf.Lerp(1f, Contrast, q) : 1f);
            _material.SetFloat(SaturationId, (!isMoon && FilmicEnabled) ? Mathf.Lerp(1f, Saturation, q) : 1f);
            _material.SetFloat(TonemapAmountId, FilmicEnabled ? (isMoon ? 0.5f : TonemapAmount) * q : 0f);
            Graphics.Blit(src, dst, _material);
        }

        private void OnDestroy()
        {
            if (_configDirty) FlushConfigSave();
            if (Instance == this) Instance = null;
            if (_material)
            {
                DestroyImmediate(_material);
                _material = null;
            }
        }
    }
}
