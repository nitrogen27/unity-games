using System;
using System.IO;
using HelloWorldRoom;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering.UnifiedRayTracing;
using Object = UnityEngine.Object;

// Run from Unity in batch mode with -executeMethod TwoRoomsLightingCheck.Run.
// The editor exits after the last capture. All changes are confined to Play Mode.
[InitializeOnLoad]
public static class TwoRoomsLightingCheck
{
    const string Key = "TwoRoomsLightingCheck.Running";
    const string Folder = "Logs/TwoRooms";
    static Camera camera;
    static RenderTexture target;
    static Light lamp, torch;
    static WolfDoor[] doors;
    static SurfaceCacheGIVolumeOverride gi;
    static float intensity;
    static bool hardware;
    static TwoRoomsLightingMode mode;
    static bool metal;
    static float ceilingClosed, ceilingOpen, ceilingDirect, ceilingRaster, floorBounce;
    static double deadline;
    static int tick;
    static int errors;
    static float entry, direct, dark, open, spot, spotCenter;
    static float originalRange, closedFloor, wallWithSun, edgeWithSun;
    static Transform leftSlab, rightSlab;
    const float Extension = 64f;

    static TwoRoomsLightingCheck()
    {
        EditorApplication.playModeStateChanged += OnPlayMode;
    }

    public static void Run()
    {
        if (!Application.isBatchMode) throw new InvalidOperationException("Run the lighting check in batch mode.");
        EditorSceneManager.OpenScene("Assets/Scenes/TwoRooms.unity");
        Directory.CreateDirectory(Folder);
        SessionState.SetBool(Key, true);
        EditorApplication.EnterPlaymode();
    }

    static void OnPlayMode(PlayModeStateChange state)
    {
        if (state != PlayModeStateChange.EnteredPlayMode || !SessionState.GetBool(Key, false)) return;
        SessionState.EraseBool(Key);
        try
        {
            ShaderUtil.allowAsyncCompilation = false;
            Time.captureDeltaTime = 1f / 60;
            camera = Camera.main;
            camera.GetComponentInParent<SimpleFirstPersonController>().enabled = false;
            lamp = GameObject.Find("Lantern").GetComponent<Light>();
            doors = Object.FindObjectsByType<WolfDoor>();
            var volume = GameObject.Find("06  Lighting").GetComponent<Volume>();
            hardware = RayTracingContext.GetCapabilities(RayTracingBackend.Hardware)
                .HasFlag(CapabilityMask.InlineRayTracing);
            mode = camera.GetComponent<TwoRoomsLightingMode>();
            if (!mode || mode.UsingHardware != hardware)
                throw new Exception("Unexpected lighting mode for this GPU");
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-testRasterBounce") >= 0)
                mode.SetMetal(false);
            if (!volume.profile.TryGet(out gi) || !gi.active || gi.enabled.value != hardware)
                throw new Exception("Unexpected Surface Cache GI state");
            if (!hardware && (!volume.profile.TryGet<ScreenSpaceReflectionVolumeSettings>(out var ssr) ||
                ssr.mode.value != ScreenSpaceReflectionVolumeSettings.ReflectionMode.Disabled))
                throw new Exception("SSR must be disabled in raster mode");
            if (!hardware && camera.GetUniversalAdditionalCameraData().scriptableRenderer !=
                UniversalRenderPipeline.asset.GetRenderer(0))
                throw new Exception("Expected raster renderer");
            if (!hardware)
            {
                var pipeline = UniversalRenderPipeline.asset;
                if (pipeline.renderScale <= 0f || pipeline.renderScale > 1f || QualitySettings.vSyncCount != 0 ||
                    Application.targetFrameRate < 60 || camera.GetUniversalAdditionalCameraData().requiresColorTexture)
                    throw new Exception("Raster frame pacing or render scaling was not configured");
                if (pipeline.additionalLightsShadowmapResolution != 2048 ||
                    pipeline.shadowCascadeCount < 2 ||
                    pipeline.mainLightShadowmapResolution != (pipeline.shadowDistance > 32f ? 4096 : 2048))
                    throw new Exception("Unexpected raster shadow budget");
            }
            intensity = gi.intensity.value;
            if (doors.Length != 2 || LightmapSettings.lightmaps.Length != 0)
                throw new Exception("Expected two sliding doors and no lightmaps");
            foreach (var light in Object.FindObjectsByType<Light>())
                if (light.lightmapBakeType != LightmapBakeType.Realtime)
                    throw new Exception("Non-realtime light " + light.name);
            target = new RenderTexture(1600, 900, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            camera.targetTexture = target;
            Application.logMessageReceived += CountErrors;
            deadline = EditorApplication.timeSinceStartup + 180;
            EditorApplication.update += CheckTimeout;
            RenderPipelineManager.endCameraRendering += Step;
            Debug.Log("TwoRooms Play Mode ready");
        }
        catch (Exception ex) { Fail(ex); }
    }

    static void CountErrors(string text, string trace, LogType type)
    {
        if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) ++errors;
    }

    static void CheckTimeout()
    {
        if (EditorApplication.timeSinceStartup > deadline) Fail(new TimeoutException("TwoRooms capture stalled"));
    }

    static void Step(ScriptableRenderContext context, Camera rendered)
    {
        if (rendered != camera) return;
        try
        {
            ++tick;
            if (tick > 600 && tick <= 630)
                torch.transform.rotation = Quaternion.Euler(0, (tick-600)*1.1f, 0);
            switch (tick)
            {
                case 108:
                    metal = mode.UsingMetal;
                    if (Array.IndexOf(Environment.GetCommandLineArgs(), "-requireMetalRT") >= 0 && !metal)
                        throw new Exception("Metal RT was required but did not complete a GPU dispatch");
                    entry = Save("Entry");
                    gi.intensity.Override(0);
                    break;
                case 144:
                    direct = Save("DirectOnly");
                    gi.intensity.Override(intensity);
                    lamp.enabled = false;
                    break;
                case 240:
                    dark = Save("LightOff");
                    foreach (var door in doors) door.Use();
                    break;
                case 320:
                    foreach (var door in doors)
                        if (!door.IsOpen) throw new Exception("Door failed to open");
                    open = Save("Open");
                    lamp.enabled = true;
                    break;
                case 321:
                    camera.transform.SetPositionAndRotation(new Vector3(3.4f,1.68f,8.85f), Quaternion.Euler(7,-55,0));
                    break;
                case 420:
                    Save("Window");
                    camera.transform.SetPositionAndRotation(new Vector3(5,1.76f,4.09f), Quaternion.Euler(0,-90,0));
                    break;
                case 516:
                    Save("Corridor");
                    camera.transform.SetPositionAndRotation(new Vector3(0,1.68f,-4.1f), Quaternion.identity);
                    lamp.enabled = false;
                    torch = new GameObject("Test spotlight").AddComponent<Light>();
                    torch.type = LightType.Spot;
                    torch.lightmapBakeType = LightmapBakeType.Realtime;
                    torch.color = new Color(.86f, .94f, 1);
                    torch.shadows = LightShadows.Soft;
                    torch.GetUniversalAdditionalLightData().additionalLightsShadowResolutionTier =
                        UniversalAdditionalLightData.AdditionalLightsShadowResolutionTierLow;
                    torch.spotAngle = 38;
                    torch.innerSpotAngle = 19;
                    torch.range = 12;
                    torch.intensity = 28f / Mathf.PI;
                    torch.transform.position = new Vector3(-1,1.4f,-4);
                    break;
                case 600:
                    spot = Save("Spotlight", out spotCenter);
                    break;
                case 642:
                    float moved = Save("SpotlightMoved", out float movedCenter);
                    if ((hardware ? entry <= direct + 1 : Math.Abs(entry - direct) > 1) ||
                        dark >= .5f * entry || open <= dark + 1 ||
                        spot <= dark + 1 || moved <= dark + 1 || movedCenter < spotCenter + .1f || errors > 0)
                        throw new Exception($"Lighting check failed. Entry {entry}, direct {direct}, dark {dark}, " +
                            $"open {open}, spotlight {spot} -> {moved}, center {spotCenter} -> {movedCenter}, errors={errors}");
                    torch.enabled = false;
                    camera.transform.SetPositionAndRotation(new Vector3(9.86f,1.68f,-11.23f), Quaternion.Euler(0,-.52f,0));
                    break;
                case 702:
                    Save("CorridorFromEntryEnd");
                    originalRange = CheckHallCoverage();
                    camera.transform.SetPositionAndRotation(new Vector3(9.6f,1.68f,19.41f), Quaternion.Euler(0,180,0));
                    break;
                case 762:
                    Save("CorridorFromWindowEnd", out _, out edgeWithSun, sampleEdge: true);
                    if (!hardware) RenderSettings.sun.enabled = false;
                    break;
                case 782:
                    if (!hardware)
                    {
                        Save("CorridorNoSun", out _, out float edgeWithoutSun, sampleEdge: true);
                        RenderSettings.sun.enabled = true;
                        Debug.Log($"TwoRooms wall edge with/without sun: {edgeWithSun:F2} / {edgeWithoutSun:F2}");
                        if (edgeWithSun > edgeWithoutSun + 5)
                            throw new Exception("Sun leaks through the wall/ceiling junction");
                    }
                    ExtendHall(Extension);
                    camera.transform.position += Vector3.forward * Extension;
                    break;
                case 822:
                    Save("ExtendedCorridor", out _, out wallWithSun);
                    float extended = CheckHallCoverage();
                    if (extended <= originalRange || (!hardware && UniversalRenderPipeline.asset.mainLightShadowmapResolution != 4096))
                        throw new Exception("Shadow coverage did not grow with the level");
                    RenderSettings.sun.enabled = false;
                    break;
                case 882:
                    Save("ExtendedNoSun", out _, out float wallWithoutSun);
                    if (!hardware && wallWithSun > wallWithoutSun + 5)
                        throw new Exception($"Sun leaks through the far wall: {wallWithSun} / {wallWithoutSun}");
                    ExtendHall(-Extension);
                    SetupFloorTest();
                    break;
                case 942:
                    closedFloor = Save("FloorClosed");
                    leftSlab.position += Vector3.left * 1.2f;
                    rightSlab.position += Vector3.right * 1.2f;
                    break;
                case 1002:
                    float through = Save("FloorOpening");
                    if (through < closedFloor + 5 || (!hardware && closedFloor > through * .5f) || errors > 0)
                        throw new Exception($"Floor opening did not transmit light: {closedFloor} -> {through}, errors={errors}");
                    if (hardware) { Pass(); break; }
                    // The only source points straight down in the hall. The
                    // camera looks up inside the entry, away from the lit floor.
                    mode.SetBlackout(true);
                    camera.transform.SetPositionAndRotation(new Vector3(0, 1.65f, -1.7f), Quaternion.Euler(-90,0,0));
                    torch.transform.position = new Vector3(0, 2.5f, 1.6f);
                    torch.intensity = 68f / Mathf.PI;
                    mode.RefreshShadowCoverage();
                    break;
                case 1050:
                    if (mode.ReturnCount == 0) throw new Exception("No reflected light was generated");
                    Save("BounceClosed", out _, out ceilingClosed);
                    foreach (var door in doors) door.Use();
                    break;
                case 1122:
                    Save("BounceOpen", out _, out ceilingOpen);
                    mode.LocalBounceEnabled = false;
                    break;
                case 1158:
                    if (mode.ReturnCount != 0) throw new Exception("Reflected light survived disable");
                    Save("BounceDirect", out _, out ceilingDirect);
                    mode.SetMetal(false);
                    mode.LocalBounceEnabled = true;
                    break;
                case 1194:
                    Save("BounceRaster", out _, out ceilingRaster);
                    if (mode.UsingMetal || mode.ReturnCount == 0 ||
                        Mathf.Min(ceilingOpen, ceilingRaster) < Mathf.Max(ceilingClosed, ceilingDirect) + 2 ||
                        Mathf.Abs(ceilingClosed - ceilingDirect) > 3)
                        throw new Exception($"Ceiling bounce failed. Closed {ceilingClosed}, open {ceilingOpen}, " +
                            $"direct {ceilingDirect}, raster {ceilingRaster}");
                    torch.enabled = false;
                    break;
                case 1230:
                    Save("BounceOff", out _, out float off);
                    if (mode.ReturnCount != 0 || off > ceilingDirect + 2) throw new Exception("Stale indirect light");
                    mode.SetMetal(metal);
                    camera.transform.SetPositionAndRotation(new Vector3(0,1.68f,-4.1f), Quaternion.identity);
                    mode.SetFlashlight(true);
                    break;
                case 1320:
                    Save("PlayerFlashlight");
                    if (mode.UsingMetal != metal || mode.ReturnCount == 0 || errors > 0)
                        throw new Exception($"Flashlight failed. Expected Metal={metal}, mode={mode.ModeName}, errors={errors}");
                    mode.SetFlashlight(false);
                    torch.transform.position = new Vector3(-2.8f, 2.4f, -3f);
                    torch.enabled = true;
                    camera.transform.SetPositionAndRotation(new Vector3(0,1.68f,-5.7f), Quaternion.Euler(14,-46,0));
                    break;
                case 1368:
                    floorBounce = Save("FloorBounce");
                    mode.LocalBounceEnabled = false;
                    break;
                case 1416:
                    float floorDirect = Save("FloorDirect");
                    if (floorBounce <= floorDirect + 1 || mode.ReturnCount != 0 || errors > 0)
                        throw new Exception($"Floor bounce {floorBounce}, direct {floorDirect}, errors={errors}");
                    mode.LocalBounceEnabled = true;
                    torch.transform.position = new Vector3(1.25f, 2.4f, -3);
                    torch.color = Color.red;
                    break;
                case 1452:
                    CheckReturn(Color.red);
                    torch.color = Color.blue;
                    break;
                case 1476:
                    CheckReturn(Color.blue);
                    if (errors > 0) throw new Exception($"Lighting errors={errors}");
                    Debug.Log($"TwoRooms ceiling bounce PASS. Closed {ceilingClosed}, open {ceilingOpen}, " +
                        $"direct {ceilingDirect}, raster {ceilingRaster}");
                    Pass();
                    break;
            }
        }
        catch (Exception ex) { Fail(ex); }
    }

    static void CheckReturn(Color expected)
    {
        // All room sources are off. Only the test spot and its floor bounce should be active.
        if (mode.ReturnCount != 1) throw new Exception("Unexpected number of floor returns");
        foreach (var light in Object.FindObjectsByType<Light>())
        {
            if (light == torch || !light.isActiveAndEnabled || light.type != LightType.Spot) continue;
            Vector3 p = light.transform.position;
            if (Mathf.Abs(p.x - 1.25f) > .1f || Mathf.Abs(p.z + 3) > .1f || Mathf.Abs(p.y) > .1f ||
                Vector3.Dot(light.transform.forward, Vector3.up) < .99f ||
                Vector4.Distance(light.color, expected) > .05f)
                throw new Exception($"Stale return after moving or recoloring spot: {p}, {light.color}");
            return;
        }
        throw new Exception("Missing reflected light");
    }

    static void Pass()
    {
        Debug.Log("TwoRooms Play Mode PASS");
        Finish(0);
    }

    static float CheckHallCoverage()
    {
        var pipeline = UniversalRenderPipeline.asset;
        float fadeStart = pipeline.shadowDistance * (1f - pipeline.cascadeBorder);
        var hall = GameObject.Find("Entry arm end").GetComponent<Renderer>().bounds;
        hall.Encapsulate(GameObject.Find("Window arm end").GetComponent<Renderer>().bounds);
        var roof = GameObject.Find("Crossbar ceiling").GetComponent<Renderer>().bounds;
        if (roof.min.x > hall.min.x + .001f || roof.max.x < hall.max.x - .001f)
            throw new Exception("Ceiling must cover the full width of both end walls");
        if (fadeStart <= hall.size.magnitude)
            throw new Exception($"Shadow fade at {fadeStart:F2} m overlaps the {hall.size.magnitude:F2} m hall diagonal");
        Debug.Log($"TwoRooms shadow coverage: hall={hall.size.magnitude:F1} fade={fadeStart:F1} cascades={pipeline.shadowCascadeCount}");
        return fadeStart;
    }

    static void ExtendHall(float metres)
    {
        foreach (var name in new[] { "Crossbar floor", "Crossbar ceiling", "Crossbar outer wall", "Window arm inner wall" })
        {
            var part = GameObject.Find(name).transform;
            part.localScale += Vector3.forward * metres;
            part.position += Vector3.forward * (.5f * metres);
        }
        GameObject.Find("Window arm end").transform.position += Vector3.forward * metres;
    }

    static void SetupFloorTest()
    {
        // Isolate direct light crossing an upper floor, with the camera below it.
        var origin = new Vector3(30, 0, 0);
        var floor = GameObject.Find("Crossbar floor");
        Transform Block(Vector3 center, Vector3 size)
        {
            var part = Object.Instantiate(floor, origin + center, Quaternion.identity).transform;
            part.localScale = size;
            return part;
        }
        Block(Vector3.down * .14f, new Vector3(10, .28f, 10));
        Block(new Vector3(0, 3, 5), new Vector3(10, 6, .28f));
        foreach (float side in new[] { -5f, 5f })
            Block(new Vector3(side, 3, 0), new Vector3(.28f, 6, 10));
        var slab = new Vector3(5, .28f, 10);
        leftSlab = Block(new Vector3(-2.5f, 3, 0), slab);
        rightSlab = Block(new Vector3(2.5f, 3, 0), slab);
        torch.transform.SetPositionAndRotation(origin + Vector3.up * 5.5f, Quaternion.Euler(90, 0, 0));
        torch.intensity = 80f / Mathf.PI;
        torch.enabled = true;
        camera.transform.position = origin + new Vector3(0, 1.6f, -3.2f);
        camera.transform.LookAt(origin);
    }

    static float Save(string name) => Save(name, out _);

    static float Save(string name, out float centerX) => Save(name, out centerX, out _);

    // A one-row leak can disappear in the average of a whole patch. Compare
    // the brightest row across the top of the far wall with and without sun.
    static float WallEdgeLuma(Color32[] pixels)
    {
        var wall = GameObject.Find("Entry arm end").GetComponent<Renderer>().bounds;
        var top = new Vector3(wall.center.x, wall.max.y, wall.max.z);
        var screen = camera.WorldToScreenPoint(top);
        int x = Mathf.RoundToInt(screen.x), y = Mathf.RoundToInt(screen.y);
        if (screen.z <= 0 || x < 80 || x + 80 >= target.width || y < 8 || y + 8 >= target.height)
            throw new Exception("The wall/ceiling junction is outside the test view");
        float brightest = 0;
        for (int row = y - 8; row <= y + 8; ++row)
        {
            float sum = 0;
            for (int col = x - 80; col < x + 80; ++col)
            {
                var c = pixels[row * target.width + col];
                sum += .2126f * c.r + .7152f * c.g + .0722f * c.b;
            }
            brightest = Mathf.Max(brightest, sum / 160f);
        }
        return brightest;
    }

    static float Save(string name, out float centerX, out float centerLuma, bool sampleEdge = false)
    {
        var img = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
        // An 8-bit camera target also quantizes the intermediate lighting buffer
        // in URP. Convert once, after HDR post-processing, for the PNG.
        var prior = RenderTexture.active;
        var ldr = RenderTexture.GetTemporary(target.width, target.height, 0,
            RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        try
        {
            Graphics.Blit(target, ldr);
            RenderTexture.active = ldr;
            img.ReadPixels(new Rect(0,0,target.width,target.height),0,0);
            File.WriteAllBytes(Path.Combine(Folder, name+".png"), img.EncodeToPNG());
            var pixels = img.GetPixels32();
            double sum = 0, moment = 0;
            for (int i = 0; i < pixels.Length; i++)
            {
                var c = pixels[i];
                double luma = .2126 * c.r + .7152 * c.g + .0722 * c.b;
                sum += luma;
                moment += (i % target.width) * luma;
            }
            // Small patch centred on the far wall in the long corridor test.
            centerLuma = 0;
            for (int y = target.height / 2 - 8; y < target.height / 2 + 8; y++)
            for (int x = target.width / 2 - 8; x < target.width / 2 + 8; x++)
            {
                var c = pixels[y * target.width + x];
                centerLuma += (.2126f * c.r + .7152f * c.g + .0722f * c.b) / 256;
            }
            if (sampleEdge) centerLuma = WallEdgeLuma(pixels);
            centerX = (float)(moment / (Math.Max(sum, 1) * target.width));
            float mean = (float)(sum / pixels.Length);
            Debug.Log($"TwoRooms recorded {name} frame={tick} mean={mean:F2} center={centerX:F2}");
            return mean;
        }
        finally
        {
            RenderTexture.active = prior;
            RenderTexture.ReleaseTemporary(ldr);
            Object.DestroyImmediate(img);
        }
    }

    static void Fail(Exception ex)
    {
        Debug.LogException(ex);
        Finish(1);
    }

    static void Finish(int code)
    {
        Application.logMessageReceived -= CountErrors;
        RenderPipelineManager.endCameraRendering -= Step;
        EditorApplication.update -= CheckTimeout;
        EditorApplication.delayCall += () => EditorApplication.Exit(code);
    }
}
