using System.Collections.Generic;
using UnityEngine;

namespace HelloWorldRoom
{
    // The floor as a grid of places a sentry fits, probed from the colliders
    // when play starts: walls and door frames need no authored points, and a
    // destroyed crate frees its places again. A route can be made dearer where
    // the player would see it, which is how a way round gets chosen.
    internal sealed class BastionNavigation
    {
        private const float Cell = .6f, Radius = .53f, Fit = .5f;
        private static readonly (int x, int z)[] Around =
            { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1) };

        private readonly Vector3 origin;
        private readonly int width, depth;
        private readonly bool[] floor;
        private readonly Collider[] furniture;
        private readonly float[] cost, weight;
        private readonly int[] back, seen, done, weighed;
        private readonly List<(float key, int place)> open = new(512);
        private readonly Collider[] overlaps = new Collider[16];
        private readonly RaycastHit[] obstacles = new RaycastHit[48];
        private int query;

        // `seeds` are places inside the building. Only floor joined to them
        // counts, so the empty space beyond the walls never does.
        public BastionNavigation(IEnumerable<Vector3> seeds)
        {
            Bounds area = default;
            bool any = false;
            foreach (var c in Object.FindObjectsByType<Collider>())
            {
                if (c.isTrigger) continue;
                if (!any) area = c.bounds;
                else area.Encapsulate(c.bounds);
                any = true;
            }
            origin = new Vector3(area.min.x, 0, area.min.z);
            width = Mathf.CeilToInt(area.size.x / Cell);
            depth = Mathf.CeilToInt(area.size.z / Cell);
            int count = width * depth;
            floor = new bool[count];
            furniture = new Collider[count];
            cost = new float[count];
            weight = new float[count];
            back = new int[count];
            seen = new int[count];
            done = new int[count];
            weighed = new int[count];

            var fits = new bool[count];
            for (int i = 0; i < count; ++i) fits[i] = Fits(Centre(i), out furniture[i]);

            var flood = new Queue<int>();
            void Reach(int place)
            {
                if (place < 0 || floor[place] || !fits[place]) return;
                floor[place] = true;
                flood.Enqueue(place);
            }
            foreach (var seed in seeds)
            {
                int at = Index(seed);
                for (int i = 0; i < 8 && at >= 0 && !fits[at]; ++i)
                {
                    int next = Offset(Index(seed), Around[i].x, Around[i].z);
                    if (next >= 0 && fits[next]) at = next;
                }
                Reach(at);
            }
            while (flood.Count > 0)
            {
                int at = flood.Dequeue();
                for (int i = 0; i < 4; ++i) Reach(Offset(at, Around[i].x, Around[i].z));
            }
        }

        // Sentries open doors, and neither they nor the player are walls.
        private static bool Passable(Collider c) =>
            c is CharacterController || c.TryGetComponent<BastionGuard>(out _) || c.GetComponentInParent<WolfDoor>();

        private bool Fits(Vector3 p, out Collider prop)
        {
            prop = null;
            int count = Physics.OverlapCapsuleNonAlloc(p + Vector3.up * .62f, p + Vector3.up * 1.8f, Fit,
                overlaps, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (count == overlaps.Length) return false;
            for (int i = 0; i < count; ++i)
            {
                var c = overlaps[i];
                if (Passable(c)) continue;
                // The encounter's furniture can be shot to pieces.
                if (!c.GetComponentInParent<BastionEncounter>()) return false;
                prop = c;
            }
            return true;
        }

        private int Index(Vector3 p)
        {
            int x = Mathf.FloorToInt((p.x - origin.x) / Cell), z = Mathf.FloorToInt((p.z - origin.z) / Cell);
            return x < 0 || z < 0 || x >= width || z >= depth ? -1 : z * width + x;
        }

        private int Offset(int place, int dx, int dz)
        {
            if (place < 0) return -1;
            int x = place % width + dx, z = place / width + dz;
            return x < 0 || z < 0 || x >= width || z >= depth ? -1 : z * width + x;
        }

        private Vector3 Centre(int place) =>
            origin + new Vector3((place % width + .5f) * Cell, 0, (place / width + .5f) * Cell);

        private bool Walkable(int place) => place >= 0 && floor[place] &&
            (!furniture[place] || !furniture[place].gameObject.activeInHierarchy);

        private int Nearest(Vector3 p)
        {
            int at = Index(p);
            if (Walkable(at)) return at;
            int best = -1;
            float nearest = float.PositiveInfinity;
            for (int dz = -3; dz <= 3; ++dz)
            for (int dx = -3; dx <= 3; ++dx)
            {
                int next = Offset(at, dx, dz);
                if (!Walkable(next)) continue;
                float d = (Centre(next) - p).sqrMagnitude;
                // Not a place on the far side of a wall.
                if (d >= nearest || !Clear(p, Centre(next), true, .12f)) continue;
                nearest = d;
                best = next;
            }
            return best;
        }

        // The place at `p` or next to it, if a sentry fits there.
        internal bool Near(Vector3 p, out Vector3 place)
        {
            int at = Nearest(p);
            place = at < 0 ? p : Centre(at);
            return at >= 0 && (place - p).sqrMagnitude < .8f * .8f;
        }

        // A* over the places. `penalty` raises the price of standing somewhere,
        // it is asked once for each place of one search.
        internal bool Path(Vector3 start, Vector3 goal, List<Vector3> path, System.Func<Vector3, float> penalty = null)
        {
            path.Clear();
            int from = Nearest(start), to = Nearest(goal);
            if (from < 0 || to < 0) return false;
            ++query;
            open.Clear();
            cost[from] = 0;
            back[from] = -1;
            seen[from] = query;
            Push(0, from);
            while (open.Count > 0)
            {
                int at = Pop();
                if (done[at] == query) continue;
                done[at] = query;
                if (at == to) break;
                for (int i = 0; i < 8; ++i)
                {
                    var (dx, dz) = Around[i];
                    int next = Offset(at, dx, dz);
                    if (!Walkable(next) || done[next] == query) continue;
                    // No cutting a corner.
                    if (i > 3 && (!Walkable(Offset(at, dx, 0)) || !Walkable(Offset(at, 0, dz)))) continue;
                    float step = (i > 3 ? 1.414f : 1) * Cell;
                    if (penalty != null)
                    {
                        if (weighed[next] != query)
                        {
                            weighed[next] = query;
                            weight[next] = penalty(Centre(next));
                        }
                        step *= 1 + weight[next];
                    }
                    float total = cost[at] + step;
                    if (seen[next] == query && total >= cost[next]) continue;
                    seen[next] = query;
                    cost[next] = total;
                    back[next] = at;
                    Push(total + (Centre(next) - Centre(to)).magnitude, next);
                }
            }
            if (done[to] != query) return false;
            for (int at = to; at >= 0; at = back[at]) path.Add(Centre(at));
            path.Reverse();
            if (Index(goal) == to) path[path.Count - 1] = new Vector3(goal.x, 0, goal.z);
            return true;
        }

        private void Push(float key, int place)
        {
            open.Add((key, place));
            for (int i = open.Count - 1; i > 0;)
            {
                int up = (i - 1) / 2;
                if (open[up].key <= open[i].key) break;
                (open[up], open[i]) = (open[i], open[up]);
                i = up;
            }
        }

        private int Pop()
        {
            int result = open[0].place, last = open.Count - 1;
            open[0] = open[last];
            open.RemoveAt(last);
            for (int i = 0; ;)
            {
                int child = i * 2 + 1;
                if (child >= open.Count) break;
                if (child + 1 < open.Count && open[child + 1].key < open[child].key) ++child;
                if (open[i].key <= open[child].key) break;
                (open[i], open[child]) = (open[child], open[i]);
                i = child;
            }
            return result;
        }

        // Places around `centre`. `edges` keeps those beside a wall or a crate,
        // which is where cover is.
        internal void Places(Vector3 centre, float radius, bool edges, List<Vector3> result)
        {
            result.Clear();
            int at = Index(centre), reach = Mathf.CeilToInt(radius / Cell);
            for (int dz = -reach; dz <= reach; ++dz)
            for (int dx = -reach; dx <= reach; ++dx)
            {
                int place = Offset(at, dx, dz);
                if (!Walkable(place) || (dx * dx + dz * dz) * Cell * Cell > radius * radius) continue;
                if (edges && Walkable(Offset(place, 1, 0)) && Walkable(Offset(place, -1, 0)) &&
                    Walkable(Offset(place, 0, 1)) && Walkable(Offset(place, 0, -1))) continue;
                result.Add(Centre(place));
            }
        }

        // An overlap at the start only counts when the move goes further in.
        private static bool Leaving(in RaycastHit hit, Vector3 from, Vector3 direction) =>
            hit.distance <= 0 && Vector3.Dot(direction, hit.collider.bounds.ClosestPoint(from) - from) <= .01f;

        // Doors can be planned through, but never walked or fired through.
        internal bool Clear(Vector3 a, Vector3 b, bool doors = true, float radius = Radius)
        {
            Vector3 line = b - a;
            float length = line.magnitude;
            if (length < .01f) return true;
            Vector3 from = a + Vector3.up * .62f, direction = line / length;
            int n = Physics.SphereCastNonAlloc(from, radius, direction,
                obstacles, length, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (n == obstacles.Length) return false;
            for (int i = 0; i < n; ++i)
            {
                var c = obstacles[i].collider;
                if (c is CharacterController || c.TryGetComponent<BastionGuard>(out _)) continue;
                if (doors && c.GetComponentInParent<WolfDoor>()) continue;
                if (Leaving(obstacles[i], from, direction)) continue;
                return false;
            }
            return true;
        }

        internal bool Step(BastionGuard guard, Vector3 move, ref float doorTime)
        {
            float distance = move.magnitude;
            if (distance < 1e-5f) return true;
            Vector3 direction = move / distance, from = guard.transform.position + Vector3.up * .62f;
            int n = Physics.SphereCastNonAlloc(from, .45f, direction,
                obstacles, distance + .06f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; ++i)
            {
                var item = obstacles[i].collider;
                if (item.gameObject == guard.gameObject) continue;
                if (Leaving(obstacles[i], from, direction)) continue;
                if (Time.time >= doorTime && item.GetComponentInParent<WolfDoor>() is WolfDoor door && !door.IsLocked)
                {
                    door.Use();
                    doorTime = Time.time + 2.2f;
                }
                return false;
            }
            guard.transform.position += move;
            return true;
        }
    }
}
