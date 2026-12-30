using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace HelloWorldRoom
{
    // One diffuse bounce. Aggregate the incident flux on each face and let
    // Forward+ shadow the return path using the actual scene meshes.
    internal sealed class TwoRoomsLocalBounce : IDisposable
    {
        const int Capacity = 8;
        readonly Camera camera;
        readonly TwoRoomsBounceGeometry geometry = new();
        readonly TwoRoomsBounceMaps maps;
        readonly Light[] returns = new Light[Capacity];
        readonly List<Light> lights = new();
        readonly List<Light> candidates = new();
        readonly Comparison<Light> compare;
        readonly Source[] batch = new Source[Capacity];
        readonly Patch[] patches = new Patch[Capacity * 2];
        Vector4[] moments = Array.Empty<Vector4>();
        float scanAt;
        int patchCount, sourceCount;
        bool rebuild = true, refreshMeshes;
        public bool Metal => maps.Metal;
        public bool Verified => maps.Verified;
        public int ActiveCount { get; private set; }

        struct Source
        {
            public Light source;
            public Vector3 position;
            public Quaternion rotation;
            public float range, angle, inner;
            public int start, end;
            public bool changed;
            public Patch main, spill;
        }

        struct Patch
        {
            public Light source;
            public int face;
            public Vector3 center;
            public float weight;
        }

        public TwoRoomsLocalBounce(Camera camera, bool allowMetal)
        {
            this.camera = camera;
            compare = CompareLights;
            maps = new TwoRoomsBounceMaps(Capacity, allowMetal);
        }

        public void Refresh()
        {
            scanAt = 0;
            refreshMeshes = true;
        }

        void Scan()
        {
            lights.Clear();
            foreach (var light in Object.FindObjectsByType<Light>())
                if (Array.IndexOf(returns, light) < 0 && light.gameObject.scene.isLoaded)
                    lights.Add(light);
            if (geometry.Scan(camera, refreshMeshes)) { rebuild = true; patchCount = 0; }
            refreshMeshes = false;
            scanAt = Time.unscaledTime + .5f;
        }

        static bool Eligible(Light light) => light && light.isActiveAndEnabled && light.intensity > 0 &&
            light.bounceIntensity > 0 && light.range > .05f && !light.bakingOutput.isBaked &&
            (light.type == LightType.Point || light.type == LightType.Spot && light.spotAngle <= 120f);

        float Priority(Light light)
        {
            if (!Eligible(light)) return float.NegativeInfinity;
            float distance = (camera.transform.position - light.transform.position).sqrMagnitude;
            float radius = light.range + 10f;
            if (distance > radius * radius) return float.NegativeInfinity;
            return (light.type == LightType.Spot ? 2f : 1f) - distance / (radius * radius);
        }

        public void Update(float pointGain, float spotGain)
        {
            if (pointGain <= 0 && spotGain <= 0) { Apply(0, 0); return; }
            if (maps.Pending)
            {
                if (!maps.Poll())
                {
                    if (!maps.Metal) rebuild = true;
                    Apply(pointGain, spotGain);
                    return;
                }
                Collect();
            }

            if (Time.unscaledTime >= scanAt) Scan();
            // Moving a mesh keeps its face numbers, so the last patches stay lit until the
            // new rays return (a frame later with Metal). Only Scan() renumbers faces.
            rebuild = geometry.Update(rebuild);
            candidates.Clear();
            foreach (var light in lights)
                if (Priority(light) >= 0) candidates.Add(light);
            if (candidates.Count > Capacity) candidates.Sort(compare);
            maps.Clear();
            int next = geometry.FaceCount == 0 ? 0 : Mathf.Min(Capacity, candidates.Count);
            // A moving flashlight must not redraw six cube faces per stationary lamp.
            for (int i = 0; i < next; ++i)
            {
                Light light = candidates[i];
                ref Source old = ref batch[i];
                Vector3 p = light.transform.position;
                bool spot = light.type == LightType.Spot;
                Quaternion q = spot ? light.transform.rotation : Quaternion.identity;
                float angle = spot ? light.spotAngle : 0;
                old.changed = rebuild || i >= sourceCount || light != old.source || p != old.position ||
                    q != old.rotation || light.range != old.range || angle != old.angle || light.innerSpotAngle != old.inner;
                if (!old.changed) continue;
                old = new Source { changed = true, source = light, position = p, rotation = q, range = light.range,
                    angle = angle, inner = light.innerSpotAngle, start = maps.Count };
                maps.Add(light);
                old.end = maps.Count;
            }
            sourceCount = next;
            if (maps.Count > 0)
            {
                maps.Draw(geometry.Vertices, geometry.PairCount, rebuild);
                rebuild = false;
            }
            if (!maps.Pending) Collect();
            Apply(pointGain, spotGain);
        }

        int CompareLights(Light a, Light b) => Priority(b).CompareTo(Priority(a));

        void Collect()
        {
            patchCount = 0;
            if (moments.Length < geometry.FaceCount) moments = new Vector4[geometry.FaceCount];
            int spill = 0;
            for (int s = 0; s < sourceCount; s++)
            {
                ref Source source = ref batch[s];
                if (source.changed) Integrate(ref source);
                if (source.main.source) patches[patchCount++] = source.main;
                if (source.spill.source) patches[Capacity + spill++] = source.spill;
            }
            int extra = Mathf.Min(spill, Capacity - patchCount);
            Array.Copy(patches, Capacity, patches, patchCount, extra);
            patchCount += extra;
        }

        void Integrate(ref Source source)
        {
            Array.Clear(moments, 0, geometry.FaceCount);
            for (int i = source.start; i < source.end; i++)
            {
                var hit = maps.hits[i];
                if (hit.face < 0 || hit.face >= geometry.PairCount) continue;
                int face = geometry.FaceForPair(hit.face);
                Vector4 sample = maps.samples[i].directionWeight;
                Vector3 direction = sample;
                if (Vector3.Dot(direction, geometry.Normals[face]) >= 0) continue;
                float ratio = hit.distance / source.range;
                float fade = Mathf.Clamp01(1f - ratio * ratio * ratio * ratio);
                float flux = sample.w * fade * fade;
                Vector3 p = source.position + direction * hit.distance;
                moments[face] += new Vector4(p.x, p.y, p.z, 1) * flux;
            }
            // Never average across a corner or a doorway. Reserve one
            // patch for each light, then fill free slots with spot spill.
            for (int k = 0; k < (source.angle > 0 ? 2 : 1); k++)
            {
                int best = -1;
                float weight = .001f;
                for (int f = 0; f < geometry.FaceCount; f++)
                    if (moments[f].w > weight) { best = f; weight = moments[f].w; }
                if (best < 0) break;
                var patch = new Patch { source = source.source, face = best,
                    center = NearestHit(source, best, (Vector3)moments[best] / weight), weight = weight / Mathf.PI };
                if (k == 0) source.main = patch;
                else source.spill = patch;
                moments[best] = Vector4.zero;
            }
        }

        // A flux centroid can lie in a stair opening or outside a concave mesh.
        // Anchor the return on a real, front-facing sample of the same patch.
        Vector3 NearestHit(in Source source, int face, Vector3 center)
        {
            float best = float.PositiveInfinity;
            Vector3 position = center;
            for (int i = source.start; i < source.end; i++)
            {
                var hit = maps.hits[i];
                if (hit.face < 0 || geometry.FaceForPair(hit.face) != face) continue;
                Vector4 sample = maps.samples[i].directionWeight;
                Vector3 direction = sample;
                if (sample.w <= 0 || Vector3.Dot(direction, geometry.Normals[face]) >= 0) continue;
                Vector3 p = source.position + direction * hit.distance;
                float distance = (p - center).sqrMagnitude;
                if (distance >= best) continue;
                best = distance;
                position = p;
            }
            return position;
        }

        void Apply(float pointGain, float spotGain)
        {
            int active = 0;
            for (int i = 0; i < patchCount && active < Capacity; ++i)
            {
                var patch = patches[i];
                Light source = patch.source;
                if (!Eligible(source)) continue;
                float gain = source.type == LightType.Spot ? spotGain : pointGain;
                if (gain <= 0) continue;
                var normal = geometry.Normals[patch.face];
                if (normal == Vector3.zero) continue; // its mesh was switched off
                Color color = source.color.linear * geometry.Reflectance(patch.face);
                if (source.useColorTemperature) color *= Mathf.CorrelatedColorTemperatureToRGB(source.colorTemperature);
                float peak = color.maxColorComponent;
                float power = peak * gain * source.intensity * source.bounceIntensity * patch.weight;
                if (power < .0001f) continue;
                if (!returns[active]) returns[active] = CreateReturn();
                var result = returns[active++];
                result.transform.SetPositionAndRotation(patch.center + normal * .045f,
                    Quaternion.LookRotation(normal, Mathf.Abs(normal.y) > .95f ? Vector3.forward : Vector3.up));
                result.color = new Color(color.r / peak, color.g / peak, color.b / peak).gamma;
                result.intensity = power;
                result.range = Mathf.Min(10f, source.range);
                result.cullingMask = source.cullingMask;
                result.enabled = true;
            }
            for (int i = active; i < ActiveCount; ++i) if (returns[i]) returns[i].enabled = false;
            ActiveCount = active;
        }

        static Light CreateReturn()
        {
            var light = new GameObject("Diffuse return (runtime)").AddComponent<Light>();
            light.type = LightType.Spot;
            light.bounceIntensity = 0;
            light.innerSpotAngle = 65;
            light.spotAngle = 148;
            light.shadows = LightShadows.Soft;
            light.shadowNearPlane = .025f;
            light.shadowBias = .015f;
            light.shadowNormalBias = .08f;
            var data = light.GetUniversalAdditionalLightData();
            data.additionalLightsShadowResolutionTier = UniversalAdditionalLightData.AdditionalLightsShadowResolutionTierLow;
            data.softShadowQuality = SoftShadowQuality.Low;
            return light;
        }

        public void Dispose()
        {
            maps.Dispose();
            foreach (var light in returns)
                if (light) { light.enabled = false; Object.Destroy(light.gameObject); }
        }
    }
}
