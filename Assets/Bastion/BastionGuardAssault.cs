using UnityEngine;

namespace HelloWorldRoom
{
    // One sentry's part in going in: waiting at the way in, shooting past the
    // partner, and the rush itself, firing on the move.
    public sealed partial class BastionGuard
    {
        private Vector3 station, opening, through, quarry, home;
        private float coverUntil, pressUntil, arrivedAt, homeYaw;
        private bool arrived, spotted;

        internal bool Sees => sees;
        internal bool Fallen => grounded;
        internal bool Lame => badLeg != 0;
        internal int Health => health;
        internal Vector3 Known => known;
        internal float KnownAt => knownAt;
        internal bool Engaged => Able && state != State.Patrol;
        internal bool Stacking => Able && state == State.Stack;
        internal bool Staged => Stacking && arrived;
        internal bool Storming => Able && state == State.Storm;

        // To its place by the way in, quietly, carbine on the opening.
        internal void Stack(Vector3 spot, Vector3 at)
        {
            station = spot;
            opening = at;
            arrived = false;
            path.Clear();
            Enter(State.Stack);
        }

        // The word to go, over the radio.
        internal void Order()
        {
            signalled = -100;
            Signal();
        }

        internal void CoverFire(float seconds, Vector3 at)
        {
            coverUntil = Time.time + seconds;
            opening = at;
        }

        internal void Storm(Vector3 spot, Vector3 at, Vector3 way, Vector3 target)
        {
            station = spot;
            opening = at;
            through = way;
            quarry = target;
            arrived = spotted = false;
            arrivedAt = 0;
            coverUntil = 0;
            path.Clear();
            Enter(State.Storm);
        }

        // The plan is over: whoever is still waiting gets on with it alone.
        internal void StandDown()
        {
            coverUntil = 0;
            if (!Able || state is not (State.Stack or State.Storm)) return;
            if (sees) Hold();
            else Hunt();
        }

        private void StackUp(float dt)
        {
            if (sees)
            {
                if (!squad.Rushing)
                {
                    Engage();
                    return;
                }
                // The partner is going in: shoot him through the way in,
                // then follow. Nobody stops in a doorway.
                focus = Eyes();
                watching = aiming = true;
                stoop = .3f;
                return;
            }
            float far = BastionSquad.Flat(station - transform.position).magnitude;
            bool close = far < 3.5f;
            bool covering = Time.time < coverUntil;
            focus = covering ? Eyes() : opening + Vector3.up * 1.3f;
            watching = aiming = close || covering;
            stoop = close ? .3f : .12f;
            if (!arrived) arrived = Travel(station, close ? 1.4f : 2.6f, dt) || since > 8;
        }

        private void StormIn(float dt)
        {
            if (sees && !spotted)
            {
                spotted = true;
                // It came in expecting him.
                reaction = Time.time + .16f;
            }
            bool past = Vector3.Dot(transform.position - opening, through) > -.6f;
            focus = sees || past && Time.time - knownAt < .5f ? Eyes() : quarry + Vector3.up * 1.2f;
            aiming = true;
            watching = sees || past;
            stoop = .08f;
            float distance = sees ? BastionSquad.Flat(known - transform.position).magnitude : float.PositiveInfinity;
            // On top of him: plant the feet and shoot.
            if (distance < 3.2f)
            {
                Press();
                return;
            }
            if (!arrived)
            {
                arrived = Travel(station, 3.4f, dt) || since > 5;
                return;
            }
            if (sees)
            {
                Press();
                return;
            }
            // Inside and he is not in front: sweep the corners.
            if (arrivedAt == 0) arrivedAt = Time.time;
            float turn = Yaw(quarry - transform.position, facing) + 80 * Mathf.Sin((Time.time - arrivedAt) * 3.2f);
            focus = transform.position + Quaternion.Euler(0, turn, 0) * Vector3.forward * 3 + Vector3.up * 1.2f * Size;
            watching = true;
            if (Time.time - arrivedAt > 1.9f) Hunt();
        }

        // Stay on him instead of going back to cover.
        private void Press()
        {
            pressUntil = Time.time + 5;
            Role = BastionSquad.Role.Support;
            Hold();
        }

        // Back to its round as when play began; wounds stay.
        internal void StartOver()
        {
            if (health <= 0 || !isActiveAndEnabled) return;
            if (!grounded) transform.SetPositionAndRotation(home, Quaternion.Euler(0, homeYaw, 0));
            path.Clear();
            velocity = wanted = Vector3.zero;
            planted = walking = false;
            walkWeight = runWeight = crouchWeight = aimWeight = aimYaw = aimPitch = aimYawSpeed = aimPitchSpeed = 0;
            barred = hurt = flinch = recoil = coverUntil = pressUntil = cooldown = reload = 0;
            rounds = 12;
            burst = bursts = 0;
            lastFeet = default;
            knownAt = heardAt = -100;
            callDue = float.PositiveInfinity;
            awareness = 0;
            sees = false;
            post = default;
            if (!grounded) Calm();
        }
    }
}
