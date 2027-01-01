using UnityEngine;

namespace HelloWorldRoom
{
    // One instance in TwoRooms. All state belongs to this play session.
    public sealed class BastionEncounter : MonoBehaviour
    {
        public enum Supply { Medkit, Ammo }

        [System.Serializable]
        public struct Pickup
        {
            public Transform model;
            public Supply kind;
        }

        [SerializeField] private Pickup[] pickups;
        [SerializeField] private BastionPistol pistol;
        // Off: wounds stop at 1 health and nobody has to start again.
        [SerializeField] private bool lethal = true;
        private SimpleFirstPersonController player;
        private BastionGuard[] guards;
        private BastionSquad squad;
        private Vector3 home;
        private Quaternion homeTurn;
        private float riseAt;
        private float hurtUntil, messageUntil;
        private string message;
        private GUIStyle digits, note;
        private string healthText, ammoText;

        public int Health { get; private set; } = 100;
        public int Ammo { get; private set; } = 48;

        private void Start()
        {
            var view = Camera.main;
            player = view.GetComponentInParent<SimpleFirstPersonController>();
            pistol.Equip(view, transform);
            guards = GetComponentsInChildren<BastionGuard>();
            var navigation = new BastionNavigation(System.Array.ConvertAll(guards, g => g.transform.position));
            squad = new BastionSquad(guards, navigation);
            foreach (var guard in guards) guard.Join(squad, navigation);
            home = player.transform.position;
            homeTurn = player.transform.rotation;
            healthText = Health.ToString();
            ammoText = Ammo.ToString();
            useGUILayout = false;
        }

        private void OnDestroy() => pistol?.Release();

        private void LateUpdate()
        {
            if (riseAt > 0)
            {
                // Puts the flames out as well.
                pistol.Draw();
                squad.HoldDoors();
                if (Time.time >= riseAt) Rise();
                return;
            }
            // The existing graphics panel disables the controller while open.
            bool playing = player && player.isActiveAndEnabled;
            if (pistol.WantsShot(playing)) Shoot();
            pistol.Draw();
            if (!playing) return;
            Vector3 feet = player.transform.position;
            squad.Tick();
            foreach (var guard in guards)
            {
                if (!guard.isActiveAndEnabled || !guard.Tick(feet, Time.deltaTime, pistol)) continue;
                // A round from across the hall grazes, one from arm's length does not.
                float near = Vector3.Distance(guard.transform.position, feet);
                float damage = Mathf.Lerp(18, 5, Mathf.InverseLerp(2.5f, 9, near)) * Random.Range(.8f, 1.2f);
                Health = Mathf.Max(lethal ? 0 : 1, Health - Mathf.RoundToInt(damage));
                healthText = Health.ToString();
                hurtUntil = Time.time + .25f;
                if (Health > 0) continue;
                Fall();
                return;
            }

            foreach (var item in pickups)
            {
                var model = item.model;
                if (!model || !model.gameObject.activeSelf) continue;
                model.Rotate(0, 78.5f * Time.deltaTime, 0);
                Vector3 reach = model.position - feet;
                if (Mathf.Abs(reach.y) > 1.5f || reach.x * reach.x + reach.z * reach.z >= 1.5f * 1.5f) continue;
                if (Physics.Linecast(feet + Vector3.up * 1.34f, model.position + Vector3.up * .32f,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) continue;

                if (item.kind == Supply.Medkit)
                {
                    if (Health == 100) continue;
                    int gain = Mathf.Min(38, 100 - Health);
                    Health += gain;
                    healthText = Health.ToString();
                    message = $"Здоровье  +{gain}";
                }
                else
                {
                    Ammo += 12;
                    ammoText = Ammo.ToString();
                    message = "Патроны  +12";
                }
                model.gameObject.SetActive(false);
                messageUntil = Time.time + 1.6f;
            }
        }

        private void Fall()
        {
            riseAt = Time.time + 3;
            player.enabled = false;
        }

        // Up again where play began; the sentries go back to their rounds.
        private void Rise()
        {
            riseAt = 0;
            var capsule = player.GetComponent<CharacterController>();
            capsule.enabled = false;
            player.transform.SetPositionAndRotation(home, homeTurn);
            capsule.enabled = true;
            Physics.SyncTransforms();
            player.enabled = true;
            Health = 100;
            Ammo = Mathf.Max(Ammo, 24);
            healthText = Health.ToString();
            ammoText = Ammo.ToString();
            squad.Reset();
            foreach (var guard in guards) guard.StartOver();
        }

        private void Shoot()
        {
            if (Ammo <= 0)
            {
                message = "Нет патронов";
                messageUntil = Time.time + 1;
                return;
            }
            --Ammo;
            ammoText = Ammo.ToString();
            pistol.Fire(pickups, guards);
        }

        private static void Fill(float x, float y, float w, float h, Color color)
        {
            GUI.DrawTexture(new Rect(x, y, w, h), Texture2D.whiteTexture,
                ScaleMode.StretchToFill, true, 0, color, 0, 0);
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint || !player) return;
            if (riseAt > 0)
            {
                Fill(0, 0, Screen.width, Screen.height, new Color(.16f, .01f, 0, .72f));
                GUI.Label(new Rect(0, Screen.height * .5f - 40, Screen.width, 80), "Вы убиты",
                    new GUIStyle(GUI.skin.label)
                    {
                        fontStyle = FontStyle.Bold, fontSize = 42, alignment = TextAnchor.MiddleCenter,
                        normal = { textColor = new Color(1f, .9f, .82f) }
                    });
                return;
            }
            if (!player.enabled) return;
            digits ??= new GUIStyle(GUI.skin.label)
            {
                fontStyle = FontStyle.Bold, fontSize = 21, alignment = TextAnchor.MiddleLeft,
                normal = { textColor = new Color(1f, .96f, .85f) }
            };
            note ??= new GUIStyle(digits) { fontSize = 16, alignment = TextAnchor.MiddleCenter };

            Matrix4x4 saved = GUI.matrix;
            float scale = Mathf.Clamp(Screen.height / 840f, .8f, 2.5f);
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
            pistol.Reticle(Screen.width / (2 * scale), Screen.height / (2 * scale));
            float y = Screen.height / scale - 61;
            var red = new Color(1f, .32f, .24f);
            var gold = new Color(.96f, .74f, .4f);
            var black = new Color(.02f, .025f, .03f, .77f);
            Fill(18, y, 184, 42, Time.time < hurtUntil ? new Color(.52f, .05f, .02f, .92f) : black);
            Fill(32, y + 18, 18, 6, red);
            Fill(38, y + 12, 6, 18, red);
            GUI.Label(new Rect(57, y, 51, 42), healthText, digits);
            Fill(112, y + 10, 1, 22, new Color(1, 1, 1, .25f));
            for (int x = 128; x <= 142; x += 7)
            {
                Fill(x + 1, y + 12, 3, 5, gold);
                Fill(x, y + 17, 5, 10, gold);
                Fill(x, y + 28, 5, 2, gold);
            }
            GUI.Label(new Rect(155, y, 46, 42), ammoText, digits);
            if (Time.time < messageUntil)
            {
                Fill(18, y - 37, 184, 32, black);
                GUI.Label(new Rect(18, y - 37, 184, 32), message, note);
            }
            GUI.matrix = saved;
        }
    }
}
