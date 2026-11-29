using System.Collections.Generic;
using UnityEngine;

namespace HideoutExtensions
{
    /// <summary>
    /// Small sums the rest of the mod shares. A facing is degrees about vertical (0 = +z, 90 = +x), as the spots and plans give
    /// them; the hideout's walls and the rooms run along x and z, so most facings are whole quarter turns, which come out exact.
    /// </summary>
    internal static class Geometry
    {
        /// <summary>The way a facing looks (what Quaternion.Euler(0, facing, 0) * forward gives, without the engine).</summary>
        public static Vector3 Forward(float facing)
        {
            float turns = facing / 90;
            if (Mathf.Abs(turns - Mathf.Round(turns)) < 1e-4f)
                switch (((int)Mathf.Round(turns) % 4 + 4) % 4)
                {
                    case 0: return Vector3.forward;
                    case 1: return Vector3.right;
                    case 2: return Vector3.back;
                    default: return Vector3.left;
                }
            float rad = facing * Mathf.Deg2Rad;
            return new Vector3(Mathf.Sin(rad), 0, Mathf.Cos(rad));
        }

        /// <summary>Sideways along a wall whose face looks <paramref name="facing"/>: a quarter turn on from it.</summary>
        public static Vector3 Along(float facing) => Forward(facing + 90);

        /// <summary>Whether something facing this way stands in a wall that runs along x (it faces along z).</summary>
        public static bool AlongX(float facing) => Mathf.Abs(Mathf.DeltaAngle(facing, 0)) < 45 || Mathf.Abs(Mathf.DeltaAngle(facing, 180)) < 45;

        /// <summary>One of a box's eight corners about its centre, as ±1 on each axis (i from 0 to 7).</summary>
        public static Vector3 Corner(int i) => new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1);

        /// <summary>A transform's place in its scene, for the log.</summary>
        public static string Path(Transform t)
        {
            var names = new List<string>();
            for (; t != null; t = t.parent) names.Add(t.name);
            names.Reverse();
            return string.Join("/", names);
        }
    }
}
