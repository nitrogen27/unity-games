using System;
using System.IO;
using HelloWorldRoom;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

// Unity -batchmode -projectPath . -executeMethod TwoRoomsLightingCheck.Run -logFile Logs/lighting.log
// Requires a graphics device (do not use -nographics). Fails rather than silently testing a fallback.
[InitializeOnLoad]
public static class TwoRoomsLightingCheck
{
    const string Key = "TwoRoomsLightingCheck.Running";
    const string Folder = "Logs/TwoRooms";
    static Camera camera;
    static TwoRoomsLightingMode mode;
    static WolfDoor[] doors;
    static Vector3[] shut, opened;
    static Vector3 view;
    static RenderTexture target;
    static Texture2D readback;
    static Color[] closedReference, firstDark;
    static float bounced;
    static int frame, errors;
    static double deadline;

    static TwoRoomsLightingCheck() => EditorApplication.playModeStateChanged += OnPlayMode;

    public static void Run()
    {
        if (!Application.isBatchMode) throw new InvalidOperationException("Run this check in Unity batch mode.");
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
            frame = errors = 0;
            ShaderUtil.allowAsyncCompilation = false;
            Time.captureDeltaTime = 1f / 60;
            camera = Camera.main;
            mode = camera.GetComponent<TwoRoomsLightingMode>();
            if (!mode || !mode.UsingSurfaceCache) throw new Exception("No geometry-traced GI backend; test not run.");
            var controller = camera.GetComponentInParent<SimpleFirstPersonController>();
            if (controller) controller.enabled = false;
            var interactor = camera.GetComponentInParent<WolfPlayerInteractor>();
            if (interactor) interactor.enabled = false;
            var menu = camera.GetComponent<TwoRoomsGraphicsMenu>();
            if (menu) menu.enabled = false;
            mode.LocalBounceEnabled = true;
            mode.BounceScale = 1;
            mode.EnvironmentIntensity = 1;
            camera.backgroundColor = Color.black;
            view = new Vector3(0, 1.68f, -4.1f);
            camera.transform.SetPositionAndRotation(view, Quaternion.identity);
            doors = Object.FindObjectsByType<WolfDoor>();
            if (doors.Length != 2) throw new Exception("Expected the two door leaves.");
            shut = new Vector3[doors.Length];
            opened = new Vector3[doors.Length];
            for (int i = 0; i < doors.Length; ++i)
            {
                shut[i] = doors[i].transform.position;
                opened[i] = shut[i] + new SerializedObject(doors[i]).FindProperty("openOffset").vector3Value;
                doors[i].enabled = false;
            }
            target = new RenderTexture(640, 360, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            camera.targetTexture = target;
            readback = new Texture2D(640, 360, TextureFormat.RGBAFloat, false, true);
            Application.logMessageReceived += CountErrors;
            RenderPipelineManager.endCameraRendering += AfterCamera;
            deadline = EditorApplication.timeSinceStartup + 600;
            EditorApplication.update += CheckTimeout;
        }
        catch (Exception e) { Fail(e); }
    }

    static void AfterCamera(ScriptableRenderContext context, Camera rendered)
    {
        if (rendered != camera) return;
        try
        {
            ++frame;
            AssertSources();
            if (errors != 0) throw new Exception("Rendering errors occurred; see log.");
            switch (frame)
            {
                case 60:
                    Capture("Authored");
                    mode.SetBlackout(true);
                    mode.SetFlashlight(true);
                    break;
                case 120:
                    bounced = Mean(Capture("FlashlightGI"));
                    mode.LocalBounceEnabled = false;
                    break;
                case 180:
                    float direct = Mean(Capture("FlashlightDirect"));
                    if (bounced <= direct + .0001f) throw new Exception($"No measurable diffuse transport: GI={bounced}, direct={direct}");
                    mode.LocalBounceEnabled = true;
                    break;
                case 240:
                    mode.SetFlashlight(false);
                    break;
                case 241:
                    firstDark = Capture("SourceOffFirstFrame");
                    break;
                case 300:
                    var dark = Capture("SourceOffSettled");
                    AssertNoResidual(firstDark, dark, "Source disable");
                    if (Mean(dark) > .003f) throw new Exception("Light remains with all emitters and external sky disabled.");
                    mode.SetBlackout(false);
                    foreach (var fixture in Object.FindObjectsByType<TwoRoomsLuminaire>())
                        fixture.GetComponent<Light>().enabled = false;
                    break;
                case 360:
                    closedReference = Capture("SunOnlyClosed");
                    SetDoors(1);
                    break;
                case 420:
                    var open = Capture("SunOnlyOpen");
                    if (Mean(open) <= Mean(closedReference) + .00005f)
                        throw new Exception("Door source-isolation setup did not transmit measurable light.");
                    SetDoors(0);
                    break;
                case 450:
                    SetDoors(1);
                    break;
                case 510:
                    camera.transform.position = view;
                    SetDoors(0);
                    break;
                case 540:
                    Capture("WalkClosedSettled");
                    Debug.Log("TwoRooms lighting PASS: real source inventory, GI/direct isolation, immediate source-off, stationary and moving-camera door closure.");
                    Finish(0);
                    break;
            }
            // Inspect the FIRST closed frame and the next seven; a settled-only
            // screenshot would miss the original disappearing blue afterglow.
            if ((frame >= 421 && frame <= 428) || (frame >= 511 && frame <= 518))
                AssertNoResidual(Capture($"Closed-{frame}"), closedReference, $"Door frame {frame}");
            if (frame > 450 && frame < 510)
            {
                float t = (frame - 450) / 60f;
                camera.transform.position = view + Vector3.forward * (6f * Mathf.Sin(t * Mathf.PI));
            }
        }
        catch (Exception e) { Fail(e); }
    }

    static void AssertSources()
    {
        foreach (var light in Object.FindObjectsByType<Light>())
        {
            if (light.gameObject.scene != camera.gameObject.scene) continue;
            bool real = light == RenderSettings.sun || light.GetComponent<TwoRoomsLuminaire>() ||
                (light.name == "Player flashlight" && light.transform.parent == camera.transform);
            if (!real) throw new Exception("Unexpected auxiliary source: " + light.name);
        }
        if (camera.GetUniversalAdditionalCameraData().antialiasing == AntialiasingMode.TemporalAntiAliasing)
            throw new Exception("Temporal camera history must not retain blocked illumination.");
    }

    static void SetDoors(float open)
    {
        for (int i = 0; i < doors.Length; ++i)
            doors[i].transform.position = Vector3.Lerp(shut[i], opened[i], open);
    }

    static Color[] Capture(string name)
    {
        var previous = RenderTexture.active;
        try
        {
            RenderTexture.active = target;
            readback.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0, false);
            readback.Apply(false);
            File.WriteAllBytes(Path.Combine(Folder, name + ".exr"), readback.EncodeToEXR());
            return readback.GetPixels();
        }
        finally { RenderTexture.active = previous; }
    }

    static float Luma(Color c) => c.r * .2126f + c.g * .7152f + c.b * .0722f;

    static float Mean(Color[] pixels)
    {
        double sum = 0;
        foreach (var p in pixels) sum += Luma(p);
        return (float)(sum / pixels.Length);
    }

    static void AssertNoResidual(Color[] current, Color[] settled, string label)
    {
        var excess = new float[current.Length];
        double sum = 0;
        for (int i = 0; i < current.Length; ++i)
        {
            excess[i] = Mathf.Max(0, Luma(current[i]) - Luma(settled[i]));
            sum += excess[i];
        }
        Array.Sort(excess);
        float high = excess[(int)(excess.Length * .999f)];
        if (sum / excess.Length > .006 || high > .05f)
            throw new Exception($"{label}: residual light mean={sum / excess.Length:F5}, p99.9={high:F5}");
    }

    static void CountErrors(string message, string stack, LogType type)
    {
        if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) ++errors;
    }

    static void CheckTimeout()
    {
        if (EditorApplication.timeSinceStartup > deadline) Fail(new Exception("Lighting validation timed out."));
    }

    static void Fail(Exception e) { Debug.LogException(e); Finish(1); }

    static void Finish(int code)
    {
        RenderPipelineManager.endCameraRendering -= AfterCamera;
        Application.logMessageReceived -= CountErrors;
        EditorApplication.update -= CheckTimeout;
        if (camera) camera.targetTexture = null;
        if (target) { target.Release(); Object.DestroyImmediate(target); }
        if (readback) Object.DestroyImmediate(readback);
        Time.captureDeltaTime = 0;
        EditorApplication.Exit(code);
    }
}

