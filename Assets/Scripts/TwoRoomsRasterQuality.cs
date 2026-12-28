using System;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace HelloWorldRoom
{
    // One active game camera in TwoRooms. Keep the output and UI at display
    // resolution, and size the URP shading buffer to the actual frame budget.
    internal sealed class TwoRoomsRasterQuality : IDisposable
    {
        const float FrameBudget = 1f / 60f;
        const float InitialPixels = 1920 * 1080;
        const float MinPixels = 1152 * 648;
        const float MaxPixels = 2560 * 1440;
        readonly Camera camera;
        readonly UniversalRenderPipelineAsset pipeline;
        readonly float originalScale;
        readonly int originalMainAtlas, originalLocalAtlas;
        int width, height, samples;
        float elapsed, headroom, minScale, maxScale;
        int cooldown;

        public TwoRoomsRasterQuality(Camera camera, UniversalRenderPipelineAsset pipeline)
        {
            this.camera = camera;
            this.pipeline = pipeline;
            originalScale = pipeline.renderScale;
            originalMainAtlas = pipeline.mainLightShadowmapResolution;
            originalLocalAtlas = pipeline.additionalLightsShadowmapResolution;

            pipeline.additionalLightsShadowmapResolution = 2048;
            Resize();
        }

        public void SetShadowDistance(float range)
        {
            // With two to four cascades each tile gets half the atlas width.
            // Limit the nominal range per texel to ~3 cm until the 4K cap.
            // A wider filter admitted sunlight at wall/ceiling junctions.
            const float smallTile = 2048f / 2f;
            pipeline.mainLightShadowmapResolution = range > smallTile / 32f ? 4096 : 2048;
        }

        void Resize()
        {
            width = camera.pixelWidth;
            height = camera.pixelHeight;
            float pixels = Mathf.Max(1f, (float)width * height);
            minScale = Mathf.Min(1, Mathf.Sqrt(MinPixels / pixels));
            maxScale = Mathf.Min(1, Mathf.Sqrt(MaxPixels / pixels));
            SetScale(Mathf.Sqrt(InitialPixels / pixels));
        }

        void SetScale(float scale)
        {
            pipeline.renderScale = Mathf.Clamp(scale, minScale, maxScale);
            headroom = elapsed = 0;
            samples = 0;
            // Do not feed render-target reallocations or TAA warm-up into the controller.
            cooldown = 12;
        }

        public void Update()
        {
            if (width != camera.pixelWidth || height != camera.pixelHeight) Resize();
            if (cooldown > 0) { --cooldown; return; }
            // A capture clock is synthetic. Only adjust for real gameplay.
            if (Time.captureDeltaTime > 0 || (!Application.isFocused && !Application.isBatchMode)) return;
            float dt = Time.unscaledDeltaTime;
            if (dt <= 0) return;
            elapsed += Mathf.Min(dt, .1f);
            samples++;
            if (elapsed < .4f) return;

            float seconds = elapsed / samples;
            float scale = pipeline.renderScale;
            // Keep a small margin under 16.67 ms and only raise quality after
            // sustained headroom. Ignore individual stalls during shader warm-up.
            headroom = seconds < FrameBudget * .83f ? headroom + elapsed : 0;
            elapsed = 0;
            samples = 0;
            if (seconds > FrameBudget * .95f && scale > minScale + .001f)
                SetScale(scale * Mathf.Clamp(Mathf.Sqrt(.91f * FrameBudget / seconds), .8f, .94f));
            else if (headroom >= 2 && scale < maxScale - .001f)
                SetScale(scale * (seconds < FrameBudget * .6f ? 1.15f : 1.06f));
        }

        public void Dispose()
        {
            if (!pipeline) return;
            pipeline.renderScale = originalScale;
            pipeline.mainLightShadowmapResolution = originalMainAtlas;
            pipeline.additionalLightsShadowmapResolution = originalLocalAtlas;
        }
    }
}
