using System.Collections.Generic;
using System.Linq;
using EFT;
using UnityEngine;

namespace HideoutExtensions
{
    /// <summary>
    /// What's behind a wall, for floor plan doors and openings through the hideout's own walls (and the rooms' outer walls).
    /// From a point on a wall's face it looks straight through: where the wall ends on the far side, and whether there's
    /// somewhere to stand there (a room of the hideout's, or a built room), not rock. Only the hideout's structure counts
    /// (the same parts <see cref="WallCut"/> cuts); furniture in the way is hidden by the cut. A wide opening has to find the
    /// same wall all the way along it: a pillar, a corner or a thicker stretch of wall is structure that holds the bunker
    /// up, and it stops there.
    /// </summary>
    internal static class HideoutWalls
    {
        internal sealed class Through
        {
            /// <summary>The doorway's two sides on the floor: A on the face it was found from, B on the far one.</summary>
            public Vector3 A, B;
            /// <summary>Out of the wall on A's side (degrees about vertical, 0 = +z).</summary>
            public float Facing;
            public float Depth => Vector3.Distance(new Vector3(A.x, 0, A.z), new Vector3(B.x, 0, B.z));
        }

        private const float Reach = 4.5f, MostDepth = 3.2f, StandRoom = .6f, StructureSize = 5f, CeilingsFrom = 2.75f;
        private static readonly float[] Heights = { .9f, 2.1f };

        /// <summary>A facing that's a whole quarter turn: the hideout's walls (and the rooms) run along x and z.</summary>
        public static float Snap(float facing) => Mathf.Repeat(Mathf.Round(facing / 90) * 90, 360);

        public static float FacingOf(Vector3 n) => Snap(Mathf.Atan2(n.x, n.z) * Mathf.Rad2Deg);

        private static bool Ours(Collider c, Transform root) => root != null && c.transform.IsChildOf(root);

        private static bool Structure(Collider c) => Mathf.Max(c.bounds.size.x, c.bounds.size.z) >= StructureSize;

        private static bool Counts(Collider c, Transform root) =>
            c != null && !c.isTrigger && !Ours(c, root) && c.GetComponentInParent<Player>() == null && Structure(c);

        // The last pick. Floor plan mode asks every frame (hovering, carrying a door), and with the mouse and the view still
        // the ray's the same: the answer's kept until either moves, or the rooms are built again (Forget).
        private static Ray pickedRay;
        private static bool picked, pickedFound;
        private static Transform pickedRoot;
        private static Vector3 pickedPoint;
        private static float pickedFacing, pickedFloor;

        /// <summary>The scene changed (the rooms were built again): the next pick looks again.</summary>
        public static void Forget() => picked = false;

        /// <summary>
        /// The wall face under the mouse: the first upright face the ray meets below the ceilings (the overview looks down
        /// through them), or, when the mouse is on the floor just in front of a wall, that wall. False if there's none near.
        /// </summary>
        public static bool Pick(Ray ray, Transform root, out Vector3 point, out float facing, out float floor)
        {
            if (!picked || root != pickedRoot || ray.origin != pickedRay.origin || ray.direction != pickedRay.direction)
            {
                pickedFound = PickNow(ray, root, out pickedPoint, out pickedFacing, out pickedFloor);
                pickedRay = ray; pickedRoot = root; picked = true;
            }
            point = pickedPoint; facing = pickedFacing; floor = pickedFloor;
            return pickedFound;
        }

        private static bool PickNow(Ray ray, Transform root, out Vector3 point, out float facing, out float floor)
        {
            point = default; facing = 0; floor = 0;
            var hits = Physics.RaycastAll(ray, 200, ~0, QueryTriggerInteraction.Ignore).OrderBy(h => h.distance);
            foreach (RaycastHit hit in hits)
            {
                if (hit.collider.GetComponentInParent<Player>() != null) continue;
                // Ceilings and roofs seen from above (the overview looks down through them): look on down.
                if (hit.point.y > CeilingsFrom) continue;
                if (Mathf.Abs(hit.normal.y) < .3f)
                {
                    // Furniture standing in front of a wall isn't the wall: look past it.
                    if (!Ours(hit.collider, root) && !Structure(hit.collider)) continue;
                    if (!FloorUnder(hit.point + Flat(hit.normal) * .3f, root, out floor)) continue;
                    if (hit.point.y > floor + 2.8f) continue;   // a beam or the top of a wall under the ceiling
                    facing = FacingOf(Flat(hit.normal));
                    point = OnFace(hit.point, facing, floor);
                    return true;
                }
                if (hit.normal.y > .7f)
                {
                    // On a floor: the nearest wall within a step of it.
                    floor = hit.point.y;
                    Vector3 from = hit.point + Vector3.up * 1f;
                    float best = .9f;
                    bool found = false;
                    foreach (Vector3 way in new[] { Vector3.forward, Vector3.back, Vector3.left, Vector3.right })
                        foreach (RaycastHit side in Physics.RaycastAll(from, way, best, ~0, QueryTriggerInteraction.Ignore))
                        {
                            if (side.distance >= best || Mathf.Abs(side.normal.y) > .3f || side.collider.GetComponentInParent<Player>() != null) continue;
                            if (!Ours(side.collider, root) && !Structure(side.collider)) continue;   // furniture isn't a wall
                            best = side.distance; found = true;
                            facing = FacingOf(-way);
                            point = OnFace(side.point, facing, floor);
                        }
                    return found;
                }
            }
            return false;
        }

        private static Vector3 Flat(Vector3 v) { v.y = 0; return v.sqrMagnitude < 1e-6f ? Vector3.forward : v.normalized; }

        private static Vector3 OnFace(Vector3 p, float facing, float floor) => new Vector3(p.x, floor, p.z);

        /// <summary>The floor under a point (the hideout's, or a built room's), within a couple of metres.</summary>
        public static bool FloorUnder(Vector3 p, Transform root, out float floor)
        {
            floor = 0;
            foreach (RaycastHit hit in Physics.RaycastAll(p, Vector3.down, 3.5f, ~0, QueryTriggerInteraction.Ignore).OrderBy(h => h.distance))
            {
                if (hit.normal.y < .7f || hit.collider.GetComponentInParent<Player>() != null) continue;
                floor = hit.point.y;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Straight through the wall from <paramref name="face"/> (on the floor, at the wall's face, which looks along
        /// <paramref name="facing"/>): the doorway's far side, or null and why not.
        /// </summary>
        public static Through Probe(Vector3 face, float facing, Transform root, IList<SpotInfo> rooms, out string why)
        {
            why = null;
            Vector3 n = Geometry.Forward(facing), d = -n;
            float? depth = null;
            bool saw = false;
            bool backfaces = Physics.queriesHitBackfaces;
            Physics.queriesHitBackfaces = true;
            try
            {
                foreach (float h in Heights)
                {
                    float? here = Exit(face + n * .05f + Vector3.up * h, d, root, out bool any, out string problem);
                    saw |= any;
                    if (here == null) { why = problem; return null; }
                    if (depth != null && Mathf.Abs(depth.Value - here.Value) > .15f) { why = "Something's built into that wall there: it holds the hideout up."; return null; }
                    depth = depth == null ? here : Mathf.Max(depth.Value, here.Value);
                }
            }
            finally { Physics.queriesHitBackfaces = backfaces; }
            if (!saw || depth == null) { why = "There's no wall there to go through."; return null; }

            float t = depth.Value - .05f;   // from the face (the looks start .05 in front of it)
            Vector3 b = face + d * t;
            // A built room just past the wall: the doorway goes on to the room's own face, so it's lined across the gap.
            foreach (SpotInfo room in rooms)
            {
                if (!FloorPlan.Editable(room)) continue;   // a space the hideout's model has already: its walls are the hideout's
                Vector2 min = FloorPlan.Min(room), max = FloorPlan.Max(room);
                float faceAt = d.x > .5f ? min.x : d.x < -.5f ? max.x : d.z > .5f ? min.y : max.y;
                float now = Mathf.Abs(d.x) > .5f ? b.x : b.z, sign = Mathf.Abs(d.x) > .5f ? Mathf.Sign(d.x) : Mathf.Sign(d.z);
                float gap = (faceAt - now) * sign;
                float lateral = Mathf.Abs(d.x) > .5f ? b.z : b.x, lo = Mathf.Abs(d.x) > .5f ? min.y : min.x, hi = Mathf.Abs(d.x) > .5f ? max.y : max.x;
                if (gap >= -.05f && gap <= .7f && lateral > lo + .3f && lateral < hi - .3f) { t += Mathf.Max(0, gap); b = face + d * t; break; }
            }
            if (t < .05f) { why = "There's no wall there to go through."; return null; }
            if (t > MostDepth) { why = "That wall's too thick to go through."; return null; }
            // Somewhere to stand on the far side.
            if (!FloorUnder(b + d * .4f + Vector3.up * 1f, root, out float far) || Mathf.Abs(far - face.y) > .4f)
            {
                why = "There's nothing to stand on behind that wall.";
                return null;
            }
            return new Through { A = face, B = new Vector3(b.x, face.y, b.z), Facing = facing };
        }

        // Along the look: where the wall it starts against ends (with room to stand past it), from the start; null if it doesn't.
        private static float? Exit(Vector3 start, Vector3 d, Transform root, out bool any, out string why)
        {
            why = null;
            var hits = Physics.RaycastAll(start, d, Reach, ~0, QueryTriggerInteraction.Ignore)
                .Where(h => Counts(h.collider, root)).OrderBy(h => h.distance).ToList();
            any = hits.Count > 0;
            // Nothing of the hideout's behind it (a room's outer wall against the rock), or not for a while.
            if (hits.Count == 0 || hits[0].distance > 1f) { why = "There's only rock behind that wall."; any = true; return null; }
            // In and out of each solid the look meets (the hideout's colliders are closed: each face going in has one coming
            // out); where it's out of all of them with room to stand, that's the far side.
            var inside = new HashSet<Collider>();
            for (int i = 0; i < hits.Count; i++)
            {
                RaycastHit hit = hits[i];
                if (Vector3.Dot(hit.normal, d) < 0) inside.Add(hit.collider);
                else inside.Remove(hit.collider);
                if (inside.Count > 0) continue;
                float next = i + 1 < hits.Count ? hits[i + 1].distance : Reach;
                if (next - hit.distance >= StandRoom) return hit.distance;
            }
            // A wall made of single sheets (no inside): the last face before a gap you can stand in.
            for (int i = 0; i < hits.Count; i++)
            {
                float next = i + 1 < hits.Count ? hits[i + 1].distance : Reach;
                if (next - hits[i].distance >= 1f && hits[i].distance > .02f) return hits[i].distance;
            }
            why = "There's only rock behind that wall.";
            return null;
        }

        // Where a doorway's already been cut through a wall the look finds no wall: there the wall is as that doorway found it.
        private static float? Cut(Vector3 face, float facing)
        {
            foreach (PlanDoor d in FloorPlan.ThroughDoors)
            {
                if (Mathf.Abs(Mathf.DeltaAngle(d.Facing, facing)) > 1 && Mathf.Abs(Mathf.DeltaAngle(d.Facing, facing + 180)) > 1) continue;
                Vector3 on = Mathf.Abs(Mathf.DeltaAngle(d.Facing, facing)) <= 1 ? d.A : d.B;
                Vector3 n = Geometry.Forward(facing), along = Geometry.Along(facing);
                if (Mathf.Abs(Vector3.Dot(face - on, n)) > .1f || Mathf.Abs(Vector3.Dot(face - on, along)) > d.W / 2 + .05f) continue;
                return d.Depth;
            }
            return null;
        }

        /// <summary>How deep the wall is from this point on its face (as cut already, or looked through), or null if there's no way through.</summary>
        public static float? DepthAt(Vector3 face, float facing, Transform root, IList<SpotInfo> rooms)
        {
            float? cut = Cut(face, facing);
            if (cut != null) return cut;
            return Probe(face, facing, root, rooms, out _)?.Depth;
        }

        /// <summary>
        /// How far either way along the wall a wide opening can go from <paramref name="face"/>: the same wall, as thick, all
        /// the way (a pillar, a corner or a change in the wall stops it). Along is the wall's sideways direction.
        /// </summary>
        public static (float from, float to) Span(Vector3 face, float facing, Through at, Transform root, IList<SpotInfo> rooms, float most = 12)
        {
            Vector3 along = Geometry.Along(facing);
            float from = 0, to = 0;
            const float step = .25f;
            for (int dir = -1; dir <= 1; dir += 2)
            {
                float reached = 0;
                for (float s = step; s <= most; s += step)
                {
                    float? here = DepthAt(face + along * (dir * s), facing, root, rooms);
                    if (here == null || Mathf.Abs(here.Value - at.Depth) > .15f) break;
                    reached = s;
                }
                if (dir < 0) from = -reached; else to = reached;
            }
            return (from, to);
        }

        /// <summary>Whether a doorway this wide fits through the same wall all the way across; null if so, else why not.</summary>
        public static string Fits(Through at, float width, Transform root, IList<SpotInfo> rooms)
        {
            Vector3 along = Geometry.Along(at.Facing);
            int steps = Mathf.Max(1, Mathf.CeilToInt(width / .5f));
            for (int i = 0; i <= steps; i++)
            {
                float s = -width / 2 + .05f + (width - .1f) * i / steps;
                Vector3 face = at.A + along * s;
                float? cut = Cut(face, at.Facing);
                float depth;
                if (cut != null) depth = cut.Value;
                else
                {
                    Through here = Probe(face, at.Facing, root, rooms, out string why);
                    if (here == null) return why ?? "Part of it is in solid structure.";
                    depth = here.Depth;
                }
                if (Mathf.Abs(depth - at.Depth) > .15f) return "A pillar or corner is in the way there: that part holds the hideout up.";
            }
            return null;
        }
    }
}
