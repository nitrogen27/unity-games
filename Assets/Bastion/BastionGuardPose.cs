using UnityEngine;

namespace HelloWorldRoom
{
    // The body, posed each frame on the rigid pieces that the meshes, hit tests
    // and wounds use. A foot stays where it landed until its next step, so
    // nothing slides. Lengths are in the guard's local metre scale.
    public sealed partial class BastionGuard
    {
        [System.Serializable]
        private struct Limb
        {
            public Transform thigh, gaiter, boot, sleeve, cuff, glove;
        }

        private struct Foot
        {
            public Vector3 at, from;        // on the floor, world
            public float yaw, fromYaw;      // world degrees
            public float swing, lift, kick;
            public bool air;
        }

        private const float ThighLength = .431f, ArmLength = .319f;

        private Foot port, starboard;       // left and right
        private float gait, walkWeight, runWeight, crouchWeight, aimWeight, twist;
        private float aimYaw, aimPitch, aimYawSpeed, aimPitchSpeed;
        private float recoil, flinch, gesture = 1;
        private Vector3 shove;              // the way the last round pushed it
        private bool walking, planted;
        // How far the carbine has had to give way to a wall: 0 as the pose has
        // it, up to .45 drawn back and in toward the middle, still on target,
        // beyond that stood up.
        private float barred;
        private readonly RaycastHit[] contact = new RaycastHit[8];
        private readonly Collider[] touched = new Collider[16];

        private void Plant()
        {
            planted = true;
            facing = transform.eulerAngles.y;
            gait = Mathf.Repeat(phase / (2 * Mathf.PI), 1);
            port = starboard = default;
            port.at = Home(-1);
            starboard.at = Home(1);
            port.yaw = facing - 9;
            starboard.yaw = facing + 9;
        }

        // Where a standing foot wants to be: feet level at ease, the left one
        // forward behind the carbine, wide apart front to back down on a knee.
        private Vector3 Home(int side)
        {
            float x = side * (.14f + .035f * aimWeight + .02f * crouchWeight);
            float z = Mathf.Lerp(side * .025f, side < 0 ? .14f : -.11f, aimWeight);
            z = Mathf.Lerp(z, side < 0 ? .22f : -.25f, crouchWeight);
            Vector3 point = transform.TransformPoint(x, 0, z);
            point.y = transform.position.y;
            return Inside(point);
        }

        // A place for a boot: drawn in to this side of anything in the way.
        private Vector3 Inside(Vector3 point)
        {
            Vector3 axis = transform.position + Vector3.up * .3f;
            Vector3 line = point - transform.position;
            float length = line.magnitude;
            if (length < .05f) return point;
            line /= length;
            int n = Physics.SphereCastNonAlloc(axis, .06f * Size, line, contact, length + .08f * Size,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; ++i)
            {
                var c = contact[i].collider;
                if (c is CharacterController || c.TryGetComponent<BastionGuard>(out _)) continue;
                length = Mathf.Min(length, Mathf.Max(0, contact[i].distance - .08f * Size));
            }
            return transform.position + line * length;
        }

        private void Legs(float dt)
        {
            float speed = velocity.magnitude / Size;
            bool moving = speed > (walking ? .08f : .2f);
            Vector3 way = moving ? velocity.normalized : transform.forward;
            // Shorter steps sideways, crouched or lame.
            float stride = badLeg != 0 ? .9f : Mathf.Lerp(1.12f, 2.1f, runWeight);
            stride *= Mathf.Lerp(.62f, 1, Mathf.Abs(Vector3.Dot(way, transform.forward)));
            stride *= Mathf.Lerp(1, .74f, crouchWeight) * Size;
            float stance = Mathf.Lerp(.62f, .4f, runWeight);

            if (moving && !walking)
            {
                // Lead off with the foot that is behind.
                bool leftFirst = Vector3.Dot(port.at - starboard.at, way) < 0;
                gait = Mathf.Repeat(stance - (leftFirst ? 0 : .5f), 1);
            }
            else if (!moving && walking)
            {
                Ground(ref port);
                Ground(ref starboard);
            }
            walking = moving;

            if (walking)
            {
                // A foot left far behind, as when it turns back on itself, comes
                // up early; while the other is still in the air the steps quicken.
                float hurry = 1;
                if (!port.air && LeftBehind(port, way))
                {
                    if (starboard.air) hurry = 3;
                    else gait = stance;
                }
                else if (!starboard.air && LeftBehind(starboard, way))
                {
                    if (port.air) hurry = 3;
                    else gait = Mathf.Repeat(stance - .5f, 1);
                }
                gait = Mathf.Repeat(gait + hurry * velocity.magnitude * dt / stride, 1);
                Stride(ref port, starboard.at, -1, gait, stance, stride, way);
                Stride(ref starboard, port.at, 1, Mathf.Repeat(gait + .5f, 1), stance, stride, way);
            }
            else
            {
                Shuffle(ref port, starboard, -1, dt);
                Shuffle(ref starboard, port, 1, dt);
            }
        }

        // How far it is to something solid straight ahead, at knee and chest.
        private float Ahead(float most)
        {
            foreach (float height in new[] { .45f, 1.5f })
            {
                int n = Physics.SphereCastNonAlloc(transform.position + Vector3.up * (height * Size * .8f), .12f * Size,
                    transform.forward, contact, most, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < n; ++i)
                {
                    var c = contact[i].collider;
                    if (c is CharacterController || c.TryGetComponent<BastionGuard>(out _)) continue;
                    most = Mathf.Min(most, contact[i].distance);
                }
            }
            return most;
        }

        private float Trailing(in Foot foot) => BastionSquad.Flat(foot.at - transform.position).magnitude / Size;

        // Behind where the body is going, not merely planted well ahead of it.
        private bool LeftBehind(in Foot foot, Vector3 way) =>
            Vector3.Dot(BastionSquad.Flat(transform.position - foot.at), way) > .46f * Size || Trailing(foot) > .62f;

        // Stopped mid step: finish it from where the foot is now.
        private static void Ground(ref Foot foot)
        {
            if (!foot.air) return;
            foot.from = foot.at;
            foot.fromYaw = foot.yaw;
            foot.kick = foot.lift;
            foot.swing = 0;
        }

        private void Stride(ref Foot foot, Vector3 other, int side, float cycle, float stance, float stride, Vector3 way)
        {
            if (cycle < stance)
            {
                foot.air = false;
                foot.lift = 0;
                return;
            }
            if (!foot.air)
            {
                foot.air = true;
                foot.from = foot.at;
                foot.fromYaw = foot.yaw;
            }
            float u = (cycle - stance) / (1 - stance);
            // Where the body will be when it lands, plus half of the ground the
            // body covers while it stands.
            float lead = (1 - cycle) * stride + stance * stride * .5f;
            // Pulling up, it does not step further than it is going to get.
            if (wanted.sqrMagnitude < .01f)
                lead = Mathf.Min(lead, velocity.sqrMagnitude / 24 + .14f * Size);
            Vector3 land = transform.position + way * lead + transform.right * (side * .13f * Size);
            land = Inside(land);
            // Never across the other leg.
            float apart = Vector3.Dot(land - other, transform.right) * side;
            if (apart < .11f * Size) land += transform.right * (side * (.11f * Size - apart));
            foot.at = Vector3.Lerp(foot.from, land, Mathf.SmoothStep(0, 1, u));
            foot.yaw = Mathf.LerpAngle(foot.fromYaw, facing + side * 7, u);
            foot.lift = Mathf.Sin(Mathf.PI * u) * Mathf.Lerp(.085f, .2f, runWeight) * (side == badLeg ? .4f : 1);
            foot.swing = u;
        }

        // Standing: one foot at a time steps back under the body once it is left
        // behind or turned too far.
        private void Shuffle(ref Foot foot, in Foot other, int side, float dt)
        {
            Vector3 home = Home(side);
            float yaw = facing + side * 9;
            if (foot.air)
            {
                // Left far behind, as after a run, it is gathered in quicker.
                float quick = Vector3.Distance(foot.from, home) > .45f * Size ? .16f : .24f;
                foot.swing = Mathf.Min(1, foot.swing + dt / quick);
                foot.at = Vector3.Lerp(foot.from, home, Mathf.SmoothStep(0, 1, foot.swing));
                foot.yaw = Mathf.LerpAngle(foot.fromYaw, yaw, foot.swing);
                foot.lift = Mathf.Max(Mathf.Sin(Mathf.PI * foot.swing) * .065f, foot.kick * (1 - foot.swing));
                if (foot.swing < 1) return;
                foot.air = false;
                foot.lift = foot.kick = 0;
                return;
            }
            if (other.air) return;
            float off = Astray(foot, side);
            if (off < .17f || off < Astray(other, -side)) return;
            foot.air = true;
            foot.from = foot.at;
            foot.fromYaw = foot.yaw;
            foot.swing = foot.kick = 0;
        }

        private float Astray(in Foot foot, int side) =>
            Vector3.Distance(foot.at, Home(side)) / Size + Mathf.Abs(Mathf.DeltaAngle(foot.yaw, facing + side * 9)) / 220;

        private void Animate(float dt)
        {
            float speed = velocity.magnitude / Size;
            float ease = 1 - Mathf.Exp(-9 * dt);
            bool running = speed > 1.8f && !aiming;
            walkWeight = Mathf.Lerp(walkWeight, Mathf.Clamp01(speed / .9f), ease);
            runWeight = Mathf.Lerp(runWeight, Mathf.InverseLerp(1.6f, 2.8f, speed), ease);
            // Face to a wall there is no room for a knee or for leaning.
            float room = grounded ? 1 : Mathf.InverseLerp(.5f, .95f, Ahead(1));
            // Nor down on a knee until the feet are back under it.
            if (!grounded && (Trailing(port) > .42f || Trailing(starboard) > .42f)) room = Mathf.Min(room, .25f);
            crouchWeight = Mathf.Lerp(crouchWeight, grounded ? 0 : Mathf.Min(stoop, room),
                1 - Mathf.Exp(-7 * dt));
            aimWeight = Mathf.MoveTowards(aimWeight, aiming && !running && reload <= 0 && hurt < .3f ? 1 : 0, 3.2f * dt);
            Legs(dt);

            float down = Mathf.SmoothStep(0, 1, fall), dead = Mathf.SmoothStep(0, 1, collapse);
            float drop = Mathf.SmoothStep(0, 1, Mathf.Clamp01(fall * 1.36f));
            float breath = Mathf.Sin(Time.time * 2.7f + phase);

            // The target as the shoulder sees it, relative to the feet's heading.
            Vector3 to = transform.InverseTransformPoint(focus) -
                new Vector3(.12f, Mathf.Lerp(1.33f - .35f * crouchWeight, .62f, fall), 0);
            float flat = Mathf.Max(.5f, new Vector2(to.x, to.z).magnitude);
            float wantYaw = Mathf.Clamp(Mathf.Atan2(to.x, to.z), -1.15f, 1.15f);
            float wantPitch = Mathf.Clamp(Mathf.Atan2(to.y, flat), -.8f, .8f);
            // The carbine chases the target on a damped spring.
            aimYaw = Spring(aimYaw, ref aimYawSpeed, aimWeight > .05f ? wantYaw : 0, .085f, dt);
            aimPitch = Spring(aimPitch, ref aimPitchSpeed, aimWeight > .05f ? wantPitch : 0, .085f, dt);

            // Pelvis: lowest with both feet down when walking, highest in flight
            // when running, and carried over the foot it stands on.
            float beat = 4 * Mathf.PI * (gait - Mathf.Lerp(.06f, .2f, runWeight));
            float bob = -Mathf.Cos(beat) * Mathf.Lerp(.017f, .034f, runWeight) * walkWeight;
            float sway = -Mathf.Sin(2 * Mathf.PI * (gait - .06f)) * Mathf.Lerp(.026f, .01f, runWeight) * walkWeight;
            float limp = badLeg == 0 ? 0 : walkWeight * Mathf.Max(0, -badLeg * Mathf.Cos(2 * Mathf.PI * gait));
            float height = Mathf.Lerp(.912f, .882f, walkWeight) - .02f * runWeight;
            height = Mathf.Lerp(height, Mathf.Lerp(.52f, .68f, walkWeight), crouchWeight);
            height += bob + .003f * breath - .05f * hurt - .09f * limp;

            float lean = .045f + .06f * walkWeight + .19f * runWeight + Mathf.Lerp(.4f, .17f, aimWeight) * crouchWeight;
            lean += .06f * aimWeight + .012f * breath + .14f * hurt + .09f * limp - .3f * aimPitch * aimWeight;
            lean *= Mathf.Lerp(.35f, 1, room);
            lean += .34f * shove.z * flinch * flinch;
            // Bladed behind the carbine, otherwise turning with the stride.
            float turn = Mathf.Lerp(.07f * Mathf.Cos(2 * Mathf.PI * gait) * walkWeight,
                Mathf.Clamp(aimYaw + .34f, -.96f, .96f), aimWeight);
            twist = Mathf.Lerp(twist, turn, 1 - Mathf.Exp(-12 * dt));
            float roll = .025f * Mathf.Sin(2 * Mathf.PI * gait) * walkWeight + .14f * limp * badLeg
                + .1f * hurt * hitSide - .24f * shove.x * flinch * flinch;

            var hips = new Vector3(sway, height, -.028f * walkWeight - .045f * crouchWeight);
            var trunk = Angles(lean, twist, roll);
            // Let the pelvis sink rather than lift a planted foot off the floor,
            // but no further than into a lunge.
            float lowest = hips.y - .2f;
            hips.y = Reach(hips, trunk, port, -1);
            hips.y = Mathf.Max(lowest, Reach(hips, trunk, starboard, 1));

            float seated = Mathf.Clamp(Mathf.Atan2(to.x, to.z), -.97f, .97f) * aimWeight;
            jacket.localPosition = Vector3.Lerp(hips, new Vector3(0, .185f + .026f * dead, -.06f), drop);
            jacket.localRotation = Angles(Mathf.Lerp(lean, -.65f - .92f * dead, down),
                Mathf.Lerp(twist, seated * .56f, down), roll * (1 - down));

            Head(dt, down, dead, seated, breath);
            Weapon(down, dead, seated, breath, bob, dt);
            Leg(left, -1, port, down, dead);
            Leg(right, 1, starboard, down, dead);
            Arms(dead);

            if (!grounded)
            {
                body.height = Mathf.Lerp(1.8f, 1.3f, crouchWeight);
                body.center = new Vector3(0, body.height * .5f, 0);
            }
        }

        // Critically damped, as in Holden's "Spring-It-On".
        private static float Spring(float value, ref float speed, float goal, float halfLife, float dt)
        {
            float y = 2 * .693147f / halfLife;
            float j0 = value - goal, j1 = speed + j0 * y, e = Mathf.Exp(-y * dt);
            speed = e * (speed - j1 * y * dt);
            return e * (j0 + j1 * dt) + goal;
        }

        private float Reach(Vector3 hips, Quaternion trunk, in Foot foot, int side)
        {
            if (foot.air) return hips.y;
            Vector3 joint = hips + trunk * new Vector3(.097f * side, -.008f, .012f);
            Vector3 ankle = transform.InverseTransformPoint(foot.at);
            ankle.y = .11f;
            float x = joint.x - ankle.x, z = joint.z - ankle.z;
            float most = ankle.y + Mathf.Sqrt(Mathf.Max(0, .736f - x * x - z * z));     // .858 squared
            return hips.y - Mathf.Max(0, joint.y - most);
        }

        // The head goes where the attention is; behind the carbine the cheek
        // comes down to the stock.
        private void Head(float dt, float down, float dead, float seated, float breath)
        {
            Vector3 look = transform.InverseTransformPoint(focus) - Relative(jacket, new Vector3(0, .69f, 0));
            look = Quaternion.Inverse(jacket.localRotation) * look;
            float yaw = Mathf.Clamp(Mathf.Atan2(look.x, look.z), -1.25f, 1.25f);
            float pitch = Mathf.Clamp(-Mathf.Atan2(look.y, new Vector2(look.x, look.z).magnitude), -.55f, .6f);
            var upright = Angles(pitch + .09f * aimWeight - .12f * hurt, yaw, -.13f * aimWeight - .2f * hitSide * hurt);
            var floored = Angles(.54f - .54f * dead - .13f * hurt, .43f * seated + .42f * dead * hitSide,
                .095f * aimWeight);
            var wanted = Quaternion.Slerp(upright, floored, down);
            mask.localRotation = Quaternion.Slerp(mask.localRotation, wanted, 1 - Mathf.Exp(-14 * dt));
            mask.localPosition = new Vector3(.032f * aimWeight, .607f - .018f * aimWeight + .002f * breath,
                .016f + .038f * aimWeight);
        }

        // Carried low and across the body, higher across the chest on the run,
        // stock in the right shoulder to aim.
        private void Weapon(float down, float dead, float seated, float breath, float bob, float dt)
        {
            Quaternion chest = jacket.localRotation;
            Vector3 low = Relative(jacket, new Vector3(.06f, .29f, .27f));
            var lowTurn = chest * Angles(.5f, -.6f, 0);
            Vector3 across = Relative(jacket, new Vector3(.02f, .27f, .25f));
            var acrossTurn = chest * Angles(-.5f, -1.05f, .1f);
            var aimTurn = Angles(-aimPitch, aimYaw, 0);
            Vector3 shouldered = Relative(jacket, new Vector3(.125f, .44f, .06f)) + aimTurn * new Vector3(0, -.012f, .29f);

            var hold = Vector3.Lerp(Vector3.Lerp(low, across, runWeight), shouldered, aimWeight);
            var turn = Quaternion.Slerp(Quaternion.Slerp(lowTurn, acrossTurn, runWeight), aimTurn, aimWeight);
            hold.y += .004f * breath * (1 - aimWeight) - .35f * bob * (1 - aimWeight);

            if (reload > 0)
            {
                // Tipped in toward the free hand.
                float w = Mathf.Clamp01(Mathf.Min(reload, 2.3f - reload) * 4);
                turn = turn * Angles(-.2f * w, -.25f * w, .65f * w);
                hold += chest * new Vector3(-.02f, .03f, -.02f) * w;
            }

            float shake = badArm == 0 ? 0 : .055f * Mathf.Sin(Time.time * 14);
            var slumped = Relative(jacket, new Vector3(.117f, .445f, 0)) +
                Angles(0, seated, 0) * new Vector3(0, .08f + .08f * aimWeight, .325f);
            var slumpedTurn = Angles(-aimPitch * aimWeight + .38f * (1 - aimWeight), seated - .57f * (1 - aimWeight),
                -.08f * (1 - aimWeight));
            hold = Vector3.Lerp(hold, slumped, down);
            turn = Quaternion.Slerp(turn, slumpedTurn, down);

            hold -= turn * Vector3.forward * (.06f * recoil);
            turn *= Angles(-.12f * recoil + .28f * hurt + shake, 0, shake);
            hold.y -= .12f * hurt - shake * .58f;
            hold = Vector3.Lerp(hold, new Vector3(.43f, .047f, .038f), dead);
            turn = Quaternion.Slerp(turn, Angles(0, .26f, 1.571f), dead);

            // Never through a wall, a door or a crate. Stood muzzle up, flat on
            // the front of the chest and clear of the mask, it takes no more
            // room than the man; a fallen man's lies along him.
            Vector3 stood = Vector3.Lerp(Relative(jacket, new Vector3(.17f, .31f, .24f)),
                new Vector3(.22f, .047f, .02f), dead);
            var upright = Quaternion.Slerp(Angles(0, twist, 0) * Angles(-1.57f, -.2f, -1.4f),
                Angles(0, 0, 1.571f), dead);
            float need = 0;
            if (Fouled(hold, turn, stood, upright, 0))
            {
                float fouled = 0;
                need = 1;
                for (int i = 0; i < 5; ++i)
                {
                    float mid = (fouled + need) * .5f;
                    if (Fouled(hold, turn, stood, upright, mid)) fouled = mid;
                    else need = mid;
                }
            }
            // At once when it must, gently back after.
            barred = need >= barred ? need : Mathf.MoveTowards(barred, need, 2 * dt);
            Give(ref hold, ref turn, stood, upright, barred);
            carbine.localPosition = hold;
            carbine.localRotation = turn;
        }

        private void Give(ref Vector3 hold, ref Quaternion turn, Vector3 stood, Quaternion upright,
            float amount)
        {
            float drawn = Mathf.Clamp01(amount / .45f);
            hold -= turn * Vector3.forward * (.14f * drawn);
            // Shouldered, it also comes in across the chest, clear of a wall on
            // the weapon's side; carried low, that would put the free arm out.
            hold.x = Mathf.Lerp(hold.x, Mathf.Min(hold.x, -.02f), drawn * aimWeight);
            float t = Mathf.InverseLerp(.45f, 1, amount);
            hold = Vector3.Lerp(hold, stood, t);
            turn = Quaternion.Slerp(turn, upright, t);
        }

        // Does the carbine run into something? Felt along its own length.
        private bool Fouled(Vector3 hold, Quaternion turn, Vector3 stood, Quaternion upright, float amount)
        {
            Give(ref hold, ref turn, stood, upright, amount);
            Vector3 trunk = transform.TransformPoint(0, Mathf.Clamp(hold.y, .25f, 1.4f), 0);
            Vector3 grip = transform.TransformPoint(hold);
            Vector3 muzzle = transform.TransformPoint(hold + turn * new Vector3(0, 0, .5f));
            // Past a corner's edge is fine: the barrel is felt from the hand.
            return Solid(trunk, grip) || Solid(grip, muzzle) ||
                Solid(grip, transform.TransformPoint(hold + turn * new Vector3(0, -.28f, .08f))) ||
                Solid(grip, transform.TransformPoint(hold + turn * new Vector3(0, -.09f, -.3f)));
        }

        // Walls, furniture and doors; the player and the guards are not.
        private bool Solid(Vector3 from, Vector3 to)
        {
            // An overlap, not a cast: a door may have slid onto the near end.
            int n = Physics.OverlapCapsuleNonAlloc(from, to, .05f * Size, touched,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (n == touched.Length) return true;
            for (int i = 0; i < n; ++i)
            {
                var c = touched[i];
                // Floors and sills are lain on and stepped over.
                if (c is CharacterController || c.TryGetComponent<BastionGuard>(out _) ||
                    c.bounds.max.y < transform.position.y + .2f) continue;
                return true;
            }
            return false;
        }

        private void Leg(Limb limb, int side, in Foot foot, float down, float dead)
        {
            bool injured = side == badLeg;
            bool bent = badLeg == 0 ? side > 0 : !injured;
            // Toe down as it leaves the floor, up as it comes back to it; the
            // knee on the floor rests that foot on its toes.
            float toe = foot.air && walking ? .42f * Mathf.Sin(2 * Mathf.PI * foot.swing) : 0;
            if (side > 0 && !walking) toe = Mathf.Max(toe, .9f * Mathf.InverseLerp(.35f, .9f, crouchWeight));
            Vector3 ankle = transform.InverseTransformPoint(foot.at);
            ankle.y = .094f + foot.lift + .17f * Mathf.Max(0, Mathf.Sin(toe));
            float yaw = Mathf.DeltaAngle(facing, foot.yaw) * Mathf.Deg2Rad;

            float extension = bent ? Mathf.Lerp(.49f, .757f, dead) : .771f;
            var floored = new Vector3(side * (.188f + .061f * dead), bent ? .114f + .005f * dead : .114f, extension);
            Vector3 place = Vector3.Lerp(ankle, floored, down);
            Vector3 hip = Relative(jacket, new Vector3(.097f * side, -.008f, .012f));
            place = hip + Vector3.ClampMagnitude(place - hip, ThighLength * 1.996f);
            limb.boot.localPosition = place;
            limb.boot.localRotation = Angles(Mathf.Lerp(toe, bent ? -.35f - .81f * dead : -1.19f, down),
                Mathf.Lerp(yaw, side * .41f, down), .12f * side * dead);

            var knee = new Vector3(Mathf.Sin(yaw) + side * .1f, 0, Mathf.Cos(yaw));
            Bend(limb.thigh, limb.gaiter, hip, place, Vector3.Lerp(knee, new Vector3(side * .16f, 1, 0), down),
                ThighLength);
        }

        private void Arms(float dead)
        {
            // Right hand on the grip, left under the fore end.
            Vector3 grip = Relative(carbine, new Vector3(.027f, -.09f, -.054f));
            Vector3 fore = Relative(carbine, new Vector3(-.027f, -.098f, .128f));
            Quaternion held = carbine.localRotation, free = held;

            if (reload > 0)
            {
                // Down to the magazine, to the pouch, back and home.
                float t = 1 - reload / 2.3f;
                Vector3 magazine = Relative(carbine, new Vector3(-.01f, -.15f, .04f));
                Vector3 pouch = Relative(jacket, new Vector3(-.15f, .07f, .14f));
                fore = t < .2f ? Vector3.Lerp(fore, magazine, t * 5)
                    : t < .45f ? Vector3.Lerp(magazine, pouch, (t - .2f) * 4)
                    : t < .75f ? Vector3.Lerp(pouch, magazine, (t - .45f) / .3f)
                    : Vector3.Lerp(magazine, fore, (t - .75f) * 4);
            }
            else if (gesture < 1 && !grounded)
            {
                // The call: an arm out toward where he is.
                float w = Mathf.SmoothStep(0, 1, Mathf.Min(gesture, 1 - gesture) * 3.5f);
                Vector3 shoulder = Relative(jacket, new Vector3(-.214f, .465f, .002f));
                Vector3 toward = (transform.InverseTransformPoint(known + Vector3.up * 1.6f) - shoulder).normalized;
                Vector3 raised = Vector3.up * (.1f + .04f * Mathf.Sin(gesture * 19));
                // With a wall in front the elbow stays bent.
                float reach = Solid(transform.TransformPoint(shoulder),
                    transform.TransformPoint(shoulder + toward * .6f + raised)) ? .2f : .52f;
                fore = Vector3.Lerp(fore, shoulder + toward * reach + raised, w);
                free = Quaternion.Slerp(held, Quaternion.LookRotation(toward), w);
            }

            Arm(left, -1, Vector3.Lerp(fore, Rest(new Vector3(-.355f, .065f, -.085f), dead), dead), free, dead);
            Arm(right, 1, Vector3.Lerp(grip, Rest(new Vector3(.355f, .065f, .026f), dead), dead), held, dead);
        }

        // Where a fallen man's hand lies: close to him if there is a wall.
        private Vector3 Rest(Vector3 hand, float dead)
        {
            if (dead > 0 && Solid(transform.TransformPoint(0, .25f, hand.z),
                    transform.TransformPoint(hand.x * 1.15f, .25f, hand.z))) hand.x *= .4f;
            return hand;
        }

        private void Arm(Limb limb, int side, Vector3 hand, Quaternion turn, float dead)
        {
            Vector3 shoulder = Relative(jacket, new Vector3(side * .214f, .465f, .002f));
            hand = shoulder + Vector3.ClampMagnitude(hand - shoulder, ArmLength * 1.99f);
            limb.glove.localPosition = hand;
            limb.glove.localRotation = turn;
            var elbow = new Vector3(side * (side > 0 ? .9f : .55f), -1 + dead, -.35f);
            // Against a wall the elbow comes in to the ribs.
            Vector3 pole = Vector3.Lerp(elbow, new Vector3(side, -.09f, -.2f), dead);
            if (Solid(transform.TransformPoint(0, Mathf.Max(.25f, shoulder.y), shoulder.z),
                    transform.TransformPoint((shoulder + hand) * .5f + pole.normalized * .3f)))
                pole = new Vector3(0, -1, 0);
            Bend(limb.sleeve, limb.cuff, shoulder, hand, pole, ArmLength);
        }

        private static Quaternion Angles(float pitch, float yaw, float roll) =>
            Quaternion.Euler(new Vector3(pitch, yaw, roll) * Mathf.Rad2Deg);

        private static Vector3 Relative(Transform part, Vector3 point) =>
            part.localPosition + part.localRotation * point;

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
