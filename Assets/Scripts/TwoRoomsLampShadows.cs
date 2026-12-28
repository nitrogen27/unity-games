#if !UNITY_6000_7_OR_NEWER
using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace HelloWorldRoom
{
    // Shadow maps of the ceiling lamps for TwoRoomsLightScattering.shader, a cube
    // for each lamp. Unity would draw them again in every frame. The rooms do not
    // move, so these stay until a door leaf, another caster or a lamp does.
    internal sealed class TwoRoomsLampShadows : IDisposable
    {
        private const int Size = 512;

        // The faces in the order of a cube map: view directions and up vectors.
        private static readonly Vector3[] Forward = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
        private static readonly Vector3[] Up = { Vector3.up, Vector3.up, Vector3.back, Vector3.forward, Vector3.up, Vector3.up };

        private readonly RenderTexture cubes;
        private readonly CommandBuffer commands = new CommandBuffer { name = "TwoRooms lamp shadows" };
        private readonly MeshRenderer[] casters;
        private readonly int[] parts;
        private readonly Material material;
        private readonly int pass;
        private readonly float near;
        // What the maps show: the lamps and the casters, zero for a hidden one.
        private readonly Vector4[] drawn;
        private readonly Matrix4x4[] places;

        public Texture Cubes => cubes;

        // far/(far-near), far*near/(far-near), texels along an edge.
        public Vector4 Depth { get; private set; }

        public TwoRoomsLampShadows(MeshRenderer[] casters, Material material, int lamps, float near)
        {
            this.casters = casters;
            parts = Array.ConvertAll(casters, r => r.sharedMaterials.Length);
            this.material = material;
            this.near = near;
            pass = material.FindPass("LAMP DEPTH");
            drawn = new Vector4[lamps];
            places = new Matrix4x4[casters.Length];
            cubes = new RenderTexture(Size, Size, 32, RenderTextureFormat.Shadowmap)
            {
                name = "TwoRooms lamp shadows", dimension = TextureDimension.CubeArray, volumeDepth = 6 * lamps, hideFlags = HideFlags.HideAndDontSave
            };
        }

        // lamps: centre and squared inverse range, as for the shader, zero without a lamp.
        public void Update(Vector4[] lamps)
        {
            bool same = cubes.IsCreated();
            for (int i = 0; same && i < drawn.Length; ++i) same = lamps[i] == drawn[i];
            for (int i = 0; same && i < places.Length; ++i) same = Place(casters[i]) == places[i];
            if (same) return;

            lamps.CopyTo(drawn, 0);
            for (int i = 0; i < places.Length; ++i) places[i] = Place(casters[i]);
            float far = 2 * near;
            foreach (var lamp in lamps) if (lamp.w > 0) far = Mathf.Max(far, 1 / Mathf.Sqrt(lamp.w));
            Depth = new Vector4(far / (far - near), far * near / (far - near), Size);

            commands.Clear();
            commands.SetInvertCulling(SystemInfo.graphicsUVStartsAtTop);
            for (int i = 0; i < drawn.Length; ++i) if (drawn[i].w > 0) Draw(i, drawn[i], far);
            commands.SetInvertCulling(false);
            Graphics.ExecuteCommandBuffer(commands);
        }

        private static Matrix4x4 Place(Renderer caster) =>
            caster && caster.enabled && caster.gameObject.activeInHierarchy ? caster.localToWorldMatrix : Matrix4x4.zero;

        private void Draw(int index, Vector3 centre, float range)
        {
            // Unity turns pictures in a texture upside down where the first row is
            // the upper one. The faces of a cube always start with the upper row.
            var lens = Matrix4x4.Perspective(90, 1, near, range);
            if (SystemInfo.graphicsUVStartsAtTop) lens = Matrix4x4.Scale(new Vector3(1, -1, 1)) * lens;
            for (int face = 0; face < 6; ++face)
            {
                var pose = Matrix4x4.TRS(centre, Quaternion.LookRotation(Forward[face], Up[face]), new Vector3(1, 1, -1));
                commands.SetRenderTarget(cubes, 0, CubemapFace.Unknown, 6 * index + face);
                commands.ClearRenderTarget(true, false, Color.clear);
                commands.SetViewProjectionMatrices(pose.inverse, lens);
                for (int i = 0; i < casters.Length; ++i)
                {
                    if (places[i] == Matrix4x4.zero || !Sees(face, casters[i].bounds, centre, range)) continue;
                    for (int part = 0; part < parts[i]; ++part) commands.DrawRenderer(casters[i], material, part, pass);
                }
            }
        }

        // Does the box reach into the pyramid of a face?
        private static bool Sees(int face, Bounds box, Vector3 centre, float range)
        {
            if (box.SqrDistance(centre) > range * range) return false;
            Vector3 low = box.min - centre, high = box.max - centre;
            int axis = face / 2;
            float far = face % 2 == 0 ? high[axis] : -low[axis];
            for (int k = 0; k < 3; ++k)
                if (k != axis && far < Mathf.Max(low[k], -high[k])) return false;
            return far > 0;
        }

        public void Dispose()
        {
            commands.Release();
            UnityEngine.Object.Destroy(cubes);
        }
    }
}

#endif
