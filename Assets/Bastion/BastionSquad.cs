using System.Collections.Generic;
using UnityEngine;

namespace HelloWorldRoom
{
    // What the sentries tell each other and who does what. A sentry knows of the
    // player only what it saw or heard itself, or what its partner called out,
    // which takes a moment to arrive. One keeps the player busy from cover while
    // the other goes round to another side.
    internal sealed partial class BastionSquad
    {
        internal enum Role { Suppress, Flank, Support }

        // A place to fight from: behind something or in the open, fired over or
        // stepped out of. `hide` is only out of sight, for a wounded sentry.
        internal struct Post
        {
            public Vector3 stand, peek;
            public bool cover, step, hide;
        }

        private static readonly float[] Sidesteps = { .8f, -.8f, 1.4f, -1.4f };

        private readonly BastionGuard[] guards;
        private readonly BastionNavigation navigation;
        private readonly List<Vector3> places = new(1024), way = new(128);
        private readonly List<(float score, Post post)> ranked = new(512);
        private readonly RaycastHit[] hits = new RaycastHit[32];

        public BastionSquad(BastionGuard[] guards, BastionNavigation navigation)
        {
            this.guards = guards;
            this.navigation = navigation;
            Survey();
        }

        internal static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0, v.z);

        // A sighting or a shot: pass it on.
        internal void Report(BastionGuard from, Vector3 feet)
        {
            clueAt = Time.time;
            foreach (var guard in guards)
                if (guard != from && guard.isActiveAndEnabled) guard.Told(feet);
        }

        private BastionGuard Mate(BastionGuard who)
        {
            foreach (var guard in guards)
                if (guard != who && guard.isActiveAndEnabled && guard.Able) return guard;
            return null;
        }

        // The first into the fight holds the player's attention, the next goes
        // round.
        internal Role Request(BastionGuard who)
        {
            var mate = Mate(who);
            return mate && mate.Fighting && mate.Role != Role.Flank ? Role.Flank : Role.Suppress;
        }

        // Is the partner on its way somewhere? Rounds on the last known place
        // then cover its move.
        internal bool Moving(BastionGuard who)
        {
            var mate = Mate(who);
            return mate && mate.Repositioning;
        }

        // Walls, furniture and doors stop sight and bullets, people do not.
        private bool Blocked(Vector3 a, Vector3 b)
        {
            Vector3 line = b - a;
            int n = Physics.RaycastNonAlloc(a, line, hits, line.magnitude,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; ++i)
            {
                var c = hits[i].collider;
                if (c is not CharacterController && !c.TryGetComponent<BastionGuard>(out _)) return true;
            }
            return false;
        }

        // Would a guard at `p` stand between the partner and the player?
        private static bool Across(Vector3 p, Vector3 shooter, Vector3 target)
        {
            Vector3 line = Flat(target - shooter);
            float t = Vector3.Dot(Flat(p - shooter), line) / Mathf.Max(.01f, line.sqrMagnitude);
            return t > .08f && t < .95f && Flat(p - shooter - line * t).sqrMagnitude < 1.3f;
        }

        // Beside a corner: a short step to either side that opens a line of fire.
        private bool StepOut(Vector3 spot, Vector3 chest, float size, out Vector3 peek)
        {
            Vector3 across = Vector3.Cross(Vector3.up, Flat(chest - spot)).normalized;
            foreach (float d in Sidesteps)
            {
                peek = spot + across * d;
                if (navigation.Clear(spot, peek, false, .46f) &&
                    !Blocked(peek + Vector3.up * (1.36f * size), chest)) return true;
            }
            peek = spot;
            return false;
        }

        // Scores the places a sentry could fight from against a player standing
        // at `threat`, and hands back the best one it can walk to, with the way.
        // `shelter` prefers near and hidden, `leave` rules out where it stands.
        internal bool Find(BastionGuard who, Role role, Vector3 threat, bool shelter, bool leave,
            out Post post, List<Vector3> path)
        {
            post = default;
            Vector3 here = who.transform.position;
            float size = who.transform.lossyScale.y;
            Vector3 eye = threat + Vector3.up * 1.68f, chest = threat + Vector3.up * 1.15f;
            var mate = Mate(who);
            Vector3 mateAt = mate ? mate.transform.position : here;
            Vector3 mateSide = mate ? Flat(mateAt - threat) : Vector3.zero;
            float away = Flat(here - threat).magnitude;
            bool round = role == Role.Flank;

            navigation.Places(round ? threat : here, round ? 13 : 9, !round, places);
            if (!round && !leave) places.Add(here);
            ranked.Clear();
            foreach (Vector3 spot in places)
            {
                float range = Flat(spot - threat).magnitude;
                if (range < 3.4f || range > 17) continue;
                float walk = Flat(spot - here).magnitude;
                if (leave && walk < 1.8f) continue;
                // A way round means another bearing than the partner's.
                float angle = mate ? Vector3.Angle(mateSide, Flat(spot - threat)) : 0;
                if (round && angle < 50) continue;

                // Knees to head of a crouched sentry, seen from the player's eye.
                int hidden = 0;
                if (Blocked(eye, spot + Vector3.up * (.55f * size))) ++hidden;
                if (Blocked(eye, spot + Vector3.up * (.92f * size))) ++hidden;
                if (Blocked(eye, spot + Vector3.up * (1.18f * size))) ++hidden;
                var candidate = new Post { stand = spot, peek = spot, cover = hidden > 0 };
                if (Blocked(spot + Vector3.up * (1.36f * size), chest))
                {
                    // Nothing to shoot over: only a corner to step out of will do,
                    // or, for the wounded, just being out of sight.
                    if (hidden < 3) continue;
                    if (StepOut(spot, chest, size, out candidate.peek)) candidate.step = true;
                    else if (shelter) candidate.hide = true;
                    else continue;
                }

                float score = hidden * (shelter ? 1.4f : .7f) - walk * (shelter ? .3f : .14f)
                    - Mathf.Abs(range - 7.5f) * .12f;
                if (round) score += Mathf.Min(angle, 130) / 42;
                if (range < away - 3) score -= .6f;
                // Nor give up ground: a far corner is a way out, not a place to fight.
                if (range > away + 2) score -= (range - away - 2) * .25f;
                if (mate)
                {
                    if (Flat(spot - mateAt).sqrMagnitude < 4.4f) score -= 2;
                    if (Across(spot, mateAt, threat)) score -= 2;
                }
                ranked.Add((score, candidate));
            }
            ranked.Sort((a, b) => b.score.CompareTo(a.score));

            // A flanker pays for crossing the player's view or the partner's fire.
            System.Func<Vector3, float> price = null;
            if (round)
                price = p =>
                {
                    float cost = 0;
                    if (!Blocked(eye, p + Vector3.up * (1.18f * size))) cost += 2;
                    if (mate && Across(p, mateAt, threat)) cost += 3;
                    if (Flat(p - threat).sqrMagnitude < 16) cost += 4;
                    return cost;
                };

            for (int i = 0; i < ranked.Count && i < 6; ++i)
            {
                if (!navigation.Path(here, ranked[i].post.stand, way, price)) continue;
                float length = 0;
                for (int k = 1; k < way.Count; ++k) length += Vector3.Distance(way[k - 1], way[k]);
                if (length > (round ? 48 : shelter ? 12 : 18)) continue;
                post = ranked[i].post;
                path.Clear();
                path.AddRange(way);
                return true;
            }
            return false;
        }

        // The next place to look: near where the player was last, preferably one
        // that cannot be seen from there and that the partner is not already at.
        internal Vector3 Hiding(BastionGuard who, Vector3 last)
        {
            navigation.Places(last, 7, true, places);
            var mate = Mate(who);
            Vector3 eye = last + Vector3.up * 1.68f, best = last;
            float top = float.NegativeInfinity;
            foreach (Vector3 spot in places)
            {
                float walk = Flat(spot - who.transform.position).magnitude;
                if (walk < 2.5f) continue;
                float score = Random.value * 3 - walk * .15f;
                if (Blocked(eye, spot + Vector3.up * 1.2f)) score += 3;
                if (mate) score += Mathf.Min(Flat(spot - mate.transform.position).magnitude, 8) * .3f;
                if (score <= top) continue;
                top = score;
                best = spot;
            }
            return best;
        }
    }
}
