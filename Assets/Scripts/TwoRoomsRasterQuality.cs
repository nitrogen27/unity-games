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
        float elapsed, busy, headroom, minScale, maxScale, startScale;
        readonly FrameTiming[] timings = new FrameTiming[1];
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
            startScale = Mathf.Clamp(Mathf.Sqrt(InitialPixels / pixels), minScale, maxScale);
            SetScale(startScale);
        }

        void SetScale(float scale)
        {
            pipeline.renderScale = Mathf.Clamp(scale, minScale, maxScale);
            headroom = elapsed = busy = 0;
            samples = 0;
            // Do not feed render-target reallocations or TAA warm-up into the controller.
            cooldown = 12;
        }

        public void Update()
        {
            if (width != camera.pixelWidth || height != camera.pixelHeight) Resize();
            FrameTimingManager.CaptureFrameTimings();
            if (cooldown > 0) { --cooldown; return; }
            // A capture clock is synthetic. Only adjust for real gameplay.
            if (Time.captureDeltaTime > 0 || (!Application.isFocused && !Application.isBatchMode)) return;
            float dt = Time.unscaledDeltaTime;
            if (dt <= 0) return;
            // With VSync the frame interval cannot drop below one refresh, so spare
            // capacity only shows in the GPU time.
            bool gpu = FrameTimingManager.GetLatestTimings(1, timings) > 0 && timings[0].gpuFrameTime > 0;
            elapsed += Mathf.Min(dt, .1f);
            if (gpu) busy += Mathf.Min((float)timings[0].gpuFrameTime * .001f, .1f);
            samples++;
            if (elapsed < .5f) return;

            float interval = elapsed / samples;
            float load = busy / samples;
            float scale = pipeline.renderScale;
            // Lower only when refreshes are really being missed and the GPU is the reason.
            // Raise only after sustained headroom: every change restarts the TAA history.
            // Without GPU timings there is no measure of it, so only return to the start scale.
            bool missed = interval > FrameBudget * 1.08f && (!gpu || load > FrameBudget * .6f);
            headroom = !missed && (!gpu || load < FrameBudget * .65f) ? headroom + elapsed : 0;
            elapsed = busy = 0;
            samples = 0;
            if (missed && scale > minScale + .001f)
                SetScale(scale * Mathf.Clamp(Mathf.Sqrt(.85f * FrameBudget / (gpu ? load : interval)), .8f, .94f));
            else if (headroom >= (gpu ? 3 : 10) && scale < (gpu ? maxScale : startScale) - .001f)
                SetScale(Mathf.Min(scale * 1.08f, gpu ? maxScale : startScale));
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
