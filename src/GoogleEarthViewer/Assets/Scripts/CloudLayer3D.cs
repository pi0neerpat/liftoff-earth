// Based on Sebastian Lague's Clouds project, adapted for a curved camera-centered shell.
// https://github.com/SebLague/Clouds
//
// MIT License
//
// Copyright (c) 2019 Sebastian Lague
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all
// copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
// SOFTWARE.
using UnityEngine;
using UnityEngine.Rendering;

namespace LiftoffPassthru
{
    // Queue the draw before PlaceThumbnailStore renders its camera in LateUpdate.
    [DefaultExecutionOrder(-100)]
    public sealed class CloudLayer3D : MonoBehaviour
    {
        private const float ShellRadius = 4500f;
        private static readonly int SunDir = Shader.PropertyToID("_SunDir");
        private static readonly int SunColor = Shader.PropertyToID("_SunColor");
        private static readonly int CloudLightColor = Shader.PropertyToID("_CloudLightColor");
        private static readonly int CloudShadowColor = Shader.PropertyToID("_CloudShadowColor");
        private static readonly int SkyHorizon = Shader.PropertyToID("_SkyHorizon");
        private static readonly int SkyZenith = Shader.PropertyToID("_SkyZenith");
        private static readonly int HazeAmount = Shader.PropertyToID("_HazeAmount");
        private static readonly int OvercastAmount = Shader.PropertyToID("_OvercastAmount");
        private static readonly int ShapeNoise = Shader.PropertyToID("_ShapeNoise3D");
        private static readonly int DetailNoise = Shader.PropertyToID("_DetailNoise3D");
        private static readonly int WeatherMap = Shader.PropertyToID("_WeatherMap2D");
        private static readonly int BlueNoise = Shader.PropertyToID("_BlueNoise2D");
        private static readonly int BaseElevation = Shader.PropertyToID("_BaseElevationY");
        private static readonly int BaseAltitude = Shader.PropertyToID("_BaseAltitude");
        private static readonly int TopAltitude = Shader.PropertyToID("_TopAltitude");
        private static readonly int Coverage = Shader.PropertyToID("_Coverage");
        private static readonly int DensityScale = Shader.PropertyToID("_DensityScale");
        private static readonly int WindOffset = Shader.PropertyToID("_WindOffset");
        private static readonly int WeatherPhase = Shader.PropertyToID("_WeatherPhase");

        private Mesh _volumeMesh;
        private Material _material;
        private Texture3D _shapeNoiseTex, _detailNoiseTex;
        private Texture2D _weatherMap, _blueNoise;
        private Camera _camera;
        private Vector3 _sunDirection;
        private Color _sunColor, _cloudLight, _cloudShadow, _horizon, _zenith;
        private float _daylight, _twilight, _night, _haze, _baseElevationY, _groundTargetY, _nextGroundProbe;
        private float _windTime;
        private float _lastLatitude = float.NaN, _lastLongitude = float.NaN;
        private EnvironmentController.SkyPreset _sky;
        private bool _isMoon, _configured, _shutdown, _cloudRenderLogged, _baseElevationSet, _groundLatched;

        internal bool ShaderSupported => _material != null && _shapeNoiseTex != null && _detailNoiseTex != null;
        internal int LastRenderedPuffCount { get; private set; }
        internal float BaseAltitudeMeters { get; private set; }
        internal float TopAltitudeMeters { get; private set; }

        public void Configure(bool isMoon, EnvironmentController.SkyPreset sky, Vector3 sunDirection,
            Color sunColor, Color zenith, Color horizon, Color cloudLight, Color cloudShadow,
            float daylight, float twilight, float night, float haze)
        {
            if (_shutdown || ViewerBoot.IsQuitting) return;
            _isMoon = isMoon;
            _sky = sky;
            _sunDirection = sunDirection.normalized;
            _sunColor = sunColor;
            _zenith = zenith;
            _horizon = horizon;
            _cloudLight = cloudLight;
            _cloudShadow = cloudShadow;
            _daylight = daylight;
            _twilight = twilight;
            _night = night;
            _haze = haze;
            _configured = true;
            SetPresetAltitudes();
            ApplyPalette();
        }

        private void Awake()
        {
            _camera = Camera.main;
            _volumeMesh = CreateSphereMesh();
            var shader = Shader.Find("Liftoff/CloudPuff");
            if (shader && shader.isSupported && SystemInfo.supports3DTextures)
            {
                CreateNoiseTextures(out _shapeNoiseTex, out _detailNoiseTex);
                _weatherMap = CreateWeatherMap();
                _blueNoise = CreateBlueNoise();
                _material = new Material(shader) { name = "Cloud Shell Material" };
                _material.SetTexture(ShapeNoise, _shapeNoiseTex);
                _material.SetTexture(DetailNoise, _detailNoiseTex);
                _material.SetTexture(WeatherMap, _weatherMap);
                _material.SetTexture(BlueNoise, _blueNoise);
            }
            Camera.onPreCull += PrepareCamera;
            if (_configured) ApplyPalette();
        }

        private static Mesh CreateSphereMesh()
        {
            const int latitude = 24, longitude = 48;
            var vertices = new Vector3[(latitude + 1) * (longitude + 1)];
            var indices = new int[latitude * longitude * 6];
            for (int y = 0; y <= latitude; y++)
            {
                float v = y / (float)latitude;
                float phi = v * Mathf.PI;
                for (int x = 0; x <= longitude; x++)
                {
                    float u = x / (float)longitude;
                    float theta = u * Mathf.PI * 2f;
                    vertices[y * (longitude + 1) + x] = new Vector3(
                        Mathf.Sin(phi) * Mathf.Cos(theta), Mathf.Cos(phi), Mathf.Sin(phi) * Mathf.Sin(theta)) * ShellRadius;
                }
            }
            int index = 0;
            for (int y = 0; y < latitude; y++)
                for (int x = 0; x < longitude; x++)
                {
                    int a = y * (longitude + 1) + x, b = a + longitude + 1;
                    indices[index++] = a; indices[index++] = a + 1; indices[index++] = b;
                    indices[index++] = a + 1; indices[index++] = b + 1; indices[index++] = b;
                }
            var mesh = new Mesh { name = "Cloud Shell Sphere" };
            mesh.vertices = vertices;
            mesh.triangles = indices;
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * (ShellRadius * 2.1f));
            mesh.UploadMeshData(true);
            return mesh;
        }

        private void SetPresetAltitudes()
        {
            switch (_sky)
            {
                case EnvironmentController.SkyPreset.Clear: BaseAltitudeMeters = 1300f; TopAltitudeMeters = 2050f; break;
                case EnvironmentController.SkyPreset.Hazy: BaseAltitudeMeters = 1200f; TopAltitudeMeters = 1950f; break;
                case EnvironmentController.SkyPreset.Overcast: BaseAltitudeMeters = 950f; TopAltitudeMeters = 1750f; break;
                default: BaseAltitudeMeters = 1050f; TopAltitudeMeters = 2150f; break;
            }
        }

        private void ApplyPalette()
        {
            if (!_material) return;
            _material.SetVector(SunDir, _sunDirection);
            _material.SetColor(SunColor, _sunColor);
            Color warmLight = Color.Lerp(_cloudLight, Color.Lerp(_cloudLight, _sunColor, 0.55f), _twilight * 0.85f);
            Color moonlight = Color.Lerp(_zenith, _horizon, 0.35f) * 0.34f;
            _material.SetColor(CloudLightColor, Color.Lerp(moonlight, warmLight,
                Mathf.Clamp01(_daylight + _twilight * 0.78f)));
            _material.SetColor(CloudShadowColor, Color.Lerp(_cloudShadow, _zenith * 0.48f, _night));
            _material.SetColor(SkyHorizon, _horizon);
            _material.SetColor(SkyZenith, _zenith);
            _material.SetFloat(HazeAmount, _haze);
            _material.SetFloat(OvercastAmount, _sky == EnvironmentController.SkyPreset.Overcast ? 1f
                : _sky == EnvironmentController.SkyPreset.PartlyCloudy ? 0.25f : 0f);
            _material.SetFloat(BaseAltitude, BaseAltitudeMeters);
            _material.SetFloat(TopAltitude, TopAltitudeMeters);
            _material.SetFloat(Coverage, _sky == EnvironmentController.SkyPreset.Clear ? 0.308f
                : _sky == EnvironmentController.SkyPreset.Overcast ? 0.55f
                : _sky == EnvironmentController.SkyPreset.Hazy ? 0.365f : 0.405f);
            _material.SetFloat(DensityScale, _sky == EnvironmentController.SkyPreset.Overcast ? 1.05f
                : _sky == EnvironmentController.SkyPreset.Hazy ? 0.70f : 0.90f);
            // Keep the cloud banks and breaks repeatable around the overview camera.
            _material.SetVector(WeatherPhase, new Vector4(0.173f, 0.619f, 0f, 0f));
        }

        private void LateUpdate()
        {
            LastRenderedPuffCount = 0;
            if (_shutdown || ViewerBoot.IsQuitting || !_configured || _isMoon || HomeMenu.Open) return;
            if (!_camera) _camera = Camera.main;
            if (!_material || !_camera || (_camera.cullingMask & 1) == 0)
            {
                if (FlightCamera.ViewerDiagnostics && !_cloudRenderLogged)
                {
                    Debug.LogFormat("ViewerDiagnostics clouds shader_ok={0} noise3d={1} base_m={2} top_m={3} rendered_puffs=0",
                        ShaderSupported, _shapeNoiseTex != null && _detailNoiseTex != null,
                        BaseAltitudeMeters, TopAltitudeMeters);
                    _cloudRenderLogged = true;
                }
                return;
            }
            WatchPlaceAndGround(_camera);
            float dt = HomeMenu.Paused ? Time.unscaledDeltaTime * 0.25f : Time.deltaTime;
            _windTime += dt;
            if (Mathf.Abs(_baseElevationY - _groundTargetY) > 0.05f)
                _baseElevationY = Mathf.MoveTowards(_baseElevationY, _groundTargetY, dt * 18f);

            _material.SetFloat(BaseElevation, _baseElevationY);
            _material.SetVector(WindOffset, new Vector4(_windTime * 3f, 0f, _windTime * 1.1f, 0f));

            _camera.depthTextureMode |= DepthTextureMode.Depth;
            Graphics.DrawMesh(_volumeMesh, Matrix4x4.TRS(_camera.transform.position, Quaternion.identity, Vector3.one),
                _material, 0, null, 0, null, ShadowCastingMode.Off, false, null, false);
            LastRenderedPuffCount = 1;
            if (FlightCamera.ViewerDiagnostics && !_cloudRenderLogged)
            {
                Debug.LogFormat("ViewerDiagnostics clouds shader_ok={0} noise3d={1} base_m={2} top_m={3} rendered_puffs={4}",
                    ShaderSupported, _shapeNoiseTex != null && _detailNoiseTex != null,
                    BaseAltitudeMeters, TopAltitudeMeters, LastRenderedPuffCount);
                _cloudRenderLogged = true;
            }
        }

        private void PrepareCamera(Camera camera)
        {
            if (camera && camera.name == "PlaceThumbnailCamera" && _material)
                camera.depthTextureMode |= DepthTextureMode.Depth;
        }

        private void WatchPlaceAndGround(Camera camera)
        {
            var world = WorldTiles.Instance;
            Vector3 camPos = camera.transform.position;
            if (world && world.Georeference)
            {
                float lat = (float)world.Georeference.latitude;
                float lon = (float)world.Georeference.longitude;
                bool changedPlace = float.IsNaN(_lastLatitude) || Mathf.Abs(lat - _lastLatitude) > 0.00005f
                    || Mathf.Abs(lon - _lastLongitude) > 0.00005f;
                if (changedPlace)
                {
                    _lastLatitude = lat;
                    _lastLongitude = lon;
                    _baseElevationY = _groundTargetY = camPos.y - 110f;
                    _baseElevationSet = true;
                    _groundLatched = false;
                    _nextGroundProbe = 0f;
                }
                if (!_groundLatched && Time.unscaledTime >= _nextGroundProbe)
                {
                    _nextGroundProbe = Time.unscaledTime + 0.5f;
                    if (WorldTiles.OverviewGroundAt(out float groundY, out _))
                    {
                        _groundTargetY = groundY;
                        _groundLatched = true;
                    }
                }
            }
            if (!_baseElevationSet)
            {
                _baseElevationY = _groundTargetY = camPos.y - 110f;
                _baseElevationSet = true;
            }
        }

        private static void CreateNoiseTextures(out Texture3D shapeTexture, out Texture3D detailTexture)
        {
            const int size = 64, detailSize = size / 2;
            var shapePixels = new Color32[size * size * size];
            var detailPixels = new Color32[detailSize * detailSize * detailSize];
            int[] frequencies = { 4, 8, 16, 32, 12, 24 };
            var features = new Vector3[frequencies.Length][];
            for (int i = 0; i < frequencies.Length; i++) features[i] = CreateFeatures(frequencies[i]);

            for (int z = 0; z < size; z++)
                for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                    {
                        float px = x / (float)size, py = y / (float)size, pz = z / (float)size;
                        float w8 = Worley(px, py, pz, 8, features[1]);
                        float w16 = Worley(px, py, pz, 16, features[2]);
                        float w32 = Worley(px, py, pz, 32, features[3]);
                        if ((x & 1) == 0 && (y & 1) == 0 && (z & 1) == 0)
                        {
                            int detailIndex = x / 2 + y / 2 * detailSize + z / 2 * detailSize * detailSize;
                            detailPixels[detailIndex] = new Color32(
                                (byte)(w8 * 255f), (byte)(w16 * 255f), (byte)(w32 * 255f), 255);
                        }

                        float w4 = Worley(px, py, pz, 4, features[0]);
                        float w12 = Worley(px, py, pz, 12, features[4]);
                        float w24 = Worley(px, py, pz, 24, features[5]);
                        float g = (w4 + w8 * 0.65f + w16 * 0.4225f) / 2.0725f;
                        float b = (w8 + w16 * 0.55f + w32 * 0.3025f) / 1.8525f;
                        float a = w12 * 0.65f + w24 * 0.35f;
                        float perlin = Perlin(px, py, pz, 4) * 0.55f
                            + Perlin(px, py, pz, 8) * 0.30f + Perlin(px, py, pz, 16) * 0.15f;
                        float r = Mathf.Lerp(g, 1f, perlin);
                        int index = x + y * size + z * size * size;
                        shapePixels[index] = new Color32((byte)(r * 255f), (byte)(g * 255f),
                            (byte)(b * 255f), (byte)(a * 255f));
                    }

            shapeTexture = CreateTexture3D(size, shapePixels, "Cloud Shape Noise");
            detailTexture = CreateTexture3D(detailSize, detailPixels, "Cloud Detail Noise");
        }

        private static Texture3D CreateTexture3D(int size, Color32[] pixels, string textureName)
        {
            var texture = new Texture3D(size, size, size, TextureFormat.RGBA32, false)
            {
                name = textureName,
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear
            };
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        private static Texture2D CreateWeatherMap()
        {
            const int size = 256;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size, v = y / (float)size;
                    float broad = Perlin2D(u, v, 4) * 0.62f + Perlin2D(u, v, 8) * 0.25f + Perlin2D(u, v, 16) * 0.13f;
                    float cells = 1f - Worley2D(u, v, 8);
                    float bank = Mathf.Clamp01(broad * 0.72f + cells * 0.28f);
                    float type = Mathf.Clamp01(0.35f + Perlin2D(u + 0.19f, v + 0.31f, 4) * 0.65f);
                    float thickness = Mathf.Clamp01(0.25f + broad * 0.75f);
                    pixels[x + y * size] = new Color32((byte)(bank * 255f), (byte)(type * 255f),
                        (byte)(thickness * 255f), 255);
                }
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false, true)
            {
                name = "Cloud Weather Map", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear
            };
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        private static Texture2D CreateBlueNoise()
        {
            const int size = 64;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float interleaved = Mathf.Repeat(52.9829189f
                        * Mathf.Repeat(0.06711056f * x + 0.00583715f * y, 1f), 1f);
                    pixels[x + y * size] = new Color32((byte)(interleaved * 255f), 0, 0, 255);
                }
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false, true)
            {
                name = "Cloud Dither", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Point
            };
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        private static Vector3[] CreateFeatures(int frequency)
        {
            var features = new Vector3[frequency * frequency * frequency];
            uint random = 0xa61c93cfu + (uint)frequency;
            for (int i = 0; i < features.Length; i++)
                features[i] = new Vector3(Next01(ref random), Next01(ref random), Next01(ref random));

            // Wrap the border once so the inner Worley loop can read consecutive cells.
            int size = frequency + 2;
            var periodic = new Vector3[size * size * size];
            for (int z = 0; z < size; z++)
                for (int y = 0; y < size; y++)
                {
                    int row = (WrapCell(y - 1, frequency) + WrapCell(z - 1, frequency) * frequency) * frequency;
                    for (int x = 0; x < size; x++)
                        periodic[x + (y + z * size) * size] = features[row + WrapCell(x - 1, frequency)];
                }
            return periodic;
        }

        private static float Worley(float x, float y, float z, int frequency, Vector3[] features)
        {
            x *= frequency; y *= frequency; z *= frequency;
            int ix = (int)x, iy = (int)y, iz = (int)z;
            int size = frequency + 2;
            float minSq = 1f;
            for (int dz = -1; dz <= 1; dz++)
                for (int dy = -1; dy <= 1; dy++)
                {
                    int cy = iy + dy, cz = iz + dz;
                    int row = ix + (cy + 1 + (cz + 1) * size) * size;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        Vector3 feature = features[row + dx + 1];
                        float ox = ix + dx + feature.x - x, oy = cy + feature.y - y, oz = cz + feature.z - z;
                        minSq = Mathf.Min(minSq, ox * ox + oy * oy + oz * oz);
                    }
                }
            return Mathf.Clamp01(1f - Mathf.Sqrt(minSq));
        }

        private static int WrapCell(int cell, int frequency)
        {
            int mask = frequency - 1;
            if ((frequency & mask) == 0) return cell & mask;
            return cell < 0 ? mask : cell == frequency ? 0 : cell;
        }

        private static float Worley2D(float x, float y, int frequency)
        {
            x *= frequency; y *= frequency;
            int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
            float minSq = 1f;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int cx = ix + dx, cy = iy + dy;
                    float fx = Hash01(cx & (frequency - 1), cy & (frequency - 1), frequency);
                    float fy = Hash01((cx + 37) & (frequency - 1), (cy + 19) & (frequency - 1), frequency);
                    float ox = cx + fx - x, oy = cy + fy - y;
                    minSq = Mathf.Min(minSq, ox * ox + oy * oy);
                }
            return Mathf.Clamp01(1f - Mathf.Sqrt(minSq));
        }

        private static float Perlin2D(float x, float y, int frequency)
        {
            x *= frequency; y *= frequency;
            int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
            float px = x - ix, py = y - iy;
            float fx = Smooth(px), fy = Smooth(py);
            int mask = frequency - 1;
            float a = Gradient2D(ix & mask, iy & mask, px, py);
            float b = Gradient2D((ix + 1) & mask, iy & mask, px - 1f, py);
            float c = Gradient2D(ix & mask, (iy + 1) & mask, px, py - 1f);
            float d = Gradient2D((ix + 1) & mask, (iy + 1) & mask, px - 1f, py - 1f);
            return Mathf.Clamp01(0.5f + 0.5f * Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fy));
        }

        private static float Gradient2D(int x, int y, float px, float py)
        {
            uint value = unchecked((uint)x * 374761393u + (uint)y * 668265263u);
            value = (value ^ (value >> 13)) * 1274126177u;
            switch (value & 7u)
            {
                case 0: return px + py;
                case 1: return -px + py;
                case 2: return px - py;
                case 3: return -px - py;
                case 4: return px;
                case 5: return -px;
                case 6: return py;
                default: return -py;
            }
        }

        private static float Hash01(int x, int y, int seed)
        {
            uint value = unchecked((uint)(x * 374761393 + y * 668265263 + seed * 2147483647));
            value = (value ^ (value >> 13)) * 1274126177u;
            return (value & 0x00ffffffu) / 16777216f;
        }

        private static float Perlin(float x, float y, float z, int frequency)
        {
            x *= frequency; y *= frequency; z *= frequency;
            int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y), iz = Mathf.FloorToInt(z);
            float px = x - ix, py = y - iy, pz = z - iz;
            float fx = Smooth(px), fy = Smooth(py), fz = Smooth(pz);
            int mask = frequency - 1;
            float x00 = Mathf.Lerp(Gradient(ix & mask, iy & mask, iz & mask, px, py, pz),
                Gradient((ix + 1) & mask, iy & mask, iz & mask, px - 1f, py, pz), fx);
            float x10 = Mathf.Lerp(Gradient(ix & mask, (iy + 1) & mask, iz & mask, px, py - 1f, pz),
                Gradient((ix + 1) & mask, (iy + 1) & mask, iz & mask, px - 1f, py - 1f, pz), fx);
            float x01 = Mathf.Lerp(Gradient(ix & mask, iy & mask, (iz + 1) & mask, px, py, pz - 1f),
                Gradient((ix + 1) & mask, iy & mask, (iz + 1) & mask, px - 1f, py, pz - 1f), fx);
            float x11 = Mathf.Lerp(Gradient(ix & mask, (iy + 1) & mask, (iz + 1) & mask, px, py - 1f, pz - 1f),
                Gradient((ix + 1) & mask, (iy + 1) & mask, (iz + 1) & mask, px - 1f, py - 1f, pz - 1f), fx);
            return Mathf.Clamp01(0.5f + 0.5f * Mathf.Lerp(Mathf.Lerp(x00, x10, fy), Mathf.Lerp(x01, x11, fy), fz));
        }

        private static float Smooth(float value) => value * value * value * (value * (value * 6f - 15f) + 10f);

        private static float Gradient(int x, int y, int z, float px, float py, float pz)
        {
            uint value = unchecked((uint)x * 374761393u + (uint)y * 668265263u + (uint)z * 2147483647u);
            value = (value ^ (value >> 13)) * 1274126177u;
            uint direction = (value ^ (value >> 16)) & 15u;
            float a = direction < 8u ? px : py;
            float b = direction < 4u ? py : (direction == 12u || direction == 14u ? px : pz);
            return ((direction & 1u) == 0 ? a : -a) + ((direction & 2u) == 0 ? b : -b);
        }

        private static float Next01(ref uint state)
        {
            state ^= state << 13; state ^= state >> 17; state ^= state << 5;
            return (state & 0x00ffffffu) / 16777216f;
        }

        internal void Shutdown()
        {
            if (_shutdown) return;
            _shutdown = true;
            LastRenderedPuffCount = 0;
            Camera.onPreCull -= PrepareCamera;
            if (_volumeMesh) { DestroyImmediate(_volumeMesh); _volumeMesh = null; }
            if (_material) { DestroyImmediate(_material); _material = null; }
            if (_shapeNoiseTex) { DestroyImmediate(_shapeNoiseTex); _shapeNoiseTex = null; }
            if (_detailNoiseTex) { DestroyImmediate(_detailNoiseTex); _detailNoiseTex = null; }
            if (_weatherMap) { DestroyImmediate(_weatherMap); _weatherMap = null; }
            if (_blueNoise) { DestroyImmediate(_blueNoise); _blueNoise = null; }
        }

        private void OnDestroy() => Shutdown();
    }
}
