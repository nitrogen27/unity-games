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
        [SerializeField] private Transform windowSill;
        private Light daylight;
        private TwoRoomsRasterQuality rasterQuality;
        private TwoRoomsShadowCoverage shadowCoverage;
        [SerializeField] private UniversalRendererData hardwareRenderer;
        [SerializeField, Range(0, 2)] private float pointBounceGain = .85f;
        [SerializeField, Range(0, 6)] private float spotBounceGain = 3.5f;
        private readonly List<Light> muted = new();
        private Light flashlight;
        private TwoRoomsLocalBounce bounce;
        private bool blackout;
        public bool UsingHardware { get; private set; }
        public bool UsingMetal => bounce != null && bounce.Verified;
        public bool LocalBounceEnabled { get; set; } = true;
        public float BounceScale { get; set; } = 1;
        public bool BounceOnMetal => bounce != null && bounce.Metal;
        public Light WindowLight => daylight;
        public int ReturnCount => bounce?.ActiveCount ?? 0;
        public string ModeName => UsingHardware ? "HW RT" : !LocalBounceEnabled ? "OFF" :
            UsingMetal ? "Metal RT" : bounce != null && bounce.Metal ? "Metal ..." : "RT OFF";

        private void OnEnable()
        {
            // The default renderer is raster only, including Scene View and previews.
            // Resolve the high-end renderer by asset so reordering the list is safe.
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
            UsingHardware = index >= 0;
            var profile = lighting ? lighting.profile : null;
            if (UsingHardware)
            {
                // SCGI samples the sky on a miss. Raster SH would apply that bright
                // exterior lighting everywhere, including behind closed doors.
                RenderSettings.ambientSkyColor = new Color(1.14f, 1.32f, 1.56f);
                RenderSettings.ambientEquatorColor = new Color(.82f, .98f, 1.2f);
                RenderSettings.ambientGroundColor = new Color(.26f, .32f, .45f);
            }
            else
            {
                if (pipeline) rasterQuality = new TwoRoomsRasterQuality(camera, pipeline);
                cameraData.requiresColorTexture = false;
                cameraData.taaSettings.quality = TemporalAAQuality.Medium;
                // Limit subpixel motion across thin occluders in the half-resolution shadow mask.
                cameraData.taaSettings.jitterScale = Mathf.Min(cameraData.taaSettings.jitterScale, .25f);

                if (profile) ConfigureRasterVolume(profile);

                // Atlas in 256px tiles: lantern 24, pendants 30, sky and torch 2,
                // up to eight shadowed return lights. Total 64 in a 2048px atlas.
                foreach (var fixture in FindObjectsByType<TwoRoomsLuminaire>())
                {
                    if (fixture.gameObject.scene != gameObject.scene) continue;
                    var source = fixture.GetComponent<Light>();
                    var data = source.GetUniversalAdditionalLightData();
                    bool lantern = source.cookie != null;
                    data.additionalLightsShadowResolutionTier = lantern
                        ? UniversalAdditionalLightData.AdditionalLightsShadowResolutionTierMedium
                        : UniversalAdditionalLightData.AdditionalLightsShadowResolutionTierLow;
                    if (!lantern) data.softShadowQuality = SoftShadowQuality.Medium;
                }
                if (RenderSettings.sun)
                    RenderSettings.sun.GetUniversalAdditionalLightData().softShadowQuality = SoftShadowQuality.Medium;
            }
            if (pipeline)
                shadowCoverage = new TwoRoomsShadowCoverage(camera, pipeline, UsingHardware, rasterQuality);
            if (!UsingHardware && windowSill && !daylight)
            {
                // Approximate diffuse sky entering the opening with one broad
                // rasterized light. Its shadow map keeps it behind closed doors.
                daylight = new GameObject("Window skylight (raster)").AddComponent<Light>();
                daylight.transform.SetParent(windowSill, false);
                daylight.transform.SetPositionAndRotation(
                    windowSill.position + windowSill.right * .62f + windowSill.up * .54f,
                    Quaternion.LookRotation(windowSill.right - windowSill.up * .32f, windowSill.up));
                daylight.type = LightType.Spot;
                daylight.spotAngle = 150;
                daylight.innerSpotAngle = 96;
                daylight.color = new Color(.65f, .8f, 1);
                // URP 17.7 omits the 1/pi normalization used by Unity 7's BRDF.
                daylight.intensity = 4f / Mathf.PI;
                daylight.bounceIntensity = 0;
                daylight.range = 10;
                daylight.shadows = LightShadows.Soft;
                var data = daylight.GetUniversalAdditionalLightData();
                data.softShadowQuality = SoftShadowQuality.Medium;
                data.additionalLightsShadowResolutionTier = UniversalAdditionalLightData.AdditionalLightsShadowResolutionTierLow;
            }
            if (!UsingHardware) SetMetal(true);
            else Debug.Log("TwoRooms lighting: Hardware RT (Surface Cache GI)");
        }

        // Apply overrides to a scene instance. The shared profile stays ready for hardware RT.
        private static void ConfigureRasterVolume(VolumeProfile profile)
        {
            if (profile.TryGet<SurfaceCacheGIVolumeOverride>(out var gi))
                gi.enabled.Override(false);
            if (profile.TryGet<ScreenSpaceReflectionVolumeSettings>(out var ssr))
                ssr.mode.Override(ScreenSpaceReflectionVolumeSettings.ReflectionMode.Disabled);
        }

        public void SetMetal(bool allow)
        {
            if (UsingHardware || !isActiveAndEnabled) return;
            bounce?.Dispose();
            bounce = new TwoRoomsLocalBounce(GetComponent<Camera>(), allow);
            Debug.Log($"TwoRooms lighting on {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}: " +
                (bounce.Metal ? "Metal RT initialized" : "Raster (RT off)") + ", Surface Cache GI off, SSR off");
        }

        public void RefreshShadowCoverage()
        {
            shadowCoverage?.Refresh();
            bounce?.Refresh();
        }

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
                bounce?.Refresh();
            }
            if (flashlight) flashlight.enabled = on;
        }

        // Only restore the sources this switch actually turned off.
        public void SetBlackout(bool on)
        {
            if (blackout == on) return;
            blackout = on;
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
            Mute(daylight);
            Mute(RenderSettings.sun);
        }

        private void Update()
        {
            rasterQuality?.Update();
            if (Input.GetKeyDown(KeyCode.F)) SetFlashlight(!flashlight || !flashlight.enabled);
            if (Input.GetKeyDown(KeyCode.L)) SetBlackout(!blackout);
            if (bounce == null) return;
            if (Input.GetKeyDown(KeyCode.B)) LocalBounceEnabled = !LocalBounceEnabled;
            if (Input.GetKeyDown(KeyCode.M)) SetMetal(!bounce.Metal);
        }

        private void LateUpdate()
        {
            shadowCoverage?.Update();
            float gain = LocalBounceEnabled ? BounceScale : 0;
            bounce?.Update(pointBounceGain * gain, spotBounceGain * gain);
        }

        private void OnDisable()
        {
            SetFlashlight(false);
            SetBlackout(false);
            bounce?.Dispose();
            bounce = null;
            shadowCoverage?.Dispose();
            shadowCoverage = null;
            rasterQuality?.Dispose();
            rasterQuality = null;
        }

        private void OnDestroy()
        {
            if (flashlight) Destroy(flashlight.gameObject);
            if (daylight) Destroy(daylight.gameObject);
        }
    }
}
