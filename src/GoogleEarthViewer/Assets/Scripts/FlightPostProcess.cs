using UnityEngine;

namespace LiftoffPassthru
{
    internal enum GraphicsTier { Off = 0, Low = 1, Medium = 2, High = 3 }

    internal readonly struct FlightGraphicsFrame
    {
        public readonly GraphicsTier Tier;
        public readonly bool AoEnabled;
        public readonly int AoSamples;
        public readonly float AoIntensity;
        public readonly float AoRadius;
        public readonly bool BloomEnabled;
        public readonly int BloomLevels;
        public readonly float BloomIntensity;
        public readonly float BloomThreshold;
        public readonly float BloomKnee;
        public readonly bool UseDepth;

        public FlightGraphicsFrame(
            GraphicsTier tier,
            bool aoEnabled, int aoSamples, float aoIntensity, float aoRadius,
            bool bloomEnabled, int bloomLevels, float bloomIntensity, float bloomThreshold, float bloomKnee)
        {
            Tier = tier;
            AoEnabled = aoEnabled;
            AoSamples = aoSamples;
            AoIntensity = aoIntensity;
            AoRadius = aoRadius;
            BloomEnabled = bloomEnabled;
            BloomLevels = bloomLevels;
            BloomIntensity = bloomIntensity;
            BloomThreshold = bloomThreshold;
            BloomKnee = bloomKnee;
            UseDepth = aoEnabled;
        }
    }

    /// <summary>
    /// Prepares the flight camera's material for the URP FlightPostProcessFeature.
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
        private static readonly int AoParamsId = Shader.PropertyToID("_AoParams");
        private static readonly int BloomParamsId = Shader.PropertyToID("_BloomParams");

        internal const float DefaultExposureEv = 0f;
        internal const float DefaultContrast = 1.03f;
        internal const float DefaultSaturation = 1.04f;
        internal const float DefaultSharpness = 0.22f;

        private Camera _cam;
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

        public GraphicsTier CurrentTier { get; private set; } = GraphicsTier.High;
        public bool AoEnabled { get; set; } = true;
        private float _aoIntensity = 0.30f;
        private float _aoRadius = 1.20f;
        public float AoIntensity { get => _aoIntensity; set => _aoIntensity = Mathf.Clamp(value, 0f, 0.55f); }
        public float AoRadius { get => _aoRadius; set => _aoRadius = Mathf.Clamp(value, 0.25f, 3.0f); }
        public bool BloomEnabled { get; set; } = true;
        private float _bloomIntensity = 0.20f;
        private float _bloomThreshold = 0.65f;
        public float BloomIntensity { get => _bloomIntensity; set => _bloomIntensity = Mathf.Clamp(value, 0f, 0.50f); }
        public float BloomThreshold { get => _bloomThreshold; set => _bloomThreshold = Mathf.Clamp(value, 0.40f, 1.0f); }

        internal void SetAoEnabled(bool enabled) => AoEnabled = enabled;
        internal void SetAoIntensity(float value) => AoIntensity = value;
        internal void SetAoRadius(float value) => AoRadius = value;
        internal void SetBloomEnabled(bool enabled) => BloomEnabled = enabled;
        internal void SetBloomIntensity(float value) => BloomIntensity = value;
        internal void SetBloomThreshold(float value) => BloomThreshold = value;

        private void Awake()
        {
            if (Instance && Instance != this)
            {
                Destroy(this);
                return;
            }

            Instance = this;
            _cam = GetComponent<Camera>();
            var shader = Shader.Find("Liftoff/FlightPostProcess");
            if (shader && shader.isSupported)
                _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            ApplyConfig(ViewerKey.Config);
        }

        internal void ApplyConfig(ViewerConfig config)
        {
            if (config == null) return;
            ExposureEv = Mathf.Clamp(config.exposureOffset, -1.5f, 1.5f);
            Contrast = Mathf.Clamp(config.contrast, 0.8f, 1.35f);
            Saturation = Mathf.Clamp(config.saturation, 0.5f, 1.5f);
            Sharpness = Mathf.Clamp01(config.sharpness);
            var tier = (GraphicsTier)ViewerConfig.GraphicsQualityToTier(config.graphicsQuality);
            ApplyTierDefaults(tier);
            Enabled = config.postProcessing && tier != GraphicsTier.Off;
        }

        private void ApplyTierDefaults(GraphicsTier tier)
        {
            CurrentTier = tier;
            GraphicsQuality = ViewerConfig.TierToGraphicsQuality((int)tier);
            bool high = tier == GraphicsTier.High;
            // Low keeps Medium values for manual AO and Bloom overrides.
            AoEnabled = BloomEnabled = high || tier == GraphicsTier.Medium;
            AoIntensity = high ? 0.30f : 0.20f;
            AoRadius = high ? 1.20f : 0.85f;
            BloomIntensity = high ? 0.20f : 0.14f;
            BloomThreshold = high ? 0.65f : 0.76f;
        }

        public void SetGraphicsTier(GraphicsTier tier, bool save = true)
        {
            ApplyTierDefaults(tier);
            ViewerKey.Config.graphicsQuality = GraphicsQuality;
            ViewerKey.Config.postProcessing = Enabled = tier != GraphicsTier.Off;
            SetFeatureToggles(tier != GraphicsTier.Off);
            EnvironmentController.Instance?.ApplyTerrainEnhancements();
            if (save) FlushConfigSave();
        }

        internal void SetGraphicsQuality(float quality)
        {
            var nextTier = (GraphicsTier)ViewerConfig.GraphicsQualityToTier(quality);
            if (nextTier == CurrentTier) return;
            SetGraphicsTier(nextTier, save: false);
            ScheduleConfigSave();
        }

        private void SetFeatureToggles(bool enabled)
        {
            FxaaEnabled = CasEnabled = FilmicEnabled = enabled;
            var env = EnvironmentController.Instance;
            if (!env) return;
            env.TerrainClarityEnabled = env.TriplanarDetailEnabled = enabled;
            env.WaterReflectionsEnabled = env.HeightFogEnabled = enabled;
        }

        internal void ApplyClassicOff()
        {
            SetFeatureToggles(false);
            SetGraphicsTier(GraphicsTier.Off, save: true);
        }

        internal void ApplyEnhancedAll()
        {
            SetFeatureToggles(true);
            SetGraphicsTier(GraphicsTier.High, save: true);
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
            if (CurrentTier != GraphicsTier.Off) SetFeatureToggles(true);
            ApplyTierDefaults(CurrentTier);
            EnvironmentController.Instance?.ApplyTerrainEnhancements();
            FlushConfigSave();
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

        public bool TryPrepare(Camera cam, out Material mat) => TryPrepare(cam, out mat, out _);

        public bool TryPrepare(Camera cam, out Material mat, out FlightGraphicsFrame frame)
        {
            mat = null;
            frame = default;
            if (!Enabled || CurrentTier == GraphicsTier.Off || HomeMenu.Open || ViewerBoot.IsQuitting || cam != _cam || !_material)
                return false;

            bool isMoon = (WorldTiles.Instance && WorldTiles.Instance.IsMoon) ||
                          (EnvironmentController.Instance && EnvironmentController.Instance.IsMoon);
            var (fxaaWeight, casWeight, filmicWeight, aoSamples, bloomLevels) = CurrentTier switch
            {
                GraphicsTier.Low => (0.60f, 0.50f, 0.40f, 6, 2),
                GraphicsTier.Medium => (0.85f, 0.80f, 0.75f, 6, 2),
                GraphicsTier.High => (1.00f, 1.00f, 1.00f, 8, 3),
                _ => (0f, 0f, 0f, 0, 0)
            };
            bool aoOn = !isMoon && AoEnabled && AoIntensity > 0.001f;
            bool bloomOn = !isMoon && BloomEnabled && BloomIntensity > 0.001f;
            float bloomThreshold = Mathf.Clamp(BloomThreshold, 0.40f, 1.0f);
            float bloomKnee = bloomThreshold * 0.5f;
            frame = new FlightGraphicsFrame(CurrentTier,
                aoOn, aoOn ? aoSamples : 0, aoOn ? AoIntensity : 0f, AoRadius,
                bloomOn, bloomOn ? bloomLevels : 0, bloomOn ? BloomIntensity : 0f, bloomThreshold, bloomKnee);

            _material.SetFloat(SharpnessId, CasEnabled ? Sharpness * casWeight : 0f);
            _material.SetFloat(AaStrengthId, FxaaEnabled ? AaStrength * fxaaWeight : 0f);
            _material.SetFloat(PostExposureId, FilmicEnabled ? ExposureEv * filmicWeight : 0f);
            _material.SetFloat(ContrastId, (!isMoon && FilmicEnabled) ? Mathf.Lerp(1f, Contrast, filmicWeight) : 1f);
            _material.SetFloat(SaturationId, (!isMoon && FilmicEnabled) ? Mathf.Lerp(1f, Saturation, filmicWeight) : 1f);
            _material.SetFloat(TonemapAmountId, FilmicEnabled ? (isMoon ? 0.5f : TonemapAmount) * filmicWeight : 0f);
            _material.SetVector(AoParamsId, new Vector4(frame.AoIntensity, frame.AoRadius, frame.AoSamples, aoOn ? 1f : 0f));
            _material.SetVector(BloomParamsId, new Vector4(bloomThreshold, bloomKnee, frame.BloomIntensity, bloomOn ? 0.50f : 0f));
            mat = _material;
            return true;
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
