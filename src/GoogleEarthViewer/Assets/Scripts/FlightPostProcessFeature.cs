using UnityEngine;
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
            if (renderingData.cameraData.cameraType != CameraType.Game || FlightPostProcess.Instance == null ||
                !FlightPostProcess.Instance.TryPrepare(renderingData.cameraData.camera, out Material mat))
                return;

            _pass.SetMaterial(mat);
            renderer.EnqueuePass(_pass);
        }

        protected override void Dispose(bool disposing)
        {
            _pass?.Dispose();
            _pass = null;
        }

        private sealed class FlightPostProcessPass : ScriptableRenderPass
        {
            private RTHandle _tempHandle;
            private Material _material;
            private readonly ProfilingSampler _profilingSampler = new ProfilingSampler("FlightPostProcess");

            public void SetMaterial(Material mat) => _material = mat;

            public override void OnCameraSetup(CommandBuffer cmd, ref RenderingData renderingData)
            {
                var desc = renderingData.cameraData.cameraTargetDescriptor;
                desc.depthBufferBits = 0;
                desc.msaaSamples = 1;
                RenderingUtils.ReAllocateIfNeeded(ref _tempHandle, desc, FilterMode.Bilinear,
                    TextureWrapMode.Clamp, name: "_FlightPostProcessTemp");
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
                        Blitter.BlitCameraTexture(cmd, colorTarget, _tempHandle, _material, 0);
                        Blitter.BlitCameraTexture(cmd, _tempHandle, colorTarget);
                    }
                    context.ExecuteCommandBuffer(cmd);
                }
                finally
                {
                    CommandBufferPool.Release(cmd);
                    _material = null;
                }
            }

            public void Dispose()
            {
                _tempHandle?.Release();
                _tempHandle = null;
            }
        }
    }
}
