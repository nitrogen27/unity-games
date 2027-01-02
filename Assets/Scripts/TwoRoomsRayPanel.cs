using UnityEngine;

namespace HelloWorldRoom
{
    // Owned by the playing camera. No scene edits, material copies or saved preferences.
    internal sealed class TwoRoomsRayPanel
    {
        private readonly TwoRoomsFilm film;
        private readonly TwoRoomsLightScattering lights;
        private readonly TwoRoomsFrameRate display;
        private readonly SimpleFirstPersonController player;
        private readonly WolfPlayerInteractor interactor;
        private bool open, wasMoving, wasInteracting, wasVisible;
        internal bool IsOpen => open;
        internal int ReflectionRays { get; private set; } = 1;
        internal int Bounces { get; private set; } = 1;
        internal int ShadowRays { get; private set; } = 1;
        internal int Distance { get; private set; } = 40;
        internal static Rect Launcher => new Rect(14, 14, 208, 36);
        private CursorLockMode previousLock;
        private float reflections = 1, indirect = 1, softness = 1, roughness = 1;
        internal int Preset { get; private set; }
        internal int View { get; private set; }

        // Isolate the same terms used by the composite, including the window.
        internal Vector4 Settings => new Vector4(View == 2 ? 0 : reflections,
            View == 1 ? 0 : indirect, softness, roughness);

        internal TwoRoomsRayPanel(TwoRoomsFilm film, TwoRoomsLightScattering lights)
        {
            this.film = film;
            this.lights = lights;
            display = film.GetComponent<TwoRoomsFrameRate>();
            player = film.GetComponentInParent<SimpleFirstPersonController>();
            interactor = film.GetComponentInParent<WolfPlayerInteractor>();
        }

        internal void Toggle()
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

        internal void Close()
        {
            if (!open) return;
            open = false;
            if (player && wasMoving) player.enabled = true;
            if (interactor && wasInteracting) interactor.enabled = true;
            Cursor.lockState = previousLock;
            Cursor.visible = wasVisible;
        }

        private static readonly string[] Presets = { "Natural", "Cinematic", "Ultra RTX" };
        private static readonly string[] Views = { "Сцена", "Отражения", "Свет GI", "Тени" };
        private static readonly string[] Filters = { "Авто", "4×", "8×", "16×" };
        private static readonly TwoRoomsFrameRate.Filtering[] Modes =
            { TwoRoomsFrameRate.Filtering.Auto, TwoRoomsFrameRate.Filtering.X4,
              TwoRoomsFrameRate.Filtering.X8, TwoRoomsFrameRate.Filtering.X16 };

        internal void Apply(int index, ref int samples)
        {
            Preset = index;
            View = 0;
            (ReflectionRays, Bounces, ShadowRays) = index switch
            {
                1 => (2, 2, 1),
                2 => (4, 3, 2),
                _ => (1, 1, 1)
            };
            Distance = 40;
            (reflections, indirect, softness, roughness, samples) = index switch
            {
                1 => (1.8f, 1.4f, 1.45f, .8f, 2),
                2 => (3.4f, 2.1f, 1.85f, .55f, 4),
                _ => (1f, 1f, 1f, 1f, 1)
            };
            (film.exposure, film.glare, film.contrast, film.saturation, film.whiteBalance, lights.skyLevel) = index switch
            {
                1 => (2.15f, .1f, 1.14f, 1.12f, 5100f, .95f),
                2 => (2.3f, .085f, 1.1f, 1.25f, 5600f, 1.2f),
                _ => (2.2f, .06f, 1.05f, 1.2f, 5600f, .8f)
            };
            Debug.Log($"TwoRooms RTX {Presets[index]}: {ReflectionRays} reflection rays, {Bounces} bounces, {ShadowRays} shadow rays, {samples} GI samples.");
        }

        private const float Width = 374, Height = 643;
        private static readonly Color Ink = new Color32(13, 19, 26, 250);
        private static readonly Color Accent = new Color32(111, 235, 197, 255);
        private static readonly Color White = new Color32(232, 239, 247, 255);
        private static readonly Color Muted = new Color32(154, 174, 193, 255);
        private static readonly Color Track = new Color32(56, 73, 89, 255);
        private static readonly Color Tile = new Color32(33, 45, 59, 255);
        private GUIStyle label;

        internal void Draw(ref bool enabled, ref int samples, bool active)
        {
            if (!lights) return;
            label ??= new GUIStyle { clipping = TextClipping.Clip };
            if (!open)
            {
                bool free = Cursor.lockState != CursorLockMode.Locked;
                if (free || Time.timeSinceLevelLoad < 6)
                {
                    Fill(Launcher, free ? Accent : Ink);
                    Text(Launcher, "RTX   /   F2   или   Tab", free ? Ink : Accent, 16, true, TextAnchor.MiddleCenter);
                }
                return;
            }
            var matrix = GUI.matrix;
            float scale = Mathf.Min(Screen.width / (Width + 20), Screen.height / (Height + 20), 1.5f);
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
            GUI.BeginGroup(new Rect(10, 10, Width, Height));
            Fill(new Rect(0, 0, Width, Height), Ink);
            Fill(new Rect(0, 0, Width, 3), Accent);
            Text(new Rect(16, 9, 180, 32), "TWO ROOMS   /   RTX", White, 15, true);
            if (Button(208, 12, 72, active ? "R   ВКЛ" : "R   ВЫКЛ", active))
                enabled = !enabled;
            bool close = Button(286, 12, 72, "F2   ×", false);

            for (int i = 0; i < Presets.Length; i++)
                if (Button(16 + i * 116, 49, 110, Presets[i], Preset == i))
                {
                    Apply(i, ref samples);
                    enabled = true;
                }

            Section(85, "ТРАССИРОВКА", !SystemInfo.supportsInlineRayTracing ? "DXR недоступен" :
                !active ? "Нажмите R" : Preset < 0 ? "Вручную" : "DXR");
            reflections = Slider(106, "Отражения", reflections, 0, 5);
            indirect = Slider(130, "Непрямой свет", indirect, 0, 4);
            softness = Slider(154, "Мягкость теней", softness, .1f, 3);
            roughness = Slider(178, "Шероховатость", roughness, .2f, 1.5f);
            samples = (int)Slider(202, "Лучи GI / 2×2", samples, 1, 8, 1, "0");

            ReflectionRays = Count(226, "Отраж. / 2×2", ReflectionRays, 4);
            Bounces = Count(250, "Отскоки", Bounces, 4);
            ShadowRays = Count(274, "Тени / пиксель", ShadowRays, 4);
            Distance = (int)Slider(298, "Путь отражения", Distance, 2, 40, 1, "0 м");
            Text(new Rect(16, 323, 342, 19), "Больше лучей — меньше шума. Отскоки дают отражения в отражениях.", Muted, 10);
            GUI.BeginGroup(new Rect(0, 116, Width, Height - 116));
            Section(231, "КАМЕРА И НЕБО", "Оба режима");
            film.exposure = Slider(252, "Экспозиция", film.exposure, -4, 6, .05f, "0.00 EV");
            film.glare = Slider(276, "Свечение", film.glare, 0, .2f, .005f, "0.000");
            film.contrast = Slider(300, "Контраст", film.contrast, .8f, 1.5f, .01f, "0.00");
            film.saturation = Slider(324, "Насыщенность", film.saturation, .5f, 1.5f, .01f, "0.00");
            film.whiteBalance = Slider(348, "Баланс белого", film.whiteBalance, 2500, 8000, 50, "0 K");
            lights.skyLevel = Slider(372, "Свет неба", lights.skyLevel, 0, 2, .01f, "0.00");

            if (display && display.isActiveAndEnabled)
            {
                Section(401, $"АНИЗОТРОПИЯ   {display.Anisotropy}×", $"VSync   /   {display.RefreshHz:0.##} Гц");
                for (int i = 0; i < Filters.Length; i++)
                    if (Button(16 + i * 87, 427, 81, Filters[i], Modes[i] == display.Mode))
                        display.Mode = Modes[i];
            }
            Section(458, "ПРОСМОТР", "F2  /  Tab   Скрыть панель");
            for (int i = 0; i < Views.Length; i++)
                if (Button(16 + i * 87, 484, 81, Views[i], i == (enabled ? View : 0)))
                {
                    View = i;
                    if (i != 0) enabled = true;
                }
            GUI.EndGroup();
            GUI.EndGroup();
            GUI.matrix = matrix;
            if (close) Close();
        }

        private static void Fill(Rect area, Color color) =>
            GUI.DrawTexture(area, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0, color, 0, 0);

        private void Text(Rect area, string value, Color color, int size = 13, bool bold = false,
            TextAnchor align = TextAnchor.MiddleLeft)
        {
            label.fontSize = size;
            label.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            label.alignment = align;
            label.normal.textColor = color;
            GUI.Label(area, value, label);
        }

        private void Section(float y, string title, string note)
        {
            Text(new Rect(16, y, 170, 20), title, Accent, 11, true);
            Text(new Rect(186, y, 172, 20), note, Muted, 11, false, TextAnchor.MiddleRight);
        }

        private bool Button(float x, float y, float width, string text, bool selected)
        {
            Rect area = new Rect(x, y, width, 27);
            bool hover = area.Contains(Event.current.mousePosition);
            Fill(area, selected ? Accent : hover ? Track : Tile);
            Text(area, text, selected ? Ink : White, 12, selected, TextAnchor.MiddleCenter);
            return GUI.Button(area, GUIContent.none, GUIStyle.none);
        }

        private int Count(float y, string title, int value, int max) =>
            (int)Slider(y, title, value, 1, max, 1, "0");

        private float Slider(float y, string title, float value, float min, float max,
            float step = .05f, string format = "0.00×")
        {
            Rect area = new Rect(135, y, 156, 24);
            int id = GUIUtility.GetControlID(FocusType.Passive, area);
            var e = Event.current;
            bool hover = area.Contains(e.mousePosition);
            if (e.type == EventType.MouseDown && e.button == 0 && hover) GUIUtility.hotControl = id;
            if (GUIUtility.hotControl == id)
            {
                if (e.type == EventType.MouseDown || e.type == EventType.MouseDrag)
                {
                    float t = Mathf.InverseLerp(area.x + 5, area.xMax - 5, e.mousePosition.x);
                    value = Mathf.Clamp(Mathf.Round(Mathf.Lerp(min, max, t) / step) * step, min, max);
                    Preset = -1;
                    e.Use();
                }
                else if (e.type == EventType.MouseUp)
                {
                    GUIUtility.hotControl = 0;
                    e.Use();
                }
            }
            float w = (area.width - 10) * Mathf.InverseLerp(min, max, value);
            Text(new Rect(16, y, 119, 24), title, White);
            Fill(new Rect(area.x + 5, y + 10, area.width - 10, 4), Track);
            Fill(new Rect(area.x + 5, y + 10, w, 4), Accent);
            Fill(new Rect(area.x + w, y + 6, 10, 12), hover || GUIUtility.hotControl == id ? White : Accent);
            Text(new Rect(292, y, 66, 24), value.ToString(format), White, 12, true, TextAnchor.MiddleRight);
            return value;
        }
    }
}
