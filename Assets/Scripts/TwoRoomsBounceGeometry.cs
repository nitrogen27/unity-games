using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace HelloWorldRoom
{
    // Oriented solid boxes are shared between the light-space z-buffer and the
    // Metal triangle acceleration structure. Door trim moves with the leaf.
    internal sealed class TwoRoomsBounceGeometry
    {
        struct Solid
        {
            public BoxCollider box;
            public Renderer renderer;
            public Matrix4x4 transform;
            public Vector3 size, center;
            public bool active;
        }

        Solid[] solids = Array.Empty<Solid>();
        public Vector4[] Vertices { get; private set; } = Array.Empty<Vector4>();
        public Vector3[] Normals { get; private set; } = Array.Empty<Vector3>();
        public int FaceCount { get; private set; }
        readonly Dictionary<Texture, Color> colors = new();
        readonly List<Solid> found = new();
        readonly List<Renderer> surfaces = new();

        public bool Scan(Camera camera)
        {
            found.Clear();
            foreach (var box in Object.FindObjectsByType<BoxCollider>())
            {
                if (box.isTrigger || (camera.cullingMask & (1 << box.gameObject.layer)) == 0 ||
                    !box.TryGetComponent<Renderer>(out var renderer)) continue;
                found.Add(new Solid { box = box, renderer = renderer });
            }
            if (found.Count == solids.Length)
            {
                int i = 0;
                while (i < solids.Length && solids[i].box == found[i].box && solids[i].renderer == found[i].renderer) i++;
                if (i == solids.Length) return false;
            }
            solids = found.ToArray();
            Vertices = new Vector4[solids.Length * 36];
            Normals = new Vector3[solids.Length * 6];
            return true;
        }

        public bool Update(bool changed)
        {
            for (int i = 0; i < solids.Length; ++i)
            {
                ref Solid solid = ref solids[i];
                var box = solid.box;
                bool active = box && box.enabled && !box.isTrigger && solid.renderer &&
                    solid.renderer.enabled && !solid.renderer.forceRenderingOff && box.gameObject.activeInHierarchy;
                if (active != solid.active) changed = true;
                solid.active = active;
                if (!active) continue;
                var matrix = box.transform.localToWorldMatrix;
                changed |= matrix != solid.transform || box.size != solid.size || box.center != solid.center;
                solid.transform = matrix;
                solid.size = box.size;
                solid.center = box.center;
            }
            if (!changed) return false;
            surfaces.Clear();
            FaceCount = 0;
            foreach (var solid in solids)
            {
                if (!solid.active) continue;
                surfaces.Add(solid.renderer);
                var m = solid.transform;
                Vector3 c = m.MultiplyPoint3x4(solid.center);
                Vector3 h = solid.size * .5f;
                Vector3 x = m.MultiplyVector(Vector3.right * h.x);
                Vector3 y = m.MultiplyVector(Vector3.up * h.y);
                Vector3 z = m.MultiplyVector(Vector3.forward * h.z);
                Pair(c, x, y, z);
                Pair(c, y, z, x);
                Pair(c, z, x, y);
            }
            return true;
        }

        void Pair(Vector3 center, Vector3 axis, Vector3 u, Vector3 v)
        {
            Vector3 normal = Vector3.Cross(u, v).normalized;
            if (Vector3.Dot(normal, axis) < 0) normal = -normal;
            Face(center + axis, u, v, normal);
            Face(center - axis, u, v, -normal);
        }

        void Face(Vector3 c, Vector3 u, Vector3 v, Vector3 normal)
        {
            int k = FaceCount * 6;
            Vertices[k] = Vertices[k + 3] = c - u - v;
            Vertices[k + 1] = c + u - v;
            Vertices[k + 2] = Vertices[k + 4] = c + u + v;
            Vertices[k + 5] = c - u + v;
            Normals[FaceCount++] = normal;
        }

        public Color Reflectance(int face)
        {
            var renderer = surfaces[face / 6];
            Material material = renderer ? renderer.sharedMaterial : null;
            if (!material) return Color.black;
            Color color = Color.white;
            if (material.HasProperty("_BaseMap") && material.GetTexture("_BaseMap") is Texture2D texture)
            {
                if (!colors.TryGetValue(texture, out color))
                {
                    color = colors[texture] = new Color(.15f, .15f, .15f);
                    if (SystemInfo.supportsAsyncGPUReadback) ReadAlbedo(texture);
                }
            }
            if (material.HasProperty("_Reflectance"))
            {
                float grey = Vector3.Dot(new Vector3(color.r, color.g, color.b), new Vector3(.2126f,.7152f,.0722f));
                color = Color.Lerp(new Color(grey, grey, grey), color, material.GetFloat("_Saturation"))
                    * material.GetFloat("_Reflectance");
            }
            else if (material.HasProperty("_BaseColor")) color *= material.GetColor("_BaseColor").linear;
            if (material.HasProperty("_Metallic")) color *= 1f - Mathf.Clamp01(material.GetFloat("_Metallic"));
            return new Color(Mathf.Min(.9f, color.r), Mathf.Min(.9f, color.g), Mathf.Min(.9f, color.b));
        }

        // Sample the smallest mip once, in linear space. Textures stay non-readable.
        void ReadAlbedo(Texture2D texture)
        {
            var previous = RenderTexture.active;
            var pixel = RenderTexture.GetTemporary(1, 1, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            bool queued = false;
            try
            {
                Graphics.Blit(texture, pixel);
                AsyncGPUReadback.Request(pixel, 0, TextureFormat.RGBA32, request =>
                {
                    if (!request.hasError && texture) colors[texture] = request.GetData<Color32>()[0];
                    RenderTexture.ReleaseTemporary(pixel);
                });
                queued = true;
            }
            finally
            {
                RenderTexture.active = previous;
                if (!queued) RenderTexture.ReleaseTemporary(pixel);
            }
        }
    }
}
