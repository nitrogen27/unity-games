using UnityEngine.Rendering.UnifiedRayTracing;
using UnityEngine.Rendering.Universal;

namespace HelloWorldRoom
{
    // Keep the class and GUID for serialized renderer compatibility.
    // Unity's compute backend traces the same scene when hardware RT is unavailable.
    public sealed class HardwareSurfaceCacheGI : SurfaceCacheGIRendererFeature
    {
        public static bool HardwareSupported =>
            (RayTracingContext.GetCapabilities(RayTracingBackend.Hardware)
                & CapabilityMask.InlineRayTracing) != 0;

        public static bool Supported => HardwareSupported ||
            (RayTracingContext.GetCapabilities(RayTracingBackend.Compute)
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

