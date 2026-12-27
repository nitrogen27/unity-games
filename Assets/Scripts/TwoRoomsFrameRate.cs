using UnityEngine;

namespace HelloWorldRoom
{
    // Frames per second in the upper right corner, in the look of WolfHud, and
    // the highest frame rate of the scene.
    [DisallowMultipleComponent]
    public sealed class TwoRoomsFrameRate : MonoBehaviour
    {
        [SerializeField, Min(30), Tooltip("Highest frame rate. At exactly 60 a single late frame would pull the reading below it")]
        private int limit = 120;

        private const float Interval = .25f;
        private const int Low = 60;

        private GUIStyle style;
        private string text = "FPS --";
        private float elapsed;
        private int frames, rate = Low, limitBefore;

        private void Awake() => useGUILayout = false;

        private void OnEnable()
        {
            limitBefore = Application.targetFrameRate;
            Application.targetFrameRate = limit;
        }

        private void OnDisable() => Application.targetFrameRate = limitBefore;

        private void Update()
        {
            elapsed += Time.unscaledDeltaTime;
            ++frames;
            if (elapsed < Interval) return;
            rate = Mathf.RoundToInt(frames / elapsed);
            text = "FPS " + rate;
            elapsed = 0;
            frames = 0;
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            float scale = Mathf.Clamp(Screen.height / 540f, 1, 2);
            var plate = new Rect(Screen.width - 106 * scale, 10 * scale, 96 * scale, 28 * scale);
            style ??= new GUIStyle { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            style.fontSize = Mathf.RoundToInt(Mathf.Min(14 * scale, 24));
            style.normal.textColor = rate < Low ? new Color(1, .62f, .36f) : Color.white;
            // The plate, its frame of two pixels and the reading.
            Fill(plate, new Color(.02f, .025f, .035f, .76f), 0);
            Fill(plate, new Color(.42f, .48f, .62f, .92f), 2);
            style.Draw(plate, text, false, false, false, false);
        }

        private static void Fill(Rect plate, Color colour, float border) =>
            GUI.DrawTexture(plate, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0, colour, border, 0);
    }
}
