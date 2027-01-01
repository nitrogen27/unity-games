using UnityEngine;

namespace HelloWorldRoom
{
    // Patrol points are authored on the clear lanes of the existing T corridor.
    public sealed class BastionGuard : MonoBehaviour
    {
        [SerializeField] private Vector3[] route;
        [SerializeField] private Transform jacket, mask, carbine;
        [SerializeField] private Limb left, right;
        [SerializeField] private float phase;
        private int waypoint;
        private float wait, alert, cooldown, walk, aim, recoil;
        private bool secondShot;
        private int hitsLeft = 3;

        public void TakeHit()
        {
            // A stagger interrupts a burst. Inactive guards also leave the shadow maps.
            alert = 7;
            recoil = 1;
            cooldown = Mathf.Max(.35f, cooldown);
            if (--hitsLeft == 0) gameObject.SetActive(false);
        }

        // A true result is one unobstructed hit. Recheck the sightline for each shot.
        public bool Tick(Vector3 feet, float dt)
        {
            Vector3 position = transform.position;
            Vector3 offset = feet - position;
            offset.y = 0;
            float distance = offset.magnitude;
            Vector3 direction = offset.normalized;
            bool sees = distance < 37 && (alert > 0 || distance < 5.2f || Vector3.Dot(transform.forward, direction) > .08f)
                && Physics.Linecast(mask.TransformPoint(0, .127f, 0), feet + Vector3.up * 1.28f,
                    out RaycastHit hit, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
                && hit.collider is CharacterController;

            bool moving = false;
            bool fired = false;
            alert = sees ? 7 : Mathf.Max(0, alert - dt);
            cooldown -= dt;
            recoil = Mathf.MoveTowards(recoil, 0, dt * 6);
            aim = Mathf.MoveTowards(aim, sees ? 1 : 0, dt * 2.4f);
            if (sees)
            {
                Turn(direction, dt);
                if (aim > .85f && cooldown <= 0 && Vector3.Dot(transform.forward, direction) > .985f)
                {
                    fired = true;
                    recoil = 1;
                    cooldown = secondShot ? 2.2f : .22f;
                    secondShot = !secondShot;
                }
            }
            else
            {
                cooldown = Mathf.Max(.65f, cooldown);
                secondShot = false;
                wait -= dt;
                Vector3 toPoint = route[waypoint] - position;
                if (toPoint.sqrMagnitude < .01f)
                {
                    waypoint = (waypoint + 1) % route.Length;
                    wait = .55f;
                }
                else if (wait <= 0)
                {
                    Turn(toPoint, dt);
                    // Travel and stride use the same uniform scale (4.2 scene units per 2.7 m).
                    float step = 1.04f * transform.lossyScale.z * dt;
                    if (Vector3.Dot(transform.forward, toPoint.normalized) > .9f &&
                        !Physics.SphereCast(position + Vector3.up, .31f * transform.lossyScale.x, toPoint.normalized, out _, step + .05f,
                            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    {
                        transform.position = Vector3.MoveTowards(position, route[waypoint], step);
                        moving = true;
                    }
                }
            }

            walk = Mathf.MoveTowards(walk, moving ? 1 : 0, dt * 8);
            phase += dt * walk * 4.97f;
            float incline = Mathf.Atan2(feet.y + 1.38f - position.y - 1.48f * transform.lossyScale.y, distance);
            Pose(incline, Mathf.Sin(Time.time * 2.7f + phase));
            return fired;
        }

        private void Turn(Vector3 direction, float dt)
        {
            if (direction.sqrMagnitude > .0001f)
                transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(direction), 310 * dt);
        }

        // Bastion-17 guard.js, upright poses. All joints except the mask are in guard space.
        private void Pose(float incline, float breath)
        {
            float rise = Mathf.Cos(phase) * walk, sway = Mathf.Sin(phase) * walk;
            float hip = .919f - .039f * walk - .021f * Mathf.Abs(sway) - .03f * aim + .003f * breath;
            float lean = .042f + .083f * walk + .067f * aim + .014f * breath - incline * .34f * aim;
            jacket.localPosition = new Vector3(-.034f * rise, hip, -.036f * walk);
            jacket.localRotation = Angles(lean, -.09f * sway + .059f * breath * (1 - aim), .024f * rise);
            mask.localPosition = new Vector3(-.032f * aim, .607f - .016f * aim, .016f + .035f * aim);
            mask.localRotation = Angles(-incline * .72f * aim - lean * .79f + .102f * aim,
                -.084f * breath * (1 - aim), .095f * aim);
            carbine.localPosition = Relative(jacket, new Vector3(-.118f + .006f * breath,
                .447f + .177f * aim + .006f * breath - .014f * Mathf.Abs(sway), .321f + .035f * aim - .065f * recoil));
            carbine.localRotation = Angles(-incline * aim + .38f * (1 - aim) + .026f * sway - .126f * recoil,
                .57f * (1 - aim) + .013f * breath + .055f * rise, .08f * (1 - aim) + .039f * sway);
            PoseSide(left, -1, -rise, -sway);
            PoseSide(right, 1, rise, sway);
        }

        [System.Serializable]
        private struct Limb
        {
            public Transform thigh, gaiter, boot, sleeve, cuff, glove;
        }

        private static Quaternion Angles(float pitch, float yaw, float roll) =>
            Quaternion.Euler(new Vector3(pitch, yaw, roll) * Mathf.Rad2Deg);

        private static Vector3 Relative(Transform part, Vector3 point) =>
            part.localPosition + part.localRotation * point;

        private void PoseSide(Limb limb, int side, float rise, float stride)
        {
            float lift = Mathf.Max(0, rise);
            limb.boot.localPosition = new Vector3(side * (.139f + .047f * aim), .094f + .147f * lift,
                side * (.064f + .05f * aim) * (1 - walk) + .309f * stride);
            limb.boot.localRotation = Angles(-.34f * lift * Mathf.Clamp(stride * 2, -1, 1), side * .123f, 0);
            Vector3 hip = Relative(jacket, new Vector3(.097f * side, -.008f, .012f + .036f * stride));
            Bend(limb.thigh, limb.gaiter, hip, limb.boot.localPosition, new Vector3(side * .16f, 0, 1), .431f);

            Vector3 grip = side > 0 ? new Vector3(.027f, -.098f, .128f) : new Vector3(-.027f, -.09f, -.054f);
            limb.glove.localPosition = Relative(carbine, grip);
            limb.glove.localRotation = carbine.localRotation;
            Vector3 shoulder = Relative(jacket, new Vector3(side * .214f, .465f, .002f));
            Bend(limb.sleeve, limb.cuff, shoulder, limb.glove.localPosition,
                new Vector3(side * (.40f + .21f * aim), -1, -.46f), .319f);
        }

        // Equal-length two-link IK keeps soles on the floor and both hands on the grips.
        private static void Bend(Transform upper, Transform lower, Vector3 a, Vector3 b, Vector3 pole, float length)
        {
            Vector3 line = b - a;
            float height = Mathf.Sqrt(Mathf.Max(.000025f, length * length - line.sqrMagnitude * .25f));
            Vector3 joint = (a + b) * .5f + Vector3.ProjectOnPlane(pole, line).normalized * height;
            Section(upper, a, joint, length);
            Section(lower, joint, b, length);
        }

        private static void Section(Transform part, Vector3 a, Vector3 b, float length)
        {
            part.localPosition = a;
            part.localRotation = Quaternion.FromToRotation(Vector3.down, b - a);
            part.localScale = new Vector3(1, (b - a).magnitude / length, 1);
        }
    }
}
