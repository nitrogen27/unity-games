using UnityEngine.Rendering.UnifiedRayTracing;
using UnityEngine.Rendering.Universal;

namespace HelloWorldRoom
{
    // URP creates every registered renderer, including ones no camera uses.
    // Block the compute fallback before URP allocates a ray tracing context.
    public sealed class HardwareSurfaceCacheGI : SurfaceCacheGIRendererFeature
    {
        public static bool Supported =>
            (RayTracingContext.GetCapabilities(RayTracingBackend.Hardware)
                & CapabilityMask.InlineRayTracing) != 0;

        public override void Create()
        {
            if (Supported) base.Create();
            else base.Dispose(true);
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (Supported) base.AddRenderPasses(renderer, ref renderingData);
        }
    }
}
