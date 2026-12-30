using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace HelloWorldRoom
{
    // A face is a connected, nearly planar patch in one submesh. Keep its identity
    // independent of tessellation and of the two-triangle packing used by Metal.
    internal sealed class TwoRoomsBounceGeometry
    {
        sealed class Part
        {
            public MeshRenderer renderer;
            public Mesh mesh;
            public Material material;
            public int submesh, firstPair, endPair, firstFace, endFace;
            public Matrix4x4 matrix;
        }

        readonly List<Part> parts = new();
        readonly List<Material> materials = new();
        readonly List<Material> surfaces = new();
        readonly List<Vector3> localVertices = new();
        readonly List<Vector3> localNormals = new();
        readonly List<int> pairFaces = new();
        readonly Dictionary<Texture, Color> colors = new();
        readonly HashSet<Mesh> warned = new();
        public Vector4[] Vertices { get; private set; } = Array.Empty<Vector4>();
        public Vector3[] Normals { get; private set; } = Array.Empty<Vector3>();
        public int FaceCount => surfaces.Count;
        public int PairCount => pairFaces.Count;
        public int FaceForPair(int pair) => pairFaces[pair];

        public bool Scan(Camera camera, bool refresh = false)
        {
            int used = 0;
            foreach (var renderer in Object.FindObjectsByType<MeshRenderer>())
            {
                // Same rule as direct shadows. A lamp sits inside its own housing, which
                // casts none: as a blocker it would stop every bounce ray of that lamp.
                if (!renderer.enabled || renderer.forceRenderingOff ||
                    renderer.shadowCastingMode == ShadowCastingMode.Off ||
                    (camera.cullingMask & (1 << renderer.gameObject.layer)) == 0 ||
                    !renderer.TryGetComponent<MeshFilter>(out var filter)) continue;
                Mesh mesh = filter.sharedMesh;
                if (!mesh || !mesh.HasVertexAttribute(VertexAttribute.Position)) continue;
#if !UNITY_EDITOR
                if (!mesh.isReadable)
                {
                    if (warned.Add(mesh)) Debug.LogWarning("Enable Read/Write for mesh bounce: " + mesh.name, renderer);
                    continue;
                }
#endif
                renderer.GetSharedMaterials(materials);
                int first = renderer.isPartOfStaticBatch ? renderer.subMeshStartIndex : 0;
                int end = renderer.isPartOfStaticBatch ? Mathf.Min(mesh.subMeshCount, first + materials.Count) : mesh.subMeshCount;
                for (int sub = first; sub < end && materials.Count > 0; sub++)
                {
                    var mat = materials[Mathf.Min(sub - first, materials.Count - 1)];
                    if (!mat || mat.renderQueue > 2500 || mesh.GetTopology(sub) != MeshTopology.Triangles) continue;
                    if (used == parts.Count) parts.Add(new Part());
                    var part = parts[used++];
                    if (part.renderer == renderer && part.mesh == mesh && part.submesh == sub && part.material == mat)
                        continue;
                    part.renderer = renderer;
                    part.mesh = mesh;
                    part.submesh = sub;
                    part.material = mat;
                    refresh = true;
                }
            }
            if (used < parts.Count)
            {
                parts.RemoveRange(used, parts.Count - used);
                refresh = true;
            }
            if (!refresh) return false;
            localVertices.Clear();
            localNormals.Clear();
            pairFaces.Clear();
            surfaces.Clear();
            foreach (var part in parts)
            {
                part.firstPair = PairCount;
                part.firstFace = FaceCount;
                Append(part);
                part.endPair = PairCount;
                part.endFace = FaceCount;
            }
            Vertices = new Vector4[localVertices.Count];
            Normals = new Vector3[FaceCount];
            return true;
        }

        // Join only triangles sharing a complete edge. Using positions also joins UV seams.
        readonly Dictionary<(Vector3, Vector3), int> edges = new();
        readonly List<int> parents = new();
        readonly List<Vector3> directions = new();
        readonly List<int> triangles = new();
        readonly Dictionary<int, int> faceIds = new();
        readonly Dictionary<int, int> openPairs = new();

        int Root(int i)
        {
            while (parents[i] != i) i = parents[i] = parents[parents[i]];
            return i;
        }

        void Join(Vector3 a, Vector3 b, int triangle)
        {
            if (edges.TryGetValue((b, a), out int other))
            {
                int left = Root(other), right = Root(triangle);
                if (left != right && Vector3.Dot(directions[left], directions[right]) > .9999f)
                    parents[right] = left;
            }
            edges[(a, b)] = triangle;
        }

        void Append(Part part)
        {
            Mesh mesh = part.mesh;
#if UNITY_EDITOR
            using var data = UnityEditor.MeshUtility.AcquireReadOnlyMeshData(mesh);
#else
            using var data = Mesh.AcquireReadOnlyMeshData(mesh);
#endif
            using var positions = new NativeArray<Vector3>(mesh.vertexCount, Allocator.Temp);
            using var indices = new NativeArray<int>(data[0].GetSubMesh(part.submesh).indexCount, Allocator.Temp);
            data[0].GetVertices(positions);
            data[0].GetIndices(indices, part.submesh, true);
            edges.Clear();
            parents.Clear();
            directions.Clear();
            triangles.Clear();
            faceIds.Clear();
            openPairs.Clear();
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                Vector3 a = positions[indices[i]], b = positions[indices[i+1]], c = positions[indices[i+2]];
                Vector3 normal = Vector3.Cross(b - a, c - a);
                if (normal.sqrMagnitude < 1e-16f) continue;
                int t = parents.Count;
                parents.Add(t);
                directions.Add(normal / normal.magnitude);
                triangles.Add(i);
                Join(a, b, t);
                Join(b, c, t);
                Join(c, a, t);
            }
            for (int t = 0; t < triangles.Count; t++)
            {
                int root = Root(t);
                if (!faceIds.TryGetValue(root, out int face))
                {
                    faceIds[root] = face = FaceCount;
                    localNormals.Add(directions[root]);
                    surfaces.Add(part.material);
                }
                int i = triangles[t];
                Vector3 a = positions[indices[i]], b = positions[indices[i+1]], c = positions[indices[i+2]];
                // The native ABI reports primitive_id / 2. Never pair different patches.
                // An unmatched triangle gets a zero-area second primitive.
                if (openPairs.Remove(face, out int offset))
                {
                    localVertices[offset] = a;
                    localVertices[offset + 1] = b;
                    localVertices[offset + 2] = c;
                }
                else
                {
                    pairFaces.Add(face);
                    localVertices.Add(a); localVertices.Add(b); localVertices.Add(c);
                    openPairs.Add(face, localVertices.Count);
                    localVertices.Add(c); localVertices.Add(c); localVertices.Add(c);
                }
            }
        }

        public bool Update(bool rebuild)
        {
            bool changed = rebuild;
            foreach (var part in parts)
            {
                var r = part.renderer;
                bool active = r && r.enabled && !r.forceRenderingOff && r.gameObject.activeInHierarchy;
                var matrix = !active ? Matrix4x4.zero : r.isPartOfStaticBatch ? Matrix4x4.identity : r.localToWorldMatrix;
                if (!rebuild && matrix == part.matrix) continue;
                changed = true;
                part.matrix = matrix;
                var normalMatrix = active ? matrix.inverse.transpose : Matrix4x4.zero;
                for (int i = part.firstFace; i < part.endFace; i++)
                    Normals[i] = normalMatrix.MultiplyVector(localNormals[i]).normalized;
                for (int i = part.firstPair * 6; i < part.endPair * 6; i++)
                    Vertices[i] = matrix.MultiplyPoint3x4(localVertices[i]);
            }
            return changed;
        }

        public Color Reflectance(int face)
        {
            Material material = surfaces[face];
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
