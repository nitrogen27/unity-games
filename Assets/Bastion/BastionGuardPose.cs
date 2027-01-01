using UnityEngine;

namespace HelloWorldRoom
{
    // All lengths are in the guard's local metre scale. The same joint
    // transforms drive the meshes, hit tests and positions of the wounds.
    public sealed partial class BastionGuard
    {
        private void Pose(float incline, float yaw, float breath)
        {
            float rise = Mathf.Cos(phase) * walk, sway = Mathf.Sin(phase) * walk;
            float run = Mathf.Clamp01((speed - 1.15f) / 1.8f) * walk;
            float limp = badLeg == 0 ? 0 : Mathf.Max(0, -badLeg * rise);
            float down = Mathf.SmoothStep(0, 1, fall);
            float dead = Mathf.SmoothStep(0, 1, collapse);
            float twist = yaw * aim * down;
            float hip = .919f - .039f * walk - .021f * Mathf.Abs(sway) - .03f * aim + .003f * breath;
            hip -= .092f * limp + .055f * hurt + .042f * run;
            float lean = .042f + .083f * walk + .067f * aim + .014f * breath - incline * .34f * aim;
            lean += .17f * run + .19f * hurt + .087f * limp;
            float roll = .024f * rise + .18f * hurt * hitSide + .14f * limp * badLeg;
            float drop = Mathf.SmoothStep(0, 1, Mathf.Clamp01(fall * 1.36f));
            var hips = new Vector3(-.034f * rise - badLeg * .046f * limp, hip, -.036f * walk);
            jacket.localPosition = Vector3.Lerp(hips, new Vector3(0, .185f + .026f * dead, -.06f), drop);
            jacket.localRotation = Angles(Mathf.Lerp(lean, -.65f - .92f * dead, down),
                Mathf.Lerp(-.09f * sway + .059f * breath * (1 - aim), twist * .56f, down), roll * (1 - down));
            mask.localPosition = new Vector3(-.032f * aim, .607f - .016f * aim, .016f + .035f * aim);
            mask.localRotation = Angles(Mathf.Lerp(-incline * .72f * aim - lean * .79f + .102f * aim,
                .54f - .54f * dead - incline * aim, down) - .13f * hurt,
                -.084f * breath * (1 - aim) * (1 - dead) + .43f * twist + .42f * dead * hitSide,
                .095f * aim - .21f * hitSide * hurt);

            float shake = badArm == 0 ? 0 : .055f * Mathf.Sin(Time.time * 14);
            var held = Relative(jacket, new Vector3(-.118f + .006f * breath,
                .447f + .177f * aim + .006f * breath - .014f * Mathf.Abs(sway), .321f + .035f * aim - .065f * recoil));
            Vector3 seated = Relative(jacket, new Vector3(-.117f, .445f, 0)) +
                Quaternion.Euler(0, twist * Mathf.Rad2Deg, 0) * new Vector3(0, .08f + .08f * aim, .325f - recoil * .06f);
            var hand = Vector3.Lerp(held, seated, down);
            hand.y -= .12f * hurt + .12f * run - shake * .58f;
            carbine.localPosition = Vector3.Lerp(hand, new Vector3(-.43f, .047f, .038f), dead);
            carbine.localRotation = Quaternion.Slerp(Angles(-incline * aim + .38f * (1 - aim) +
                .026f * sway - .126f * recoil + .28f * hurt + shake,
                .57f * (1 - aim) + .013f * breath + .055f * rise + twist, .08f * (1 - aim) + .039f * sway + shake),
                Angles(0, -.26f, -1.571f), dead);
            PoseSide(left, -1, -rise, -sway, run, down, dead);
            PoseSide(right, 1, rise, sway, run, down, dead);
        }

        [System.Serializable]
        private struct Limb
        {
            public Transform thigh, gaiter, boot, sleeve, cuff, glove;
        }

        private static Quaternion Angles(float pitch, float yaw, float roll) =>
            Quaternion.Euler(new Vector3(pitch, yaw, roll) * Mathf.Rad2Deg);

        private static Vector3 Relative(Transform part, Vector3 point) =>
            part.localPosition + part.localRotation * point;

        private void PoseSide(Limb limb, int side, float rise, float stride, float run, float down, float dead)
        {
            bool injured = side == badLeg;
            float lift = Mathf.Max(0, rise);
            float reach = badLeg == 0 ? .309f + .128f * run : injured ? .122f : .261f;
            Vector3 foot = new Vector3(side * (.139f + .047f * aim),
                .094f + (injured ? .034f : .147f + .134f * run) * lift,
                side * (.064f + .05f * aim) * (1 - walk) + reach * stride - (injured ? .103f : 0));
            bool bent = badLeg == 0 ? side > 0 : !injured;
            float extension = bent ? Mathf.Lerp(.49f, .757f, dead) : .771f;
            limb.boot.localPosition = Vector3.Lerp(foot, new Vector3(side * (.188f + .061f * dead),
                bent ? .114f + .005f * dead : .114f, extension), down);
            limb.boot.localRotation = Angles(Mathf.Lerp(-.34f * lift * Mathf.Clamp(stride * 2, -1, 1),
                bent ? -.35f - .81f * dead : -1.19f, down), side * (.123f + .29f * down), .12f * side * dead);
            Vector3 hip = Relative(jacket, new Vector3(.097f * side, -.008f, .012f + .036f * stride));
            Bend(limb.thigh, limb.gaiter, hip, limb.boot.localPosition, new Vector3(side * .16f, down, 1 - down), .431f);

            Vector3 grip = side > 0 ? new Vector3(.027f, -.098f, .128f) : new Vector3(-.027f, -.09f, -.054f);
            limb.glove.localPosition = Vector3.Lerp(Relative(carbine, grip), new Vector3(side * .355f, .065f,
                side > 0 ? .026f : -.085f), dead);
            limb.glove.localRotation = carbine.localRotation;
            Vector3 shoulder = Relative(jacket, new Vector3(side * .214f, .465f, .002f));
            var elbow = new Vector3(side * (.40f + .21f * aim), -1 + dead, -.46f);
            Bend(limb.sleeve, limb.cuff, shoulder, limb.glove.localPosition,
                Vector3.Lerp(elbow, new Vector3(side, -.09f, -.2f), dead), .319f);
        }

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
