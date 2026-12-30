#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace HelloWorldRoom
{
    // Run in Play Mode. Layer 31 isolates the fixture from the demo geometry.
    internal static class TwoRoomsMeshBounceCheck
    {
        [MenuItem("Tools/TwoRooms/Check mesh bounce")]
        static void Run()
        {
            if (!Application.isPlaying) throw new InvalidOperationException("Run the mesh bounce check in Play Mode.");
            var root = new GameObject("Mesh bounce check");
            var mesh = new Mesh { name = "Opening and a sloping receiver" };
            var red = new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = Color.red };
            var green = new Material(red) { color = Color.green };
            try
            {
                root.transform.position = new Vector3(1000, 1000, 1000);
                var camera = root.AddComponent<Camera>();
                camera.enabled = false;
                camera.cullingMask = 1 << 31;
                var light = root.AddComponent<Light>();
                light.type = LightType.Spot;
                light.spotAngle = 60;
                light.innerSpotAngle = 45;
                light.range = 10;
                light.bounceIntensity = 1;

                var wall = new GameObject("No collider") { layer = 31 };
                wall.transform.SetParent(root.transform, false);
                // The front rectangles leave a real gap. A single tilted triangle
                // behind it must keep its own normal and material, even after packing.
                mesh.vertices = new Vector3[] {
                    new(-2,-2,2), new(-2,2,2), new(-.4f,2,2), new(-.4f,-2,2),
                    new(.4f,-2,2), new(.4f,2,2), new(2,2,2), new(2,-2,2),
                    new(-5,-5,3), new(0,6,4), new(5,-5,5)
                };
                mesh.subMeshCount = 2;
                mesh.SetTriangles(new[] {0,1,2, 0,2,3, 4,5,6, 4,6,7}, 0);
                mesh.SetTriangles(new[] {8,9,10}, 1);
                wall.AddComponent<MeshFilter>().sharedMesh = mesh;
                wall.AddComponent<MeshRenderer>().sharedMaterials = new[] {red, green};
                var geometry = new TwoRoomsBounceGeometry();
                geometry.Scan(camera);
                geometry.Update(true);
                if (geometry.FaceCount != 3 || geometry.PairCount != 3)
                    throw new Exception("Incorrect mesh patch grouping. Check for other renderers on layer 31.");
                using var raster = new TwoRoomsBounceMaps(1, false);
                using var metal = new TwoRoomsBounceMaps(1, true);
                for (int step = 0; step < 2; step++)
                {
                    if (step == 1)
                    {
                        wall.transform.localPosition = Vector3.forward;
                        if (!geometry.Update(false)) throw new Exception("Mesh motion missed");
                    }
                    CheckMap(raster, geometry, light, step);
                    if (metal.Metal)
                    {
                        CheckMap(metal, geometry, light, step);
                        if (!metal.Verified) throw new Exception("Metal fell back to raster");
                        for (int i = 0; i < raster.Count; i++)
                            if (metal.hits[i].face != raster.hits[i].face ||
                                Mathf.Abs(metal.hits[i].distance - raster.hits[i].distance) > .002f)
                                throw new Exception("Metal/raster mismatch at sample " + i);
                    }
                }
                // The demo lamps sit inside their own housings, which cast no shadows.
                var housing = GameObject.CreatePrimitive(PrimitiveType.Cube);
                housing.layer = 31;
                housing.transform.SetParent(root.transform, false);
                housing.transform.localScale = Vector3.one * .4f;
                housing.GetComponent<MeshRenderer>().shadowCastingMode = ShadowCastingMode.Off;
                using var bounce = new TwoRoomsLocalBounce(camera, false);
                bounce.Update(1, 1);
                if (bounce.ActiveCount == 0)
                    throw new Exception("No diffuse light from collider-free mesh around a lamp housing");
                if (metal.Metal)
                {
                    // Metal answers a frame late. The last light has to stay on meanwhile.
                    using var moving = new TwoRoomsLocalBounce(camera, true);
                    double deadline = EditorApplication.timeSinceStartup + 2;
                    while (moving.ActiveCount == 0)
                    {
                        if (EditorApplication.timeSinceStartup > deadline) throw new TimeoutException("Metal bounce test");
                        moving.Update(1, 1);
                        System.Threading.Thread.Sleep(1);
                    }
                    if (!moving.Verified) throw new Exception("Metal bounce fell back to raster");
                    wall.transform.localPosition += Vector3.right * .05f;
                    moving.Update(1, 1);
                    if (moving.ActiveCount == 0) throw new Exception("Diffuse light went out while a mesh was moving");
                }
                wall.SetActive(false);
                bounce.Update(1, 1);
                if (bounce.ActiveCount != 0) throw new Exception("Disabled mesh still contributes light");
                Debug.Log($"Mesh bounce PASS: no collider, opening, submeshes, motion, diffuse return, lamp housing, raster, Metal={metal.Verified}");
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(red);
                Object.DestroyImmediate(green);
            }
        }

        static void CheckMap(TwoRoomsBounceMaps map, TwoRoomsBounceGeometry geometry, Light light, int step)
        {
            map.Clear();
            map.Add(light);
            map.Draw(geometry.Vertices, geometry.PairCount, true);
            double deadline = EditorApplication.timeSinceStartup + 2;
            while (map.Pending && !map.Poll())
            {
                if (EditorApplication.timeSinceStartup > deadline) throw new TimeoutException("Metal mesh test");
                System.Threading.Thread.Sleep(1);
            }
            int size = Mathf.RoundToInt(Mathf.Sqrt(map.Count));
            int middle = size / 2 * size;
            foreach (int i in new[] {middle + 1, middle + size / 2, middle + size - 2})
            {
                var hit = map.hits[i];
                if (hit.face < 0) throw new Exception("Missed mesh");
                int face = geometry.FaceForPair(hit.face);
                bool gap = i == middle + size / 2;
                Vector3 p = (Vector3)map.samples[i].directionWeight * hit.distance;
                float z = (gap ? 4 + p.x * .2f : 2) + step;
                Color color = geometry.Reflectance(face);
                if (Mathf.Abs(p.z - z) > .002f || (gap ? color.g : color.r) < .5f ||
                    (gap && geometry.Normals[face].x < .1f))
                    throw new Exception($"Wrong mesh hit at {i}: {p}, {color}, normal={geometry.Normals[face]}");
            }
        }
    }
}
#endif
