using UnityEngine;

namespace HelloWorldRoom
{
    // Patrol points are authored on the clear lanes of the existing T corridor.
    public sealed partial class BastionGuard : MonoBehaviour
    {
        [SerializeField] private Vector3[] route;
        [SerializeField] private Transform jacket, mask, carbine;
        [SerializeField] private Limb left, right;
        [SerializeField] private float phase;
        private enum State { Patrol, Pursue, Search, Engage, Retreat, Hide, Peek, Down, Dead }
        private State state;
        internal BastionNavigation navigation;
        private AudioSource voice;
        private int waypoint, burst;
        private Vector3 known, cover, peek, turn, destination;
        private float memory, wait, cooldown, walk, aim, recoil, speed, stuck;
        private float replan, doorTime, flashUntil, obstructed;
        private bool moving;

        private void Remember(Vector3 source)
        {
            known = new Vector3(source.x, 0, source.z);
            memory = 10;
        }

        internal void Hear(Vector3 source)
        {
            if (grounded || state is State.Retreat or State.Hide or State.Peek) return;
            float range = Physics.Linecast(transform.position + Vector3.up * 2, source,
                out var hit, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
                && hit.collider is not CharacterController ? 12 : 24;
            if ((source - transform.position).sqrMagnitude > range * range) return;
            Remember(source);
            if (state != State.Engage) state = State.Pursue;
        }

        private void SeekCover()
        {
            if (navigation.Cover(transform.position, known, out cover, out peek))
            {
                state = State.Retreat;
                wait = 5;
            }
            else
            {
                // In the open, break the firing line with a short lateral run.
                Vector3 side = Vector3.Cross(Vector3.up, known - transform.position).normalized * 2.7f;
                if (hitSide > 0) side = -side;
                if (!navigation.Clear(transform.position, transform.position + side, false)) side = -side;
                if (!navigation.Clear(transform.position, transform.position + side, false)) return;
                state = State.Peek;
                peek = transform.position + side;
                wait = 2.8f;
            }
        }

        // In the seated pose the eyes are behind our own capsule. Ignore only
        // that capsule, not the other sentry, geometry or a sliding door.
        private readonly RaycastHit[] sight = new RaycastHit[16];
        private bool ClearLine(Vector3 origin, Vector3 target)
        {
            Vector3 line = target - origin;
            int count = Physics.RaycastNonAlloc(origin, line, sight, line.magnitude,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (count == sight.Length) return false;
            for (int i = 0; i < count; ++i)
            {
                Collider c = sight[i].collider;
                if (c != body && c is not CharacterController) return false;
            }
            return true;
        }

        // Only a clear shot that hits the player deals damage. Motion, muzzle
        // flashes and actual shots are independent of whether the round hits.
        internal bool Tick(Vector3 feet, float dt, BastionPistol pistol)
        {
            if (collapse >= 1) return false;
            cooldown -= dt;
            wait -= dt;
            memory -= dt;
            hurt = Mathf.MoveTowards(hurt, 0, 3.2f * dt);
            recoil = Mathf.MoveTowards(recoil, 0, 6 * dt);
            moving = false;
            Vector3 position = transform.position;
            Vector3 target = feet + Vector3.up * 1.34f;
            Vector3 offset = feet - position;
            offset.y = 0;
            float distance = offset.magnitude;
            bool sees = health > 0 && distance < 37 &&
                (distance < 4 || Vector3.Dot(transform.forward, offset.normalized) > (memory > 0 ? -.38f : .16f)) &&
                ClearLine(mask.TransformPoint(0, .127f, 0), target);
            if (sees)
            {
                Remember(feet);
                if (state is State.Patrol or State.Pursue or State.Search)
                {
                    state = State.Engage;
                    cooldown = Mathf.Max(.48f, cooldown);
                    burst = 0;
                }
            }
            else if (state == State.Engage)
            {
                state = State.Pursue;
                burst = 0;
            }

            if (grounded)
            {
                transform.rotation = Quaternion.RotateTowards(transform.rotation, restFacing, 400 * dt);
                fall = Mathf.MoveTowards(fall, 1, 1.75f * dt);
                if (health <= 0) collapse = Mathf.MoveTowards(collapse, 1, 1.35f * dt);
                if (body.enabled)
                {
                    body.height = Mathf.Lerp(1.8f, .82f, fall);
                    body.center = new Vector3(0, body.height * .5f, -.12f * fall);
                }
            }
            else if (hurt < .4f)
            {
                Think(dt, sees);
            }

            if (!moving) speed = 0;
            bool shooting = sees && (state == State.Engage || (state == State.Down && fall >= 1));
            walk = Mathf.MoveTowards(walk, moving ? 1 : 0, dt * 8);
            aim = Mathf.MoveTowards(aim, shooting && hurt < .3f ? 1 : 0, dt * 3);
            float eye = Mathf.Lerp(1.48f, .55f, fall) * transform.lossyScale.y;
            float incline = Mathf.Atan2(target.y - eye, Mathf.Max(.8f, distance));
            Vector3 local = transform.InverseTransformDirection(offset);
            float yaw = Mathf.Clamp(Mathf.Atan2(local.x, local.z), -.97f, .97f);
            Pose(incline, yaw, Mathf.Sin(Time.time * 2.7f + phase));

            if (health < 100 && Time.time > lastDrop && (moving || grounded))
            {
                lastDrop = Time.time + (grounded ? .62f : .44f);
                pistol.Drip((badLeg == 0 ? jacket : badLeg < 0 ? left.thigh : right.thigh).position);
            }
            Vector3 muzzle = carbine.TransformPoint(0, 0, .457f);
            bool landed = false;
            bool ready = shooting && aim > .9f && cooldown <= 0 && Mathf.Abs(yaw) < (grounded ? .94f : .15f);
            bool lineOfFire = ready && ClearLine(mask.position, muzzle) && ClearLine(muzzle, target);
            // A corner or the other sentry can block the barrel even when
            // the target is visible at eye level. Move for another angle.
            obstructed = ready && !lineOfFire ? obstructed + dt : 0;
            if (!grounded && obstructed > .44f)
            {
                SeekCover();
                obstructed = 0;
            }
            if (lineOfFire)
            {
                recoil = 1;
                flashUntil = Time.time + .065f;
                pistol.Report(voice);
                float accuracy = Mathf.Clamp(.98f - .024f * distance, .46f, .94f);
                if (badArm != 0) accuracy *= .54f;
                if (grounded) accuracy *= .68f;
                landed = Random.value < accuracy;
                if (++burst >= (badArm != 0 || grounded ? 1 : 2))
                {
                    burst = 0;
                    cooldown = grounded ? 1.65f : 1.35f;
                    if (!grounded) SeekCover();
                }
                else cooldown = .24f;
            }
            if (Time.time < flashUntil) pistol.Muzzle(muzzle, carbine.rotation);
            return landed;
        }

        private void Think(float dt, bool sees)
        {
            switch (state)
            {
                case State.Patrol:
                    if (wait > 0) return;
                    if (Move(route[waypoint], false, dt) || stuck > 1.45f)
                    {
                        waypoint = (waypoint + 1) % route.Length;
                        wait = .48f;
                        stuck = 0;
                    }
                    break;
                case State.Engage:
                    Turn(known - transform.position, dt);
                    break;
                case State.Retreat:
                    if (Move(cover, true, dt) || wait < 0 || stuck > .9f)
                    {
                        state = State.Hide;
                        wait = badLeg != 0 ? 1.35f : .83f;
                    }
                    break;
                case State.Hide:
                    Turn(known - transform.position, dt);
                    if (sees) state = State.Engage;
                    else if (wait <= 0)
                    {
                        state = State.Peek;
                        wait = 3;
                    }
                    break;
                case State.Peek:
                    if (Move(peek, true, dt) || wait < 0 || stuck > .8f)
                    {
                        state = sees ? State.Engage : State.Pursue;
                        cooldown = .27f;
                    }
                    break;
                case State.Pursue:
                    if (memory < 0 || stuck > 2.2f || (transform.position - known).sqrMagnitude < 1.1f ||
                        Move(known, true, dt))
                    {
                        state = State.Search;
                        wait = 3.6f;
                        stuck = 0;
                    }
                    break;
                case State.Search:
                    // Sweep the last known area without following a hidden player.
                    transform.Rotate(0, dt * 112, 0);
                    if (wait <= 0)
                    {
                        memory = 0;
                        state = State.Patrol;
                        float nearest = float.PositiveInfinity;
                        for (int i = 0; i < route.Length; ++i)
                        {
                            float d = (route[i] - transform.position).sqrMagnitude;
                            if (d >= nearest) continue;
                            nearest = d;
                            waypoint = i;
                        }
                    }
                    break;
            }
        }

        private bool Move(Vector3 to, bool run, float dt)
        {
            var here = transform.position;
            if ((to - here).sqrMagnitude < .04f) return true;
            if (Time.time >= replan || (destination - to).sqrMagnitude > .16f || (turn - here).sqrMagnitude < .03f)
            {
                destination = to;
                turn = navigation.Next(here, to);
                replan = Time.time + .42f;
            }

            Vector3 dir = (turn - here).normalized;
            Turn(dir, dt);
            if (dir == Vector3.zero) { stuck += dt; return false; }
            if (Vector3.Dot(transform.forward, dir) < .8f) return false;
            float pace = run ? 3.24f : 1.04f;
            if (badLeg != 0)
            {
                // Short stance on the injured side, with a much slower transfer.
                pace = (run ? 1.25f : .78f) * (1 - .5f * badLeg * Mathf.Sin(phase));
            }
            float stride = badLeg != 0 ? .9f : run ? 2.02f : 1.31f;
            speed = Mathf.MoveTowards(speed, pace, dt * 9);
            float metres = Mathf.Min(speed * dt, Vector3.Distance(here, turn) / transform.lossyScale.z);
            moving = navigation.Step(this, dir, metres * transform.lossyScale.z, ref doorTime);
            stuck = moving ? 0 : stuck + dt;
            if (moving) phase += metres * 2 * Mathf.PI / stride;
            return false;
        }

        private void Turn(Vector3 direction, float dt)
        {
            if (direction.sqrMagnitude > .0001f)
                transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(direction), 310 * dt);
        }
    }
}
