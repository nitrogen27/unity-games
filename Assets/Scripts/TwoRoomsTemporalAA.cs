#if !UNITY_6000_7_OR_NEWER
using UnityEngine;

namespace HelloWorldRoom
{
    // Temporal resolve for the perspective camera in the Built-in Render Pipeline.
    [DisallowMultipleComponent, RequireComponent(typeof(Camera))]
    public sealed class TwoRoomsTemporalAA : MonoBehaviour
    {
        [SerializeField] private Shader resolveShader;

        private static readonly int HistoryId = Shader.PropertyToID("_HistoryTex");
        private static readonly int WeightId = Shader.PropertyToID("_HistoryWeight");
        private static readonly int JitterId = Shader.PropertyToID("_SampleOffset");

        private Camera view;
        private Material resolve;
        private RenderTexture history;
        private RenderTexture next;
        private DepthTextureMode requestedModes;
        private Vector2 jitter;
        private Vector3 previousPosition;
        private Quaternion previousRotation;
        private float previousFov;
        private int samples;
        private int lastFrame;
        private bool jittered;

        internal void ResetHistory() => samples = 0;

        private void OnEnable()
        {
            view = GetComponent<Camera>();
            if (!resolveShader || !resolveShader.isSupported || !SystemInfo.supportsMotionVectors ||
                !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf))
            {
                Debug.LogWarning("TwoRooms TAA requires the resolve shader, motion vectors and HDR history textures.", this);
                enabled = false;
                return;
            }

            resolve = new Material(resolveShader) { hideFlags = HideFlags.HideAndDontSave };
            requestedModes = (DepthTextureMode.Depth | DepthTextureMode.MotionVectors) & ~view.depthTextureMode;
            view.depthTextureMode |= requestedModes;
        }

        private void OnPreCull()
        {
            if (view.orthographic || !resolve || view.pixelWidth == 0 || view.pixelHeight == 0)
                return;

            if (Time.frameCount > lastFrame + 1 ||
                (transform.position - previousPosition).sqrMagnitude > 1f ||
                Quaternion.Angle(previousRotation, transform.rotation) > 25f ||
                !Mathf.Approximately(previousFov, view.fieldOfView))
                samples = 0;

            // The 16-point lattice covers every subpixel interval on each axis once.
            int phase = samples % 16;
            jitter = new Vector2((phase * 5 % 16) - 7.5f, (phase * 7 % 16) - 7.5f) / 16f;
            Matrix4x4 projection = view.projectionMatrix;
            view.nonJitteredProjectionMatrix = projection;
            Matrix4x4 shifted = projection;
            shifted.m02 += 2f * jitter.x / view.pixelWidth;
            shifted.m12 += 2f * jitter.y / view.pixelHeight;
            view.projectionMatrix = shifted;
            jittered = true;
        }

        private void OnPostRender() => RestoreProjection();

        private void RestoreProjection()
        {
            // Keep the normal projection for gameplay, raycasts and the next cull.
            if (!jittered || !view)
                return;

            view.ResetProjectionMatrix();
            view.nonJitteredProjectionMatrix = view.projectionMatrix;
            jittered = false;
        }

        private static RenderTexture CreateHistory(int width, int height)
        {
            var texture = new RenderTexture(width, height, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            {
                name = "TwoRooms TAA history",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            texture.Create();
            return texture;
        }

        private void OnRenderImage(RenderTexture source, RenderTexture destination)
        {
            if (!resolve || view.orthographic)
            {
                samples = 0;
                Graphics.Blit(source, destination);
                return;
            }

            if (!history || !history.IsCreated() || !next || !next.IsCreated() ||
                history.width != source.width || history.height != source.height)
            {
                ReleaseHistory();
                history = CreateHistory(source.width, source.height);
                next = CreateHistory(source.width, source.height);
            }

            // Start with an equal-weight average, then retain a rolling history.
            resolve.SetTexture(HistoryId, samples == 0 ? source : history);
            resolve.SetFloat(WeightId, 1f - 1f / Mathf.Min(samples + 1, 16));
            resolve.SetVector(JitterId, new Vector4(jitter.x, jitter.y, 0, 0));
            Graphics.Blit(source, next, resolve, 0);
            Graphics.Blit(next, destination, resolve, 1);
            (history, next) = (next, history);

            previousPosition = transform.position;
            previousRotation = transform.rotation;
            previousFov = view.fieldOfView;
            lastFrame = Time.frameCount;
            samples++;
        }

        private void ReleaseHistory()
        {
            if (history) Destroy(history);
            if (next) Destroy(next);
            history = next = null;
            samples = 0;
        }

        private void OnDisable()
        {
            RestoreProjection();
            if (view) view.depthTextureMode &= ~requestedModes;
            requestedModes = DepthTextureMode.None;
            ReleaseHistory();
            if (resolve) Destroy(resolve);
            resolve = null;
        }
    }
}

#endif
