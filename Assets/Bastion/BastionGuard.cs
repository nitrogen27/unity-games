using UnityEngine;

namespace HelloWorldRoom
{
    // One sentry's decisions. Senses, legs, body and wounds are the other parts
    // of the class, BastionSquad holds what the two of them share.
    public sealed partial class BastionGuard : MonoBehaviour
    {
        [SerializeField] private Vector3[] route;
        [SerializeField] private Transform jacket, mask, carbine;
        [SerializeField] private Limb left, right;
        [SerializeField] private float phase;

        private enum State { Patrol, Investigate, Advance, Fight, Search, Stack, Storm, Down, Dead }
        private State state;
        private BastionSquad squad;
        private BastionNavigation navigation;
        private AudioSource voice;

        private BastionSquad.Post post;
        private Vector3 searchAt;
        private int waypoint, rounds = 12, burst, burstLength = 3, bursts;
        private float wait, since, phaseUntil, rise, sweep, cooldown, reaction;
        private float reload, steady, obstructed, blocked, flashUntil, signalled = -100;
        private bool up, bolting, bleeding;

        // What the body should be doing this frame.
        private Vector3 focus;
        private bool watching;      // turn the body to `focus`, not along the way
        private bool aiming;        // carbine to the shoulder, on `focus`
        private float stoop;        // 0 upright, 1 down on one knee

        internal BastionSquad.Role Role { get; private set; }
        internal bool Able => health > 0 && !grounded;
        internal bool Fighting => Able && state is State.Advance or State.Fight;
        internal bool Repositioning => Able && state == State.Advance;

        internal void Join(BastionSquad team, BastionNavigation floor)
        {
            squad = team;
            navigation = floor;
            home = transform.position;
            homeYaw = transform.eulerAngles.y;
        }

        // Only a clear shot that hits the player deals damage. Motion, muzzle
        // flashes and actual shots are independent of whether the round hits.
        internal bool Tick(Vector3 feet, float dt, BastionPistol pistol)
        {
            if (collapse >= 1) return false;
            if (!planted) Plant();
            cooldown -= dt;
            since += dt;
            hurt = Mathf.MoveTowards(hurt, 0, 3.2f * dt);
            flinch = Mathf.MoveTowards(flinch, 0, 1.9f * dt);
            recoil = Mathf.MoveTowards(recoil, 0, 6 * dt);
            gesture = Mathf.MoveTowards(gesture, 1, dt / 1.2f);
            if (reload > 0 && (reload -= dt) <= 0) rounds = 12;
            Sense(feet, dt);

            watching = aiming = false;
            stoop = 0;
            wanted = Vector3.zero;
            focus = transform.position + transform.forward * 4 + Vector3.up * 1.5f * Size;
            if (grounded) Lie(feet, dt);
            else if (hurt < .45f) Think(dt);
            Walk(dt);
            Animate(dt);
            steady = aiming && sees ? steady + dt : Mathf.MoveTowards(steady, 0, 2 * dt);
            // Too close to a wall to bring it to bear: that place is no good.
            if (aiming && (sees || Time.time < coverUntil) && barred > .45f) obstructed += dt;

            if (health < 100 && Time.time > lastDrop && (walking || grounded))
            {
                lastDrop = Time.time + (grounded ? .62f : .44f);
                pistol.Drip((badLeg == 0 ? jacket : badLeg < 0 ? left.thigh : right.thigh).position);
            }
            // Once it lies still the floor under its chest begins to fill.
            if (fall >= 1 && !bleeding)
            {
                bleeding = true;
                pistol.Bleed(jacket.TransformPoint(0, .3f, -.05f), transform.position.y);
            }
            bool landed = health > 0 && Shoot(feet, pistol);
            if (Time.time < flashUntil) pistol.Muzzle(carbine.TransformPoint(0, 0, .457f), carbine.rotation);
            return landed;
        }

        // Knocked down it turns to lie where there is room, and alive it can
        // still shoot from the floor.
        private void Lie(Vector3 feet, float dt)
        {
            transform.rotation = Quaternion.RotateTowards(transform.rotation, restFacing, 400 * dt);
            facing = transform.eulerAngles.y;
            velocity = Vector3.zero;
            fall = Mathf.MoveTowards(fall, 1, 1.75f * dt);
            if (health <= 0) collapse = Mathf.MoveTowards(collapse, 1, 1.35f * dt);
            if (body.enabled)
            {
                body.height = Mathf.Lerp(1.8f, .82f, fall);
                body.center = new Vector3(0, body.height * .5f, -.12f * fall);
            }
            if (health <= 0 || !sees) return;
            focus = feet + Vector3.up * 1.2f;
            aiming = fall >= 1;
        }

        private void Think(float dt)
        {
            if (sees && state is State.Patrol or State.Investigate or State.Search) Engage();
            switch (state)
            {
                case State.Patrol: Patrol(dt); break;
                case State.Investigate: Investigate(dt); break;
                case State.Advance: Advance(dt); break;
                case State.Fight: Fight(dt); break;
                case State.Search: Search(dt); break;
                case State.Stack: StackUp(dt); break;
                case State.Storm: StormIn(dt); break;
            }
        }

        private void Enter(State next)
        {
            state = next;
            since = wait = 0;
        }

        private void Patrol(float dt)
        {
            // Something at the edge of its eye: stop and look before anything.
            if (awareness > .3f)
            {
                focus = glimpse + Vector3.up * 1.3f;
                watching = true;
                return;
            }
            if (wait > 0)
            {
                wait -= dt;
                float glance = facing + 60 * Mathf.Sin(Time.time * 1.3f + phase);
                focus = transform.position + Quaternion.Euler(0, glance, 0) * Vector3.forward * 4 + Vector3.up * 1.5f * Size;
                return;
            }
            if (!Travel(route[waypoint], 1.02f, dt)) return;
            waypoint = (waypoint + 1) % route.Length;
            wait = Random.Range(1f, 2.6f);
        }

        // A noise to go and see to, carbine ready.
        private void Check()
        {
            Enter(State.Investigate);
            wait = 9;
        }

        private void Investigate(float dt)
        {
            focus = known + Vector3.up * 1.2f;
            watching = true;
            float range = BastionSquad.Flat(known - transform.position).magnitude;
            aiming = range < 11;
            stoop = .15f;
            wait -= dt;
            if (wait <= 0 || range < 2.5f || Travel(known, 1.3f, dt)) Hunt();
        }

        // The player came into sight. The call to the partner is a burst of
        // radio and an arm toward him.
        private void Engage()
        {
            bool surprised = state == State.Patrol;
            squad.Report(this, known);
            Signal();
            reaction = Time.time + (surprised ? .45f : .2f);
            Take(squad.Request(this));
        }

        // The partner called: join in without calling back.
        private void Answer()
        {
            reaction = Time.time + .4f;
            Take(squad.Request(this));
        }

        private void Take(BastionSquad.Role role)
        {
            if (role == BastionSquad.Role.Flank && badLeg != 0) role = BastionSquad.Role.Support;
            Role = role;
            // Somebody this close is shot at, not run from.
            bool close = sees && BastionSquad.Flat(known - transform.position).magnitude < 6;
            if (role != BastionSquad.Role.Flank)
            {
                if (close || !Choose(false, false)) Hold();
                return;
            }
            if (Choose(false, false)) return;
            // No other side to come from: support from wherever there is a line.
            Role = BastionSquad.Role.Support;
            if (!Choose(false, false)) Hold();
        }

        private bool Choose(bool shelter, bool leave)
        {
            if (!squad.Find(this, Role, known, shelter, leave, out var found, path)) return false;
            post = found;
            pathGoal = post.stand;
            pathStep = 0;
            bolting = shelter;
            Enter(State.Advance);
            return true;
        }

        // Fight from where it stands.
        private void Hold()
        {
            post = new BastionSquad.Post { stand = transform.position, peek = transform.position };
            Arrive();
        }

        private void Arrive()
        {
            Enter(State.Fight);
            bolting = false;
            up = !post.cover;
            phaseUntil = Time.time + (post.cover ? .45f : 2);
            rise = obstructed = blocked = 0;
            bursts = 0;
        }

        // Hit: break the line of fire if there is anywhere near to do it.
        private void Retreat()
        {
            Role = BastionSquad.Role.Support;
            if (!Choose(true, true)) Hold();
        }

        private void Advance(float dt)
        {
            float remaining = BastionSquad.Flat(post.stand - transform.position).magnitude;
            bool flanking = Role == BastionSquad.Role.Flank;
            bool ready = !bolting && (remaining < 2.5f || sees && !flanking);
            // Running it carries the carbine across the chest; near the place or
            // under the player's eye it walks, carbine up, facing him.
            focus = Eyes();
            watching = aiming = ready;
            stoop = flanking && !ready ? .45f : .12f;
            float pace = ready ? 1.35f : flanking ? 2.35f : 3.1f;
            if (Travel(post.stand, pace, dt) || since > 16)
            {
                Arrive();
                return;
            }
            // A flanker with the player already in its sights stops and fires.
            if (flanking && sees && since > 1.2f && remaining < 6) Hold();
        }

        private void Fight(float dt)
        {
            focus = Eyes();
            watching = true;
            float patience = Role == BastionSquad.Role.Suppress && squad.Moving(this) ? 9 : 5.5f;
            if (!sees && Time.time - knownAt > patience)
            {
                Hunt();
                return;
            }
            if (reload <= 0 && (rounds == 0 || rounds < 5 && !sees && !up)) Reload();
            if (post.hide)
            {
                // Out of sight to get its breath back, then back into it.
                stoop = 1;
                aiming = sees;
                if (since > 3.5f && !Choose(false, true)) post.hide = false;
                return;
            }

            // The rhythm behind cover: down, up to fire, down again.
            if (Time.time >= phaseUntil)
            {
                up = !up;
                phaseUntil = Time.time + (up ? Random.Range(1.6f, 2.8f) : Random.Range(.5f, 1.4f));
            }
            if (reload > 0 && post.cover) up = false;
            bool shows = up || !post.cover;
            if (post.step)
            {
                Travel(up ? post.peek : post.stand, 1.5f, dt);
                stoop = up ? 0 : .3f;
            }
            else if (post.cover) stoop = up ? Mathf.Max(0, .55f - rise) : 1;
            // In the open one knee makes a smaller mark, unless rushed.
            else stoop = BastionSquad.Flat(known - transform.position).magnitude > 5 ? .85f : 0;
            aiming = shows;

            // Barrel behind its own cover: come up higher, then go elsewhere.
            if (obstructed > .35f)
            {
                obstructed = 0;
                if (rise < .55f) rise += .2f;
                else blocked += 1;
            }
            // Nobody under the player's eye stays long enough to be lined up.
            if (sees && Time.time > pressUntil &&
                (blocked > 1 || bursts >= (Role == BastionSquad.Role.Suppress ? 6 : 4)))
            {
                blocked = 0;
                bursts = 0;
                if (badLeg == 0) Choose(false, true);
            }
        }

        private void Reload()
        {
            reload = 2.3f;
            burst = 0;
        }

        // Lost him: to where he was last, then round the places he could be.
        private void Hunt()
        {
            Enter(State.Search);
            searchAt = known;
            path.Clear();
        }

        private void Search(float dt)
        {
            aiming = true;
            stoop = .22f;
            if (since > 22)
            {
                Calm();
                return;
            }
            if (wait > 0)
            {
                wait -= dt;
                // Stand and sweep the carbine over what might hide somebody.
                float yaw = sweep + 80 * Mathf.Sin(wait * 2.3f);
                focus = transform.position + Quaternion.Euler(0, yaw, 0) * Vector3.forward * 4 + Vector3.up * 1.1f * Size;
                if (wait <= 0) searchAt = squad.Hiding(this, known);
                return;
            }
            Vector3 ahead = velocity.sqrMagnitude > .1f ? velocity.normalized : transform.forward;
            focus = transform.position + ahead * 5 + Vector3.up * 1.25f * Size;
            if (!Travel(searchAt, 1.25f, dt)) return;
            wait = 2.7f;
            sweep = facing;
        }

        // Back to the round, from its nearest point.
        private void Calm()
        {
            Enter(State.Patrol);
            awareness = 0;
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < route.Length; ++i)
            {
                float d = (route[i] - transform.position).sqrMagnitude;
                if (d >= nearest) continue;
                nearest = d;
                waypoint = i;
            }
        }

        // Only a carbine that has come to bear fires, with sight of the player
        // or, to cover the partner's move, on the place he was.
        private bool Shoot(Vector3 feet, BastionPistol pistol)
        {
            if (!aiming || aimWeight < .85f || cooldown > 0 || reload > 0 || rounds == 0 || Time.time < reaction)
                return false;
            bool unseen = !sees;
            bool covering = Time.time < coverUntil;
            if (unseen && !covering && (state != State.Fight || Role != BastionSquad.Role.Suppress ||
                Time.time - knownAt > 5 || bursts > 5 || !squad.Moving(this))) return false;
            // Cover goes through the way in, once that is open.
            if (unseen && covering && !ClearLine(carbine.position, opening + Vector3.up * 1.2f)) return false;
            Vector3 point = unseen ? known + Vector3.up * 1.2f : feet + Vector3.up * 1.22f;
            Vector3 muzzle = carbine.TransformPoint(0, 0, .457f);
            if (Vector3.Angle(carbine.forward, point - muzzle) > (grounded ? 14 : 4.5f)) return false;
            // A corner, its own cover or the partner can be in the way even when
            // the eyes are over it.
            if (!ClearLine(mask.position, muzzle) || !unseen && !ClearLine(muzzle, point))
            {
                obstructed += Time.deltaTime;
                return false;
            }

            bool landed = false;
            if (unseen)
            {
                Vector3 spread = point + Random.insideUnitSphere * .9f - muzzle;
                if (Physics.Raycast(muzzle, spread, out var hit, 60, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore))
                {
                    if (hit.distance < 2 || hit.collider.TryGetComponent<BastionGuard>(out _))
                    {
                        obstructed += Time.deltaTime;
                        return false;
                    }
                    if (hit.collider is CharacterController) landed = Random.value < .25f;
                    else pistol.Strike(hit);
                }
            }
            else
            {
                // Settles the longer it holds on him.
                float distance = Vector3.Distance(muzzle, point);
                float accuracy = Mathf.Clamp(.92f - .022f * distance, .36f, .86f);
                accuracy *= Mathf.Lerp(.6f, 1.1f, steady / 1.4f);
                float running = playerVelocity.magnitude;
                if (running > 2) accuracy *= running > 5 ? .6f : .8f;
                if (walking) accuracy *= .75f;
                // Point blank it hardly misses.
                if (distance < 4.5f) accuracy = Mathf.Max(accuracy, .7f);
                if (badArm != 0) accuracy *= .54f;
                if (grounded) accuracy *= .68f;
                landed = Random.value < accuracy;
                if (!landed) Stray(muzzle, point, pistol);
            }

            --rounds;
            recoil = 1;
            flashUntil = Time.time + .065f;
            pistol.Report(voice);
            if (unseen && covering) cooldown = .16f;
            else if (++burst >= (badArm != 0 || grounded ? 1 : burstLength))
            {
                burst = 0;
                burstLength = Random.Range(2, 4);
                ++bursts;
                bool close = !unseen && (point - muzzle).sqrMagnitude < 25;
                cooldown = grounded ? 1.6f : close ? Random.Range(.3f, .55f)
                    : unseen ? Random.Range(.3f, .8f) : Random.Range(.7f, 1.3f);
            }
            else cooldown = .2f;
            return landed;
        }

        // A miss strikes something beside him.
        private void Stray(Vector3 muzzle, Vector3 point, BastionPistol pistol)
        {
            Vector3 side = Vector3.Cross(Vector3.up, point - muzzle).normalized;
            side *= Random.Range(.45f, 1.1f) * (Random.value < .5f ? -1 : 1);
            Vector3 line = point + side + Vector3.up * Random.Range(-.6f, .5f) - muzzle;
            if (Physics.Raycast(muzzle, line, out var hit, 60, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore) && hit.distance > 2 && hit.collider is not CharacterController &&
                !hit.collider.TryGetComponent<BastionGuard>(out _)) pistol.Strike(hit);
        }
    }
}
