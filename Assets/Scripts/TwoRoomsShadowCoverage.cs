using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace HelloWorldRoom
{
    // URP 17.7 stores cascades on the shared pipeline asset. Use a stable 3D envelope
    // so turning or walking inside the level doesn't move the cascade splits.
    internal sealed class TwoRoomsShadowCoverage : System.IDisposable
    {
        readonly Camera camera;
        readonly UniversalRenderPipelineAsset pipeline;
        readonly float originalDistance, originalBorder, originalSplit2;
        readonly int originalCount;
        readonly Vector2 originalSplit3;
        readonly Vector3 originalSplit4;
        readonly bool hardware;
        readonly TwoRoomsRasterQuality rasterQuality;
        readonly List<GameObject> roots = new();
        readonly List<Renderer> renderers = new();
        Bounds level;
        int sceneCount, mask;
        float nextScan, appliedRange, appliedBorder;
        bool warned;

        public TwoRoomsShadowCoverage(Camera camera, UniversalRenderPipelineAsset pipeline, bool hardware,
            TwoRoomsRasterQuality rasterQuality)
        {
            this.camera = camera;
            this.hardware = hardware;
            this.rasterQuality = rasterQuality;
            this.pipeline = pipeline;
            originalDistance = pipeline.shadowDistance;
            originalBorder = pipeline.cascadeBorder;
            originalCount = pipeline.shadowCascadeCount;
            originalSplit2 = pipeline.cascade2Split;
            originalSplit3 = pipeline.cascade3Split;
            originalSplit4 = pipeline.cascade4Split;
            Refresh();
        }

        public void Dispose()
        {
            if (!pipeline) return;
            pipeline.shadowDistance = originalDistance;
            pipeline.cascadeBorder = originalBorder;
            pipeline.shadowCascadeCount = originalCount;
            pipeline.cascade2Split = originalSplit2;
            pipeline.cascade3Split = originalSplit3;
            pipeline.cascade4Split = originalSplit4;
        }

        public void Refresh()
        {
            mask = camera.cullingMask;
            sceneCount = SceneManager.sceneCount;
            level = new Bounds(camera.transform.position, Vector3.zero);
            for (int i = 0; i < sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                scene.GetRootGameObjects(roots);
                foreach (var root in roots)
                {
                    root.GetComponentsInChildren(false, renderers);
                    foreach (var item in renderers)
                    {
                        // Particle, trail and line bounds can grow far outside the level.
                        if (!(item is MeshRenderer || item is SkinnedMeshRenderer) ||
                            !item.enabled || item.forceRenderingOff || (mask & (1 << item.gameObject.layer)) == 0)
                            continue;
                        level.Encapsulate(item.bounds);
                    }
                }
            }
            roots.Clear();
            renderers.Clear();
            // OnEnable can precede the initial scene's loaded flag.
            nextScan = camera.gameObject.scene.isLoaded ? Time.unscaledTime + .5f : 0f;
            Apply();
        }

        public void Update()
        {
            // Catch edits, spawned geometry and streamed scenes without a hierarchy
            // walk on each frame. Call Refresh after generating a chunk for immediate coverage.
            if (Time.unscaledTime >= nextScan || sceneCount != SceneManager.sceneCount || mask != camera.cullingMask)
                Refresh();
            else
                Apply();
        }

        void Apply()
        {
            var bounds = level;
            bounds.Encapsulate(camera.transform.position);
            float span = bounds.size.magnitude;
            const float fade = .08f;
            // URP limits the radial shadow distance to the camera far plane.
            float required = 2f * Mathf.Ceil((span + .5f) / (2f * (1f - fade)));
            float range = Mathf.Min(required, camera.farClipPlane);
            if (span >= range && !warned)
                Debug.LogWarning("TwoRooms: level exceeds camera far clip. Shadow coverage is limited at the far plane.", camera);
            warned = span >= range;
            float border = Mathf.Clamp(1f - (span + .5f) / range, 0, fade);
            if (appliedRange == range && appliedBorder == border) return;
            appliedRange = range;
            appliedBorder = border;
            pipeline.shadowDistance = range;
            pipeline.cascadeBorder = border;

            // Keep the near cascade in metres. More distant splits grow geometrically.
            int count = hardware ? 4 : range <= 48f ? 2 : range <= 96f ? 3 : 4;
            float first = Mathf.Min(.32f, (hardware ? 6.15f : 10.24f) / range);
            pipeline.shadowCascadeCount = count;
            rasterQuality?.SetShadowDistance(range);
            if (count == 2) pipeline.cascade2Split = first;
            else if (count == 3) pipeline.cascade3Split = new Vector2(first, Mathf.Sqrt(first));
            else pipeline.cascade4Split = new Vector3(first, Mathf.Pow(first, 2f / 3f), Mathf.Pow(first, 1f / 3f));
        }
    }
}
