using UnityEngine;
using UnityEngine.Rendering;

namespace LiftoffPassthru
{
    [RequireComponent(typeof(Camera))]
    [DisallowMultipleComponent]
    internal sealed class ArenaPostProcess : MonoBehaviour
    {
        private static readonly int Active = Shader.PropertyToID("_ArenaPostProcessActive");
        private static readonly int CornerBL = Shader.PropertyToID("_ArenaCornerBL");
        private static readonly int CornerTL = Shader.PropertyToID("_ArenaCornerTL");
        private static readonly int CornerTR = Shader.PropertyToID("_ArenaCornerTR");
        private static readonly int CornerBR = Shader.PropertyToID("_ArenaCornerBR");
        private static readonly int ProjParams = Shader.PropertyToID("_ArenaProjParams");
        private static readonly int DepthTexelSize = Shader.PropertyToID("_ArenaDepthTexelSize");
        private static readonly int CameraDepth = Shader.PropertyToID("_CameraDepthTexture");
        private static readonly int BlurAxis = Shader.PropertyToID("_ArenaBlurAxis");
        private static readonly int BloomPrev = Shader.PropertyToID("_ArenaBloomPrev");
        private static readonly int Bloom = Shader.PropertyToID("_ArenaBloom");
        private static readonly int Occlusion = Shader.PropertyToID("_ArenaOcclusion");

        private readonly Vector3[] _frustumCorners = new Vector3[4];
        private Camera _cam;
        private Material _material;
        private bool _activeThisFrame;
        private RenderTextureFormat _bloomFormat, _aoFormat;

        private void Awake()
        {
            _cam = GetComponent<Camera>();
            var shader = Shader.Find("Liftoff/ArenaPostProcess");
            if (!shader || !shader.isSupported)
            {
                Debug.LogWarning("Arena PostFX unavailable. Using inline lighting.");
                return;
            }
            _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            _bloomFormat = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGB111110Float)
                ? RenderTextureFormat.RGB111110Float
                : SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf)
                    ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.DefaultHDR;
            _aoFormat = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8)
                ? RenderTextureFormat.R8 : RenderTextureFormat.ARGB32;
        }

        private void OnPreRender()
        {
            if (!_material || !_cam || !_cam.allowHDR)
            {
                _activeThisFrame = false;
                Shader.SetGlobalFloat(Active, 0f);
                return;
            }
            _cam.depthTextureMode |= DepthTextureMode.Depth;
            _activeThisFrame = true;
            Shader.SetGlobalFloat(Active, 1f);
        }

        private void OnPostRender()
        {
            Shader.SetGlobalFloat(Active, 0f);
        }

        private void OnDisable()
        {
            _activeThisFrame = false;
            Shader.SetGlobalFloat(Active, 0f);
        }

        private void OnDestroy()
        {
            _activeThisFrame = false;
            Shader.SetGlobalFloat(Active, 0f);
            if (_material) Destroy(_material);
        }

        private void SetProjection(RenderTexture source)
        {
            float far = _cam.farClipPlane;
            _cam.CalculateFrustumCorners(new Rect(0, 0, 1, 1), far, Camera.MonoOrStereoscopicEye.Mono, _frustumCorners);
            var view = _cam.transform;
            _material.SetVector(CornerBL, view.TransformVector(_frustumCorners[0]));
            _material.SetVector(CornerTL, view.TransformVector(_frustumCorners[1]));
            _material.SetVector(CornerTR, view.TransformVector(_frustumCorners[2]));
            _material.SetVector(CornerBR, view.TransformVector(_frustumCorners[3]));
            Vector3 span = (_frustumCorners[2] - _frustumCorners[0]) * (0.5f / far);
            _material.SetVector(ProjParams, new Vector4(span.x, span.y, _cam.nearClipPlane, far));
            _material.SetVector(DepthTexelSize, new Vector4(1f / source.width, 1f / source.height, source.width, source.height));

            // The forward depth prepass can omit terrain without a ShadowCaster pass.
            if (source.depth > 0 && source.antiAliasing == 1 && (source.memorylessMode & RenderTextureMemoryless.Depth) == 0)
                _material.SetTexture(CameraDepth, source, RenderTextureSubElement.Depth);
            else
                _material.SetTexture(CameraDepth, Shader.GetGlobalTexture(CameraDepth));
        }

        private static RenderTexture Temporary(RenderTexture source, int divisor, RenderTextureFormat format)
        {
            var rt = RenderTexture.GetTemporary(Mathf.Max(1, source.width / divisor),
                Mathf.Max(1, source.height / divisor), 0, format, RenderTextureReadWrite.Linear);
            rt.filterMode = FilterMode.Bilinear;
            rt.wrapMode = TextureWrapMode.Clamp;
            return rt;
        }

        private void OnRenderImage(RenderTexture source, RenderTexture destination)
        {
            bool active = _activeThisFrame;
            _activeThisFrame = false;
            if (!active || !_material)
            {
                Shader.SetGlobalFloat(Active, 0f);
                Graphics.Blit(source, destination);
                return;
            }
            SetProjection(source);
            RenderTexture ao = null, blur = null, quarter = null, eighth = null, sixteenth = null,
                upEighth = null, upQuarter = null;
            try
            {
                ao = Temporary(source, 2, _aoFormat);
                blur = Temporary(source, 2, _aoFormat);
                // Keep AO in depth coordinates even when the camera color is flipped.
                Graphics.Blit(Texture2D.blackTexture, ao, _material, 0);
                _material.SetVector(BlurAxis, new Vector4(1f, 0f, 0f, 0f));
                Graphics.Blit(ao, blur, _material, 1);
                _material.SetVector(BlurAxis, new Vector4(0f, 1f, 0f, 0f));
                Graphics.Blit(blur, ao, _material, 1);

                quarter = Temporary(source, 4, _bloomFormat);
                eighth = Temporary(source, 8, _bloomFormat);
                sixteenth = Temporary(source, 16, _bloomFormat);
                Graphics.Blit(source, quarter, _material, 2);
                Graphics.Blit(quarter, eighth, _material, 3);
                Graphics.Blit(eighth, sixteenth, _material, 3);

                upEighth = Temporary(source, 8, _bloomFormat);
                upQuarter = Temporary(source, 4, _bloomFormat);
                _material.SetTexture(BloomPrev, eighth);
                Graphics.Blit(sixteenth, upEighth, _material, 4);
                _material.SetTexture(BloomPrev, quarter);
                Graphics.Blit(upEighth, upQuarter, _material, 4);

                _material.SetTexture(Occlusion, ao);
                _material.SetTexture(Bloom, upQuarter);
                Graphics.Blit(source, destination, _material, 5);
            }
            finally
            {
                Shader.SetGlobalFloat(Active, 0f);
                if (ao) RenderTexture.ReleaseTemporary(ao);
                if (blur) RenderTexture.ReleaseTemporary(blur);
                if (quarter) RenderTexture.ReleaseTemporary(quarter);
                if (eighth) RenderTexture.ReleaseTemporary(eighth);
                if (sixteenth) RenderTexture.ReleaseTemporary(sixteenth);
                if (upEighth) RenderTexture.ReleaseTemporary(upEighth);
                if (upQuarter) RenderTexture.ReleaseTemporary(upQuarter);
            }
        }
    }
}
