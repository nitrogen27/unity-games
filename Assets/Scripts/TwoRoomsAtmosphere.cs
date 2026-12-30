using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace HelloWorldRoom
{
    // Keep the real-time shadow maps alive through the scattering pass.
    public sealed class TwoRoomsAtmosphere : ScriptableRendererFeature
    {
        public Material material;
        public bool halfResolution;
        private ScatteringPass pass;
        // Haze strength chosen in the graphics menu; the material asset is left alone.
        internal static float Density = 1;

        public override void Create()
        {
            pass = new ScatteringPass { renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing };
            pass.ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            var camera = renderingData.cameraData;
            if (!material || Density <= 0 || camera.renderType == CameraRenderType.Overlay ||
                camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView) return;
            if (TwoRoomsRayMode.RayHaze)
                TwoRoomsRayMode.Current?.Direct?.RequestHaze(camera.camera, material.GetFloat("_MaxDistance"), halfResolution);
            pass.material = material;
            pass.halfResolution = halfResolution;
            renderer.EnqueuePass(pass);
        }

        sealed class ScatteringPass : ScriptableRenderPass
        {
            public Material material;
            public bool halfResolution;
            static readonly int Params = Shader.PropertyToID("_ScatteringParams");
            sealed class Data
            {
                public Material material;
                public TextureHandle source;
                public readonly MaterialPropertyBlock properties = new();
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
            {
                var resources = frame.Get<UniversalResourceData>();
                if (!resources.cameraDepthTexture.IsValid()) return;

                var color = resources.activeColorTexture;
                var target = color;
                var settings = new Vector4(1, 1, 48, Density);
                if (halfResolution)
                {
                    var desc = frame.Get<UniversalCameraData>().cameraTargetDescriptor;
                    int width = desc.width, height = desc.height;
                    desc.width = (width + 1) / 2;
                    desc.height = (height + 1) / 2;
                    desc.depthBufferBits = 0;
                    desc.msaaSamples = 1;
                    settings = new Vector4((float)width / desc.width, (float)height / desc.height, 20, Density);
                    target = UniversalRenderer.CreateRenderGraphTexture(graph, desc,
                        "TwoRooms scattering", true, FilterMode.Bilinear);
                }

                using (var scatter = graph.AddRasterRenderPass<Data>("TwoRooms light scattering", out var data))
                {
                    data.material = material;
                    data.properties.SetVector(Params, settings);
                    scatter.SetRenderAttachment(target, 0, AccessFlags.ReadWrite);
                    scatter.UseTexture(resources.cameraDepthTexture);
                    if (resources.mainShadowsTexture.IsValid()) scatter.UseTexture(resources.mainShadowsTexture);
                    if (resources.additionalShadowsTexture.IsValid()) scatter.UseTexture(resources.additionalShadowsTexture);
                    scatter.SetRenderFunc(static (Data d, RasterGraphContext ctx) =>
                        ctx.cmd.DrawProcedural(Matrix4x4.identity, d.material, 0, MeshTopology.Triangles, 3, 1, d.properties));
                }

                if (!halfResolution) return;
                using var blend = graph.AddRasterRenderPass<Data>("TwoRooms scattering upscale", out var composite);
                composite.source = target;
                composite.material = material;
                blend.UseTexture(target);
                blend.SetRenderAttachment(color, 0, AccessFlags.ReadWrite);
                blend.SetRenderFunc(static (Data d, RasterGraphContext ctx) =>
                    Blitter.BlitTexture(ctx.cmd, d.source, new Vector4(1, 1, 0, 0), d.material, 1));
            }
        }
    }
}
