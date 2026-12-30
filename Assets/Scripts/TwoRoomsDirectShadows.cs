using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace HelloWorldRoom
{
    // One depth/normal prepass, one Metal command buffer, one visibility bit per light.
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

        static readonly int Mask = Shader.PropertyToID("_TRMetalMask");
        static readonly int Params = Shader.PropertyToID("_TRMetalParams");
        static readonly int HazeMask = Shader.PropertyToID("_TRHazeMask");
        static readonly int HazeSteps = Shader.PropertyToID("_TRHazeSteps");
        static readonly int HazeSettings = Shader.PropertyToID("_TRHazeSettings");
        static readonly int SunSteps = Shader.PropertyToID("_TRSunSteps");
        static readonly int Size = Shader.PropertyToID("_TRSize");
        static readonly int Surface = Shader.PropertyToID("_TRSurface");
        static readonly int Depth = Shader.PropertyToID("_CameraDepthTexture");
        static readonly int Normals = Shader.PropertyToID("_CameraNormalsTexture");
        readonly Instance[] instances;
        readonly Vector4[] lights = new Vector4[2 + 64 * 3];
        readonly ComputeShader prepare;
        readonly IntPtr callback;
        readonly int surfaceKernel, hazeKernel;
        IntPtr state, texture, hazeTexture;
        RenderTexture mask, hazeMask;
        Camera activeCamera;
        float hazeDistance;
        int steps;
        bool halfHaze, hazeVerified;
        public bool UsingHaze => Enabled && Verified && hazeVerified && steps > 0;

        bool failed;
        public bool Enabled;
        public bool Verified { get; private set; }

        public static TwoRoomsDirectShadows Create(Vector4[] vertices, int[] counts)
        {
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Metal ||
                SystemInfo.operatingSystemFamily != OperatingSystemFamily.MacOSX) return null;
            var shader = Resources.Load<ComputeShader>("TwoRoomsDirect");
            if (!shader || !shader.HasKernel("Prepare") || !shader.IsSupported(shader.FindKernel("Prepare"))) return null;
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
                Debug.Log($"Metal direct shadows: GPU completed, {mask.width}x{mask.height}, sun={lights[1].w}, local={lights[0].w}, instances={instances.Length}");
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
                name = property == Mask ? "TwoRooms Metal shadow mask" : "TwoRooms Metal haze mask",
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
            ReleaseMask(ref mask, ref texture, Mask);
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
            if (!EnsureMask(ref mask, ref texture, Mask, desc.width, desc.height))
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
            Gather(frame.Get<UniversalLightData>(), camera.camera.transform.position);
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

        void Dispatch(CommandBuffer cmd, Data data)
        {
            PrepareMask(cmd, data, surfaceKernel, mask);
            if (steps > 0)
            {
                cmd.SetComputeVectorParam(prepare, HazeSettings, new Vector4(hazeDistance, halfHaze ? 1 : 0,
                    (float)mask.width / hazeMask.width, (float)mask.height / hazeMask.height));
                PrepareMask(cmd, data, hazeKernel, hazeMask);
            }
            IntPtr job = TRDirectFrameV2(state, texture, lights, instances, steps > 0 ? hazeTexture : IntPtr.Zero, steps);
            if (job == IntPtr.Zero) { Fail("could not queue rays"); return; }
            cmd.IssuePluginEventAndDataWithFlags(callback, 0,
                CustomMarkerCallbackFlags.CustomMarkerCallbackForceInvalidateStateTracking, job);
            cmd.SetGlobalTexture(Mask, mask);
            cmd.SetGlobalVector(Params, new Vector4(mask.width, mask.height, lights[0].w, lights[1].w));
            if (steps > 0) cmd.SetGlobalTexture(HazeMask, hazeMask);
            cmd.SetGlobalFloat(HazeSteps, steps);
        }
    }
}
