using UnityEngine;
using UnityEngine.Rendering;

namespace HelloWorldRoom
{
    // Owned by the TwoRooms encounter. The view model is drawn only for the player,
    // with the same opaque material as the guards and no collider or shadow caster.
    [System.Serializable]
    internal sealed class BastionPistol
    {
        [System.Serializable]
        private sealed class Prop
        {
            public Collider body;
            public bool cot;
            public int hits;
            public Transform cargo;
        }

        [SerializeField] private Mesh receiver, slide, flare;
        [SerializeField] private Material finish, flash;
        [SerializeField] private AudioClip shot, impact, crash;
        [SerializeField] private Prop[] props;
        [SerializeField] private BastionFragments fragments;
        private AudioSource sound;
        private Camera view;
        private float fired = -1, stride, sway;
        private bool wasLocked, struck, enemy;
        private Vector3 previousPosition;
        private Transform falling;
        private float velocity;

        public void Equip(Camera camera)
        {
            view = camera;
            previousPosition = camera.transform.position;
            sound = camera.gameObject.AddComponent<AudioSource>();
            sound.playOnAwake = false;
            sound.spatialBlend = 0;
        }

        public bool WantsShot(bool playing)
        {
            bool locked = playing && Cursor.lockState == CursorLockMode.Locked;
            bool press = locked && wasLocked && Input.GetMouseButtonDown(0);
            wasLocked = locked;
            return press && Time.time - fired >= .19f;
        }

        public void Fire(BastionEncounter.Pickup[] pickups)
        {
            fired = Time.time;
            sound.PlayOneShot(shot, .54f);
            struck = enemy = false;
            Transform t = view.transform;
            // Do not use the jittered projection of the temporal AA camera.
            Ray ray = new Ray(t.position, t.forward);
            bool blocked = Physics.Raycast(ray, out RaycastHit hit, 60f, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore);
            float nearest = blocked ? hit.distance : 60f;

            // Pickups have no physics colliders. Test their rotating local bounds
            // only up to the nearest solid hit, so they never obstruct walking or E.
            Transform picked = null;
            bool medicine = false;
            foreach (var item in pickups)
            {
                Transform model = item.model;
                if (!model || !model.gameObject.activeInHierarchy) continue;
                var local = new Ray(model.InverseTransformPoint(ray.origin), model.InverseTransformDirection(ray.direction));
                if (!model.GetComponent<MeshFilter>().sharedMesh.bounds.IntersectRay(local, out float distance)
                    || distance >= nearest) continue;
                nearest = distance;
                picked = model;
                medicine = item.kind == BastionEncounter.Supply.Medkit;
            }
            if (picked)
            {
                struck = true;
                fragments.Shatter(picked, medicine ? BastionFragments.Kind.Kit : BastionFragments.Kind.Tin, ray.direction);
                picked.gameObject.SetActive(false);
                sound.PlayOneShot(crash, .24f);
                return;
            }
            if (!blocked) return;

            if (hit.collider.TryGetComponent(out BastionGuard guard))
            {
                struck = enemy = true;
                guard.TakeHit();
                fragments.Chips(hit.point, hit.normal, BastionFragments.Kind.Metal);
                return;
            }
            foreach (var prop in props)
            {
                if (prop.body != hit.collider) continue;
                struck = true;
                var kind = prop.cot ? BastionFragments.Kind.Bed : BastionFragments.Kind.Wood;
                if (--prop.hits > 0)
                {
                    fragments.Chips(hit.point, hit.normal, kind);
                    sound.PlayOneShot(impact, .23f);
                }
                else
                {
                    fragments.Shatter(prop.body.transform, kind, ray.direction);
                    prop.body.gameObject.SetActive(false);
                    if (prop.cargo && prop.cargo.gameObject.activeSelf)
                    {
                        falling = prop.cargo;
                        velocity = 0;
                    }
                    sound.PlayOneShot(crash, .46f);
                }
                return;
            }
            // The architecture and both sliding doors are solid and indestructible.
            fragments.Chips(hit.point, hit.normal, BastionFragments.Kind.Metal);
            sound.PlayOneShot(impact, .24f);
        }

        public void Draw()
        {
            float dt = Time.deltaTime;
            if (falling)
            {
                var point = falling.position;
                velocity += 15.26f * dt;
                point.y = Mathf.Max(0, point.y - velocity * dt);
                falling.position = point;
                if (point.y <= 0 || !falling.gameObject.activeSelf) falling = null;
            }

            var render = new RenderParams(finish)
            {
                camera = view, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true
            };
            fragments.Tick(render, dt);
            Transform t = view.transform;
            var move = t.position - previousPosition;
            previousPosition = t.position;
            move.y = 0;
            float travel = Mathf.Min(move.magnitude, 13 * dt);
            stride += travel * 2.8f;
            sway = Mathf.MoveTowards(sway, Mathf.Clamp01(travel / Mathf.Max(.001f, 6 * dt)), dt * 8);
            float age = Time.time - fired;
            float kick = 1 - Mathf.SmoothStep(0, 1, Mathf.Clamp01(age / .17f));
            var pos = new Vector3(.133f + sway * .008f * Mathf.Sin(stride),
                -.160f + sway * .006f * Mathf.Sin(2 * stride) + .014f * kick, .374f - .033f * kick);
            // Keep the near model inside the controller radius even against a door.
            var pose = Matrix4x4.TRS(t.position, t.rotation, Vector3.one * .39f)
                * Matrix4x4.TRS(pos, Quaternion.Euler(-7 - 12 * kick, -12, -4 - 3 * kick), Vector3.one);
            Graphics.RenderMesh(render, receiver, 0, pose);
            Graphics.RenderMesh(render, slide, 0, pose * Matrix4x4.Translate(Vector3.back * (.033f * Mathf.Clamp01(1 - age / .09f))));
            if (age < .055f)
            {
                render.material = flash;
                var burst = Matrix4x4.TRS(new Vector3(0, .032f, .169f),
                    Quaternion.Euler(0, 0, fired * 137f), Vector3.one * (1 - 10 * age));
                Graphics.RenderMesh(render, flare, 0, pose * burst);
            }
        }

        public void Reticle(float x, float y)
        {
            if (Cursor.lockState != CursorLockMode.Locked) return;
            float age = Time.time - fired;
            float gap = 4 + 5 * Mathf.Clamp01(1 - age / .15f);
            Color ink = age < .15f && struck ? (enemy ? new Color(1, .32f, .21f) : new Color(1, .75f, .28f)) : Color.white;
            for (int i = 0; i < 2; i++)
            {
                float g = i == 0 ? gap : -gap - 5;
                void Line(Rect r)
                {
                    GUI.DrawTexture(new Rect(r.x-1, r.y-1, r.width+2, r.height+2), Texture2D.whiteTexture,
                        ScaleMode.StretchToFill, true, 0, new Color(0, 0, 0, .68f), 0, 0);
                    GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0, ink, 0, 0);
                }
                Line(new Rect(x+g, y-.75f, 5, 1.5f));
                Line(new Rect(x-.75f, y+g, 1.5f, 5));
            }
        }
    }
}
