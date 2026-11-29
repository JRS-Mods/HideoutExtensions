using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using UnityEngine;
using UnityEngine.Rendering;

namespace HideoutExtensions.Tests
{
    /// <summary>
    /// The doorway cut: a wall's triangles clipped to what's outside the doorway's box, every attribute blended for the new
    /// corners. Run on a mesh made here (the game's own come from the graphics card, which isn't there).
    /// </summary>
    internal static class WallCutTests
    {
        private static readonly Type SourceType = typeof(WallCut).GetNestedType("Source", BindingFlags.NonPublic);
        private static readonly Type CopyType = SourceType.GetNestedType("Copy", BindingFlags.NonPublic);

        private static T Get<T>(object o, string name) => (T)o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(o);
        private static void Set(object o, string name, object value) => o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(o, value);

        // A wall face from (0,0,0) to (4,3,0): positions and UVs (u = x/4, v = y/3) in one stream, two triangles.
        private static object Wall()
        {
            var corners = new[] { new Vector3(0, 0, 0), new Vector3(4, 0, 0), new Vector3(4, 3, 0), new Vector3(0, 3, 0) };
            const int stride = 20;
            var bytes = new byte[corners.Length * stride];
            for (int v = 0; v < corners.Length; v++)
            {
                float[] values = { corners[v].x, corners[v].y, corners[v].z, corners[v].x / 4, corners[v].y / 3 };
                for (int k = 0; k < values.Length; k++) Buffer.BlockCopy(BitConverter.GetBytes(values[k]), 0, bytes, v * stride + k * 4, 4);
            }
            object source = FormatterServices.GetUninitializedObject(SourceType);
            Set(source, "attributes", new[]
            {
                new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3, 0),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2, 0),
            });
            Set(source, "offsets", new[] { 0, 12 });
            Set(source, "strides", new[] { stride });
            Set(source, "streams", new[] { bytes });
            Set(source, "vertexCount", corners.Length);
            Set(source, "indexFormat", IndexFormat.UInt16);
            Set(source, "indices", new[] { new[] { 0, 1, 2, 0, 2, 3 } });
            Set(source, "subMeshes", new[] { new SubMeshDescriptor(0, 6, MeshTopology.Triangles) });
            return Activator.CreateInstance(CopyType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { source }, null);
        }

        private static bool Cut(object copy, Vector3 centre, Vector3 half) =>
            (bool)CopyType.GetMethod("Cut").Invoke(copy, new object[] { Matrix4x4.Translate(-centre), half });

        private static List<(Vector3 a, Vector3 b, Vector3 c)> Triangles(object copy)
        {
            var positions = Get<List<Vector3>>(copy, "positions");
            List<int> list = Get<List<int>[]>(copy, "triangles")[0];
            var result = new List<(Vector3, Vector3, Vector3)>();
            for (int t = 0; t + 2 < list.Count; t += 3) result.Add((positions[list[t]], positions[list[t + 1]], positions[list[t + 2]]));
            return result;
        }

        private static float Area(IEnumerable<(Vector3 a, Vector3 b, Vector3 c)> triangles) => triangles.Sum(t => Vector3.Cross(t.b - t.a, t.c - t.a).magnitude / 2);

        [Test]
        private static void DoorwayIsTakenOutOfTheWall()
        {
            object copy = Wall();
            // A 1 m wide, 2 m high doorway from the floor, through the wall.
            Vector3 centre = new Vector3(2, 1, 0), half = new Vector3(.5f, 1, .3f);
            Assert.True(Cut(copy, centre, half), "something was cut");
            var triangles = Triangles(copy);
            Assert.Near(12 - 2, Area(triangles), .001f, "the wall less the doorway");
            foreach (var (a, b, c) in triangles)
            {
                Vector3 mid = (a + b + c) / 3 - centre;
                Assert.False(Mathf.Abs(mid.x) < half.x - 1e-4f && Mathf.Abs(mid.y) < half.y - 1e-4f, $"a triangle is left in the doorway at {mid + centre}");
            }
        }

        [Test]
        private static void NewCornersCarryTheirAttributes()
        {
            object copy = Wall();
            Cut(copy, new Vector3(2, 1, 0), new Vector3(.5f, 1, .3f));
            var positions = Get<List<Vector3>>(copy, "positions");
            Assert.True(positions.Count > 4, "new corners were made");
            byte[] data = Get<byte[][]>(copy, "data")[0];
            for (int v = 0; v < positions.Count; v++)
            {
                float u = BitConverter.ToSingle(data, v * 20 + 12), w = BitConverter.ToSingle(data, v * 20 + 16);
                Assert.Near(positions[v].x / 4, u, 1e-4f, $"corner {v}'s u");
                Assert.Near(positions[v].y / 3, w, 1e-4f, $"corner {v}'s v");
            }
        }

        [Test]
        private static void WallTheDoorwayMissesIsLeftAlone()
        {
            object copy = Wall();
            Assert.False(Cut(copy, new Vector3(10, 1, 0), new Vector3(.5f, 1, .3f)), "nothing to cut");
            Assert.Equal(2, Triangles(copy).Count, "triangles");
            Assert.False(Cut(Wall(), new Vector3(2, 1, 1), new Vector3(.5f, 1, .3f)), "a doorway in front of the wall, not through it");
        }

        [Test]
        private static void TwoDoorwaysInOneWall()
        {
            object copy = Wall();
            Cut(copy, new Vector3(1, 1, 0), new Vector3(.4f, 1, .3f));
            Cut(copy, new Vector3(3, 1, 0), new Vector3(.4f, 1, .3f));
            Assert.Near(12 - 2 * .8f * 2, Area(Triangles(copy)), .001f, "the wall less both doorways");
        }
    }
}
