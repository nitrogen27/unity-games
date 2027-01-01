using UnityEngine;

namespace HelloWorldRoom
{
    // Eyes and ears. The cone of sight is wide close by and narrow far off, and
    // it takes a moment to be sure: a glimpse turns the head before it raises
    // the carbine. Nothing is known that was not seen, heard or called out.
    public sealed partial class BastionGuard
    {
        private Vector3 known;          // the player's last known place
        private Vector3 glimpse, called, lastFeet, playerVelocity;
        private float knownAt = -100, heardAt = -100, callDue = float.PositiveInfinity;
        private float awareness;
        private bool sees;
        private readonly RaycastHit[] sight = new RaycastHit[16];

        private void Remember(Vector3 source)
        {
            known = new Vector3(source.x, 0, source.z);
            knownAt = Time.time;
        }

        private void Sense(Vector3 feet, float dt)
        {
            if (lastFeet != default && dt > 0)
                playerVelocity = Vector3.Lerp(playerVelocity, BastionSquad.Flat(feet - lastFeet) / dt,
                    1 - Mathf.Exp(-8 * dt));
            lastFeet = feet;

            if (Time.time >= callDue)
            {
                callDue = float.PositiveInfinity;
                if (health > 0 && !sees)
                {
                    Remember(called);
                    if (Able && state is State.Patrol or State.Investigate or State.Search) Answer();
                }
            }

            Vector3 offset = BastionSquad.Flat(feet - transform.position);
            float distance = offset.magnitude;
            float angle = Vector3.Angle(BastionSquad.Flat(mask.forward), offset);
            bool alert = state != State.Patrol;
            float cone = Mathf.Lerp(105, 40, Mathf.InverseLerp(2, 20, distance)) + (alert ? 25 : 0);
            bool visible = health > 0 && distance < 37 && angle < cone && Sighted(feet);
            // Seconds until it is sure.
            float certainty = Mathf.Lerp(.25f, 1.3f, Mathf.InverseLerp(3, 24, distance));
            if (alert) certainty *= .35f;
            if (angle > cone * .7f) certainty *= 1.6f;
            awareness = Mathf.Clamp01(awareness + (visible ? dt / certainty : -.4f * dt));
            sees = visible && awareness >= 1;
            if (visible) glimpse = feet;
            if (sees)
            {
                Remember(feet);
                squad.Spotted(playerVelocity);
                squad.Report(this, known);
                return;
            }

            // Footsteps: running carries, walking only from close by.
            if (health <= 0 || Time.time - heardAt < .5f) return;
            float speed = playerVelocity.magnitude;
            float reach = speed > 5 ? 9 : speed > 2.5f ? 3.5f : 0;
            if (distance >= reach || distance >= reach * .6f && !Sighted(feet)) return;
            heardAt = Time.time;
            Remember(feet);
            awareness = Mathf.Max(awareness, .6f);
            if (!grounded && state == State.Patrol) Check();
        }

        private bool Sighted(Vector3 feet)
        {
            Vector3 eye = mask.TransformPoint(0, .127f, 0);
            return ClearLine(eye, feet + Vector3.up * 1.6f) || ClearLine(eye, feet + Vector3.up * 1.05f);
        }

        // In the seated pose the eyes are behind our own capsule. Ignore only
        // that capsule, not the other sentry, geometry or a sliding door.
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

        // What the eyes and the carbine rest on while fighting.
        private Vector3 Eyes() => (sees ? lastFeet : known) + Vector3.up * 1.22f;

        // A shot gives the shooter away, further when nothing is between.
        internal void Hear(Vector3 source)
        {
            if (health <= 0 || !isActiveAndEnabled) return;
            float range = Physics.Linecast(transform.position + Vector3.up * 2, source,
                out var hit, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
                && hit.collider is not CharacterController ? 12 : 24;
            if ((source - transform.position).sqrMagnitude > range * range) return;
            Remember(source);
            awareness = Mathf.Max(awareness, .7f);
            squad.Report(this, known);
            if (!grounded && state is State.Patrol or State.Search) Check();
        }

        // The partner's report. An idle sentry takes a moment to answer it.
        internal void Told(Vector3 feet)
        {
            if (health <= 0 || sees) return;
            if (state is State.Patrol or State.Investigate or State.Search)
            {
                called = feet;
                if (float.IsPositiveInfinity(callDue)) callDue = Time.time + .8f;
            }
            else Remember(feet);
        }

        private void Signal()
        {
            if (Time.time - signalled < 8) return;
            signalled = Time.time;
            gesture = 0;
            voice.PlayOneShot(Radio(), .6f);
        }

        private static AudioClip radio;

        // The squelch of a handset: there are no recorded voices.
        private static AudioClip Radio()
        {
            if (radio) return radio;
            const int rate = 22050;
            var data = new float[rate * 3 / 10];
            var random = new System.Random(41);
            float last = 0;
            for (int i = 0; i < data.Length; ++i)
            {
                float t = i / (float)rate;
                float white = (float)random.NextDouble() * 2 - 1;
                float hiss = (white - last) * .5f;
                last = white;
                float gate = t < .012f || t > .262f && t < .278f ? 1.3f : t > .03f && t < .24f ? .4f : 0;
                float tone = t > .05f && t < .2f ? Mathf.Sin(t * 2 * Mathf.PI * 1150) * .07f : 0;
                data[i] = Mathf.Clamp(hiss * gate + tone, -1, 1);
            }
            radio = AudioClip.Create("Radio squelch (runtime)", data.Length, 1, rate, false);
            radio.SetData(data, 0);
            return radio;
        }
    }
}
