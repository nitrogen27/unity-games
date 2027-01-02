using System.Linq;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace HelloWorldRoom
{
    // Optional ray tracing for the TwoRooms camera: shadows of the lamp and the
    // sun, reflections and one bounce of diffuse light with the real geometry and
    // any position of the door. Off, unsupported or without TwoRoomsFilm the
    // scene keeps its ordinary lighting.
    [DisallowMultipleComponent, RequireComponent(typeof(TwoRoomsFilm))]
    public sealed class TwoRoomsRayTracing : MonoBehaviour
    {
        [SerializeField, Tooltip("Trace shadows, reflections and bounced light in Play mode")]
        private bool rayTracing;
        [SerializeField, Tooltip("Switches ray tracing in Play mode")]
        private KeyCode key = KeyCode.R;
        [SerializeField, Range(1, 8), Tooltip("Rays for the bounced light per 2x2 pixels in a frame")]
        private int samples = 1;
        [SerializeField] private ComputeShader tracer;
        [SerializeField] private TwoRoomsLightScattering lighting;

        private const string Keyword = "TWO_ROOMS_RAYS", Units = "TWO_ROOMS_RTX";
        private const int ColourSize = 1024, Photons = 1024, Settling = 24, Settled = 192;

        private static readonly int[] Vectors = Ids("_Beam", "_Window", "_Bars", "_Opening", "_Lamp", "_Tungsten", "_Daylight", "_Sky", "_Dust");
        private static readonly int[] ViewNow = Ids("_RayEye", "_RayCorner", "_RayAcross", "_RayUpward"), ViewThen = Ids("_EyeThen", "_CornerThen", "_AcrossThen", "_UpwardThen");
        private static readonly int[] New = Ids("_New0", "_New1"), Old = Ids("_Old0", "_Old1"), Out = Ids("_Out0", "_Out1");
        private static readonly int Planes = Shader.PropertyToID("_RayPlanes"), PlanesThen = Shader.PropertyToID("_PlanesThen");

        private Camera view;
        private TwoRoomsFilm film;
        private CommandBuffer commands;
        private TwoRoomsRayScene scene;
        private RenderTexture colours;
        private GraphicsBuffer photons;
        // Two frames of planes, shadows, light and reflections, and the targets
        // in between.
        private RenderTexture[] planes, shadows, shade, mirrors, mirror;
        private RenderTexture[][] lights, bounce;
        private int width, height, frame, turn;
        private Matrix4x4 clipThen;
        private Vector3[] viewThen;
        private readonly Vector4[] valuesThen = new Vector4[Vectors.Length];
        private readonly Vector4[] pendantThen = new Vector4[TwoRoomsLightScattering.PendantCount];
        private Vector2 shiftThen;
        private bool running, hardware;
        private TwoRoomsRayPanel panel;
        private TwoRoomsTemporalAA temporal;
        private Vector2 lastShape;
        private Vector4 lastQuality;
        private int lastSamples;
        private bool shortcutHeld;
        public bool PanelOpen => panel != null && panel.IsOpen;
        public int ReflectionRays => panel?.ReflectionRays ?? 0;
        public int ReflectionBounces => panel?.Bounces ?? 0;
        public int ShadowRays => panel?.ShadowRays ?? 0;
        private int lastView;

        // Runtime preset selection also available to the Unity editor bridge.
        public enum Look { Custom = -1, Natural, Cinematic, UltraRTX }
        public Look Preset
        {
            get => panel == null ? Look.Custom : (Look)panel.Preset;
            set
            {
                if (panel == null || !lighting || value < Look.Natural || value > Look.UltraRTX) return;
                panel.Apply((int)value, ref samples);
                rayTracing = true;
            }
        }

        private static int[] Ids(params string[] names) => names.Select(Shader.PropertyToID).ToArray();

        // Only the ray tracing units of a graphics card keep the frame short enough.
        // Unity does not offer them on Metal, so a Mac keeps the ordinary light.
        private bool Supported
        {
            get
            {
                if (!SystemInfo.supportsInlineRayTracing || !tracer || !lighting || !tracer.HasKernel("Light")) return false;
                tracer.EnableKeyword(Units);
                return tracer.IsSupported(tracer.FindKernel("Light")) &&
                    SystemInfo.IsFormatSupported(GraphicsFormat.R32G32_UInt, GraphicsFormatUsage.LoadStore) &&
                    SystemInfo.IsFormatSupported(GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormatUsage.LoadStore);
            }
        }

        private void Awake()
        {
            view = GetComponent<Camera>();
            film = GetComponent<TwoRoomsFilm>();
            temporal = GetComponent<TwoRoomsTemporalAA>();
            panel = new TwoRoomsRayPanel(film, lighting);
        }

        private void Update()
        {
            if (Input.GetKeyDown(key)) rayTracing = !rayTracing;
            // Also poll held keys when the Game view gains focus mid-press.
            bool held = Input.GetKey(KeyCode.F2) || Input.GetKey(KeyCode.Tab);
            if (!shortcutHeld && (held || Input.GetKeyDown(KeyCode.F2) || Input.GetKeyDown(KeyCode.Tab)))
                panel.Toggle();
            else if (Input.GetKeyDown(KeyCode.Escape)) panel.Close();
            shortcutHeld = held;
        }

        public bool TryOpenPanel(Vector3 mouse)
        {
            if (!isActiveAndEnabled || panel == null || PanelOpen || Cursor.lockState == CursorLockMode.Locked ||
                !TwoRoomsRayPanel.Launcher.Contains(new Vector2(mouse.x, Screen.height - mouse.y))) return false;
            panel.Toggle();
            return true;
        }

#if UNITY_EDITOR
        [UnityEditor.MenuItem("Tools/TwoRooms/RTX Settings")]
        private static void ToggleSettings()
        {
            if (Camera.main && Camera.main.TryGetComponent(out TwoRoomsRayTracing rays) && rays.isActiveAndEnabled)
                rays.panel?.Toggle();
        }

        [UnityEditor.MenuItem("Tools/TwoRooms/RTX Settings", true)]
        private static bool CanToggleSettings() => Application.isPlaying && Camera.main &&
            Camera.main.TryGetComponent(out TwoRoomsRayTracing rays) && rays.isActiveAndEnabled;
#endif

        private void OnGUI() => panel.Draw(ref rayTracing, ref samples, running && hardware);

        private void OnPreRender()
        {
            if (rayTracing && !running && !Supported)
            {
                Debug.LogWarning("Ray tracing for TwoRooms needs a graphics card with ray tracing units, its tracer and the lighting component. The ordinary lighting stays on.", this);
                rayTracing = false;
            }
            if (!rayTracing || !film.isActiveAndEnabled || !lighting.isActiveAndEnabled || view.orthographic)
            {
                Stop();
                return;
            }
            if (!running) Begin();
            if (lastView != panel.View && temporal) temporal.ResetHistory();
            lastView = panel.View;
            Record();
            Shader.EnableKeyword(Keyword);
        }

        private void OnPostRender() => Shader.DisableKeyword(Keyword);

        private void Begin()
        {
            running = true;
            if (temporal) temporal.ResetHistory();
            commands = new CommandBuffer { name = "TwoRooms rays" };
            view.AddCommandBuffer(CameraEvent.BeforeLighting, commands);
            if (scene == null) Load();
            Debug.Log("TwoRooms ray tracing on: " + (hardware ? "ray tracing units of " : "compute shader on ") + SystemInfo.graphicsDeviceName + ".", this);
        }

        private void Stop()
        {
            if (!running) return;
            running = false;
            if (temporal) temporal.ResetHistory();
            view.RemoveCommandBuffer(CameraEvent.BeforeLighting, commands);
            commands.Release();
            Release();
            Debug.Log("TwoRooms ray tracing off.", this);
        }

        private void OnDisable()
        {
            panel?.Close();
            Shader.DisableKeyword(Keyword);
            Stop();
            scene?.Dispose();
            photons?.Dispose();
            scene = null;
            photons = null;
            if (colours) Destroy(colours);
        }

        // The geometry is read once. Later both leaves and the movers change places.
        private void Load()
        {
            // The compute shader alone is left for checks without such a card,
            // Supported keeps it out of the game.
            hardware = SystemInfo.supportsInlineRayTracing;
            if (hardware)
            {
                tracer.EnableKeyword(Units);
                hardware = tracer.IsSupported(tracer.FindKernel("Light"));
            }
            if (!hardware) tracer.DisableKeyword(Units);

            // What the encounter draws walks, spins, breaks or is picked up.
            var movers = FindObjectsByType<BastionEncounter>()
                .SelectMany(encounter => encounter.GetComponentsInChildren<MeshRenderer>(true)).ToHashSet();
            var readable = FindObjectsByType<MeshRenderer>()
                .Where(r => r.enabled && r.gameObject.scene == gameObject.scene && !movers.Contains(r)).Concat(movers)
                .Where(r => r.sharedMaterial && r.TryGetComponent(out MeshFilter filter) && filter.sharedMesh)
                .ToLookup(r => r.GetComponent<MeshFilter>().sharedMesh.isReadable);
            foreach (var renderer in readable[false])
                Debug.LogWarning("Rays pass through " + renderer.name + ". Its mesh needs Read/Write in the import settings.", renderer);
            scene = new TwoRoomsRayScene(readable[true].Where(r => !movers.Contains(r)), readable[true].Where(movers.Contains),
                lighting.Leaf, lighting.WindowLeaf, lighting.Fixture, hardware);
            photons = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2 * Photons + 1, 32);

            colours = new RenderTexture(ColourSize, ColourSize, 0, GraphicsFormat.R16G16B16A16_SFloat)
            {
                name = "TwoRooms ray colours", dimension = TextureDimension.Tex2DArray, volumeDepth = Mathf.Max(1, scene.Materials.Count),
                enableRandomWrite = true, useMipMap = true, autoGenerateMips = false, hideFlags = HideFlags.HideAndDontSave
            };
            colours.Create();
            int kernel = tracer.FindKernel("Reflectances");
            for (int i = 0; i < scene.Materials.Count; ++i)
            {
                var material = scene.Materials[i];
                Texture Map(string name) => material.HasProperty(name) ? material.GetTexture(name) : null;
                float Number(string name) => material.HasProperty(name) ? material.GetFloat(name) : 1;
                var metal = Map("_MAHS") ?? Map("_MetallicGlossMap");
                tracer.SetTexture(kernel, "_New0", material.mainTexture);
                tracer.SetTexture(kernel, "_New1", metal ? metal : Texture2D.blackTexture);
                tracer.SetTexture(kernel, "_OutColours", colours);
                tracer.SetVector("_Tone", new Vector4(Number("_Reflectance"), Number("_Saturation"), i, metal ? 1 : 0));
                tracer.Dispatch(kernel, ColourSize / 8, ColourSize / 8, 1);
            }
            colours.GenerateMips();
        }

        private static RenderTexture Target(string name, GraphicsFormat format, int width, int height)
        {
            var texture = new RenderTexture(width, height, 0, format)
            {
                name = "TwoRooms ray " + name, enableRandomWrite = true, filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave
            };
            texture.Create();
            return texture;
        }

        private void Allocate()
        {
            Release();
            width = view.pixelWidth;
            height = view.pixelHeight;
            const GraphicsFormat Half4 = GraphicsFormat.R16G16B16A16_SFloat;
            int w = (width + 1) / 2, h = (height + 1) / 2;
            RenderTexture[] Pair(string name, GraphicsFormat format) => new[] { Target(name, format, width, height), Target(name, format, width, height) };
            RenderTexture[] Halves(string name) => new[] { Target(name + " light", Half4, w, h), Target(name + " moment", Half4, w, h) };
            planes = Pair("planes", GraphicsFormat.R32G32_UInt);
            shadows = Pair("shadow history", Half4);
            shade = Pair("shadows", Half4);
            lights = new[] { Halves("history"), Halves("history") };
            bounce = new[] { Halves("new"), Halves("new") };
            mirrors = Pair("mirror history", Half4);
            // Each reflection sample keeps its own hit position and sampling density.
            int rows = h * ReflectionRays;
            mirror = new[] { Target("mirror", Half4, w, rows), Target("mirror hits", GraphicsFormat.R32G32B32A32_SFloat, w, rows) };
            // An empty history counts as no frames.
            var active = RenderTexture.active;
            foreach (var texture in shadows.Concat(lights[0]).Concat(lights[1]).Concat(mirrors).Concat(planes))
            {
                RenderTexture.active = texture;
                GL.Clear(false, true, Color.clear);
            }
            RenderTexture.active = active;
            viewThen = null;
        }

        private void Release()
        {
            if (planes == null) return;
            foreach (var texture in planes.Concat(shadows).Concat(shade).Concat(lights[0]).Concat(lights[1]).Concat(bounce[0]).Concat(bounce[1]).Concat(mirrors).Concat(mirror))
                Destroy(texture);
            planes = null;
        }

        private void Record()
        {
            commands.Clear();
            if (planes == null || width != view.pixelWidth || height != view.pixelHeight ||
                mirror[0].height != ((height + 1) / 2) * ReflectionRays) Allocate();

            // The light comes from the ordinary mode, the values are the same.
            var block = lighting.Values;
            Vector2 shift = lighting.Shifts;
            // Only a change to the ray distribution invalidates the accumulated samples.
            // Gains and diagnostic views are applied when compositing.
            var settings = panel.Settings;
            var shape = new Vector2(settings.z, settings.w);
            var quality = new Vector4(ReflectionRays, ReflectionBounces, ShadowRays, panel.Distance);
            bool same = shape == lastShape && quality == lastQuality && samples == lastSamples;
            if (!same && temporal) temporal.ResetHistory();
            lastQuality = quality;
            lastSamples = samples;
            commands.SetComputeIntParam(tracer, "_ReflectionRays", ReflectionRays);
            commands.SetComputeIntParam(tracer, "_ReflectionBounces", ReflectionBounces);
            commands.SetComputeIntParam(tracer, "_ShadowRays", ShadowRays);
            commands.SetComputeFloatParam(tracer, "_ReflectionDistance", panel.Distance);
            lastShape = shape;
            commands.SetComputeVectorParam(tracer, "_TwoRoomsRaySettings", settings);
            commands.SetGlobalVector("_TwoRoomsRaySettings", settings);
            commands.SetGlobalInt("_TwoRoomsRayView", panel.View);
            for (int i = 0; i < Vectors.Length; ++i)
            {
                var value = block.GetVector(Vectors[i]);
                commands.SetComputeVectorParam(tracer, Vectors[i], value);
                same &= value.Equals(valuesThen[i]);
                valuesThen[i] = value;
            }
            for (int i = 0; i < pendantThen.Length; ++i)
            {
                same &= pendantThen[i].Equals(lighting.PendantPower[i]);
                pendantThen[i] = lighting.PendantPower[i];
            }
            commands.SetComputeVectorArrayParam(tracer, "_Pendants", lighting.PendantPositions);
            commands.SetComputeVectorArrayParam(tracer, "_PendantPower", lighting.PendantPower);
            commands.SetComputeMatrixParam(tracer, "_LampSpace", block.GetMatrix("_LampSpace"));
            commands.SetComputeVectorParam(tracer, "_TwoRoomsDoors", shift);
            commands.SetComputeFloatParam(tracer, "_PatchInset", block.GetFloat("_PatchInset"));
            // Discard indirect and mirror history the instant either leaf seals its opening,
            // or something is destroyed or picked up. Where a body only moves, the
            // shaders shorten the history of the pixels around its light paths.
            bool changed = scene.Place(commands, shift);
            bool sealedDoor = (shift.x <= 0 && shiftThen.x > 0) || (shift.y <= 0 && shiftThen.y > 0);
            commands.SetComputeFloatParam(tracer, "_Memory", !same || sealedDoor || changed ? 1 : shift != shiftThen ? Settling : Settled);
            commands.SetComputeFloatParam(tracer, "_Settling", Settling);
            commands.SetComputeVectorArrayParam(tracer, "_Moved", scene.Moved);
            commands.SetComputeIntParam(tracer, "_MovedCount", scene.MovedCount);
            shiftThen = shift;

            // Rays through the pixel centres, with the jitter of the TAA.
            var lens = view.projectionMatrix;
            var pose = view.cameraToWorldMatrix;
            var corner = pose.MultiplyVector(new Vector3(
                (-1 + 1f / width + lens.m02) / lens.m00, (-1 + 1f / height + lens.m12) / lens.m11, -1));
            // Subtracting neighbouring rays amplifies jitter-dependent rounding across the
            // screen. Compute the steps directly so a wall stays on the same side of a portal.
            var across = pose.MultiplyVector(new Vector3(2f / (width * lens.m00), 0, 0));
            var up = pose.MultiplyVector(new Vector3(0, 2f / (height * lens.m11), 0));
            var rays = new[] { view.transform.position, corner, across, up };
            var clip = view.nonJitteredProjectionMatrix * view.worldToCameraMatrix;
            bool first = viewThen == null;
            for (int i = 0; i < 4; ++i)
            {
                commands.SetComputeVectorParam(tracer, ViewNow[i], rays[i]);
                commands.SetGlobalVector(ViewNow[i], rays[i]);
                commands.SetComputeVectorParam(tracer, ViewThen[i], first ? rays[i] : viewThen[i]);
            }
            commands.SetComputeMatrixParam(tracer, "_Now", clip);
            commands.SetComputeMatrixParam(tracer, "_Then", first ? clip : clipThen);
            viewThen = rays;
            clipThen = clip;

            float near = 1 / view.nearClipPlane, far = 1 / view.farClipPlane;
            commands.SetComputeVectorParam(tracer, "_DepthScale", SystemInfo.usesReversedZBuffer ? new Vector2(near - far, far) : new Vector2(far - near, near));
            commands.SetComputeIntParams(tracer, "_RaySize", width, height);
            commands.SetComputeIntParam(tracer, "_RayFrame", frame);
            commands.SetGlobalInt("_RayFrame", frame);
            frame = (frame + 1) & 1023;
            commands.SetComputeIntParam(tracer, "_Samples", samples);

            turn = 1 - turn;
            var plane = planes[turn];
            int kernel = Kernel("Planes", plane);
            commands.SetComputeTextureParam(tracer, kernel, "_Depth", BuiltinRenderTextureType.ResolvedDepth);
            commands.SetComputeTextureParam(tracer, kernel, "_OutPlanes", plane);
            Run(kernel, width, height);

            Pass("Shadows", null, shade[..1], width, height);
            Pass("ShadowHistory", shade[..1], shadows[turn..(turn + 1)], width, height, shadows[(1 - turn)..(2 - turn)]);
            var from = shadows[turn];
            for (int i = 0; i < 3; ++i)
            {
                commands.SetComputeIntParam(tracer, "_Stride", 1 << i);
                Pass("ShadowFilter", new[] { from }, new[] { shade[i & 1] }, width, height);
                from = shade[i & 1];
            }
            commands.SetGlobalTexture("_RayShadow", from);

            int w = (width + 1) / 2, h = (height + 1) / 2;
            kernel = Kernel("Photons", plane);
            commands.SetComputeBufferParam(tracer, kernel, "_OutPhotons", photons);
            commands.DispatchCompute(tracer, kernel, (2 * Photons + 64) / 64, 1, 1);
            Pass("Light", null, bounce[0], w, h);
            Pass("LightHistory", bounce[0], lights[turn], w, h, lights[1 - turn]);
            var last = lights[turn];
            for (int i = 0; i < 4; ++i)
            {
                commands.SetComputeIntParam(tracer, "_Stride", 1 << i);
                Pass("LightFilter", last, bounce[i & 1], w, h);
                last = bounce[i & 1];
            }
            Pass("Mirror", null, mirror, w, h * ReflectionRays);
            Pass("MirrorHistory", mirror, mirrors[turn..(turn + 1)], width, height, mirrors[(1 - turn)..(2 - turn)]);
            commands.SetGlobalTexture(Planes, plane);
            commands.SetGlobalTexture("_RayLight", last[0]);
            commands.SetGlobalTexture("_RayMoment", last[1]);
            commands.SetGlobalTexture("_RayMirror", mirrors[turn]);
        }

        private int Kernel(string name, RenderTexture plane)
        {
            int kernel = tracer.FindKernel(name);
            if (name == "Planes") return kernel;
            commands.SetComputeTextureParam(tracer, kernel, Planes, plane);
            commands.SetComputeTextureParam(tracer, kernel, PlanesThen, planes[1 - turn]);
            commands.SetComputeTextureParam(tracer, kernel, "_Specular", BuiltinRenderTextureType.GBuffer1);
            commands.SetComputeTextureParam(tracer, kernel, "_Relief", BuiltinRenderTextureType.GBuffer2);
            if (name != "Shadows" && name != "Photons" && name != "Light" && name != "Mirror") return kernel;
            if (name != "Photons") commands.SetComputeBufferParam(tracer, kernel, "_Photons", photons);
            if (hardware) commands.SetRayTracingAccelerationStructure(tracer, kernel, "_RayAccel", scene.Hardware);
            else
            {
                commands.SetComputeBufferParam(tracer, kernel, "_RayNodes", scene.Nodes);
                commands.SetComputeIntParams(tracer, "_RayRoots", scene.LanternRoot, scene.LeafRoot);
                commands.SetComputeBufferParam(tracer, kernel, "_RayMovers", scene.Movers);
                commands.SetComputeIntParam(tracer, "_RayMoverCount", scene.MoverCount);
            }
            commands.SetComputeBufferParam(tracer, kernel, "_RayTriangles", scene.Triangles);
            commands.SetComputeBufferParam(tracer, kernel, "_RayLooks", scene.Looks);
            commands.SetComputeTextureParam(tracer, kernel, "_RayColours", colours);
            commands.SetComputeTextureParam(tracer, kernel, "_Transport", lighting.Values.GetTexture("_Transport"));
            commands.SetComputeTextureParam(tracer, kernel, "_Distribution", lighting.Values.GetTexture("_Distribution"));
            return kernel;
        }

        private void Pass(string name, RenderTexture[] input, RenderTexture[] output, int w, int h, RenderTexture[] past = null)
        {
            int kernel = Kernel(name, planes[turn]);
            void Bind(int[] slots, RenderTexture[] textures)
            {
                for (int i = 0; textures != null && i < textures.Length; ++i) commands.SetComputeTextureParam(tracer, kernel, slots[i], textures[i]);
            }
            Bind(New, input);
            Bind(Old, past);
            Bind(Out, output);
            Run(kernel, w, h);
        }

        private void Run(int kernel, int w, int h) => commands.DispatchCompute(tracer, kernel, (w + 7) / 8, (h + 7) / 8, 1);
    }
}
