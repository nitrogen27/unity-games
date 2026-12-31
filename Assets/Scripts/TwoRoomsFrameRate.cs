using System.Collections.Generic;
using UnityEngine;

namespace HelloWorldRoom
{
    // Keep pacing and texture overrides local to the lifetime of the TwoRooms camera.
    [DisallowMultipleComponent]
    public sealed class TwoRoomsFrameRate : MonoBehaviour
    {
        public enum Filtering { Auto = 0, X4 = 4, X8 = 8, X16 = 16 }
        public Filtering Mode
        {
            get => mode;
            set
            {
                if (value != Filtering.Auto && value != Filtering.X4 && value != Filtering.X8 && value != Filtering.X16) return;
                mode = value;
                ApplyFiltering(mode == Filtering.Auto ? 8 : (int)mode);
            }
        }
        public int Anisotropy { get; private set; }
        public float RefreshHz { get; private set; }
        public float Fps { get; private set; }
        public int VSync => QualitySettings.vSyncCount;
        private readonly Dictionary<Texture2D, int> originals = new();
        private Filtering mode;
        private int previousSync, limitBefore;
        private AnisotropicFiltering previousFiltering;
        private float stable, slow, retryDelay;

        private GUIStyle style;
        private string text = "FPS --";
        private TwoRoomsLightingMode lighting;
        private bool raster;
        private float elapsed;
        private int frames;

        private void Awake() => useGUILayout = false;

        private void OnEnable()
        {
            lighting = GetComponent<TwoRoomsLightingMode>();
            limitBefore = Application.targetFrameRate;
            previousSync = QualitySettings.vSyncCount;
            previousFiltering = QualitySettings.anisotropicFiltering;
            raster = lighting && !lighting.UsingHardware;
            // Present on the display refresh: a free-running 120 fps limit paces motion unevenly.
            QualitySettings.vSyncCount = 1;
            Application.targetFrameRate = -1;
            QualitySettings.anisotropicFiltering = AnisotropicFiltering.Enable;
#if UNITY_EDITOR
            ConfigureGameViewSync();
#endif
            RefreshHz = 0;
            ReadDisplay();
            // Only mipmapped surface maps already authored for AF. Skip lookup tables,
            // render targets, point-filtered art and objects belonging to other scenes.
            var materials = new HashSet<Material>();
            foreach (var renderer in FindObjectsByType<MeshRenderer>())
            {
                if (renderer.gameObject.scene != gameObject.scene) continue;
                foreach (var material in renderer.sharedMaterials)
                {
                    if (!material || !materials.Add(material)) continue;
                    foreach (var name in material.GetTexturePropertyNames())
                        if (material.GetTexture(name) is Texture2D map && map.mipmapCount > 1 &&
                            map.filterMode != FilterMode.Point && map.anisoLevel > 1)
                            originals.TryAdd(map, map.anisoLevel);
                }
            }
            Mode = mode;
            Debug.Log($"TwoRooms display {RefreshHz:0.##} Hz, VSync {VSync}, AF {Anisotropy}x on {originals.Count} maps.");
        }

        private void OnDisable()
        {
            foreach (var pair in originals)
                if (pair.Key) pair.Key.anisoLevel = pair.Value;
            originals.Clear();
            QualitySettings.anisotropicFiltering = previousFiltering;
            QualitySettings.vSyncCount = previousSync;
            Application.targetFrameRate = limitBefore;
#if UNITY_EDITOR
            if (gameView) syncProperty.SetValue(gameView, previousGameSync);
            gameView = null;
#endif
        }

#if UNITY_EDITOR
        // The editor has a separate Game View switch. PlayModeWindow does not
        // expose it in Unity 6.4. Use the view's setter so it updates its swap chain.
        private UnityEditor.EditorWindow gameView;
        private System.Reflection.PropertyInfo syncProperty;
        private bool previousGameSync;
        public bool GameViewSync => gameView && (bool)syncProperty.GetValue(gameView);

        private void ConfigureGameViewSync()
        {
            foreach (var window in Resources.FindObjectsOfTypeAll<UnityEditor.EditorWindow>())
            {
                if (window.GetType().FullName != "UnityEditor.GameView") continue;
                syncProperty = window.GetType().GetProperty("vSyncEnabled");
                if (syncProperty?.CanWrite != true || !syncProperty.CanRead) continue;
                gameView = window;
                previousGameSync = GameViewSync;
                syncProperty.SetValue(window, true);
                break;
            }
        }
#endif

        private void ReadDisplay()
        {
            float hz = (float)Screen.mainWindowDisplayInfo.refreshRate.value;
            if (!(hz > 0)) hz = (float)Screen.currentResolution.refreshRateRatio.value;
            if (!(hz > 0) || Mathf.Approximately(RefreshHz, hz)) return;
            RefreshHz = hz;
            stable = slow = retryDelay = 0;
#if UNITY_EDITOR
            if (!GameViewSync) Application.targetFrameRate = Mathf.RoundToInt(hz);
#endif
        }

        private void ApplyFiltering(int level)
        {
            Anisotropy = level;
            foreach (var map in originals.Keys)
                if (map && map.anisoLevel != level) map.anisoLevel = level;
            stable = slow = retryDelay = 0;
        }

        // VSync hides GPU headroom. Try 16x only after sustained full refresh,
        // then back off to the authored 8x and avoid oscillation near the limit.
        private void Adapt(float seconds)
        {
            if (raster || mode != Filtering.Auto || RefreshHz <= 0 || !Application.isFocused) return;
            retryDelay -= seconds;
            stable = Fps >= RefreshHz * .98f ? stable + seconds : 0;
            slow = Fps < RefreshHz * .92f ? slow + seconds : 0;
            if (Anisotropy == 8 && stable >= 3 && retryDelay <= 0) ApplyFiltering(16);
            else if (Anisotropy == 16 && slow >= 2)
            {
                ApplyFiltering(8);
                retryDelay = 30;
            }
        }

        private void Update()
        {
            elapsed += Time.unscaledDeltaTime;
            ++frames;
            if (elapsed < 1f) return;
            Fps = frames / elapsed;
            ReadDisplay();
            Adapt(elapsed);
            text = $"FPS {Fps:0} / {RefreshHz:0.#} Hz   {(lighting ? lighting.ModeName : "RT OFF")}";
            var rayMode = TwoRoomsRayMode.Current;
            if (rayMode)
            {
                string label = rayMode.Direct?.UsingHaze == true ? "Shadows + Fog" : "Shadows";
                text = $"FPS {Fps:0} / {RefreshHz:0.#} Hz   {(lighting ? lighting.ModeName : "GI OFF")}\n{label}  {rayMode.ShadowMode}";
            }
            elapsed = 0;
            frames = 0;
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            float scale = Mathf.Clamp(Screen.height / 540f, 1, 2);
            var plate = new Rect(Screen.width - 244 * scale, 10 * scale, 234 * scale, (TwoRoomsRayMode.Current ? 47 : 28) * scale);
            style ??= new GUIStyle { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            style.fontSize = Mathf.RoundToInt(Mathf.Min(14 * scale, 24));
            style.normal.textColor = Fps < (raster ? 59.5f : .95f * RefreshHz) ? new Color(1, .62f, .36f) : Color.white;
            // The plate, its frame of two pixels and the reading.
            Fill(plate, new Color(.02f, .025f, .035f, .76f), 0);
            Fill(plate, new Color(.42f, .48f, .62f, .92f), 2);
            style.Draw(plate, text, false, false, false, false);
        }

        private static void Fill(Rect plate, Color colour, float border) =>
            GUI.DrawTexture(plate, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0, colour, border, 0);
    }
}

