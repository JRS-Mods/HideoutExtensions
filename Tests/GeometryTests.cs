using System.Linq;
using UnityEngine;

namespace HideoutExtensions.Tests
{
    internal static class GeometryTests
    {
        private static void Same(Vector3 expected, Vector3 actual, string what)
        {
            Assert.True((expected - actual).sqrMagnitude < 1e-10f, $"{what}: expected {expected.ToString("F6")}, got {actual.ToString("F6")}");
        }

        [Test]
        private static void QuarterTurnsAreExact()
        {
            Same(Vector3.forward, Geometry.Forward(0), "0");
            Same(Vector3.right, Geometry.Forward(90), "90");
            Same(Vector3.back, Geometry.Forward(180), "180");
            Same(Vector3.left, Geometry.Forward(270), "270");
            Same(Vector3.left, Geometry.Forward(-90), "-90");
            Same(Vector3.right, Geometry.Forward(450), "450");
            Same(Vector3.forward, Geometry.Forward(360), "360");
        }

        [Test]
        private static void OtherFacingsTurnLikeTheEngine()
        {
            // Quaternion.Euler(0, a, 0) * forward is (sin a, 0, cos a).
            foreach (float a in new[] { 15f, 45f, 133.3f, -60f, 300f })
            {
                Vector3 v = Geometry.Forward(a);
                Assert.Near(Mathf.Sin(a * Mathf.Deg2Rad), v.x, 1e-6f, $"{a}: x");
                Assert.Near(Mathf.Cos(a * Mathf.Deg2Rad), v.z, 1e-6f, $"{a}: z");
                Assert.Near(1, v.magnitude, 1e-6f, $"{a}: length");
            }
        }

        [Test]
        private static void AlongIsAQuarterTurnOn()
        {
            // A wall facing +z runs along +x (as Quaternion.Euler(0, 90, 0) turns forward to right).
            Same(Vector3.right, Geometry.Along(0), "facing +z");
            Same(Vector3.back, Geometry.Along(90), "facing +x");
            Assert.True(Geometry.AlongX(0) && Geometry.AlongX(180) && Geometry.AlongX(-180) && Geometry.AlongX(359.5f), "facing along z: a wall along x");
            Assert.False(Geometry.AlongX(90) || Geometry.AlongX(270) || Geometry.AlongX(-90), "facing along x: a wall along z");
        }

        [Test]
        private static void EightDifferentCorners()
        {
            var corners = Enumerable.Range(0, 8).Select(Geometry.Corner).ToList();
            Assert.Equal(8, corners.Distinct().Count(), "different corners");
            Assert.True(corners.All(c => Mathf.Abs(c.x) == 1 && Mathf.Abs(c.y) == 1 && Mathf.Abs(c.z) == 1), "all at ±1");
        }

        [Test]
        private static void ThroughDoorsFarSideIsBehindItsFace()
        {
            var door = new PlanDoor { X = 2, Y = .1f, Z = 5, Facing = 180, Depth = .6f };
            Same(new Vector3(2, .1f, 5.6f), door.B, "a face looking -z: the far side is further +z");
            door.Facing = 90;
            Same(new Vector3(1.4f, .1f, 5), door.B, "a face looking +x: the far side is further -x");
        }
    }
}
