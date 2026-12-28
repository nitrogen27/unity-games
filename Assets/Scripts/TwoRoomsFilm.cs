#if !UNITY_6000_7_OR_NEWER
using UnityEngine;
using UnityEngine.Rendering;

namespace HelloWorldRoom
{
    // Camera of the TwoRooms scene. The project stays in the Gamma colour space
    // for the other scenes; here the direct light is computed in linear radiance
    // and developed with a fixed exposure. Must sit above TwoRoomsTemporalAA.
    [DisallowMultipleComponent, RequireComponent(typeof(Camera))]
    public sealed class TwoRoomsFilm : MonoBehaviour
    {
        [SerializeField] private Shader lightingShader, filmShader;
        [SerializeField, Range(-4, 6), Tooltip("Fixed exposure in stops")] internal float exposure = 2.2f;
        [SerializeField, Range(2500, 8000), Tooltip("Neutral colour temperature in kelvin")] internal float whiteBalance = 5600;
        [SerializeField, Range(0, .2f), Tooltip("Part of the light scattered by the lens")] internal float glare = .06f;
        [SerializeField, Range(.8f, 1.5f)] internal float contrast = 1.05f;
        [SerializeField, Range(.5f, 1.5f)] internal float saturation = 1.2f;

        private const string LinearKeyword = "TWO_ROOMS_LINEAR";
        private const int Levels = 6;
        private static readonly int FrameId = Shader.PropertyToID("_TwoRoomsFrame");
        private static readonly int GlareId = Shader.PropertyToID("_Glare");

        private readonly RenderTexture[] pyramid = new RenderTexture[Levels];
        private Material film;
        private BuiltinShaderMode previousMode;
        private Shader previousShader;
        private int frame;

        private void OnEnable()
        {
            if (!lightingShader || !filmShader || !lightingShader.isSupported || !filmShader.isSupported ||
                !GetComponent<Camera>().allowHDR)
            {
                Debug.LogWarning("TwoRooms film requires its two shaders and an HDR camera.", this);
                enabled = false;
                return;
            }

            film = new Material(filmShader) { hideFlags = HideFlags.HideAndDontSave };
            previousMode = GraphicsSettings.GetShaderMode(BuiltinShaderType.DeferredShading);
            previousShader = GraphicsSettings.GetCustomShader(BuiltinShaderType.DeferredShading);
            GraphicsSettings.SetShaderMode(BuiltinShaderType.DeferredShading, BuiltinShaderMode.UseCustom);
            GraphicsSettings.SetCustomShader(BuiltinShaderType.DeferredShading, lightingShader);
        }

        // Other cameras, such as the Scene view, keep the built-in result.
        private void OnPreRender()
        {
            Shader.EnableKeyword(LinearKeyword);
            Shader.SetGlobalFloat(FrameId, frame++ % 64);
        }

        private void OnPostRender() => Shader.DisableKeyword(LinearKeyword);

        private void OnRenderImage(RenderTexture source, RenderTexture destination)
        {
            film.SetFloat("_Exposure", Mathf.Pow(2, exposure));
            film.SetFloat("_GlareAmount", glare);
            film.SetFloat("_Contrast", contrast);
            film.SetFloat("_Saturation", saturation);
            film.SetVector("_Balance", Balance(whiteBalance));

            int width = source.width, height = source.height;
            var from = source;
            for (int i = 0; i < Levels; ++i)
            {
                width = Mathf.Max(1, width / 2);
                height = Mathf.Max(1, height / 2);
                pyramid[i] = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                pyramid[i].filterMode = FilterMode.Bilinear;
                Graphics.Blit(from, pyramid[i], film, i == 0 ? 0 : 1);
                from = pyramid[i];
            }
            for (int i = Levels - 1; i > 0; --i)
                Graphics.Blit(pyramid[i], pyramid[i - 1], film, 2);

            film.SetTexture(GlareId, pyramid[0]);
            Graphics.Blit(source, destination, film, 3);
            foreach (var level in pyramid) RenderTexture.ReleaseTemporary(level);
        }

        // Scale from the Planckian white of the film stock to the D65 display
        // in the cone space. Locus: Kim et al. 2002.
        private static Vector3 Balance(float t)
        {
            float x = t < 4000
                ? -.2661239e9f / (t * t * t) - .2343589e6f / (t * t) + .8776956e3f / t + .179910f
                : -3.0258469e9f / (t * t * t) + 2.1070379e6f / (t * t) + .2226347e3f / t + .240390f;
            float y = t < 4000
                ? ((-.9549476f * x - 1.37418593f) * x + 2.09137015f) * x - .16748867f
                : ((3.0817580f * x - 5.87338670f) * x + 3.75112997f) * x - .37001483f;
            float X = x / y, Z = (1 - x - y) / y;
            return new Vector3(.949237f / (.7328f * X + .4296f - .1624f * Z),
                1.03542f / (-.7036f * X + 1.6975f + .0061f * Z),
                1.08728f / (.0030f * X + .0136f + .9834f * Z));
        }

        private void OnDisable()
        {
            if (!film) return;
            Shader.DisableKeyword(LinearKeyword);
            GraphicsSettings.SetCustomShader(BuiltinShaderType.DeferredShading, previousShader);
            GraphicsSettings.SetShaderMode(BuiltinShaderType.DeferredShading, previousMode);
            Destroy(film);
        }
    }
}

#endif
