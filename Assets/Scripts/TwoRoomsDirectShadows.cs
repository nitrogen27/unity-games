using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace HelloWorldRoom
{
    // One depth/normal prepass, one Metal command buffer, one visibility bit per light.
    // Rays are traced for a quarter of the pixels and a compute pass fills in the rest.
    // The mask is scoped to the game camera. No rays or pixels cross the CPU boundary.
    internal sealed class TwoRoomsDirectShadows : ScriptableRenderPass, IDisposable
    {
        const string Lib = "TwoRoomsDirect";
        [StructLayout(LayoutKind.Sequential)]
        internal struct Instance { public Matrix4x4 matrix; public Vector4 enabled; }
        [DllImport(Lib)] static extern IntPtr TRDirectCreate([In] Vector4[] vertices, int length, [In] int[] counts, int parts);
        [DllImport(Lib)] static extern IntPtr TRDirectEvent();
        [DllImport(Lib)] static extern IntPtr TRDirectFrameV2(IntPtr state, IntPtr texture, [In] Vector4[] lights,
            [In] Instance[] instances, IntPtr hazeTexture, int steps);
        [DllImport(Lib)] static extern int TRHazeStatus(IntPtr state);
        [DllImport(Lib)] static extern int TRDirectStatus(IntPtr state);
        [DllImport(Lib)] static extern void TRDirectDestroy(IntPtr state);
        [DllImport(Lib)] static extern int TRDirectSoftShadows();

        static readonly int Traced = Shader.PropertyToID("_TRTraced");
        static readonly int Vis0 = Shader.PropertyToID("_TRVis0");
        static readonly int Vis1 = Shader.PropertyToID("_TRVis1");
        static readonly int Vis2 = Shader.PropertyToID("_TRVis2");
        static readonly int VisCount = Shader.PropertyToID("_TRVisCount");
        static readonly int View = Shader.PropertyToID("_TRView");
        static readonly int Sample = Shader.PropertyToID("_TRSample");
        static readonly int Params = Shader.PropertyToID("_TRMetalParams");
        static readonly int HazeMask = Shader.PropertyToID("_TRHazeMask");
        static readonly int HazeSteps = Shader.PropertyToID("_TRHazeSteps");
        static readonly int HazeSettings = Shader.PropertyToID("_TRHazeSettings");
        static readonly int SunSteps = Shader.PropertyToID("_TRSunSteps");
        static readonly int Size = Shader.PropertyToID("_TRSize");
        static readonly int Surface = Shader.PropertyToID("_TRSurface");
        static readonly int Depth = Shader.PropertyToID("_CameraDepthTexture");
        static readonly int Normals = Shader.PropertyToID("_CameraNormalsTexture");
        // _TRVis0 holds the sun and 17 lamps, _TRVis1 the next 24, _TRVis2 another 23.
        const int FirstLamps = 17, SecondLamps = 41;
        readonly Instance[] instances;
        readonly Vector4[] lights = new Vector4[3 + 64 * 3];    // eye, sun, 64 lamps, softness
        readonly ComputeShader prepare;
        readonly bool softSupported = SoftSupported;
        readonly IntPtr callback;
        readonly int surfaceKernel, resolveKernel, hazeKernel;
        IntPtr state, texture, hazeTexture, vis0Texture, vis1Texture, vis2Texture;
        RenderTexture mask, vis0, vis1, vis2, hazeMask;
        Camera activeCamera;
        float hazeDistance;
        int steps;
        bool halfHaze, hazeVerified;
        public bool UsingHaze => Enabled && Verified && hazeVerified && steps > 0;

        bool failed;
        public bool Enabled;
        public bool Verified { get; private set; }

        // Soft edges: lamp radius in metres (the plug-in caps it at the light's shadow
        // near plane) and tangent of the sun's angular radius. Zero keeps them sharp.
        public float LampRadius, SunTangent;

        // A plug-in rebuilt while the editor runs is only loaded after a restart.
        public static bool SoftSupported
        {
            get
            {
                try { return TRDirectSoftShadows() > 0; }
                catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException) { return false; }
            }
        }

        public static TwoRoomsDirectShadows Create(Vector4[] vertices, int[] counts)
        {
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Metal ||
                SystemInfo.operatingSystemFamily != OperatingSystemFamily.MacOSX) return null;
            var shader = Resources.Load<ComputeShader>("TwoRoomsDirect");
            if (!shader || !shader.HasKernel("Prepare") || !shader.IsSupported(shader.FindKernel("Prepare")) ||
                !shader.HasKernel("Resolve") || !shader.IsSupported(shader.FindKernel("Resolve"))) return null;
            try
            {
                IntPtr render = TRDirectEvent();
                IntPtr handle = TRDirectCreate(vertices, vertices.Length, counts, counts.Length);
                if (handle != IntPtr.Zero)
                {
                    try { return new TwoRoomsDirectShadows(handle, render, shader, counts.Length); }
                    catch { TRDirectDestroy(handle); throw; }
                }
                Debug.LogWarning("Metal direct shadows unavailable. Using software ray tracing.");
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException || e is BadImageFormatException)
            {
                Debug.LogWarning("Using software shadows: " + e.Message);
            }
            return null;
        }

        TwoRoomsDirectShadows(IntPtr handle, IntPtr render, ComputeShader shader, int count)
        {
            state = handle;
            callback = render;
            prepare = shader;
            surfaceKernel = shader.FindKernel("Prepare");
            resolveKernel = shader.FindKernel("Resolve");
            hazeKernel = TRHazeStatus(handle) >= 0 && shader.HasKernel("PrepareHaze") ? shader.FindKernel("PrepareHaze") : -1;
            if (hazeKernel >= 0 && !shader.IsSupported(hazeKernel)) hazeKernel = -1;
            instances = new Instance[count];
            SetInstance(0, Matrix4x4.identity, true);
            renderPassEvent = RenderPassEvent.AfterRenderingPrePasses;
            ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal);
            RenderPipelineManager.beginCameraRendering += Begin;
            RenderPipelineManager.endCameraRendering += End;
        }

        public void SetInstance(int index, Matrix4x4 matrix, bool enabled)
        {
            instances[index].matrix = matrix;
            instances[index].enabled.x = enabled ? 1 : 0;
        }

        void Begin(ScriptableRenderContext context, Camera camera)
        {
            if (failed || !Enabled || camera.cameraType != CameraType.Game ||
                !camera.TryGetComponent<TwoRoomsLightingMode>(out var mode) || !mode.isActiveAndEnabled) return;
            int completed = TRDirectStatus(state);
            if (completed < 0) { Fail("native dispatch failed"); return; }
            if (!Verified && completed > 0)
            {
                Verified = true;
                Debug.Log($"Metal direct shadows: GPU completed, rays {mask.width}x{mask.height} for {vis0.width}x{vis0.height}, sun={lights[1].w}, local={lights[0].w}, instances={instances.Length}");
            }
            if (!hazeVerified && steps > 0 && TRHazeStatus(state) > 0)
            {
                hazeVerified = true;
                Debug.Log($"Metal haze shadows: GPU completed, {hazeMask.width}x{hazeMask.height}, sun steps={steps}, local={lights[0].w}");
            }
            activeCamera = camera;
            hazeDistance = 0;
            camera.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(this);
        }

        // The renderer feature supplies its actual material and resolution before
        // URP records this pass. Skip the second dispatch if scattering is off.
        public void RequestHaze(Camera camera, float distance, bool halfResolution)
        {
            if (camera != activeCamera || hazeKernel < 0 || distance <= 0 || distance >= 64) return;
            hazeDistance = distance;
            halfHaze = halfResolution;
        }

        void End(ScriptableRenderContext context, Camera camera)
        {
            if (camera != activeCamera) return;
            activeCamera = null;
            var cmd = CommandBufferPool.Get("End Metal direct shadows");
            cmd.SetGlobalVector(Params, Vector4.zero);
            cmd.SetGlobalFloat(HazeSteps, 0);
            context.ExecuteCommandBuffer(cmd);
            CommandBufferPool.Release(cmd);
        }

        void Fail(string reason)
        {
            failed = true;
            Verified = false;
            Debug.LogWarning("Metal direct shadows: " + reason + ". Using software rays.");
        }

        static void ReleaseMask(ref RenderTexture target, ref IntPtr pointer, int property)
        {
            Shader.SetGlobalTexture(property, Texture2D.blackTexture);
            if (target) UnityEngine.Object.Destroy(target);
            pointer = IntPtr.Zero;
            target = null;
        }

        static bool EnsureMask(ref RenderTexture target, ref IntPtr pointer, int property, int width, int height)
        {
            if (target && target.IsCreated() && target.width == width && target.height == height)
                return pointer != IntPtr.Zero;
            ReleaseMask(ref target, ref pointer, property);
            target = new RenderTexture(width, height, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear)
            {
                name = property == Traced ? "TwoRooms Metal rays" : property == HazeMask ? "TwoRooms Metal haze mask" : "TwoRooms Metal visibility",
                enableRandomWrite = true, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
            };
            if (target.Create()) pointer = target.GetNativeTexturePtr();
            return pointer != IntPtr.Zero;
        }

        public void Dispose()
        {
            RenderPipelineManager.beginCameraRendering -= Begin;
            RenderPipelineManager.endCameraRendering -= End;
            Shader.SetGlobalVector(Params, Vector4.zero);
            Shader.SetGlobalFloat(HazeSteps, 0);
            ReleaseMask(ref mask, ref texture, Traced);
            ReleaseMask(ref vis0, ref vis0Texture, Vis0);
            ReleaseMask(ref vis1, ref vis1Texture, Vis1);
            ReleaseMask(ref vis2, ref vis2Texture, Vis2);
            ReleaseMask(ref hazeMask, ref hazeTexture, HazeMask);
            if (state != IntPtr.Zero) TRDirectDestroy(state);
            state = IntPtr.Zero;
        }

        // Match ForwardLights.SetupAdditionalLightConstants: preserve the visible
        // light order, excluding only the main light. Slot zero is the sun.
        void Gather(UniversalLightData data, Vector3 eye)
        {
            int count = 0;
            lights[1] = Vector4.zero;
            for (int i = 0; i < data.visibleLights.Length; ++i)
            {
                var l = data.visibleLights[i];
                Vector3 forward = l.localToWorldMatrix.GetColumn(2);
                if (i == data.mainLightIndex)
                {
                    lights[1] = -forward.normalized;
                    lights[1].w = 1;
                    continue;
                }
                if (count == 64) continue;
                int index = 2 + count++ * 3;
                bool spot = l.lightType == LightType.Spot;
                lights[index] = l.localToWorldMatrix.GetColumn(3);
                lights[index].w = l.light ? l.light.shadowNearPlane : .1f;
                lights[index + 1] = spot ? forward.normalized : Vector3.zero;
                lights[index + 1].w = spot ? Mathf.Cos(l.spotAngle * .5f * Mathf.Deg2Rad) : -1;
                lights[index + 2].x = spot || l.lightType == LightType.Point ? l.range * l.range : -1;
            }
            lights[0] = new Vector4(eye.x, eye.y, eye.z, count);
            // Keep the disc pattern spatial. Changing its phase makes stationary penumbrae pulse.
            lights[2 + 64 * 3] = new Vector4(LampRadius, SunTangent, 0, 0);
        }

        sealed class Data
        {
            public TextureHandle depth, normals;
            public TwoRoomsDirectShadows pass;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var resources = frame.Get<UniversalResourceData>();
            var camera = frame.Get<UniversalCameraData>();
            var desc = camera.cameraTargetDescriptor;
            if (!resources.cameraDepthTexture.IsValid() || !resources.cameraNormalsTexture.IsValid() ||
                desc.dimension != TextureDimension.Tex2D) { Fail("missing depth/normal prepass"); return; }
            Gather(frame.Get<UniversalLightData>(), camera.camera.transform.position);
            bool second = lights[0].w > FirstLamps, third = lights[0].w > SecondLamps;
            // Too few lamps for a texture: the kernel still needs something bound.
            if (!EnsureMask(ref mask, ref texture, Traced, (desc.width + 1) / 2, (desc.height + 1) / 2) ||
                !EnsureMask(ref vis0, ref vis0Texture, Vis0, desc.width, desc.height) ||
                !EnsureMask(ref vis1, ref vis1Texture, Vis1, second ? desc.width : 1, second ? desc.height : 1) ||
                !EnsureMask(ref vis2, ref vis2Texture, Vis2, third ? desc.width : 1, third ? desc.height : 1))
            {
                Fail("texture allocation failed");
                return;
            }
            steps = 0;
            if (hazeDistance > 0)
            {
                int w = halfHaze ? (desc.width + 1) / 2 : desc.width;
                int h = halfHaze ? (desc.height + 1) / 2 : desc.height;
                int count = (int)Shader.GetGlobalFloat(SunSteps);
                if (count <= 0) count = halfHaze ? 20 : 48;
                if (count <= 64 && EnsureMask(ref hazeMask, ref hazeTexture, HazeMask, w, h))
                    steps = count;
            }
            using var builder = graph.AddUnsafePass<Data>("TwoRooms Metal direct shadows", out var data);
            data.depth = resources.cameraDepthTexture;
            data.normals = resources.cameraNormalsTexture;
            data.pass = this;
            builder.UseTexture(data.depth);
            builder.UseTexture(data.normals);
            builder.AllowPassCulling(false);
            builder.AllowGlobalStateModification(true);
            builder.SetRenderFunc(static (Data d, UnsafeGraphContext ctx) =>
                d.pass.Dispatch(CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd), d));
        }

        void PrepareMask(CommandBuffer cmd, Data data, int kernel, RenderTexture target)
        {
            int w = target.width, h = target.height;
            cmd.SetComputeVectorParam(prepare, Size, new Vector4(w, h, 1f / w, 1f / h));
            cmd.SetComputeTextureParam(prepare, kernel, Depth, data.depth);
            if (kernel == surfaceKernel) cmd.SetComputeTextureParam(prepare, kernel, Normals, data.normals);
            cmd.SetComputeTextureParam(prepare, kernel, Surface, target);
            cmd.DispatchCompute(prepare, kernel, (w+7)/8, (h+7)/8, 1);
        }

        // Full-resolution visibility from the traced quarter.
        void Resolve(CommandBuffer cmd, Data data)
        {
            cmd.SetComputeTextureParam(prepare, resolveKernel, Depth, data.depth);
            cmd.SetComputeTextureParam(prepare, resolveKernel, Normals, data.normals);
            cmd.SetComputeTextureParam(prepare, resolveKernel, Traced, mask);
            cmd.SetComputeTextureParam(prepare, resolveKernel, Vis0, vis0);
            cmd.SetComputeTextureParam(prepare, resolveKernel, Vis1, vis1);
            cmd.SetComputeTextureParam(prepare, resolveKernel, Vis2, vis2);
            cmd.SetComputeFloatParam(prepare, VisCount, vis2.width > 1 ? 3 : vis1.width > 1 ? 2 : 1);
            cmd.DispatchCompute(prepare, resolveKernel, (vis0.width+7)/8, (vis0.height+7)/8, 1);
        }

        void Dispatch(CommandBuffer cmd, Data data)
        {
            // The plug-in jitters its rays only when there is something to soften. The softer,
            // the wider the window Resolve averages; 0.2 m and 0.0135 are full softness.
            float softness = softSupported ? Mathf.Max(LampRadius / .2f, SunTangent / .0135f) : 0;
            int reach = softness <= 0 ? 0 : softness <= .5f ? 1 : 2;
            cmd.SetComputeVectorParam(prepare, View, new Vector4(vis0.width, vis0.height, 1f / vis0.width, 1f / vis0.height));
            cmd.SetComputeVectorParam(prepare, Sample, new Vector4(0, 0, reach, 0));
            PrepareMask(cmd, data, surfaceKernel, mask);
            if (steps > 0)
            {
                cmd.SetComputeVectorParam(prepare, HazeSettings, new Vector4(hazeDistance, halfHaze ? 1 : 0,
                    (float)vis0.width / hazeMask.width, (float)vis0.height / hazeMask.height));
                PrepareMask(cmd, data, hazeKernel, hazeMask);
            }
            IntPtr job = TRDirectFrameV2(state, texture, lights, instances, steps > 0 ? hazeTexture : IntPtr.Zero, steps);
            if (job == IntPtr.Zero) { Fail("could not queue rays"); return; }
            cmd.IssuePluginEventAndDataWithFlags(callback, 0,
                CustomMarkerCallbackFlags.CustomMarkerCallbackForceInvalidateStateTracking, job);
            Resolve(cmd, data);
            cmd.SetGlobalTexture(Vis0, vis0);
            if (vis1.width > 1) cmd.SetGlobalTexture(Vis1, vis1);
            if (vis2.width > 1) cmd.SetGlobalTexture(Vis2, vis2);
            cmd.SetGlobalVector(Params, new Vector4(vis0.width, vis0.height, lights[0].w, lights[1].w));
            if (steps > 0) cmd.SetGlobalTexture(HazeMask, hazeMask);
            cmd.SetGlobalFloat(HazeSteps, steps);
        }
    }
}
