using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace HelloWorldRoom
{
    // Owned by the TwoRooms encounter. The view model is drawn only for the player,
    // with its own baked skin on the guards' shader, no collider and no shadow caster.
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
        [SerializeField] private Material skin;    // the hand and the sidearm
        [SerializeField] private Material gore, liquid, haze;    // blood marks, drops and mist
        [SerializeField] private AudioClip shot, impact, crash;
        [SerializeField] private Prop[] props;
        [SerializeField] private BastionFragments fragments;
        private BastionBlood blood;
        private MaterialPropertyBlock unhurt;
        private AudioSource sound;
        private Camera view;
        private float fired = -1, stride, sway;
        private bool wasLocked, struck, enemy;
        private Vector3 previousPosition;
        private Transform falling;
        private float velocity;
        // The flame at a muzzle is a real source for the frames it burns. Unity's
        // deferred pass lights and shadows it, TwoRoomsDeferred.shader knows it by
        // this range.
        private const float FlameRange = 8, FlameStrength = 3;
        private readonly List<Light> flames = new List<Light>();
        private Transform owner;
        private int burning;

        public void Equip(Camera camera, Transform encounter)
        {
            view = camera;
            owner = encounter;
            blood = new BastionBlood(gore, liquid, haze);
            // The sentries' shader takes wounds from a property block. Where no
            // block sets them there must be none, the player's own hand included.
            var none = new Vector4[4];
            Shader.SetGlobalVectorArray("_Wounds", none);
            Shader.SetGlobalVectorArray("_Opened", none);
            unhurt = new MaterialPropertyBlock();
            unhurt.SetVectorArray("_Wounds", none);
            unhurt.SetVectorArray("_Opened", none);
            previousPosition = camera.transform.position;
            sound = camera.gameObject.AddComponent<AudioSource>();
            sound.playOnAwake = false;
            sound.spatialBlend = 0;
        }

        public void Release()
        {
            blood?.Release();
            if (sound) Object.Destroy(sound);
        }

        public bool WantsShot(bool playing)
        {
            bool locked = playing && Cursor.lockState == CursorLockMode.Locked;
            bool press = locked && wasLocked && Input.GetMouseButtonDown(0);
            wasLocked = locked;
            return press && Time.time - fired >= .19f;
        }

        public void Report(AudioSource source) => source.PlayOneShot(shot, .38f);

        public void Drip(Vector3 origin) => blood.Drip(origin);

        public void Bleed(Vector3 body, float ground) => blood.Pool(body, ground);

        // Where a sentry's round ends up when it does not end in the player.
        public void Strike(RaycastHit hit)
        {
            var kind = BastionFragments.Kind.Metal;
            foreach (var prop in props)
                if (prop.body == hit.collider) kind = prop.cot ? BastionFragments.Kind.Bed : BastionFragments.Kind.Wood;
            fragments.Chips(hit.point, hit.normal, kind);
            AudioSource.PlayClipAtPoint(impact, hit.point, .22f);
        }

        public void Muzzle(Vector3 origin, Quaternion rotation)
        {
            var render = new RenderParams(flash) { camera = view, shadowCastingMode = ShadowCastingMode.Off };
            Graphics.RenderMesh(render, flare, 0, Matrix4x4.TRS(origin, rotation, Vector3.one * 1.38f));
            Burn(origin, 1);
        }

        // One light for each flame of this frame, Draw puts them all out first.
        private void Burn(Vector3 origin, float strength)
        {
            if (burning == flames.Count)
            {
                var made = new GameObject("Muzzle flash (runtime)").AddComponent<Light>();
                made.transform.SetParent(owner, false);
                made.type = LightType.Point;
                made.color = new Color(1, .64f, .32f);
                made.range = FlameRange;
                made.shadows = LightShadows.Soft;
                made.shadowBias = .014f;
                made.shadowNormalBias = .14f;
                made.shadowNearPlane = .1f;
                made.shadowCustomResolution = 512;
                flames.Add(made);
            }
            var flame = flames[burning++];
            flame.transform.position = origin;
            flame.intensity = FlameStrength * strength;
            flame.enabled = true;
        }

        public void Fire(BastionEncounter.Pickup[] pickups, BastionGuard[] guards)
        {
            fired = Time.time;
            sound.PlayOneShot(shot, .54f);
            struck = enemy = false;
            Transform t = view.transform;
            // Do not use the jittered projection of the temporal AA camera.
            Ray ray = new Ray(t.position, t.forward);
            // Compare all solid geometry, supplies and posed body parts along
            // the same ray. A movement capsule is not a bullet target.
            RaycastHit hit = default;
            float nearest = 60f;
            foreach (var solid in Physics.RaycastAll(ray, nearest, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                if (solid.distance >= nearest || solid.collider.TryGetComponent<BastionGuard>(out _)) continue;
                hit = solid;
                nearest = solid.distance;
            }
            BastionGuard victim = null;
            BastionGuard.Part part = null;
            foreach (var guard in guards)
            {
                if (!guard.isActiveAndEnabled) continue;
                guard.Hear(ray.origin);
                var contact = guard.Trace(ray, ref nearest);
                if (contact == null) continue;
                part = contact;
                victim = guard;
            }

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
            if (victim)
            {
                struck = enemy = true;
                Vector3 point = ray.GetPoint(nearest);
                Vector3 exit = victim.TakeHit(part, point, ray.origin);
                blood.Spray(point, exit, ray.direction, part.region == BastionGuard.Region.Head);
                sound.PlayOneShot(impact, .14f);
                return;
            }
            if (!hit.collider) return;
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
            foreach (var flame in flames) flame.enabled = false;
            burning = 0;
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
            blood.Draw(view, dt);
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
            var held = render;
            held.material = skin;
            held.matProps = unhurt;
            Graphics.RenderMesh(held, receiver, 0, pose);
            Graphics.RenderMesh(held, slide, 0, pose * Matrix4x4.Translate(Vector3.back * (.033f * Mathf.Clamp01(1 - age / .09f))));
            if (age < .055f)
            {
                render.material = flash;
                var burst = Matrix4x4.TRS(new Vector3(0, .032f, .169f),
                    Quaternion.Euler(0, 0, fired * 137f), Vector3.one * (1 - 10 * age));
                Graphics.RenderMesh(render, flare, 0, pose * burst);
                Burn(pose.MultiplyPoint3x4(new Vector3(0, .032f, .169f)), 1 - 10 * age);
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
