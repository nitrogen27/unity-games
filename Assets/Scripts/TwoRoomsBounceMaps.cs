using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace HelloWorldRoom
{
    // One light-space map for a spot, six 90 degree maps for a point light.
    // Both paths return a face id and distance for the same solid angle samples.
    internal sealed class TwoRoomsBounceMaps : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct Sample { public Vector4 originRange, directionWeight; }
        [StructLayout(LayoutKind.Sequential)]
        public struct Hit { public float distance; public int face; }

        const int PointSize = 8, SpotSize = 20;
        struct View
        {
            public Vector3 origin;
            public Quaternion rotation;
            public float scale;
            public int size, start;
        }

        public readonly Sample[] samples;
        public readonly Hit[] hits;
        readonly View[] views;
        readonly Vector3[] polygon = new Vector3[5];
        readonly Vector3[] corners = new Vector3[4];
        int viewCount, count;
        IntPtr context;
        public bool Metal => context != IntPtr.Zero;
        public bool Pending { get; private set; }
        public bool Verified { get; private set; }

        public TwoRoomsBounceMaps(int capacity, bool allowMetal)
        {
            views = new View[capacity * 6];
            samples = new Sample[capacity * Mathf.Max(SpotSize * SpotSize, 6 * PointSize * PointSize)];
            hits = new Hit[samples.Length];
#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
            if (allowMetal && SystemInfo.graphicsDeviceType == GraphicsDeviceType.Metal &&
                SystemInfo.operatingSystemFamily == OperatingSystemFamily.MacOSX)
            {
                try { context = TRCreate(); }
                catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException ||
                                           e is BadImageFormatException)
                {
                    Debug.LogWarning("TwoRooms Metal plug-in unavailable. Using raster maps. " + e.Message);
                }
            }
#endif
        }

        public void Clear() => count = viewCount = 0;
        public int Count => count;

        public void Add(Light source)
        {
            var t = source.transform;
            if (source.type == LightType.Spot)
            {
                AddView(t.position, t.rotation, source.range, SpotSize, source.spotAngle, source.innerSpotAngle);
                return;
            }
            for (int i = 0; i < 4; i++)
                AddView(t.position, Quaternion.Euler(0, 90 * i, 0), source.range, PointSize);
            AddView(t.position, Quaternion.Euler(90, 0, 0), source.range, PointSize);
            AddView(t.position, Quaternion.Euler(-90, 0, 0), source.range, PointSize);
        }

        void AddView(Vector3 origin, Quaternion rotation, float range, int size, float angle = 0, float inner = 0)
        {
            float outerCos = Mathf.Cos(angle * .5f * Mathf.Deg2Rad);
            float width = Mathf.Max(.0001f, Mathf.Cos(inner * .5f * Mathf.Deg2Rad) - outerCos);
            float scale = (angle > 0 ? Mathf.Tan(angle * .5f * Mathf.Deg2Rad) : 1f) * 2f / size;
            views[viewCount++] = new View { origin = origin, rotation = rotation, size = size, scale = scale, start = count };
            Vector4 position = new Vector4(origin.x, origin.y, origin.z, range);
            for (int y = 0; y < size; ++y)
            for (int x = 0; x < size; ++x)
            {
                var dir = new Vector3((x + .5f - size * .5f) * scale, (y + .5f - size * .5f) * scale, 1).normalized;
                float cone = angle > 0 ? Mathf.Clamp01((dir.z - outerCos) / width) : 1f;
                // Solid angle of one texel times the URP smooth spotlight falloff.
                float weight = scale * scale * dir.z * dir.z * dir.z * cone * cone;
                dir = rotation * dir;
                samples[count++] = new Sample { originRange = position,
                    directionWeight = new Vector4(dir.x, dir.y, dir.z, weight) };
            }
        }

        public void Draw(Vector4[] vertices, int faces, bool rebuild)
        {
#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
            if (Metal)
            {
                if (TRSubmit(context, vertices, rebuild ? faces : 0, samples, count) == 1)
                {
                    Pending = true;
                    return;
                }
                Fail();
            }
#endif
            for (int i = 0; i < count; ++i)
                hits[i] = new Hit { distance = samples[i].originRange.w, face = -1 };
            for (int v = 0; v < viewCount; ++v)
            {
                View view = views[v];
                var inverse = Quaternion.Inverse(view.rotation);
                for (int f = 0; f < faces; ++f)
                {
                    int start = f * 6;
                    corners[0] = inverse * ((Vector3)vertices[start] - view.origin);
                    corners[1] = inverse * ((Vector3)vertices[start+1] - view.origin);
                    corners[2] = inverse * ((Vector3)vertices[start+2] - view.origin);
                    corners[3] = inverse * ((Vector3)vertices[start+5] - view.origin);
                    Rasterize(view, f);
                }
            }
        }

        // Clip the quad to the near plane and rasterize a triangle fan.
        // Interpolate inverse depth in projection space. No physics queries or ray marching.
        void Rasterize(View view, int face)
        {
            const float near = .005f;
            int n = 0;
            Vector3 a = corners[3];
            for (int i = 0; i < 4; i++)
            {
                Vector3 b = corners[i];
                if ((a.z >= near) != (b.z >= near))
                    polygon[n++] = Vector3.LerpUnclamped(a, b, (near - a.z) / (b.z - a.z));
                if (b.z >= near) polygon[n++] = b;
                a = b;
            }
            if (n < 3) return;
            float mid = (view.size - 1) * .5f;
            for (int i = 0; i < n; ++i)
            {
                Vector3 p = polygon[i];
                float k = 1f / (p.z * view.scale);
                polygon[i] = new Vector3(mid + p.x * k, mid + p.y * k, 1f / p.z);
            }
            for (int i = 2; i < n; ++i)
                Triangle(view, face, polygon[0], polygon[i-1], polygon[i]);
        }

        void Triangle(View view, int face, Vector3 a, Vector3 b, Vector3 c)
        {
            int left = Mathf.Max(0, Mathf.CeilToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x))));
            int right = Mathf.Min(view.size - 1, Mathf.FloorToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x))));
            int bottom = Mathf.Max(0, Mathf.CeilToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y))));
            int top = Mathf.Min(view.size - 1, Mathf.FloorToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y))));
            Vector3 u = b - a, v = c - a;
            float det = u.x * v.y - u.y * v.x;
            if (Mathf.Abs(det) < 1e-8f || left > right || bottom > top) return;
            float mid = (view.size - 1) * .5f;
            for (int y = bottom; y <= top; y++)
            for (int x = left; x <= right; x++)
            {
                float s = ((x - a.x) * v.y - (y - a.y) * v.x) / det;
                float t = ((y - a.y) * u.x - (x - a.x) * u.y) / det;
                if (s < -1e-5f || t < -1e-5f || s+t > 1.00001f) continue;
                float iz = a.z + s * u.z + t * v.z;
                if (iz <= 0) continue;
                float dx = (x - mid) * view.scale, dy = (y - mid) * view.scale;
                float distance = Mathf.Sqrt(1f + dx * dx + dy * dy) / iz;
                int index = view.start + view.size * y + x;
                if (distance < hits[index].distance)
                    hits[index] = new Hit { distance = distance, face = face };
            }
        }

        public bool Poll()
        {
#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
            int result = TRPoll(context, hits, hits.Length);
            if (result == 0) return false;
            Pending = false;
            if (result != count) { Fail(); return false; }
            if (!Verified) Debug.Log("TwoRooms Metal RT completed first GPU batch, samples=" + count);
            Verified = true;
#endif
            return true;
        }

        void Fail()
        {
            Debug.LogWarning("TwoRooms Metal dispatch failed. Switching to raster maps.");
            Dispose();
        }

        public void Dispose()
        {
#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
            if (Metal) TRDestroy(context);
#endif
            context = IntPtr.Zero;
            Pending = Verified = false;
        }

#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
        [DllImport("TwoRoomsMetal")] static extern IntPtr TRCreate();
        [DllImport("TwoRoomsMetal")] static extern int TRSubmit(IntPtr c, [In] Vector4[] vertices,
            int faces, [In] Sample[] samples, int count);
        [DllImport("TwoRoomsMetal")] static extern int TRPoll(IntPtr c, [Out] Hit[] hits, int capacity);
        [DllImport("TwoRoomsMetal")] static extern void TRDestroy(IntPtr c);
#endif
    }
}
