using System.Collections.Generic;
using UnityEngine;

namespace HelloWorldRoom
{
    // Getting about. A sentry speeds up and slows down instead of snapping,
    // backs off and side-steps with the carbine on the player, and standing
    // only brings its feet round once the torso has twisted far enough.
    public sealed partial class BastionGuard
    {
        private readonly List<Vector3> path = new(128);
        private Vector3 pathGoal, velocity, wanted;
        private int pathStep;
        private float stuck, doorTime, facing, replanAt;
        private bool turning;

        private float Size => transform.lossyScale.y;

        // One frame toward `goal` at `pace` guard units a second. True once there.
        private bool Travel(Vector3 goal, float pace, float dt)
        {
            Vector3 here = transform.position;
            float remaining = BastionSquad.Flat(goal - here).magnitude;
            if (remaining < .2f) return true;
            if (stuck > 2.5f)
            {
                // Give up rather than walk on the spot.
                stuck = 0;
                path.Clear();
                return true;
            }
            // Again for a new goal, or once when something has been in the way.
            if (path.Count == 0 && Time.time >= replanAt || BastionSquad.Flat(goal - pathGoal).sqrMagnitude > .2f ||
                stuck > .9f && stuck - dt <= .9f)
            {
                replanAt = Time.time + .5f;
                navigation.Path(here, goal, path);
                pathGoal = goal;
                pathStep = 0;
            }

            // The furthest of the next few places it can walk straight to.
            Vector3 next = goal;
            if (path.Count > 0)
            {
                while (pathStep < path.Count - 1 && BastionSquad.Flat(path[pathStep] - here).sqrMagnitude < .15f)
                    ++pathStep;
                next = path[pathStep];
                for (int i = Mathf.Min(pathStep + 5, path.Count - 1); i > pathStep; --i)
                {
                    if (!navigation.Clear(here, path[i], true, .45f)) continue;
                    next = path[pathStep = i];
                    break;
                }
            }

            Vector3 direction = BastionSquad.Flat(next - here).normalized;
            float off = Vector3.Angle(transform.forward, direction);
            float ease = off < 60 ? 1 : off < 120 ? .8f : .68f;     // sideways, backwards
            if (badLeg != 0) ease *= .42f;
            // Brake so as to stop on the place.
            wanted = direction * Mathf.Min(pace * ease * Size, Mathf.Sqrt(12 * remaining));
            return false;
        }

        private void Walk(float dt)
        {
            if (grounded) return;
            // The rush goes off like a start, not like a stroll.
            velocity = Vector3.MoveTowards(velocity, wanted,
                (state == State.Storm ? 16 : wanted.sqrMagnitude > velocity.sqrMagnitude ? 7 : 12) * dt);
            if (velocity.sqrMagnitude > .001f)
            {
                if (navigation.Step(this, velocity * dt, ref doorTime)) stuck = 0;
                else
                {
                    velocity = Vector3.zero;
                    stuck += dt;
                }
            }

            float speed = velocity.magnitude, want = facing;
            if (watching) want = Yaw(focus - transform.position, facing);
            else if (speed > .3f) want = Yaw(velocity, facing);
            else if (state is State.Search or State.Fight or State.Stack) want = Yaw(focus - transform.position, facing);
            float off = Mathf.Abs(Mathf.DeltaAngle(facing, want));
            // Standing, the torso follows first and the feet come round after.
            if (speed > .3f || off > 40) turning = true;
            else if (off < 5) turning = false;
            if (turning) facing = Mathf.MoveTowardsAngle(facing, want, (speed > 3 ? 420 : 230) * dt);
            transform.rotation = Quaternion.Euler(0, facing, 0);
        }

        private static float Yaw(Vector3 direction, float otherwise) =>
            direction.x * direction.x + direction.z * direction.z < .01f
                ? otherwise
                : Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
    }
}
