// Prototype: ray-traced shadows in Play. R compares with the shadow maps used before.
// Goes together with Packages/com.unity.render-pipelines.universal (TRRays.hlsl) and TwoRoomsAtmosphere.shader.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace HelloWorldRoom
{
    [DefaultExecutionOrder(1000)]   // after the scripts that create lights and move doors
    public sealed class TwoRoomsRayMode : MonoBehaviour
    {
        const int MaxInstances = 8;

        struct Node { public Vector4 lo, hi; }
        struct Tri { public Vector4 v0, e1, e2; }
        // A part with its own tree. A door leaf follows its transform; the side blockers
        // stay where they are and only count while their door is shut.
        sealed class Part { public WolfDoor door; public Vector3 shut; public bool onlyWhileShut; public int root, start; }

        static GraphicsBuffer nodeBuffer, triBuffer;

        readonly List<Part> parts = new();
        readonly Dictionary<Light, LightShadows> original = new();
        readonly Matrix4x4[] toLocal = new Matrix4x4[MaxInstances];
        readonly Vector4[] roots = new Vector4[MaxInstances];
        readonly Vector4[] lightData = new Vector4[64];
        TwoRoomsDirectShadows direct;
        internal TwoRoomsDirectShadows Direct => direct;
        bool rays = true, ready, preferMetal = true;
        internal static TwoRoomsRayMode Current { get; private set; }
        // Haze shadows traced like the surfaces. Off: the haze reads the shadow maps,
        // which is smooth and much cheaper than ten rays along every view ray.
        internal static bool RayHaze;
        internal bool Rays => rays;
        internal bool Hardware => rays && preferMetal;
        // For the graphics menu: hardware rays, or the shadow maps.
        internal void SetHardware(bool on)
        {
            preferMetal = true;
            if (ready) Set(on);
        }
        internal string ShadowMode => !rays ? "Maps" :
            direct != null && direct.Enabled && direct.Verified ? "Metal RT" : "Software RT";
        Light[] lights = Array.Empty<Light>();

#if UNITY_EDITOR
        // The lit shaders declare the ray buffers in edit mode too: without a binding Metal skips the draw.
        [UnityEditor.InitializeOnLoadMethod]
        static void BindInEditor()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) return;
            BindPlaceholders();
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += Release;
            UnityEditor.EditorApplication.quitting += Release;
        }

        static void Release()
        {
            nodeBuffer?.Release();
            triBuffer?.Release();
            nodeBuffer = triBuffer = null;
        }
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void BindPlaceholders()
        {
            // Every lit shader declares the buffers, so something must always be bound.
            Bind(new List<Node> { default }, new List<Tri> { default });
            Shader.SetGlobalFloat("_TRRayShadows", 0);
            Shader.SetGlobalFloat("_TRInstanceCount", 0);
            Shader.SetGlobalVector("_TRMetalParams", Vector4.zero);
            Shader.SetGlobalTexture("_TRVis0", Texture2D.blackTexture);
            Shader.SetGlobalTexture("_TRVis1", Texture2D.blackTexture);
            Shader.SetGlobalTexture("_TRVis2", Texture2D.blackTexture);
            Shader.SetGlobalFloat("_TRHazeSteps", 0);
            Shader.SetGlobalTexture("_TRHazeMask", Texture2D.blackTexture);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Attach()
        {
            if (FindObjectsByType<WolfDoor>().Length == 0) return;
            new GameObject("Ray mode (prototype)").AddComponent<TwoRoomsRayMode>();
        }

        IEnumerator Start()
        {
            yield return null;   // the lighting scripts add their runtime lights first
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var doors = FindObjectsByType<WolfDoor>();
            foreach (var door in doors) AddStrips(door);

            var nodes = new List<Node>();
            var tris = new List<Tri>();
            var casters = FindObjectsByType<MeshRenderer>();
            Append(Corners(casters.Where(r => !r.GetComponentInParent<WolfDoor>()), Matrix4x4.identity), nodes, tris);
            foreach (var door in doors)
            {
                var leaf = door.transform;
                var own = leaf.GetComponentsInChildren<MeshRenderer>();
                parts.Add(new Part { door = door, shut = leaf.position, start = tris.Count, root = Append(Corners(own, leaf.worldToLocalMatrix), nodes, tris) });

                // The narrow openings beside the leaf: blockers that only exist for the rays.
                var sides = new List<Vector3>();
                foreach (float x in new[] { -1.765f, 1.765f })
                    foreach (float z in new[] { -.24f, .24f })
                        AddBox(sides, leaf.parent.localToWorldMatrix * Matrix4x4.TRS(new Vector3(x, 1.94f, z), Quaternion.identity, new Vector3(.07f, 3.88f, .21f)));
                parts.Add(new Part { door = door, shut = leaf.position, onlyWhileShut = true, start = tris.Count, root = Append(sides, nodes, tris) });
            }
            if (parts.Count > MaxInstances) parts.RemoveRange(MaxInstances, parts.Count - MaxInstances);
            Bind(nodes, tris);
#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
            // Reuse the software tracer's exact triangles and instance boundaries,
            // including the temporary blockers at the edges of a closed door.
            var vertices = new Vector4[tris.Count * 3];
            for (int i = 0; i < tris.Count; i++)
            {
                var t = tris[i];
                vertices[3*i] = t.v0;
                vertices[3*i+1] = t.v0 + t.e1;
                vertices[3*i+2] = t.v0 + t.e2;
            }
            var counts = new int[parts.Count + 1];
            for (int i = 0; i < counts.Length; i++)
                counts[i] = (i == parts.Count ? tris.Count : parts[i].start) - (i == 0 ? 0 : parts[i-1].start);
            direct = TwoRoomsDirectShadows.Create(vertices, counts);
#endif
            Current = this;
            ready = true;
            Set(true);
            Debug.Log($"Ray mode ready: triangles={tris.Count} nodes={nodes.Count} parts={parts.Count} build={watch.Elapsed.TotalMilliseconds:F0}ms");
        }

        // Seals over the straight openings above and below a leaf, for rays and maps. They move with it.
        void AddStrips(WolfDoor door)
        {
            var material = door.GetComponent<MeshRenderer>().sharedMaterial;
            void Strip(string name, float y, float height)
            {
                var strip = GameObject.CreatePrimitive(PrimitiveType.Cube);
                strip.name = name;
                DestroyImmediate(strip.GetComponent<Collider>());
                strip.transform.SetParent(door.transform, false);
                strip.transform.localPosition = new Vector3(0, y, 0);
                strip.transform.localScale = new Vector3(3.6f, height, .14f);
                strip.GetComponent<MeshRenderer>().sharedMaterial = material;
            }
            Strip("Top seal", 3.785f, .17f);
            Strip("Bottom seal", .027f, .034f);
        }

        void Set(bool on)
        {
            rays = on;
            if (direct != null) direct.Enabled = rays && preferMetal;
            Shader.SetGlobalFloat("_TRRayShadows", on ? 1 : 0);
            Shader.SetGlobalFloat("_TRRaySamples", 1);
            Shader.SetGlobalFloat("_TRSunSteps", RayHaze ? 10 : 0);
            if (!on)
                foreach (var pair in original)
                    if (pair.Key) pair.Key.shadows = pair.Value;
        }

        // Switching at run time: hand the maps back first, LateUpdate strips them again if asked.
        internal void SetRayHaze(bool on)
        {
            RayHaze = on;
            if (!ready) return;
            foreach (var pair in original)
                if (pair.Key) pair.Key.shadows = pair.Value;
            Set(rays);
        }

        void Update()
        {
            if (ready && Input.GetKeyDown(KeyCode.R)) Set(!rays);
            if (ready && rays && direct != null && Input.GetKeyDown(KeyCode.T))
            {
                direct.Enabled = preferMetal = !preferMetal;
                Debug.Log(preferMetal ? "Direct shadows: Metal requested" : "Direct shadows: software BVH");
            }
        }

        void LateUpdate()
        {
            if (!ready || !rays) return;
            // New real sources must participate immediately, including the first
            // frame of the flashlight. Disabled lamps must not occupy the 64 slots.
            lights = FindObjectsByType<Light>();
            int count = 0;
            foreach (var light in lights)
            {
                if (!light || !light.isActiveAndEnabled || light.intensity <= 0) continue;
                // Real sources can appear later (flashlight). Surfaces never read their
                // maps here; they are rendered only while the haze needs them.
                if (RayHaze && light.shadows != LightShadows.None) { original[light] = light.shadows; light.shadows = LightShadows.None; }
                if (light.type != LightType.Directional && count < 64)
                {
                    var p = light.transform.position;
                    lightData[count++] = new Vector4(p.x, p.y, p.z, light.shadowNearPlane);
                }
            }
            for (int i = 0; i < MaxInstances; i++)
            {
                toLocal[i] = Matrix4x4.identity;
                roots[i] = Vector4.zero;
                if (i >= parts.Count) continue;
                var part = parts[i];
                bool shut = (part.door.transform.position - part.shut).sqrMagnitude < 1e-4f;
                if (!part.onlyWhileShut) toLocal[i] = part.door.transform.worldToLocalMatrix;
                bool visible = !part.onlyWhileShut || shut;
                roots[i] = new Vector4(part.root, visible ? 1 : 0, 0, 0);
                direct?.SetInstance(i + 1, part.onlyWhileShut ? Matrix4x4.identity : part.door.transform.localToWorldMatrix, visible);
            }
            Shader.SetGlobalVectorArray("_TRLights", lightData);
            Shader.SetGlobalFloat("_TRLightCount", count);
            Shader.SetGlobalMatrixArray("_TRInstanceToLocal", toLocal);
            Shader.SetGlobalVectorArray("_TRInstanceRoot", roots);
            Shader.SetGlobalFloat("_TRInstanceCount", parts.Count);
        }

        void OnDestroy()
        {
            if (Current == this) Current = null;
            if (ready) Set(false);
            direct?.Dispose();
            BindPlaceholders();
        }

        // ---------------------------------------------------------------- geometry

        static List<Vector3> Corners(IEnumerable<MeshRenderer> renderers, Matrix4x4 into)
        {
            var corners = new List<Vector3>();
            foreach (var r in renderers)
            {
                var filter = r.GetComponent<MeshFilter>();
                var mesh = filter ? filter.sharedMesh : null;
                if (!mesh || !r.enabled || r.forceRenderingOff || r.shadowCastingMode == ShadowCastingMode.Off) continue;
                if (!mesh.isReadable) { Debug.LogWarning("Ray mode: mesh not readable, casts nothing: " + r.name); continue; }
                var matrix = into * (r.isPartOfStaticBatch ? Matrix4x4.identity : r.localToWorldMatrix);
                int first = r.isPartOfStaticBatch ? r.subMeshStartIndex : 0;
                var vertices = mesh.vertices;
                var materials = r.sharedMaterials;
                for (int m = 0; m < materials.Length && first + m < mesh.subMeshCount; m++)
                {
                    var material = materials[m];
                    if (!material || material.renderQueue >= 2500 || material.FindPass("ShadowCaster") < 0 ||
                        !material.GetShaderPassEnabled("ShadowCaster") || mesh.GetTopology(first + m) != MeshTopology.Triangles)
                        continue;
                    var indices = mesh.GetTriangles(first + m);
                    for (int i = 0; i + 2 < indices.Length; i += 3)
                    {
                        Vector3 a = matrix.MultiplyPoint3x4(vertices[indices[i]]);
                        Vector3 b = matrix.MultiplyPoint3x4(vertices[indices[i + 1]]);
                        Vector3 c = matrix.MultiplyPoint3x4(vertices[indices[i + 2]]);
                        if (Vector3.Cross(b - a, c - a).sqrMagnitude < 1e-14f) continue;
                        corners.Add(a); corners.Add(b); corners.Add(c);
                    }
                }
            }
            return corners;
        }

        static void AddBox(List<Vector3> corners, Matrix4x4 matrix)
        {
            Vector3 P(int i) => matrix.MultiplyPoint3x4(new Vector3((i & 1) - .5f, (i >> 1 & 1) - .5f, (i >> 2 & 1) - .5f));
            foreach (var (a, b, c, d) in new[] { (0, 1, 3, 2), (4, 5, 7, 6), (0, 1, 5, 4), (2, 3, 7, 6), (0, 2, 6, 4), (1, 3, 7, 5) })
            {
                corners.Add(P(a)); corners.Add(P(b)); corners.Add(P(c));
                corners.Add(P(a)); corners.Add(P(c)); corners.Add(P(d));
            }
        }

        // Builds one tree (binned surface-area heuristic) and adds it to the shared lists.
        static int Append(List<Vector3> corners, List<Node> allNodes, List<Tri> allTris)
        {
            int n = corners.Count / 3, nodeBase = allNodes.Count, triBase = allTris.Count;
            var order = new int[n];
            var lo = new Vector3[n];
            var hi = new Vector3[n];
            var mid = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                order[i] = i;
                lo[i] = Vector3.Min(corners[i * 3], Vector3.Min(corners[i * 3 + 1], corners[i * 3 + 2]));
                hi[i] = Vector3.Max(corners[i * 3], Vector3.Max(corners[i * 3 + 1], corners[i * 3 + 2]));
                mid[i] = (lo[i] + hi[i]) * .5f;
            }
            var nodes = new List<Node> { default };
            var huge = Vector3.one * 1e9f;
            float Area(Vector3 a, Vector3 b) { var d = Vector3.Max(b - a, Vector3.zero); return d.x * d.y + d.y * d.z + d.z * d.x; }
            const int Bins = 16;
            var binLo = new Vector3[Bins];
            var binHi = new Vector3[Bins];
            var binCount = new int[Bins];
            var rightArea = new float[Bins];
            var rightCount = new int[Bins];

            void Split(int node, int start, int count, int depth)
            {
                Vector3 min = huge, max = -huge, midLo = huge, midHi = -huge;
                for (int i = start; i < start + count; i++)
                {
                    int t = order[i];
                    min = Vector3.Min(min, lo[t]); max = Vector3.Max(max, hi[t]);
                    midLo = Vector3.Min(midLo, mid[t]); midHi = Vector3.Max(midHi, mid[t]);
                }
                int axis = -1, cut = 0;
                float best = float.MaxValue;
                int Bin(int t, int a) => Mathf.Min(Bins - 1, (int)((mid[t][a] - midLo[a]) / (midHi[a] - midLo[a]) * Bins));
                if (count > 2 && depth < 30)
                    for (int a = 0; a < 3; a++)
                    {
                        if (midHi[a] - midLo[a] < 1e-5f) continue;
                        for (int b = 0; b < Bins; b++) { binLo[b] = huge; binHi[b] = -huge; binCount[b] = 0; }
                        for (int i = start; i < start + count; i++)
                        {
                            int t = order[i], b = Bin(t, a);
                            binLo[b] = Vector3.Min(binLo[b], lo[t]); binHi[b] = Vector3.Max(binHi[b], hi[t]); binCount[b]++;
                        }
                        Vector3 l = huge, h = -huge;
                        int total = 0;
                        for (int b = Bins - 1; b > 0; b--)
                        {
                            l = Vector3.Min(l, binLo[b]); h = Vector3.Max(h, binHi[b]); total += binCount[b];
                            rightArea[b] = Area(l, h); rightCount[b] = total;
                        }
                        l = huge; h = -huge; total = 0;
                        for (int b = 1; b < Bins; b++)
                        {
                            l = Vector3.Min(l, binLo[b - 1]); h = Vector3.Max(h, binHi[b - 1]); total += binCount[b - 1];
                            if (total == 0 || rightCount[b] == 0) continue;
                            float cost = Area(l, h) * total + rightArea[b] * rightCount[b];
                            if (cost < best) { best = cost; axis = a; cut = b; }
                        }
                    }
                // A flat box would be missed by a grazing ray, so give every node some thickness.
                var pad = Vector3.one * 1e-3f;
                Vector3 boxLo = min - pad, boxHi = max + pad;
                if (axis < 0 || (count <= 6 && best >= Area(min, max) * count))
                {
                    nodes[node] = new Node
                    {
                        lo = new Vector4(boxLo.x, boxLo.y, boxLo.z, BitConverter.Int32BitsToSingle(triBase + start)),
                        hi = new Vector4(boxHi.x, boxHi.y, boxHi.z, BitConverter.Int32BitsToSingle(count))
                    };
                    return;
                }
                int left = start, right = start + count - 1;
                while (left <= right)
                {
                    if (Bin(order[left], axis) < cut) left++;
                    else { (order[left], order[right]) = (order[right], order[left]); right--; }
                }
                int half = left - start;
                int child = nodes.Count;
                nodes.Add(default); nodes.Add(default);
                nodes[node] = new Node
                {
                    lo = new Vector4(boxLo.x, boxLo.y, boxLo.z, BitConverter.Int32BitsToSingle(nodeBase + child)),
                    hi = new Vector4(boxHi.x, boxHi.y, boxHi.z, 0)
                };
                Split(child, start, half, depth + 1);
                Split(child + 1, start + half, count - half, depth + 1);
            }

            Split(0, 0, n, 0);
            allNodes.AddRange(nodes);
            for (int i = 0; i < n; i++)
            {
                int t = order[i] * 3;
                Vector3 a = corners[t], e1 = corners[t + 1] - a, e2 = corners[t + 2] - a;
                allTris.Add(new Tri { v0 = a, e1 = e1, e2 = e2 });
            }
            return nodeBase;
        }

        static void Bind(List<Node> nodes, List<Tri> tris)
        {
            nodeBuffer?.Release();
            triBuffer?.Release();
            nodeBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, nodes.Count, 32);
            triBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, tris.Count, 48);
            nodeBuffer.SetData(nodes);
            triBuffer.SetData(tris);
            Shader.SetGlobalBuffer("_TRNodes", nodeBuffer);
            Shader.SetGlobalBuffer("_TRTris", triBuffer);
        }
    }
}

