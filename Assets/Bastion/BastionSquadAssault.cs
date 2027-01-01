using System.Collections.Generic;
using UnityEngine;

namespace HelloWorldRoom
{
    // Going in after him. When he drops out of sight and stays out, both come
    // up to the way in, one gives the word, the other rushes through while the
    // first shoots past it, then follows him in to the other side.
    internal sealed partial class BastionSquad
    {
        private enum Stage { Idle, Stacking, Word, Entering }

        private readonly List<(Bounds shut, WolfDoor door)> doors = new();
        private readonly List<Vector3> route = new(128), spots = new(256);
        private Stage stage;
        private BastionGuard entry, cover;
        private WolfDoor entryDoor;
        private Vector3 mouth, inward, target, inside, second, heading;
        private float seenAt = -100, clueAt = -100, nextAssault, startedAt, readyAt, goAt, patience = 2.6f;
        private bool coverSees, opened, fired;

        private const float Eye = 2.2f;

        private void Survey()
        {
            foreach (var door in Object.FindObjectsByType<WolfDoor>())
            {
                Bounds shut = default;
                bool any = false;
                foreach (var c in door.GetComponentsInChildren<Collider>())
                {
                    if (any) shut.Encapsulate(c.bounds);
                    else shut = c.bounds;
                    any = true;
                }
                if (any) doors.Add((shut, door));
            }
        }

        // One of them has him in sight this frame.
        internal void Spotted(Vector3 velocity)
        {
            if (Time.time - seenAt > .5f) patience = Random.Range(2.2f, 3.6f);
            seenAt = Time.time;
            heading = velocity;
        }

        internal void Reset()
        {
            stage = Stage.Idle;
            seenAt = clueAt = -100;
            nextAssault = Time.time + 4;
        }

        internal bool Rushing => stage == Stage.Entering || stage == Stage.Word && opened;

        // A door does not shut on whoever is in the way through, or on whoever
        // fell there.
        internal void HoldDoors()
        {
            foreach (var (shut, door) in doors)
                foreach (var guard in guards)
                {
                    if (!guard.isActiveAndEnabled) continue;
                    Vector3 off = Flat(guard.transform.position - shut.center);
                    float reach = guard.Fallen ? 1.9f : .9f;
                    if (Mathf.Abs(off.x) < shut.extents.x + (shut.size.x < shut.size.z ? reach : 0) &&
                        Mathf.Abs(off.z) < shut.extents.z + (shut.size.z < shut.size.x ? reach : 0))
                        door.HoldOpen();
                }
        }

        public void Tick()
        {
            HoldDoors();
            switch (stage)
            {
                case Stage.Idle:
                    Consider();
                    return;
                case Stage.Stacking:
                    if (!entry.Stacking || cover && cover.Sees) Finish();
                    else if (entry.Staged)
                    {
                        if (readyAt == 0) readyAt = Time.time;
                        if (!cover || cover.Staged || Time.time - readyAt > 1.5f) Word();
                    }
                    else if (Time.time - startedAt > 9) Finish();
                    return;
                case Stage.Word:
                    if (!entry.Stacking) Finish();
                    else
                    {
                        // The door is on its way before they are, and the first
                        // rounds go through it before the man does.
                        if (entryDoor && !opened && Time.time >= goAt - .6f)
                        {
                            opened = true;
                            entryDoor.Use();
                        }
                        if (cover && coverSees && !fired && Time.time >= goAt - .3f)
                        {
                            fired = true;
                            cover.CoverFire(1.1f, mouth);
                        }
                        if (Time.time < goAt) return;
                        entry.Storm(inside, mouth, inward, target);
                        stage = Stage.Entering;
                    }
                    return;
                case Stage.Entering:
                    if (cover && cover.Stacking && Time.time >= goAt + 1.15f)
                        cover.Storm(second, mouth, inward, target);
                    if (Time.time > goAt + 8 || !entry.Storming && (!cover || !cover.Storming && !cover.Stacking))
                        Finish();
                    return;
            }
        }

        private void Word()
        {
            stage = Stage.Word;
            goAt = Time.time + .8f;
            opened = fired = false;
            (cover ? cover : entry).Order();
        }

        private void Finish()
        {
            stage = Stage.Idle;
            nextAssault = Time.time + 11;
            if (entry) entry.StandDown();
            if (cover) cover.StandDown();
        }

        private void Consider()
        {
            float quiet = Time.time - clueAt;
            if (Time.time < nextAssault || seenAt < 0 || quiet < patience || quiet > 14) return;
            BastionGuard first = null, other = null;
            float best = float.PositiveInfinity;
            Vector3 clue = default;
            float freshest = float.NegativeInfinity;
            foreach (var guard in guards)
            {
                if (!guard.isActiveAndEnabled || !guard.Able) continue;
                if (guard.Sees) return;
                if (guard.Engaged && guard.KnownAt > freshest)
                {
                    freshest = guard.KnownAt;
                    clue = guard.Known;
                }
            }
            if (float.IsNegativeInfinity(freshest)) return;

            // Where he was going, not only where he was last.
            Vector3 ahead = clue + Vector3.ClampMagnitude(heading * .7f, 3);
            if (clueAt - seenAt < .1f && navigation.Clear(clue, ahead, true, .3f)) clue = ahead;

            foreach (var guard in guards)
            {
                if (!guard.isActiveAndEnabled || !guard.Able || !guard.Engaged) continue;
                if (guard.Lame || guard.Health <= 40 || !navigation.Path(guard.transform.position, clue, route)) continue;
                float length = Length(route);
                if (length >= best || length > 28) continue;
                best = length;
                first = guard;
            }
            if (!first) return;
            foreach (var guard in guards)
                if (guard != first && guard.isActiveAndEnabled && guard.Able && guard.Engaged) other = guard;
            // On its own it is slower to go in.
            if (!other && quiet < 6) return;

            if (!Draw(first, other, clue))
            {
                nextAssault = Time.time + 2;
                return;
            }
            entry = first;
            cover = other;
            stage = Stage.Stacking;
            startedAt = Time.time;
            readyAt = 0;
        }

        // The way in and everybody's place around it.
        private bool Draw(BastionGuard first, BastionGuard other, Vector3 clue)
        {
            target = clue;
            if (!navigation.Path(first.transform.position, target, route) || route.Count < 3) return false;
            entryDoor = null;
            for (int i = 1; i < route.Count && !entryDoor; ++i)
                foreach (var (shut, door) in doors)
                {
                    if (!Crosses(route[i - 1], route[i], shut)) continue;
                    entryDoor = door;
                    mouth = new Vector3(shut.center.x, 0, shut.center.z);
                    Vector3 normal = shut.size.x < shut.size.z ? Vector3.right : Vector3.forward;
                    inward = Vector3.Dot(target - mouth, normal) > 0 ? normal : -normal;
                    break;
                }

            Vector3 back = default;
            if (entryDoor) back = mouth - inward * 1.1f;
            else
            {
                // No door: the first step from which he would be in view.
                Vector3 chest = target + Vector3.up * 1.2f;
                int open = 0;
                while (open < route.Count && Walled(route[open] + Vector3.up * Eye, chest)) ++open;
                if (open == 0 || open >= route.Count) return false;
                mouth = route[open];
                inward = Flat(target - route[open - 1]).normalized;
                float walked = 0;
                int at = open;
                while (at > 0 && walked < 1.2f)
                {
                    walked += Vector3.Distance(route[at], route[at - 1]);
                    --at;
                }
                back = route[at];
            }

            Vector3 across = Vector3.Cross(Vector3.up, inward);
            float wide = entryDoor ? 2.1f : .9f;
            if (!Beside(first, back, across, new[] { wide, -wide, wide * .7f, -wide * .7f, 0 }, out var stack))
                return false;
            float side = Vector3.Dot(stack - mouth, across) >= 0 ? 1 : -1;

            coverSees = false;
            if (other)
            {
                // Back from the way in with a view through it, else the other jamb.
                Vector3 beyond = mouth + inward * 1.4f + Vector3.up * 1.2f;
                foreach (float far in new[] { 3.2f, 4.8f, 2.2f })
                foreach (float off in new[] { -side * 1.1f, 0, side * 1.1f })
                {
                    if (coverSees) break;
                    Vector3 p = mouth - inward * far + across * off;
                    if (!navigation.Near(p, out var place) || Flat(place - stack).sqrMagnitude < 2.6f ||
                        Walled(place + Vector3.up * Eye, beyond) ||
                        !navigation.Path(other.transform.position, place, route) || Length(route) > 18) continue;
                    coverSees = true;
                    hold = place;
                }
                if (!coverSees && !Beside(other, back, across,
                        new[] { -side * wide, -side * wide * .7f, -side * 1.3f }, out hold)) other = null;
            }

            inside = Deep(-side);
            second = Deep(side);
            first.Stack(stack, mouth + inward * .8f);
            if (other) other.Stack(hold, mouth + inward * .8f);
            return true;
        }

        private Vector3 hold;

        private bool Beside(BastionGuard who, Vector3 from, Vector3 across, float[] offsets, out Vector3 spot)
        {
            // Best out of his sight; failing that anywhere there is room.
            foreach (bool hidden in new[] { true, false })
                foreach (float off in offsets)
                {
                    if (!navigation.Near(from + across * off, out spot)) continue;
                    if (hidden && !Walled(target + Vector3.up * 1.68f, spot + Vector3.up * 1.6f)) continue;
                    if (navigation.Path(who.transform.position, spot, route) && Length(route) < 24) return true;
                }
            spot = default;
            return false;
        }

        // A place well inside, to one side of the way in, that sees where he was.
        private Vector3 Deep(float side)
        {
            navigation.Places(mouth + inward * 2.6f, 2.8f, false, spots);
            Vector3 across = Vector3.Cross(Vector3.up, inward), chest = target + Vector3.up * 1.2f;
            Vector3 best = mouth + inward * 2;
            float top = float.NegativeInfinity;
            foreach (Vector3 p in spots)
            {
                float depth = Vector3.Dot(p - mouth, inward), off = Vector3.Dot(p - mouth, across) * side;
                if (depth < .9f || !navigation.Clear(mouth + inward * .9f, p, true, .45f)) continue;
                float range = Flat(p - target).magnitude;
                float score = Mathf.Clamp(off, -1, 2.4f) * .8f - Mathf.Abs(depth - 2.4f) * .25f;
                if (!Walled(p + Vector3.up * Eye, chest)) score += 2;
                if (range < 1.6f) score -= 1.5f;
                if (score <= top) continue;
                top = score;
                best = p;
            }
            return best;
        }

        // Sight with every door taken as open.
        private bool Walled(Vector3 a, Vector3 b)
        {
            Vector3 line = b - a;
            int n = Physics.RaycastNonAlloc(a, line, hits, line.magnitude,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; ++i)
            {
                var c = hits[i].collider;
                if (c is not CharacterController && !c.TryGetComponent<BastionGuard>(out _) &&
                    !c.GetComponentInParent<WolfDoor>()) return true;
            }
            return false;
        }

        private static bool Crosses(Vector3 a, Vector3 b, Bounds shut)
        {
            a.y = b.y = shut.center.y;
            shut.Expand(new Vector3(.2f, 0, .2f));
            Vector3 line = b - a;
            return shut.IntersectRay(new Ray(a, line), out float distance) && distance <= line.magnitude;
        }

        private static float Length(List<Vector3> way)
        {
            float length = 0;
            for (int i = 1; i < way.Count; ++i) length += Vector3.Distance(way[i - 1], way[i]);
            return length;
        }
    }
}
