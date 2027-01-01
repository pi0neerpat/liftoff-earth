using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace LiftoffPassthru
{
    [DefaultExecutionOrder(100)]
    public sealed class EnvironmentController : MonoBehaviour
    {
        public enum SkyPreset { Clear, PartlyCloudy, Overcast, Hazy }

        public static EnvironmentController Instance { get; private set; }

        private const float Dawn = 6.15f, Day = 15.5f, Golden = 17.55f, Dusk = 18.70f, Night = 23f;
        private float _timeOfDayHours = Day;

        private readonly struct TimePalette
        {
            public readonly float Hour, Exposure, Stars;
            public readonly Color Zenith, Horizon, Tint;

            public TimePalette(float hour, Color zenith, Color horizon, Color tint, float exposure, float stars)
            {
                Hour = hour;
                Zenith = zenith;
                Horizon = horizon;
                Tint = tint;
                Exposure = exposure;
                Stars = stars;
            }
        }

        private static readonly TimePalette[] TimePalettes =
        {
            new TimePalette(Dawn, new Color(0.24f, 0.34f, 0.58f), new Color(0.95f, 0.62f, 0.64f), new Color(0.96f, 0.84f, 0.86f), 0.74f, 0f),
            new TimePalette(Day, new Color(0.11f, 0.35f, 0.78f), new Color(0.52f, 0.72f, 0.89f), new Color(1.0f, 0.985f, 0.96f), 1.0f, 0f),
            new TimePalette(Golden, new Color(0.19f, 0.33f, 0.58f), new Color(0.98f, 0.56f, 0.24f), new Color(1.05f, 0.82f, 0.58f), 0.82f, 0f),
            new TimePalette(Dusk, new Color(0.07f, 0.10f, 0.26f), new Color(0.48f, 0.24f, 0.42f), new Color(0.66f, 0.62f, 0.82f), 0.46f, 0.35f),
            new TimePalette(Night, new Color(0.012f, 0.020f, 0.055f), new Color(0.035f, 0.055f, 0.11f), new Color(0.45f, 0.60f, 0.88f), 0.16f, 1f),
        };

        public SkyPreset Sky { get; set; } = SkyPreset.PartlyCloudy;
        public float TimeOfDayHours
        {
            get => _timeOfDayHours;
            set => _timeOfDayHours = float.IsNaN(value) ? Day : Mathf.Clamp(value, 0f, 24f);
        }
        public bool FogEnabled { get; set; } = true;
        public bool HeadlightEnabled { get; set; }
        public bool HeadlightAuto { get; set; } = true;
        public bool IsDark => TimeOfDayHours < 6f || TimeOfDayHours >= Dusk;
        public bool IsHeadlightActive => !_isMoon && (HeadlightEnabled || (HeadlightAuto && IsDark));
        public Material TerrainMaterial { get; private set; }
        public Material SkyMaterial { get; private set; }

        public string CurrentTimePresetName
        {
            get
            {
                if (Mathf.Approximately(TimeOfDayHours, Dawn)) return "Dawn";
                if (Mathf.Approximately(TimeOfDayHours, Day)) return "Day";
                if (Mathf.Approximately(TimeOfDayHours, Golden)) return "Golden";
                if (Mathf.Approximately(TimeOfDayHours, Dusk)) return "Dusk";
                if (Mathf.Approximately(TimeOfDayHours, Night)) return "Night";
                return "Custom";
            }
        }

        private static readonly int EnvTint = Shader.PropertyToID("_EnvTint");
        private static readonly int EnvExposure = Shader.PropertyToID("_EnvExposure");
        private static readonly int EnvNightAmount = Shader.PropertyToID("_EnvNightAmount");
        private static readonly int DroneLightPos = Shader.PropertyToID("_DroneLightPos");
        private static readonly int DroneLightDir = Shader.PropertyToID("_DroneLightDir");
        private static readonly int DroneLightParams = Shader.PropertyToID("_DroneLightParams");
        private static readonly int DroneLightColor = Shader.PropertyToID("_DroneLightColor");
        private static readonly int ZenithColor = Shader.PropertyToID("_ZenithColor");
        private static readonly int HorizonColor = Shader.PropertyToID("_HorizonColor");
        private static readonly int EnvFogColor = Shader.PropertyToID("_EnvFogColor");
        private static readonly int EnvFogParams = Shader.PropertyToID("_EnvFogParams");
        private static readonly int GroundColor = Shader.PropertyToID("_GroundColor");
        private static readonly int HorizonExponent = Shader.PropertyToID("_HorizonExponent");
        private static readonly int SunDir = Shader.PropertyToID("_SunDir");
        private static readonly int SunColor = Shader.PropertyToID("_SunColor");
        private static readonly int SunSize = Shader.PropertyToID("_SunSize");
        private static readonly int MoonColor = Shader.PropertyToID("_MoonColor");
        private static readonly int StarIntensity = Shader.PropertyToID("_StarIntensity");
        private static readonly int HazeAmount = Shader.PropertyToID("_HazeAmount");
        private static readonly int CloudCoverage = Shader.PropertyToID("_CloudCoverage");
        private static readonly int CloudSoftness = Shader.PropertyToID("_CloudSoftness");
        private static readonly int CloudColor = Shader.PropertyToID("_CloudColor");
        private static readonly int CloudShadowColor = Shader.PropertyToID("_CloudShadowColor");
        private static readonly int ArenaLightingFlags = Shader.PropertyToID("_ArenaLightingFlags");
        private static readonly int ArenaSkyColor = Shader.PropertyToID("_ArenaSkyColor");
        private static readonly int ArenaAmbientSky = Shader.PropertyToID("_ArenaAmbientSky");
        private static readonly int ArenaHorizonColor = Shader.PropertyToID("_ArenaHorizonColor");
        private static readonly int ArenaGroundBounce = Shader.PropertyToID("_ArenaGroundBounce");
        private static readonly int ArenaSunDir = Shader.PropertyToID("_ArenaSunDir");
        private static readonly int ArenaFogHeightParams = Shader.PropertyToID("_ArenaFogHeightParams");
        private static readonly int ArenaSunColor = Shader.PropertyToID("_ArenaSunColor");

        private static readonly Vector4 HeadlightBeam = new Vector4(110f, 0.883f, 2.3f, 0.966f);
        private static readonly Color HeadlightColor = new Color(1f, 0.88f, 0.73f);

        private Material _originalSky;
        private DefaultReflectionMode _originalReflectionMode;
        private float _originalReflectionIntensity;
        private AmbientMode _originalAmbient;
        private Color _originalSkyColor, _originalEquator, _originalGround;
        private bool _iblActive;
        private int _shadowLevel = -1;
        private Light _shadowSun;
        private SkyPreset _iblSky;
        private float _iblTime;
        private Light _sun;
        private Camera _camera;
        private bool _isMoon, _appliedFog, _appliedHomeOpen;
        private bool _shutdown;
        public float FogEndDistance { get; private set; } = 1600f;
        private SkyPreset _appliedSky;
        private float _appliedTime;

        private void Awake()
        {
            if (Instance && Instance != this)
            {
                Destroy(this);
                return;
            }

            Instance = this;
            _originalSky = RenderSettings.skybox;
            _originalReflectionMode = RenderSettings.defaultReflectionMode;
            _originalReflectionIntensity = RenderSettings.reflectionIntensity;
            _originalAmbient = RenderSettings.ambientMode;
            _originalSkyColor = RenderSettings.ambientSkyColor;
            _originalEquator = RenderSettings.ambientEquatorColor;
            _originalGround = RenderSettings.ambientGroundColor;
            ArenaDebugConfig.OnChanged -= ApplyAll;
            ArenaDebugConfig.OnChanged += ApplyAll;
            var terrainShader = Shader.Find("Liftoff/CesiumMatteTerrain");
            if (terrainShader && terrainShader.isSupported) TerrainMaterial = new Material(terrainShader);
            var skyShader = Shader.Find("Liftoff/FpvSky");
            if (skyShader && skyShader.isSupported) SkyMaterial = new Material(skyShader);
            ApplyAll();
        }

        internal static Light FindSun()
        {
            var sun = RenderSettings.sun;
            if (sun && sun.type == LightType.Directional && sun.name != "HomeSun") return sun;
            foreach (var light in FindObjectsOfType<Light>())
            {
                if (light.type != LightType.Directional || light.name == "HomeSun") continue;
                return light;
            }
            return null;
        }

        private void Start()
        {
            _sun = FindSun();
            if (_sun) RenderSettings.sun = _sun;
            ApplyAll();
        }

        internal void ApplyQualityFromConfig()
        {
            int level = ArenaDebugConfig.ShadowQualityLevel;
            var quality = level == 0 ? ShadowQuality.Disable :
                level == 1 ? ShadowQuality.HardOnly : ShadowQuality.All;
            if (_shadowLevel != level || _shadowSun != _sun || QualitySettings.shadows != quality)
            {
                _shadowLevel = level;
                _shadowSun = _sun;
                QualitySettings.shadows = quality;
                if (level > 0)
                {
                    QualitySettings.shadowCascades = level == 1 ? 1 : 4;
                    QualitySettings.shadowDistance = level == 1 ? 75f : level == 2 ? 90f : 180f;
                    QualitySettings.shadowResolution = level == 1 ? ShadowResolution.Medium :
                        level == 2 ? ShadowResolution.High : ShadowResolution.VeryHigh;
                }
                QualitySettings.shadowCascade2Split = 0.22f;
                QualitySettings.shadowCascade4Split = new Vector3(0.08f, 0.22f, 0.48f);
                QualitySettings.shadowNearPlaneOffset = 2f;
                if (_sun)
                {
                    _sun.shadows = level == 0 ? LightShadows.None : level == 1 ? LightShadows.Hard : LightShadows.Soft;
                    _sun.shadowBias = 0.02f;
                    _sun.shadowNormalBias = 0.18f;
                    _sun.shadowStrength = 0.62f;
                }
            }
            if (QualitySettings.antiAliasing != ArenaDebugConfig.MsaaLevel)
                QualitySettings.antiAliasing = ArenaDebugConfig.MsaaLevel;

            if (_isMoon || !ArenaDebugConfig.SkyIblReflections)
            {
                RenderSettings.reflectionIntensity = 0f;
                _iblActive = false;
                return;
            }
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.reflectionIntensity = 0.85f;
            // Ignore sub-minute slider jitter and unrelated menu changes.
            if (_iblActive && _iblSky == Sky && Mathf.Abs(_iblTime - TimeOfDayHours) < 1f / 60f) return;
            _iblActive = true;
            _iblSky = Sky;
            _iblTime = TimeOfDayHours;
            try { DynamicGI.UpdateEnvironment(); }
            catch (Exception e) { Debug.LogWarning($"Sky reflection update failed: {e.Message}"); }
        }

        private void RestoreAmbient()
        {
            RenderSettings.ambientMode = _originalAmbient;
            RenderSettings.ambientSkyColor = _originalSkyColor;
            RenderSettings.ambientEquatorColor = _originalEquator;
            RenderSettings.ambientGroundColor = _originalGround;
        }

        private void ApplyArenaLighting(Color zenith, Color horizon, Color groundBounce,
            Vector3 sunDirection, float daylight, Color sunColor)
        {
            Shader.SetGlobalVector(ArenaLightingFlags, new Vector4(ArenaDebugConfig.LinearFilmicLighting ? 1f : 0f,
                (!_isMoon && ArenaDebugConfig.SkyIblReflections) ? 1f : 0f, ArenaDebugConfig.BuildingPolish ? 1f : 0f, 0f));
            // Global colors bypass the sky material's sRGB-to-linear conversion.
            Shader.SetGlobalColor(ArenaSkyColor, zenith.linear);
            Color diffuseSky = Color.Lerp(horizon, zenith, 0.25f);
            float skyLuma = diffuseSky.r * 0.2126f + diffuseSky.g * 0.7152f + diffuseSky.b * 0.0722f;
            diffuseSky = Color.Lerp(new Color(skyLuma, skyLuma, skyLuma), diffuseSky, 0.42f);
            Shader.SetGlobalColor(ArenaAmbientSky, diffuseSky.linear);
            Shader.SetGlobalColor(ArenaHorizonColor, horizon.linear);
            Shader.SetGlobalColor(ArenaGroundBounce, groundBounce.linear);
            Shader.SetGlobalVector(ArenaSunDir, new Vector4(sunDirection.x, sunDirection.y, sunDirection.z, daylight));
            Shader.SetGlobalVector(ArenaSunColor, new Vector4(sunColor.r, sunColor.g, sunColor.b, 1f));
            if (!_isMoon && ArenaDebugConfig.LinearFilmicLighting)
            {
                RenderSettings.ambientMode = AmbientMode.Trilight;
                RenderSettings.ambientSkyColor = diffuseSky;
                RenderSettings.ambientEquatorColor = horizon;
                RenderSettings.ambientGroundColor = groundBounce;
            }
            else RestoreAmbient();
            ApplyQualityFromConfig();
        }

        public void SetTimePreset(string name)
        {
            if (string.Equals(name, "Dawn", StringComparison.OrdinalIgnoreCase)) SetTimeOfDay(Dawn);
            else if (string.Equals(name, "Day", StringComparison.OrdinalIgnoreCase)) SetTimeOfDay(Day);
            else if (string.Equals(name, "Golden", StringComparison.OrdinalIgnoreCase)) SetTimeOfDay(Golden);
            else if (string.Equals(name, "Dusk", StringComparison.OrdinalIgnoreCase)) SetTimeOfDay(Dusk);
            else if (string.Equals(name, "Night", StringComparison.OrdinalIgnoreCase)) SetTimeOfDay(Night);
        }

        public void SetSky(SkyPreset preset)
        {
            Sky = preset;
            ApplyAll();
        }

        public void SetTimeOfDay(float hours)
        {
            TimeOfDayHours = hours;
            ApplyAll();
        }

        public void SetFogEnabled(bool enabled)
        {
            FogEnabled = enabled;
            ApplyAll();
        }

        public void SetHeadlight(bool enabled)
        {
            HeadlightAuto = false;
            HeadlightEnabled = enabled;
            ApplyHeadlight();
        }

        public void ToggleHeadlight() => SetHeadlight(!IsHeadlightActive);

        private static bool OnMoon => WorldTiles.Instance && WorldTiles.Instance.IsMoon;

        private void Update()
        {
            if (_shutdown || ViewerBoot.IsQuitting) return;
            if (_isMoon != OnMoon || _appliedSky != Sky || _appliedHomeOpen != HomeMenu.Open ||
                _appliedTime != TimeOfDayHours || _appliedFog != FogEnabled)
                ApplyAll();
        }

        private void LateUpdate() => ApplyHeadlight();

        public void ApplyAll()
        {
            if (_shutdown || ViewerBoot.IsQuitting) return;
            _isMoon = OnMoon;
            _appliedSky = Sky;
            _appliedTime = TimeOfDayHours;
            _appliedFog = FogEnabled;
            _appliedHomeOpen = HomeMenu.Open;
            if (!_sun && RenderSettings.sun) _sun = FindSun();

            float hour = Mathf.Repeat(TimeOfDayHours, 24f);
            float phase = (hour - 6f) * (Mathf.PI / 12f);
            // Keep midnight inside the Night-to-Dawn segment.
            if (hour < Dawn) hour += 24f;
            int paletteIndex = 0;
            while (paletteIndex < TimePalettes.Length - 1 && hour >= TimePalettes[paletteIndex + 1].Hour)
                paletteIndex++;
            var from = TimePalettes[paletteIndex];
            var to = TimePalettes[(paletteIndex + 1) % TimePalettes.Length];
            float endHour = to.Hour > from.Hour ? to.Hour : to.Hour + 24f;
            float blend = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(from.Hour, endHour, hour));
            Color zenith = Color.Lerp(from.Zenith, to.Zenith, blend);
            Color horizon = Color.Lerp(from.Horizon, to.Horizon, blend);
            Color terrainTint = Color.Lerp(from.Tint, to.Tint, blend);
            float exposure = Mathf.Lerp(from.Exposure, to.Exposure, blend);
            float stars = Mathf.Lerp(from.Stars, to.Stars, blend);

            var sunDirection = new Vector3(Mathf.Cos(phase), Mathf.Sin(phase), 0.28f).normalized;
            float daylight = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.16f, 0.32f, sunDirection.y));
            float night = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.32f, 0.03f, sunDirection.y));
            float twilight = (1f - daylight) * (1f - night);
            Color warm = new Color(1f, 0.61f, 0.37f);
            Color nightTint = new Color(0.43f, 0.61f, 0.88f);
            Color sunTint = Color.Lerp(Color.white, warm, twilight);
            float terrainCloudShade, haze = 0f, fogStart, fogEnd;
            float cloudCoverage = 0f, cloudSoftness = 0.13f;
            Color cloudLight = new Color(1.0f, 0.96f, 0.88f);
            Color cloudShadow = new Color(0.57f, 0.64f, 0.74f);
            switch (Sky)
            {
                case SkyPreset.Clear:
                    terrainCloudShade = 0f; fogStart = 380f; fogEnd = 1650f;
                    break;
                case SkyPreset.Overcast:
                    terrainCloudShade = 0.30f; fogStart = 320f; fogEnd = 1550f;
                    cloudCoverage = 0.85f; cloudSoftness = 0.23f;
                    cloudLight = new Color(0.92f, 0.94f, 0.98f);
                    cloudShadow = new Color(0.40f, 0.46f, 0.55f);
                    break;
                case SkyPreset.Hazy:
                    terrainCloudShade = 0f; haze = 1f; fogStart = 110f; fogEnd = 600f;
                    break;
                default:
                    terrainCloudShade = 0.14f; fogStart = 350f; fogEnd = 1600f;
                    cloudCoverage = 0.48f;
                    break;
            }

            Color sunColor = sunTint * ((1f - night) * (1.7f - haze));
            if (!_isMoon && Sky == SkyPreset.Overcast)
            {
                zenith = MuteSkyColor(zenith);
                horizon = MuteSkyColor(horizon);
                sunColor = Color.Lerp(sunColor, new Color(0.78f, 0.82f, 0.88f) * (1f - night), 0.40f);
            }
            if (_isMoon)
            {
                RenderSettings.skybox = null;
                RenderSettings.fog = false;
                FogEndDistance = 0f;
                Shader.SetGlobalColor(EnvFogColor, Color.clear);
                Shader.SetGlobalVector(EnvFogParams, Vector4.zero);
                Shader.SetGlobalVector(ArenaFogHeightParams, Vector4.zero);
                Shader.SetGlobalColor(EnvTint, Color.white);
                Shader.SetGlobalFloat(EnvExposure, 1f);
                Shader.SetGlobalFloat(EnvNightAmount, 0f);
                if (_sun)
                {
                    _sun.color = Color.white;
                    _sun.intensity = 1f;
                    _sun.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
                }
                ApplyArenaLighting(Color.gray, Color.gray, Color.gray, _sun ? -_sun.transform.forward : Vector3.up,
                    0f, Color.black);
                ApplyHeadlight();
                return;
            }

            RenderSettings.skybox = SkyMaterial ? SkyMaterial : _originalSky;
            RenderSettings.fog = FogEnabled;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = horizon;
            RenderSettings.fogStartDistance = fogStart;
            RenderSettings.fogEndDistance = fogEnd;
            FogEndDistance = fogEnd;
            Shader.SetGlobalColor(EnvFogColor, horizon.linear);
            Shader.SetGlobalVector(ArenaFogHeightParams, new Vector4(0f, 0.0085f,
                Mathf.Lerp(0.32f, 0.58f, haze) * daylight, Mathf.Lerp(0.55f, 1.85f, haze)));
            Shader.SetGlobalVector(EnvFogParams, new Vector4(fogStart, fogEnd, FogEnabled ? 1f : 0f, haze));

            Shader.SetGlobalColor(EnvTint, terrainTint);
            Shader.SetGlobalFloat(EnvExposure, exposure);
            Shader.SetGlobalFloat(EnvNightAmount, night);

            Vector3 activeDirection = sunDirection.y < 0f ? -sunDirection : sunDirection;
            Color activeTint = Color.Lerp(sunTint, nightTint, night);
            float intensity = Mathf.Lerp(0.14f, 1f - 0.45f * haze - terrainCloudShade, daylight);
            if (_sun)
            {
                _sun.transform.rotation = Quaternion.LookRotation(-activeDirection);
                _sun.color = activeTint;
                _sun.intensity = intensity;
            }

            if (SkyMaterial)
            {
                SkyMaterial.SetColor(ZenithColor, zenith);
                SkyMaterial.SetColor(HorizonColor, horizon);
                SkyMaterial.SetColor(GroundColor, horizon * 0.48f);
                SkyMaterial.SetFloat(HorizonExponent, Mathf.Lerp(0.55f, 1.85f, haze));
                SkyMaterial.SetVector(SunDir, sunDirection);
                SkyMaterial.SetColor(SunColor, sunColor);
                SkyMaterial.SetFloat(SunSize, 0.014f);
                SkyMaterial.SetColor(MoonColor, nightTint * night);
                SkyMaterial.SetFloat(StarIntensity, stars);
                SkyMaterial.SetFloat(HazeAmount, haze);
                SkyMaterial.SetFloat(CloudCoverage, _appliedHomeOpen ? 0f : cloudCoverage);
                SkyMaterial.SetFloat(CloudSoftness, cloudSoftness);
                Color warmLight = Color.Lerp(cloudLight, Color.Lerp(cloudLight, sunColor, 0.55f), twilight * 0.85f);
                Color moonlight = Color.Lerp(zenith, horizon, 0.35f) * 0.34f;
                SkyMaterial.SetColor(CloudColor, Color.Lerp(moonlight, warmLight,
                    Mathf.Clamp01(daylight + twilight * 0.78f)));
                SkyMaterial.SetColor(CloudShadowColor, Color.Lerp(cloudShadow, zenith * 0.48f, night));
            }
            Color groundBounce = Color.Lerp(horizon, terrainTint * exposure, 0.45f) * 0.48f;
            ApplyArenaLighting(zenith, horizon, groundBounce, activeDirection, daylight, activeTint.linear * (intensity * 1.25f));
            ApplyHeadlight();
        }

        private void ApplyHeadlight()
        {
            if (_shutdown || ViewerBoot.IsQuitting) return;
            if (IsHeadlightActive && !_camera) _camera = Camera.main;
            if (!IsHeadlightActive || !_camera)
            {
                Shader.SetGlobalVector(DroneLightParams, Vector4.zero);
                return;
            }

            Transform view = _camera.transform;
            Shader.SetGlobalVector(DroneLightPos, view.position);
            Shader.SetGlobalVector(DroneLightDir, view.forward);
            Shader.SetGlobalVector(DroneLightParams, HeadlightBeam);
            Shader.SetGlobalColor(DroneLightColor, HeadlightColor);
        }

        private static Color MuteSkyColor(Color color)
        {
            float gray = color.r * 0.30f + color.g * 0.59f + color.b * 0.11f;
            return Color.Lerp(color, new Color(gray * 0.94f, gray, gray * 1.06f, color.a), 0.38f);
        }

        internal void Shutdown()
        {
            if (_shutdown || Instance != this) return;
            _shutdown = true;
            ArenaDebugConfig.OnChanged -= ApplyAll;
            Instance = null;
            Shader.SetGlobalVector(ArenaLightingFlags, Vector4.zero);
            Shader.SetGlobalVector(ArenaFogHeightParams, Vector4.zero);
            RenderSettings.defaultReflectionMode = _originalReflectionMode;
            RenderSettings.reflectionIntensity = _originalReflectionIntensity;
            RestoreAmbient();
            Shader.SetGlobalVector(DroneLightParams, Vector4.zero);
            Shader.SetGlobalVector(EnvFogParams, Vector4.zero);
            Shader.SetGlobalColor(EnvFogColor, Color.clear);
            if ((SkyMaterial && RenderSettings.skybox == SkyMaterial) || (_isMoon && !RenderSettings.skybox))
                RenderSettings.skybox = _originalSky ? _originalSky : null;
            if (TerrainMaterial) { DestroyImmediate(TerrainMaterial); TerrainMaterial = null; }
            if (SkyMaterial) { DestroyImmediate(SkyMaterial); SkyMaterial = null; }
        }

        private void OnDestroy() => Shutdown();
    }
}
