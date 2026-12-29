using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace LiftoffPassthru
{
    public sealed class FlightPostProcessFeature : ScriptableRendererFeature
    {
        private FlightPostProcessPass _pass;

        public override void Create()
        {
            _pass?.Dispose();
            _pass = new FlightPostProcessPass
            {
                renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing
            };
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (_pass == null) return;
            _pass.ConfigureInput(ScriptableRenderPassInput.None);
            if (renderingData.cameraData.cameraType != CameraType.Game || FlightPostProcess.Instance == null ||
                !FlightPostProcess.Instance.TryPrepare(renderingData.cameraData.camera, out Material mat, out FlightGraphicsFrame frame))
                return;

            _pass.ConfigureInput(frame.UseDepth ? ScriptableRenderPassInput.Depth : ScriptableRenderPassInput.None);
            _pass.SetState(mat, frame);
            renderer.EnqueuePass(_pass);
        }

        protected override void Dispose(bool disposing)
        {
            _pass?.Dispose();
            _pass = null;
        }

        private sealed class FlightPostProcessPass : ScriptableRenderPass
        {
            private static readonly int FlightAoId = Shader.PropertyToID("_FlightAO");
            private static readonly int FlightBloomId = Shader.PropertyToID("_FlightBloom");
            private static readonly int BloomHigherMipId = Shader.PropertyToID("_BloomHigherMip");
            private static readonly int FlightAoTexelSizeId = Shader.PropertyToID("_FlightAoTexelSize");
            private static readonly int FlightDepthAvailableId = Shader.PropertyToID("_FlightDepthAvailable");

            private RTHandle _tempHandle;
            private RTHandle _aoA;
            private RTHandle _aoB;
            private RTHandle _bloomDown0;
            private RTHandle _bloomDown1;
            private RTHandle _bloomDown2;
            private RTHandle _bloomUp0;
            private RTHandle _bloomUp1;
            private FlightGraphicsFrame _frame;
            private Material _material;
            private readonly ProfilingSampler _profilingSampler = new ProfilingSampler("FlightPostProcess");

            public void SetState(Material mat, FlightGraphicsFrame frame)
            {
                _material = mat;
                _frame = frame;
            }

            public override void OnCameraSetup(CommandBuffer cmd, ref RenderingData renderingData)
            {
                var desc = renderingData.cameraData.cameraTargetDescriptor;
                int width = desc.width = Mathf.Max(1, desc.width);
                int height = desc.height = Mathf.Max(1, desc.height);
                desc.depthBufferBits = 0;
                desc.msaaSamples = 1;
                RenderingUtils.ReAllocateIfNeeded(ref _tempHandle, desc, FilterMode.Bilinear,
                    TextureWrapMode.Clamp, name: "_FlightPostProcessTemp");

                desc.sRGB = false;
                if (_frame.AoEnabled)
                {
                    desc.graphicsFormat = SystemInfo.IsFormatSupported(GraphicsFormat.R8_UNorm, FormatUsage.Render)
                        ? GraphicsFormat.R8_UNorm : GraphicsFormat.R8G8B8A8_UNorm;
                    desc.width = Mathf.Max(1, width / 2);
                    desc.height = Mathf.Max(1, height / 2);
                    RenderingUtils.ReAllocateIfNeeded(ref _aoA, desc, FilterMode.Bilinear,
                        TextureWrapMode.Clamp, name: "_FlightAoA");
                    RenderingUtils.ReAllocateIfNeeded(ref _aoB, desc, FilterMode.Bilinear,
                        TextureWrapMode.Clamp, name: "_FlightAoB");
                }

                if (_frame.BloomEnabled)
                {
                    desc.graphicsFormat = SystemInfo.IsFormatSupported(GraphicsFormat.B10G11R11_UFloatPack32, FormatUsage.Render)
                        ? GraphicsFormat.B10G11R11_UFloatPack32
                        : SystemInfo.IsFormatSupported(GraphicsFormat.R16G16B16A16_SFloat, FormatUsage.Render)
                            ? GraphicsFormat.R16G16B16A16_SFloat : GraphicsFormat.R8G8B8A8_UNorm;
                    desc.width = Mathf.Max(1, width / 4);
                    desc.height = Mathf.Max(1, height / 4);
                    RenderingUtils.ReAllocateIfNeeded(ref _bloomDown0, desc, FilterMode.Bilinear,
                        TextureWrapMode.Clamp, name: "_FlightBloomDown0");
                    RenderingUtils.ReAllocateIfNeeded(ref _bloomUp0, desc, FilterMode.Bilinear,
                        TextureWrapMode.Clamp, name: "_FlightBloomUp0");
                    desc.width = Mathf.Max(1, width / 8);
                    desc.height = Mathf.Max(1, height / 8);
                    RenderingUtils.ReAllocateIfNeeded(ref _bloomDown1, desc, FilterMode.Bilinear,
                        TextureWrapMode.Clamp, name: "_FlightBloomDown1");
                    if (_frame.BloomLevels >= 3)
                    {
                        RenderingUtils.ReAllocateIfNeeded(ref _bloomUp1, desc, FilterMode.Bilinear,
                            TextureWrapMode.Clamp, name: "_FlightBloomUp1");
                        desc.width = Mathf.Max(1, width / 16);
                        desc.height = Mathf.Max(1, height / 16);
                        RenderingUtils.ReAllocateIfNeeded(ref _bloomDown2, desc, FilterMode.Bilinear,
                            TextureWrapMode.Clamp, name: "_FlightBloomDown2");
                    }
                }
            }

            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                if (_material == null || _tempHandle == null) return;
                var colorTarget = renderingData.cameraData.renderer.cameraColorTargetHandle;
                if (colorTarget == null) return;

                var cmd = CommandBufferPool.Get("FlightPostProcess");
                try
                {
                    using (new ProfilingScope(cmd, _profilingSampler))
                    {
                        cmd.SetGlobalFloat(FlightDepthAvailableId, _frame.UseDepth ? 1f : 0f);
                        if (_frame.AoEnabled && _aoA != null && _aoB != null)
                        {
                            int w = _aoA.rt.width;
                            int h = _aoA.rt.height;
                            cmd.SetGlobalVector(FlightAoTexelSizeId, new Vector4(1f / w, 1f / h, w, h));
                            Blitter.BlitCameraTexture(cmd, colorTarget, _aoA, _material, 1);
                            Blitter.BlitCameraTexture(cmd, _aoA, _aoB, _material, 2);
                            Blitter.BlitCameraTexture(cmd, _aoB, _aoA, _material, 3);
                            cmd.SetGlobalTexture(FlightAoId, _aoA.nameID);
                        }
                        else
                        {
                            cmd.SetGlobalVector(FlightAoTexelSizeId, Vector4.zero);
                            cmd.SetGlobalTexture(FlightAoId, Texture2D.whiteTexture);
                        }

                        if (_frame.BloomEnabled && _bloomDown0 != null && _bloomDown1 != null && _bloomUp0 != null)
                        {
                            Blitter.BlitCameraTexture(cmd, colorTarget, _bloomDown0, _material, 4);
                            Blitter.BlitCameraTexture(cmd, _bloomDown0, _bloomDown1, _material, 5);
                            if (_frame.BloomLevels >= 3 && _bloomDown2 != null && _bloomUp1 != null)
                            {
                                Blitter.BlitCameraTexture(cmd, _bloomDown1, _bloomDown2, _material, 5);
                                cmd.SetGlobalTexture(BloomHigherMipId, _bloomDown1.nameID);
                                Blitter.BlitCameraTexture(cmd, _bloomDown2, _bloomUp1, _material, 6);
                                cmd.SetGlobalTexture(BloomHigherMipId, _bloomDown0.nameID);
                                Blitter.BlitCameraTexture(cmd, _bloomUp1, _bloomUp0, _material, 6);
                            }
                            else
                            {
                                cmd.SetGlobalTexture(BloomHigherMipId, _bloomDown0.nameID);
                                Blitter.BlitCameraTexture(cmd, _bloomDown1, _bloomUp0, _material, 6);
                            }
                            cmd.SetGlobalTexture(FlightBloomId, _bloomUp0.nameID);
                        }
                        else
                        {
                            cmd.SetGlobalTexture(BloomHigherMipId, Texture2D.blackTexture);
                            cmd.SetGlobalTexture(FlightBloomId, Texture2D.blackTexture);
                        }

                        Blitter.BlitCameraTexture(cmd, colorTarget, _tempHandle, _material, 0);
                        Blitter.BlitCameraTexture(cmd, _tempHandle, colorTarget);
                    }
                    context.ExecuteCommandBuffer(cmd);
                }
                finally
                {
                    CommandBufferPool.Release(cmd);
                    _material = null;
                    _frame = default;
                }
            }

            public void Dispose()
            {
                _tempHandle?.Release();
                _tempHandle = null;
                _aoA?.Release();
                _aoA = null;
                _aoB?.Release();
                _aoB = null;
                _bloomDown0?.Release();
                _bloomDown0 = null;
                _bloomDown1?.Release();
                _bloomDown1 = null;
                _bloomDown2?.Release();
                _bloomDown2 = null;
                _bloomUp0?.Release();
                _bloomUp0 = null;
                _bloomUp1?.Release();
                _bloomUp1 = null;
            }
        }
    }
}
