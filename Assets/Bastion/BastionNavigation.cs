using UnityEngine;

namespace HelloWorldRoom
{
    // Short visibility graph for the two doorways and the two corners of the T.
    // These are waypoints on the existing floor, never teleport destinations.
    internal sealed class BastionNavigation
    {
        private const float Radius = .53f;
        private static readonly Vector3[] Points =
        {
            new(0,0,-1.7f), new(0,0,1.7f), new(0,0,6.45f), new(0,0,9.9f),
            new(-3.55f,0,1.48f), new(3.55f,0,1.48f), new(-3.55f,0,6.7f), new(3.55f,0,6.7f),
            new(-3.64f,0,2.4f), new(3.64f,0,2.4f), new(-3.64f,0,5.78f), new(3.64f,0,5.78f),
            new(-1.85f,0,-1.33f), new(-2.87f,0,-6.14f), new(2.94f,0,-3.36f),
            new(-2.98f,0,9.72f), new(2.98f,0,9.72f), new(0,0,13.55f),
            new(6.96f,0,1.45f), new(6.96f,0,6.69f), new(7.05f,0,-1.45f), new(7.05f,0,9.7f),
            new(9.8f,0,4.09f), new(10.3f,0,-7.7f), new(9.7f,0,16.2f), new(-11,0,4.09f)
        };

        private readonly RaycastHit[] obstacles = new RaycastHit[48];
        private readonly float[,] edges = new float[Points.Length, Points.Length];
        private readonly float[] costs = new float[Points.Length];
        private readonly int[] first = new int[Points.Length];
        private readonly bool[] visited = new bool[Points.Length];

        public BastionNavigation()
        {
            for (int i = 0; i < Points.Length; ++i)
                for (int j = 0; j < i; ++j)
                    if (Clear(Points[i], Points[j]))
                        edges[i,j] = edges[j,i] = Vector3.Distance(Points[i], Points[j]);
        }

        // Doors can be planned through, but never walked or fired through.
        internal bool Clear(Vector3 a, Vector3 b, bool doors = true, float radius = Radius)
        {
            Vector3 line = b - a;
            float length = line.magnitude;
            if (length < .01f) return true;
            int n = Physics.SphereCastNonAlloc(a + Vector3.up * .62f, radius, line / length,
                obstacles, length, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (n == obstacles.Length) return false;
            for (int i = 0; i < n; ++i)
            {
                var c = obstacles[i].collider;
                if (c is CharacterController || c.TryGetComponent<BastionGuard>(out _)) continue;
                if (doors && c.GetComponentInParent<WolfDoor>()) continue;
                return false;
            }
            return true;
        }

        // Return just the next visible turn. Re-evaluating the direct route
        // allows a shortcut as soon as a blocking crate has been destroyed.
        internal Vector3 Next(Vector3 from, Vector3 to)
        {
            // The player's radius is smaller than the guard's. A position
            // against a wall is still reachable within search distance.
            bool Reach(Vector3 a) => Clear(a, Vector3.MoveTowards(to, a, .31f));
            if (Reach(from)) return to;
            for (int i = 0; i < Points.Length; ++i)
            {
                visited[i] = false;
                first[i] = i;
                costs[i] = Clear(from, Points[i]) ? Vector3.Distance(from, Points[i]) : float.PositiveInfinity;
            }
            float best = float.PositiveInfinity;
            Vector3 next = from;
            while (true)
            {
                int k = -1;
                for (int i = 0; i < costs.Length; ++i)
                    if (!visited[i] && costs[i] < best && (k < 0 || costs[i] < costs[k])) k = i;
                if (k < 0) return next;
                visited[k] = true;
                float total = costs[k] + Vector3.Distance(Points[k], to);
                if (total < best && Reach(Points[k]))
                {
                    best = total;
                    next = Points[first[k]];
                }
                for (int i = 0; i < costs.Length; ++i)
                {
                    float d = edges[k,i];
                    if (d <= 0 || costs[i] <= costs[k] + d) continue;
                    costs[i] = costs[k] + d;
                    first[i] = first[k];
                }
            }
        }

        internal bool Step(BastionGuard guard, Vector3 direction, float distance, ref float doorTime)
        {
            int n = Physics.SphereCastNonAlloc(guard.transform.position + Vector3.up * .62f, .49f, direction,
                obstacles, distance + .06f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; ++i)
            {
                var item = obstacles[i].collider;
                if (item.gameObject == guard.gameObject) continue;
                if (Time.time >= doorTime && item.GetComponentInParent<WolfDoor>() is WolfDoor door && !door.IsLocked)
                {
                    door.Use();
                    doorTime = Time.time + 2.2f;
                }
                return false;
            }
            guard.transform.position += direction * distance;
            return true;
        }

        internal bool Cover(Vector3 here, Vector3 target, out Vector3 cover, out Vector3 peek)
        {
            cover = peek = here;
            float best = 11;
            foreach (Vector3 spot in Points)
            {
                float distance = Vector3.Distance(here, spot);
                if (distance < .8f || distance > best || (target - spot).sqrMagnitude < 8) continue;
                if (Physics.CheckSphere(spot + Vector3.up * .62f, .48f, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore)) continue;
                if (!Clear(here, spot, false) || !Hidden(spot, target)) continue;
                // Find the edge of actual occlusion along the retreat line.
                Vector3 safe = spot, exposed = here;
                for (int i = 0; i < 5; ++i)
                {
                    var mid = (safe + exposed) * .5f;
                    if (Hidden(mid, target)) safe = mid;
                    else exposed = mid;
                }
                var candidate = Vector3.MoveTowards(exposed, here, .75f);
                if (Hidden(candidate, target) || (candidate - spot).sqrMagnitude < .35f) continue;
                best = distance;
                cover = spot;
                peek = candidate;
            }
            return best < 11;
        }

        private bool Hidden(Vector3 point, Vector3 target)
        {
            Vector3 origin = point + Vector3.up * 2.08f;
            Vector3 ray = target + Vector3.up * 1.36f - origin;
            int n = Physics.RaycastNonAlloc(origin, ray, obstacles, ray.magnitude,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; ++i)
            {
                var c = obstacles[i].collider;
                if (c is not CharacterController && !c.TryGetComponent<BastionGuard>(out _)) return true;
            }
            return false;
        }
    }
}
