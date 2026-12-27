using UnityEngine;
using UnityEngine.Rendering;

namespace HelloWorldRoom
{
    // One transparent pass after the opaque geometry, before the existing TAA.
    // The transport texture stores unit responses, never a baked-in light level.
    // The result is linear radiance for TwoRoomsFilm on the same camera.
    [DisallowMultipleComponent]
    public sealed class TwoRoomsLightScattering : MonoBehaviour
    {
        [SerializeField] private Shader scatteringShader;
        [SerializeField] private Light lamp, sunlight;
        public const int PendantCount = 5;
        [SerializeField] private Light[] pendants = new Light[PendantCount];
        public Light Pendant(int index) => pendants[index];
        private readonly Renderer[] shades = new Renderer[PendantCount];
        internal readonly Vector4[] PendantPositions = new Vector4[PendantCount];
        internal readonly Vector4[] PendantPower = new Vector4[PendantCount];
        [SerializeField] private Renderer fixture;
        [SerializeField] private Transform leaf, windowLeaf;
        [SerializeField] private Texture2D transport;
        [SerializeField] private Transform sill, lintel, nearPier, farPier, firstBar, secondBar;
        [SerializeField, Tooltip("Colour of the sky behind the window")]
        private Color sky = new Color(.84f, .876f, 1);
        [SerializeField, Range(0, 2), Tooltip("Radiance of the sky relative to the sunlight")]
        private float skyLevel = .8f;
        [SerializeField, Tooltip("Extinction of the dust per metre: entry, window room")]
        private Vector2 dust = new Vector2(.002f, .006f);

        [SerializeField, Min(0), Tooltip("Extinction of dust per metre in the T corridor")]
        private float corridorDust = .0008f;

        // Area means of linear albedo * (1 - metallic) * (1 - F0): floor, ceiling,
        // wall, door. Measured on the 4K maps, the wall includes the reflectance
        // and saturation of its material. Also used to solve the light transfer.
        public static readonly Vector4[] Reflectance =
        {
            new Vector4(.17498f, .15273f, .12687f), new Vector4(.05231f, .05048f, .04760f),
            new Vector4(.08105f, .11016f, .19993f), new Vector4(.01877f, .07639f, .08227f)
        };

        // For TwoRoomsRayTracing, which lights its hits with the same values.
        internal MaterialPropertyBlock Values => lighting;
        internal Transform Leaf => leaf;
        internal Transform WindowLeaf => windowLeaf;
        internal Vector2 Shifts => new Vector2(leaf.localPosition.x, windowLeaf.localPosition.x);
        private static readonly int DoorsId = Shader.PropertyToID("_TwoRoomsDoors");
        internal Renderer Fixture => fixture;

        private Material pass;
        private MaterialPropertyBlock emission, lighting;
        private RenderParams draw;

        private void OnEnable()
        {
            if (!scatteringShader || !scatteringShader.isSupported || !transport || !leaf || !windowLeaf ||
                !sill || !lintel || !nearPier || !farPier || !firstBar || !secondBar)
            {
                Debug.LogWarning("Check the lighting data and window references for TwoRooms.", this);
                enabled = false;
                return;
            }

            pass = new Material(scatteringShader) { hideFlags = HideFlags.HideAndDontSave };
            emission = new MaterialPropertyBlock();
            lighting = new MaterialPropertyBlock();
            draw = new RenderParams(pass)
            {
                matProps = lighting,
                worldBounds = new Bounds(new Vector3(-1.2f, 2.1f, 4.09f), new Vector3(31, 6, 33)),
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                motionVectorMode = MotionVectorGenerationMode.ForceNoMotion,
                lightProbeUsage = LightProbeUsage.Off,
                reflectionProbeUsage = ReflectionProbeUsage.Off
            };

            lighting.SetTexture("_Transport", transport);
            lighting.SetFloat("_PatchInset", 3f / transport.width);
            lighting.SetVectorArray("_Reflectance", Reflectance);

            for (int i = 0; i < PendantCount; ++i)
                if (pendants[i]) shades[i] = pendants[i].GetComponent<Renderer>();

            float plane = firstBar.position.x;
            float inside = nearPier.position.x + nearPier.lossyScale.x * .5f;
            float outside = nearPier.position.x - nearPier.lossyScale.x * .5f;
            float lip = sill.position.x + sill.lossyScale.x * .5f;
            float low = sill.position.y + sill.lossyScale.y * .5f;
            float high = lintel.position.y - lintel.lossyScale.y * .5f;
            float near = nearPier.position.z + nearPier.lossyScale.z * .5f;
            float far = farPier.position.z - farPier.lossyScale.z * .5f;
            lighting.SetVector("_Opening", new Vector4(low, high, near, far));
            lighting.SetVector("_Bars", new Vector4(firstBar.position.z,
                secondBar.position.z - firstBar.position.z, firstBar.lossyScale.z * .5f, outside));

            // Account for the depth of the masonry when projecting the sunlight.
            Vector3 direction = sunlight ? sunlight.transform.forward : Vector3.right;
            Vector2 slope = new Vector2(direction.y, direction.z) / Mathf.Max(.001f, direction.x);
            lighting.SetVector("_Window", new Vector4(low - slope.x * (lip - plane),
                high - slope.x * (outside - plane), near - slope.y * (inside - plane),
                far - slope.y * (outside - plane)));
            lighting.SetVector("_Beam", new Vector4(plane, slope.x, slope.y, inside));
        }

        // Decode the hue and keep the brightness linear, as TwoRoomsDeferred does.
        private static Color Power(Color color, float intensity)
        {
            float peak = Mathf.Max(color.maxColorComponent, 1e-5f);
            return (color / peak).linear * (peak * intensity);
        }

        private static float Level(Light source) => source && source.isActiveAndEnabled ? source.intensity : 0;

        private void LateUpdate()
        {
            draw.camera = Camera.main;
            if (!draw.camera || !pass) return;
            if (!draw.camera.TryGetComponent(out TwoRoomsFilm film) || !film.isActiveAndEnabled)
            {
                ClearEmission();
                return;
            }

            Color tungsten = lamp ? Power(lamp.color, Level(lamp)) : Color.black;
            if (fixture)
            {
                emission.SetVector("_Bulb", tungsten);
                fixture.SetPropertyBlock(emission);
            }

            if (lamp)
            {
                var p = lamp.transform.position;
                lighting.SetVector("_Lamp", new Vector4(p.x,p.y,p.z,lamp.range));
                lighting.SetMatrix("_LampSpace", lamp.transform.worldToLocalMatrix);
                if (lamp.cookie) lighting.SetTexture("_Distribution", lamp.cookie);
            }
            // The same Light drives the glass, direct light, air and unit-response
            // layer. Turning one off also removes its indirect contribution.
            for (int i = 0; i < PendantCount; ++i)
            {
                Light source = pendants[i];
                PendantPower[i] = source ? Power(source.color, Level(source)) : Color.black;
                if (!source) continue;
                var centre = source.transform.position;
                PendantPositions[i] = new Vector4(centre.x, centre.y, centre.z, 1 / Mathf.Max(.001f,source.range*source.range));
                if (!shades[i]) continue;
                emission.SetVector("_Bulb", PendantPower[i]);
                shades[i].SetPropertyBlock(emission);
            }
            lighting.SetVectorArray("_Pendants", PendantPositions);
            lighting.SetVectorArray("_PendantPower", PendantPower);
            lighting.SetVector("_Tungsten", tungsten);
            lighting.SetVector("_Daylight", sunlight ? Power(sunlight.color, Level(sunlight)) : Color.black);
            // The sky follows the sun, so one light still controls the daylight.
            lighting.SetVector("_Sky", Power(sky, Level(sunlight) * skyLevel));
            lighting.SetVector("_Dust", new Vector4(dust.x, dust.y, corridorDust, 0));
            // The deferred lights do not receive the scattering pass's property block.
            // Publish the same two measured displacements and the actual window there.
            Shader.SetGlobalVector(DoorsId, Shifts);
            Shader.SetGlobalVector("_TwoRoomsBeam", lighting.GetVector("_Beam"));
            Shader.SetGlobalVector("_TwoRoomsWindow", lighting.GetVector("_Window"));
            Graphics.RenderPrimitives(draw, MeshTopology.Triangles, 3);
        }

        private void ClearEmission()
        {
            if (fixture) fixture.SetPropertyBlock(null);
            foreach (var shade in shades) if (shade) shade.SetPropertyBlock(null);
        }

        private void OnDisable()
        {
            ClearEmission();
            Shader.SetGlobalVector(DoorsId, Vector4.zero);
            if (pass) Destroy(pass);
        }
    }
}
