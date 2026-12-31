using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace HelloWorldRoom
{
    [DefaultExecutionOrder(-50), DisallowMultipleComponent, RequireComponent(typeof(Camera))]
    public sealed class TwoRoomsLightingMode : MonoBehaviour
    {
        [SerializeField] private Volume lighting;
        private TwoRoomsRasterQuality rasterQuality;
        private TwoRoomsShadowCoverage shadowCoverage;
        [SerializeField] private UniversalRendererData hardwareRenderer;
        private SurfaceCacheGIVolumeOverride gi;
        private AmbientMode previousAmbientMode;
        private Color previousSky, previousEquator, previousGround;
        private float previousAmbientIntensity;
        private float environmentIntensity = 1;
        private readonly List<Light> muted = new();
        private Light flashlight;
        private bool blackout;
        public bool UsingSurfaceCache { get; private set; }
        public bool UsingHardware => UsingSurfaceCache && HardwareSurfaceCacheGI.HardwareSupported;
        public bool LocalBounceEnabled { get; set; } = true;
        public float BounceScale { get; set; } = 1;
        public float EnvironmentIntensity
        {
            get => environmentIntensity;
            set { environmentIntensity = Mathf.Max(0, value); ApplyEnvironment(); }
        }
        public string ModeName => !UsingSurfaceCache || !LocalBounceEnabled ? "GI OFF" :
            UsingHardware ? "GI HW RT" : "GI COMPUTE";

        private void OnEnable()
        {
            previousAmbientMode = RenderSettings.ambientMode;
            previousSky = RenderSettings.ambientSkyColor;
            previousEquator = RenderSettings.ambientEquatorColor;
            previousGround = RenderSettings.ambientGroundColor;
            previousAmbientIntensity = RenderSettings.ambientIntensity;

            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            int index = -1;
            if (HardwareSurfaceCacheGI.Supported && hardwareRenderer && pipeline)
            {
                var renderers = pipeline.rendererDataList;
                for (int i = 0; i < renderers.Length; i++)
                    if (renderers[i] == hardwareRenderer) { index = i; break; }
            }
            var camera = GetComponent<Camera>();
            var cameraData = camera.GetUniversalAdditionalCameraData();
            cameraData.SetRenderer(index);
            UsingSurfaceCache = index >= 0;
            // Spatial AA cannot retain a bright frame after an occluder moves.
            cameraData.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
            cameraData.antialiasingQuality = AntialiasingQuality.High;
            cameraData.resetHistory = true;

            var profile = lighting ? lighting.profile : null;
            if (profile)
            {
                profile.TryGet(out gi);
                if (gi)
                {
                    gi.enabled.Override(UsingSurfaceCache && LocalBounceEnabled);
                    gi.intensity.Override(BounceScale);
                    // The global probe cannot test visibility at the receiving surface.
                    gi.volumeDistanceFallback.Override(false);
                    // Avoid spreading cached energy between walls and moving door leaves.
                    gi.patchFilteringSpatialEnabled.Override(false);
                    gi.patchFilteringPostTemporalEnabled.Override(false);
                    gi.screenFilteringLookupSampleCount.Override(1);
                    gi.screenFilteringDenoisingPassCount.Override(0);
                }
                if (profile.TryGet<ScreenSpaceReflectionVolumeSettings>(out var ssr))
                {
                    ssr.temporalFiltering.Override(false);
                    ssr.reflectSky.Override(false);
                }
            }
            UsingSurfaceCache &= gi != null;
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = UsingSurfaceCache ? new Color(1.14f, 1.32f, 1.56f) : Color.black;
            RenderSettings.ambientEquatorColor = UsingSurfaceCache ? new Color(.82f, .98f, 1.2f) : Color.black;
            RenderSettings.ambientGroundColor = UsingSurfaceCache ? new Color(.26f, .32f, .45f) : Color.black;
            ApplyEnvironment();
            if (!UsingHardware && pipeline) rasterQuality = new TwoRoomsRasterQuality(camera, pipeline);
            if (pipeline) shadowCoverage = new TwoRoomsShadowCoverage(camera, pipeline, UsingHardware, rasterQuality);
            Debug.Log($"TwoRooms lighting: {ModeName}; indirect light uses real emitters and mesh visibility.");
            if (!UsingSurfaceCache)
                Debug.LogWarning("Surface Cache GI unavailable. Direct light only; no helper lights are created.");
        }

        private void ApplyEnvironment()
        {
            // SCGI samples the external sky only after a ray misses the scene.
            // A renderer without SCGI must not apply unoccluded ambient SH indoors.
            RenderSettings.ambientIntensity = UsingSurfaceCache && !blackout ? environmentIntensity : 0;
        }

        public void RefreshShadowCoverage() => shadowCoverage?.Refresh();

        public void SetFlashlight(bool on)
        {
            if (!flashlight && on)
            {
                flashlight = new GameObject("Player flashlight").AddComponent<Light>();
                flashlight.transform.SetParent(transform, false);
                flashlight.type = LightType.Spot;
                flashlight.color = new Color(.93f, .97f, 1);
                flashlight.intensity = 36f / Mathf.PI;
                flashlight.spotAngle = 39;
                flashlight.innerSpotAngle = 21;
                flashlight.range = 16;
                flashlight.shadows = LightShadows.Soft;
                flashlight.shadowBias = .018f;
                flashlight.shadowNormalBias = .1f;
                var data = flashlight.GetUniversalAdditionalLightData();
                data.additionalLightsShadowResolutionTier = UniversalAdditionalLightData.AdditionalLightsShadowResolutionTierLow;
                data.softShadowQuality = SoftShadowQuality.Medium;
            }
            if (flashlight) flashlight.enabled = on;
        }

        // Only restore the sources this switch actually turned off.
        public void SetBlackout(bool on)
        {
            if (blackout == on) return;
            blackout = on;
            ApplyEnvironment();
            if (!on)
            {
                foreach (var light in muted) if (light) light.enabled = true;
                muted.Clear();
                return;
            }
            void Mute(Light light)
            {
                if (!light || !light.enabled) return;
                muted.Add(light);
                light.enabled = false;
            }
            foreach (var fixture in FindObjectsByType<TwoRoomsLuminaire>())
                if (fixture.gameObject.scene == gameObject.scene) Mute(fixture.GetComponent<Light>());
            Mute(RenderSettings.sun);
        }

        private void Update()
        {
            rasterQuality?.Update();
            if (Input.GetKeyDown(KeyCode.F)) SetFlashlight(!flashlight || !flashlight.enabled);
            if (Input.GetKeyDown(KeyCode.L)) SetBlackout(!blackout);
            if (Input.GetKeyDown(KeyCode.B)) LocalBounceEnabled = !LocalBounceEnabled;
        }

        private void LateUpdate()
        {
            shadowCoverage?.Update();
            if (gi)
            {
                gi.enabled.Override(UsingSurfaceCache && LocalBounceEnabled);
                gi.intensity.Override(Mathf.Max(0, BounceScale));
            }
        }

        private void OnDisable()
        {
            SetFlashlight(false);
            SetBlackout(false);
            shadowCoverage?.Dispose();
            shadowCoverage = null;
            rasterQuality?.Dispose();
            rasterQuality = null;
            RenderSettings.ambientMode = previousAmbientMode;
            RenderSettings.ambientSkyColor = previousSky;
            RenderSettings.ambientEquatorColor = previousEquator;
            RenderSettings.ambientGroundColor = previousGround;
            RenderSettings.ambientIntensity = previousAmbientIntensity;
        }

        private void OnDestroy()
        {
            if (flashlight) Destroy(flashlight.gameObject);
        }
    }
}

