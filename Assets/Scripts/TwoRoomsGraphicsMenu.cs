using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace HelloWorldRoom
{
    // In-game graphics settings on G or F2: hardware ray tracing (Metal RT on this Mac),
    // presets and sliders. Every slider is relative to the authored look, so the defaults
    // leave lamps and grading as they are. Choices are kept in PlayerPrefs.
    [DisallowMultipleComponent]
    public sealed class TwoRoomsGraphicsMenu : MonoBehaviour
    {
        const string Key = "TwoRooms.Graphics.";
        const float Width = 390, Height = 534;
        // Softness 1: lamps up to 0.4 m across and a sun of 1.5 degrees. The default,
        // 0.35, gives the sun its real half degree.
        const float SoftLampRadius = .2f, SoftSunTangent = .0135f;

        static readonly float[] ShadowPresets = { 0f, .35f, 1f };
        static readonly float[] BouncePresets = { 0f, 1f, 2f };
        static readonly float[] HazePresets = { 0f, 1f, 2.5f };
        static readonly string[] RayNames = { "Вкл", "Выкл" };
        static readonly string[] ShadowNames = { "Резкие", "Мягкие", "Очень мягкие" };
        static readonly string[] LightingNames = { "Только прямой", "Обычное", "Яркое" };
        static readonly string[] HazeNames = { "Выкл", "Обычная", "Густая" };

        static readonly Color Ink = new Color32(13, 19, 26, 250);
        static readonly Color Accent = new Color32(111, 235, 197, 255);
        static readonly Color White = new Color32(232, 239, 247, 255);
        static readonly Color Muted = new Color32(154, 174, 193, 255);
        static readonly Color Track = new Color32(56, 73, 89, 255);
        static readonly Color Tile = new Color32(33, 45, 59, 255);

        TwoRoomsLightingMode lighting;
        SimpleFirstPersonController player;
        WolfPlayerInteractor interactor;
        GUIStyle label;
        CursorLockMode previousLock;
        bool open, raysLoaded, softReady, wasMoving, wasInteracting, wasVisible;

        float softness, haze, lamps, sun, exposure, contrast, saturation, glow;
        readonly Dictionary<Light, float> lampPower = new(), skyPower = new();
        Volume grade;
        ColorAdjustments colors;
        Bloom bloom;
        float baseExposure, baseContrast, baseSaturation, baseBloom;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Attach()
        {
            var lighting = FindAnyObjectByType<TwoRoomsLightingMode>();
            if (lighting) lighting.gameObject.AddComponent<TwoRoomsGraphicsMenu>();
        }

        void Awake() => useGUILayout = false;

        void Start()
        {
            lighting = GetComponent<TwoRoomsLightingMode>();
            player = GetComponentInParent<SimpleFirstPersonController>();
            interactor = GetComponentInParent<WolfPlayerInteractor>();
            foreach (var fixture in FindObjectsByType<TwoRoomsLuminaire>())
                if (fixture.TryGetComponent(out Light lamp)) lampPower[lamp] = lamp.intensity;
            if (RenderSettings.sun) skyPower[RenderSettings.sun] = RenderSettings.sun.intensity;
            if (lighting.WindowLight) skyPower[lighting.WindowLight] = lighting.WindowLight.intensity;
            CreateGrade();
            Load();
        }

        // The defaults come from the preset numbers an earlier version of the menu saved.
        void Load()
        {
            softness = Saved("Softness", ShadowPresets[Preset("Shadows", 1)], 0, 1);
            float bounce = Saved("Bounce", BouncePresets[Preset("Lighting", 1)], 0, 4);
            haze = Saved("HazeDensity", HazePresets[Preset("Haze", 1)], 0, 4);
            lamps = Saved("Lamps", 1, 0, 2);
            sun = Saved("Sun", 1, 0, 3);
            exposure = Saved("Exposure", 0, -2, 2);
            contrast = Saved("Contrast", 0, -40, 40);
            saturation = Saved("Saturation", 0, -40, 40);
            glow = Saved("Glow", 1, 0, 4);
            SetBounce(bounce);
            Apply();
        }

        static float Saved(string name, float fallback, float min, float max) =>
            Mathf.Clamp(PlayerPrefs.GetFloat(Key + name, fallback), min, max);

        static int Preset(string name, int fallback) => Mathf.Clamp(PlayerPrefs.GetInt(Key + name, fallback), 0, 2);

        static void Keep(string name, float value) => PlayerPrefs.SetFloat(Key + name, value);

        void Update()
        {
            // The ray mode builds its geometry a frame after the scene starts.
            if (!raysLoaded && TwoRoomsRayMode.Current) LoadRays();
            if (Input.GetKeyDown(KeyCode.G) || Input.GetKeyDown(KeyCode.F2)) Toggle();
        }

        void OnDisable()
        {
            Close();
            TwoRoomsAtmosphere.Density = 1;
            foreach (var pair in lampPower) if (pair.Key) pair.Key.intensity = pair.Value;
            foreach (var pair in skyPower) if (pair.Key) pair.Key.intensity = pair.Value;
        }

        void OnDestroy()
        {
            if (grade) Destroy(grade.gameObject);
            if (colors) { Destroy(colors); Destroy(bloom); }
        }

        void LoadRays()
        {
            raysLoaded = true;
            softReady = TwoRoomsRayMode.Current.Direct != null && TwoRoomsDirectShadows.SoftSupported;
            if (PlayerPrefs.GetInt(Key + "Rays", 1) == 0) SetRays(false);
            Apply();
        }

        void SetRays(bool on)
        {
            var rays = TwoRoomsRayMode.Current;
            if (rays) rays.SetHardware(on);
            if (lighting.BounceOnMetal != on) lighting.SetMetal(on);
        }

        // The setters only apply; clicks in the menu are what gets remembered.
        void SetShadows(int index)
        {
            softness = ShadowPresets[index];
            Apply();
        }

        void SetLighting(int index) => SetBounce(BouncePresets[index]);

        void SetHaze(int index)
        {
            haze = HazePresets[index];
            Apply();
        }

        float Bounce => lighting.LocalBounceEnabled ? lighting.BounceScale : 0;

        void SetBounce(float value)
        {
            lighting.LocalBounceEnabled = value > 0;
            if (value > 0) lighting.BounceScale = value;
        }

        // Everything except the bounce, which the B key also switches.
        void Apply()
        {
            var direct = TwoRoomsRayMode.Current ? TwoRoomsRayMode.Current.Direct : null;
            if (direct != null)
            {
                direct.LampRadius = SoftLampRadius * softness;
                direct.SunTangent = SoftSunTangent * softness;
            }
            TwoRoomsAtmosphere.Density = haze;
            foreach (var pair in lampPower) if (pair.Key) pair.Key.intensity = pair.Value * lamps;
            foreach (var pair in skyPower) if (pair.Key) pair.Key.intensity = pair.Value * sun;
            // Override a value only when its slider has moved.
            Grade(colors.postExposure, baseExposure + exposure, exposure != 0);
            Grade(colors.contrast, baseContrast + contrast, contrast != 0);
            Grade(colors.saturation, baseSaturation + saturation, saturation != 0);
            Grade(bloom.intensity, baseBloom * glow, glow != 1);
        }

        static void Grade(VolumeParameter<float> parameter, float value, bool changed)
        {
            parameter.value = value;
            parameter.overrideState = changed;
        }

        // A volume above the scene's own one, so that no asset is edited.
        void CreateGrade()
        {
            int layer = gameObject.layer;
            foreach (var volume in FindObjectsByType<Volume>())
            {
                if (!volume.isGlobal || !volume.sharedProfile ||
                    !volume.sharedProfile.TryGet(out ColorAdjustments authored)) continue;
                layer = volume.gameObject.layer;
                if (authored.postExposure.overrideState) baseExposure = authored.postExposure.value;
                if (authored.contrast.overrideState) baseContrast = authored.contrast.value;
                if (authored.saturation.overrideState) baseSaturation = authored.saturation.value;
                if (volume.sharedProfile.TryGet(out Bloom glowing)) baseBloom = glowing.intensity.value;
            }
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            colors = profile.Add<ColorAdjustments>();
            bloom = profile.Add<Bloom>();
            grade = new GameObject("Graphics menu grading") { layer = layer }.AddComponent<Volume>();
            grade.isGlobal = true;
            grade.priority = 1000;
            grade.sharedProfile = profile;
        }

        void Defaults()
        {
            foreach (var name in new[] { "Rays", "Shadows", "Lighting", "Haze", "Softness", "Bounce",
                         "HazeDensity", "Lamps", "Sun", "Exposure", "Contrast", "Saturation", "Glow" })
                PlayerPrefs.DeleteKey(Key + name);
            PlayerPrefs.Save();
            SetRays(true);
            Load();
        }

        void Toggle()
        {
            if (open) { Close(); return; }
            open = true;
            previousLock = Cursor.lockState;
            wasVisible = Cursor.visible;
            wasMoving = player && player.enabled;
            wasInteracting = interactor && interactor.enabled;
            if (wasMoving) player.enabled = false;
            if (wasInteracting) interactor.enabled = false;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        void Close()
        {
            if (!open) return;
            open = false;
            PlayerPrefs.Save();
            if (player && wasMoving) player.enabled = true;
            if (interactor && wasInteracting) interactor.enabled = true;
            Cursor.lockState = previousLock;
            Cursor.visible = wasVisible;
        }

        void OnGUI()
        {
            if (!open) return;
            var rays = TwoRoomsRayMode.Current;
            // The R, T, B and M keys change the same things, so read the live state.
            int rayState = !rays ? -1 : rays.Hardware && lighting.BounceOnMetal ? 0 :
                !rays.Rays && !lighting.BounceOnMetal ? 1 : -1;
            bool traced = rays && rays.Hardware && rays.Direct != null;

            label ??= new GUIStyle { clipping = TextClipping.Clip };
            var matrix = GUI.matrix;
            float scale = Mathf.Min(Screen.width / (Width + 20), Screen.height / (Height + 20), 2f);
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
            GUI.BeginGroup(new Rect(10, 10, Width, Height));
            Fill(new Rect(0, 0, Width, Height), Ink);
            Fill(new Rect(0, 0, Width, 3), Accent);
            Text(new Rect(16, 9, 180, 30), "ГРАФИКА", White, 15, true);
            bool close = Button(new Rect(302, 11, 72, 26), "G   ×", false);

            float y = 42;
            Section(ref y, "ТРАССИРОВКА ЛУЧЕЙ", "Metal RT (не NVIDIA RTX)");
            int click = Row(ref y, RayNames, rayState, rays);
            if (click >= 0) { SetRays(click == 0); PlayerPrefs.SetInt(Key + "Rays", click == 0 ? 1 : 0); Apply(); }

            Section(ref y, "ТЕНИ", !traced ? "мягкость — только с лучами" :
                softReady ? "края теней" : "мягкие — после перезапуска Unity");
            click = Row(ref y, ShadowNames, traced ? Match(ShadowPresets, softness) : -1, traced);
            if (click >= 0) { SetShadows(click); Keep("Softness", softness); }
            if (Slider(ref y, "Мягкость", ref softness, 0, 1, .05f, $"{softness * 100:0}%", traced)) { Keep("Softness", softness); Apply(); }

            Section(ref y, "ОСВЕЩЕНИЕ", "");
            click = Row(ref y, LightingNames, Match(BouncePresets, Bounce), true);
            if (click >= 0) { SetLighting(click); Keep("Bounce", Bounce); }
            float bounce = Bounce;
            if (Slider(ref y, "Отражённый свет", ref bounce, 0, 4, .1f, $"{bounce:0.0}×", true)) { SetBounce(bounce); Keep("Bounce", bounce); }
            if (Slider(ref y, "Лампы", ref lamps, 0, 2, .05f, $"{lamps:0.00}×", true)) { Keep("Lamps", lamps); Apply(); }
            if (Slider(ref y, "Солнце и окно", ref sun, 0, 3, .05f, $"{sun:0.00}×", true)) { Keep("Sun", sun); Apply(); }

            Section(ref y, "ДЫМКА", "лучи света в воздухе");
            click = Row(ref y, HazeNames, Match(HazePresets, haze), true);
            if (click >= 0) { SetHaze(click); Keep("HazeDensity", haze); }
            if (Slider(ref y, "Плотность", ref haze, 0, 4, .1f, $"{haze:0.0}×", true)) { Keep("HazeDensity", haze); Apply(); }

            Section(ref y, "КАРТИНКА", "");
            if (Slider(ref y, "Экспозиция", ref exposure, -2, 2, .1f, $"{exposure:+0.0;-0.0;0} EV", true)) { Keep("Exposure", exposure); Apply(); }
            if (Slider(ref y, "Контраст", ref contrast, -40, 40, 1, $"{contrast:+0;-0;0}", true)) { Keep("Contrast", contrast); Apply(); }
            if (Slider(ref y, "Насыщенность", ref saturation, -40, 40, 1, $"{saturation:+0;-0;0}", true)) { Keep("Saturation", saturation); Apply(); }
            if (Slider(ref y, "Свечение", ref glow, 0, 4, .1f, $"{glow:0.0}×", true)) { Keep("Glow", glow); Apply(); }

            y += 8;
            if (Button(new Rect(16, y, 110, 26), "Сбросить", false)) Defaults();
            Text(new Rect(136, y, 238, 26), "G или F2 — закрыть", Muted, 11, false, TextAnchor.MiddleRight);
            GUI.EndGroup();
            GUI.matrix = matrix;
            if (close) Close();
        }

        static int Match(float[] values, float value)
        {
            for (int i = 0; i < values.Length; i++)
                if (Mathf.Abs(values[i] - value) < .001f) return i;
            return -1;
        }

        void Section(ref float y, string title, string note)
        {
            Text(new Rect(16, y, 160, 20), title, Accent, 11, true);
            Text(new Rect(160, y, 214, 20), note, Muted, 11, false, TextAnchor.MiddleRight);
            y += 21;
        }

        // A row of equal buttons. Returns the clicked one, or -1.
        int Row(ref float y, string[] names, int selected, bool active)
        {
            int clicked = -1;
            float width = (Width - 32 - 6 * (names.Length - 1)) / names.Length;
            for (int i = 0; i < names.Length; i++)
                if (Button(new Rect(16 + i * (width + 6), y, width, 26), names[i], i == selected, active))
                    clicked = i;
            y += 31;
            return clicked;
        }

        bool Button(Rect area, string text, bool selected, bool active = true)
        {
            bool hover = active && area.Contains(Event.current.mousePosition);
            Fill(area, selected ? Accent : hover ? Track : Tile);
            Text(area, text, selected ? Ink : active ? White : Muted, 12, selected, TextAnchor.MiddleCenter);
            return active && GUI.Button(area, GUIContent.none, GUIStyle.none);
        }

        // True while the pointer changes the value.
        bool Slider(ref float y, string title, ref float value, float min, float max, float step, string shown, bool active)
        {
            var area = new Rect(140, y, 166, 22);
            int id = GUIUtility.GetControlID(FocusType.Passive, area);
            var e = Event.current;
            bool hover = active && area.Contains(e.mousePosition), changed = false;
            if (e.type == EventType.MouseDown && e.button == 0 && hover) GUIUtility.hotControl = id;
            if (GUIUtility.hotControl == id)
            {
                if (e.type == EventType.MouseDown || e.type == EventType.MouseDrag)
                {
                    float t = Mathf.InverseLerp(area.x + 5, area.xMax - 5, e.mousePosition.x);
                    float next = Mathf.Clamp(Mathf.Round(Mathf.Lerp(min, max, t) / step) * step, min, max);
                    changed = !Mathf.Approximately(next, value);
                    value = next;
                    e.Use();
                }
                else if (e.type == EventType.MouseUp)
                {
                    GUIUtility.hotControl = 0;
                    e.Use();
                }
            }
            float w = (area.width - 10) * Mathf.InverseLerp(min, max, value);
            Text(new Rect(16, y, 124, 22), title, active ? White : Muted, 12, false);
            Fill(new Rect(area.x + 5, y + 9, area.width - 10, 4), Track);
            Fill(new Rect(area.x + 5, y + 9, w, 4), active ? Accent : Muted);
            Fill(new Rect(area.x + w, y + 5, 10, 12), !active ? Muted : hover || GUIUtility.hotControl == id ? White : Accent);
            Text(new Rect(308, y, 66, 22), shown, active ? White : Muted, 12, true, TextAnchor.MiddleRight);
            y += 24;
            return changed;
        }

        void Text(Rect area, string value, Color color, int size, bool bold,
            TextAnchor align = TextAnchor.MiddleLeft)
        {
            label.fontSize = size;
            label.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            label.alignment = align;
            label.normal.textColor = color;
            GUI.Label(area, value, label);
        }

        static void Fill(Rect area, Color color) =>
            GUI.DrawTexture(area, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0, color, 0, 0);
    }
}
