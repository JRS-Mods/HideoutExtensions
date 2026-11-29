using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace HideoutExtensions
{
    /// <summary>An open doorway in one of a room's walls: on the floor, halfway through the wall it's in.</summary>
    internal sealed class Doorway
    {
        public Vector3 Centre;
        /// <summary>The room that owns the doorway (the one reached through it) fills its sides, top and threshold.</summary>
        public bool Owner;
        /// <summary>Its size in metres (0 = an ordinary door's).</summary>
        public float Width, Height;
    }

    /// <summary>
    /// A spot's room: floor, ceiling and four walls in the hideout's own materials (the spot's room.style: the hall's
    /// paint, or the raw concrete of the room behind the emergency wall), tiled as densely as the originals, with open doorways where its neighbours are built, solid where you'd walk into it, ceiling
    /// lamps, and any pillar walls across it. Faces look inwards only, so from the overview you see into it like the hideout's own rooms. Rooms next to
    /// each other stand <see cref="Gap"/> apart, which is the wall between them.
    /// </summary>
    internal static class Room
    {
        public const float Gap = .2f, OpeningWidth = 1.05f, OpeningHeight = 2.13f;
        public const string BulletBoxName = "Extension bullet surface";
        private const float WallCollider = .1f, SlabCollider = .3f;

        public static Vector3 Corner(SpotInfo spot) => new Vector3(spot.Room.Min[0], spot.Room.Floor, spot.Room.Min[1]);
        public static Vector3 Size(SpotInfo spot) => new Vector3(spot.Room.Max[0] - spot.Room.Min[0], spot.Room.Height, spot.Room.Max[1] - spot.Room.Min[1]);

        /// <summary>The room's walls, floor, ceiling and lamps, into <paramref name="shell"/> (at the room's corner, unturned).</summary>
        public static void Build(SpotInfo spot, SceneParts parts, Transform shell, IList<Doorway> doorways, RoomPlan plan = null)
        {
            Vector3 size = Size(spot);
            float w = size.x, h = size.y, d = size.z;
            if (spot.Room.Style == "existing")
            {
                // A space the hideout's model already has: only a floor to be safe on, blocks over what pokes into it,
                // and lamps.
                Box(shell, parts, "Floor collider", new Vector3(w / 2, -SlabCollider / 2, d / 2), new Vector3(w, SlabCollider, d));
                Blocks(spot, parts.For("basement"), parts, shell);
                Lamps(spot, parts, shell, size);
                return;
            }
            SceneParts.Look look = parts.For(spot.Room.Style);

            var walls = new[]
            {
                new Side("South wall", Vector3.zero, Vector3.right, w, Vector3.forward),
                new Side("North wall", new Vector3(0, 0, d), Vector3.right, w, Vector3.back),
                new Side("West wall", Vector3.zero, Vector3.forward, d, Vector3.right),
                new Side("East wall", new Vector3(w, 0, 0), Vector3.forward, d, Vector3.left),
            };
            foreach (Doorway door in doorways)
            {
                Vector3 local = shell.InverseTransformPoint(door.Centre);
                Side wall = walls.OrderBy(s => Mathf.Abs(Vector3.Dot(local - s.Start, s.Inward))).First();
                if (Mathf.Abs(Vector3.Dot(local - wall.Start, wall.Inward)) > Gap * 2)
                {
                    Plugin.Log.LogWarning($"'{spot.Name}': a doorway at {door.Centre} isn't in any of its walls; left out.");
                    continue;
                }
                wall.Openings.Add((Vector3.Dot(local - wall.Start, wall.Along), door.Owner, door.Width > 0 ? door.Width : OpeningWidth, door.Height > 0 ? door.Height : OpeningHeight));
            }

            Surface(shell, "Floor", look.Floor, new[] { new Vector3(0, 0, 0), new Vector3(0, 0, d), new Vector3(w, 0, d), new Vector3(w, 0, 0) },
                    Vector3.up, p => new Vector2(p.x, p.z) * look.FloorUv, look.FloorColour, ShadowCastingMode.On);
            Surface(shell, "Ceiling", look.Ceiling, new[] { new Vector3(0, h, 0), new Vector3(w, h, 0), new Vector3(w, h, d), new Vector3(0, h, d) },
                    Vector3.down, p => new Vector2(p.x, p.z) * look.CeilingUv, Color.white, ShadowCastingMode.TwoSided);
            foreach (Side wall in walls) Wall(shell, look, parts, wall, h);
            // The arches as the spot has them, or as the floor plan has made them: a wall (with its doors), or gone.
            var arches = spot.Room.PillarWalls ?? new List<PillarWallInfo>();
            for (int i = 0; i < arches.Count; i++)
            {
                Vector3 a = shell.InverseTransformPoint(new Vector3(arches[i].From[0], spot.Room.Floor, arches[i].From[1]));
                Vector3 b = shell.InverseTransformPoint(new Vector3(arches[i].To[0], spot.Room.Floor, arches[i].To[1]));
                string mode = plan?.Arch(i) ?? FloorPlan.ArchKeep;
                if (mode == FloorPlan.ArchKeep) PillarWall(shell, look, parts, a, b, h);
                else if (mode == FloorPlan.ArchWall) SolidWall(shell, look, parts, "Arch wall", a, b, PillarDepth, h, PlanDoors(plan, "a:" + i, shell, spot));
            }
            if (plan != null)
                foreach (PlanWall wall in plan.Walls)
                {
                    Vector3 a = shell.InverseTransformPoint(new Vector3(wall.X0, spot.Room.Floor, wall.Z0)), b = shell.InverseTransformPoint(new Vector3(wall.X1, spot.Room.Floor, wall.Z1));
                    // Named with the piece's id, so floor plan mode can hide it while a copy of it is carried.
                    if (wall.IsArch) PillarWall(shell, look, parts, a, b, h, " #" + wall.Id);
                    else SolidWall(shell, look, parts, "Plan wall #" + wall.Id, a, b, FloorPlan.WallThickness, h, PlanDoors(plan, "w:" + wall.Id, shell, spot));
                }

            Blocks(spot, look, parts, shell);
            Props(spot, shell);
            RangeFittings.Marks(spot, shell);
            Box(shell, parts, "Floor collider", new Vector3(w / 2, -SlabCollider / 2, d / 2), new Vector3(w + 2 * Gap, SlabCollider, d + 2 * Gap));
            Box(shell, parts, "Ceiling collider", new Vector3(w / 2, h + SlabCollider / 2, d / 2), new Vector3(w + 2 * Gap, SlabCollider, d + 2 * Gap));

            Lamps(spot, parts, shell, size, plan);
        }

        // Spread evenly over the whole floor: rows running the same way as any pillar walls (so none crosses a beam), a few metres
        // apart both ways, at least as many as the spot asks for. A tube and a bulb at each, for the light switch, and a soft
        // light that reaches the walls, as the game's own lamps have.
        private const float RowEvery = 5, LampEvery = 4.5f;
        private const int MostLamps = 24;

        private static void Lamps(SpotInfo spot, SceneParts parts, Transform shell, Vector3 size, RoomPlan plan = null)
        {
            if (spot.Room.Lamps <= 0) return;
            var walls = (spot.Room.PillarWalls ?? new List<PillarWallInfo>())
                .Select(p => (a: shell.InverseTransformPoint(new Vector3(p.From[0], spot.Room.Floor, p.From[1])), b: shell.InverseTransformPoint(new Vector3(p.To[0], spot.Room.Floor, p.To[1]))))
                .ToList();
            // The axis the lamps run along, and where the bays split across the other one.
            bool alongX = walls.Count > 0 ? Mathf.Abs(walls[0].b.x - walls[0].a.x) >= Mathf.Abs(walls[0].b.z - walls[0].a.z) : size.x > size.z;
            float across = alongX ? size.z : size.x, along = alongX ? size.x : size.z;
            var edges = new List<float> { 0 };
            edges.AddRange(walls.Select(wl => alongX ? wl.a.z : wl.a.x).Where(c => c > .5f && c < across - .5f).OrderBy(c => c));
            edges.Add(across);

            // Every row, as its place across the room.
            var rows = new List<float>();
            for (int bay = 0; bay + 1 < edges.Count; bay++)
            {
                int inBay = Mathf.Max(1, Mathf.FloorToInt((edges[bay + 1] - edges[bay]) / RowEvery));
                for (int i = 0; i < inBay; i++) rows.Add(Mathf.Lerp(edges[bay], edges[bay + 1], (i + .5f) / inBay));
            }
            int each = Mathf.Max(1, Mathf.RoundToInt(along / LampEvery));
            while (rows.Count * each < spot.Room.Lamps) each++;
            while (rows.Count * each > MostLamps && each > 1) each--;

            var spots = new List<Vector3>();
            foreach (float row in rows)
                for (int i = 0; i < each; i++)
                {
                    float place = along * (i + .5f) / each;
                    spots.Add(shell.TransformPoint(alongX ? new Vector3(place, 0, row) : new Vector3(row, 0, place)));
                }

            // With a floor plan: no lamp in a wall (moved off it), and every part of the room walled off from the rest gets one.
            if (plan != null)
            {
                var grid = new PlanGrid(spot, plan);
                var steps = new[] { new Vector2(.5f, 0), new Vector2(-.5f, 0), new Vector2(0, .5f), new Vector2(0, -.5f), new Vector2(.8f, 0), new Vector2(-.8f, 0), new Vector2(0, .8f), new Vector2(0, -.8f) };
                for (int i = 0; i < spots.Count; i++)
                {
                    var p = new Vector2(spots[i].x, spots[i].z);
                    if (!grid.Blocked(p, .35f)) continue;
                    foreach (Vector2 step in steps)
                        if (!grid.Blocked(p + step, .35f)) { spots[i] += new Vector3(step.x, 0, step.y); break; }
                }
                foreach (PlanGrid.Region dark in grid.Regions(spots.Select(s => new Vector2(s.x, s.z))).Where(r => !r.Reached && r.Area >= 1))
                    spots.Add(new Vector3(dark.Middle.x, spot.Room.Floor, dark.Middle.y));
            }

            foreach (Vector3 at in spots)
            {
                Transform tube = parts.Tube(shell, at, alongX ? 90 : 0, size.y), bulb = parts.Bulb(shell, at, size.y);
                if (tube == null && bulb == null) Bulb(shell, at + Vector3.up * (size.y - .35f));
                else Lighting.Add(tube, bulb, Lighting.Fill(shell, at + Vector3.up * (size.y - .5f)));
            }
        }

        // Plain concrete blocks the spot asks for (over parts of the hideout's model that poke into the room).
        private static void Blocks(SpotInfo spot, SceneParts.Look look, SceneParts parts, Transform shell)
        {
            foreach (BlockInfo block in spot.Room.Blocks ?? new List<BlockInfo>())
            {
                Vector3 a = shell.InverseTransformPoint(new Vector3(block.Min[0], block.Min[1], block.Min[2]));
                Vector3 b = shell.InverseTransformPoint(new Vector3(block.Max[0], block.Max[1], block.Max[2]));
                Block(shell, look, parts, "Block", Vector3.Min(a, b), Vector3.Max(a, b));
            }
        }

        // Copies of the hideout's own things, standing in the room. They wait in a switched-off holder while they're placed (and
        // their scripts come off, unless they're live targets), so no script acts on a copy that isn't ready.
        private static void Props(SpotInfo spot, Transform shell)
        {
            if (spot.Room.Props == null || spot.Room.Props.Count == 0) return;
            GameObject[] roots = shell.gameObject.scene.GetRootGameObjects();
            var holder = new GameObject("Extension props");
            holder.SetActive(false);
            holder.transform.SetParent(shell, false);
            foreach (PropInfo prop in spot.Room.Props)
            {
                string[] names = (prop.Path ?? "").Split(new[] { '/' }, 2);
                Transform source = roots.Where(r => r.name == names[0]).Select(r => names.Length > 1 ? r.transform.Find(names[1]) : r.transform).FirstOrDefault(s => s != null);
                if (source == null) { Plugin.Log.LogWarning($"'{spot.Name}': the hideout has no {prop.Path} to copy."); continue; }
                bool moved = prop.Move != null && prop.Move.Length == 3;
                if (!moved && (prop.Position == null || prop.Position.Length != 3)) continue;
                GameObject copy = Object.Instantiate(source.gameObject, holder.transform);
                copy.name = "Extension prop " + source.name;
                if (!prop.Live)
                    foreach (MonoBehaviour script in copy.GetComponentsInChildren<MonoBehaviour>(true)) Object.DestroyImmediate(script);
                copy.transform.SetPositionAndRotation(
                    moved ? source.position + new Vector3(prop.Move[0], prop.Move[1], prop.Move[2]) : new Vector3(prop.Position[0], prop.Position[1], prop.Position[2]),
                    moved ? source.rotation : Quaternion.Euler(0, prop.Facing, 0) * source.rotation);
                copy.transform.localScale = source.lossyScale;
                // More paper targets on a rail that's there already: only the target shows.
                if (prop.TargetOnly)
                    foreach (EFT.Hideout.ShootingRange.RailTarget rail in copy.GetComponentsInChildren<EFT.Hideout.ShootingRange.RailTarget>(true))
                        foreach (MeshRenderer part in copy.GetComponentsInChildren<MeshRenderer>(true))
                            if (!part.transform.IsChildOf(rail._target)) part.enabled = false;
                copy.SetActive(true);
                copy.transform.SetParent(shell, true);
                if (prop.Live) copy.AddComponent<LiveTargets>().Distance = prop.Distance;
            }
            Object.Destroy(holder);
        }

        private sealed class Side
        {
            public readonly string Name; public readonly Vector3 Start, Along, Inward; public readonly float Length;
            public readonly List<(float t, bool owner, float width, float height)> Openings = new List<(float, bool, float, float)>();
            public Side(string name, Vector3 start, Vector3 along, float length, Vector3 inward) { Name = name; Start = start; Along = along; Length = length; Inward = inward; }
            // A point on the wall: t along it, y up, `off` out of the room (into the wall between rooms).
            public Vector3 At(float t, float y, float off = 0) => Start + Along * t + Vector3.up * y - Inward * off;
        }

        private static void Wall(Transform shell, SceneParts.Look look, SceneParts parts, Side wall, float h)
        {
            var holes = wall.Openings.OrderBy(o => o.t)
                .Select(o => (from: Mathf.Max(0, o.t - o.width / 2), to: Mathf.Min(wall.Length, o.t + o.width / 2), o.owner, top: Mathf.Min(o.height, h - .1f))).ToList();
            float t = 0;
            foreach (var hole in holes)
            {
                float top = hole.top;
                Piece(shell, look, parts, wall, t, hole.from, 0, h);
                Piece(shell, look, parts, wall, hole.from, hole.to, top, h);   // over the doorway
                if (hole.owner) Reveal(shell, look, wall, hole.from, hole.to, top);
                t = hole.to;
            }
            Piece(shell, look, parts, wall, t, wall.Length, 0, h);
        }

        // The pillar wall across the room behind the emergency wall, as its model has it (measured from Basement_Room):
        // a beam under the ceiling on pillars, open between them; a pillar at each end, and one in the middle of a long span.
        internal const float PillarDepth = .42f; private const float BeamBottom = 2.49f, EndPillar = .98f, MiddlePillar = 1.63f, MiddleOver = 9;

        internal static void PillarWall(Transform shell, SceneParts.Look look, SceneParts parts, Vector3 a, Vector3 b, float h, string tag = "")
        {
            bool alongX = Mathf.Abs(b.x - a.x) >= Mathf.Abs(b.z - a.z);
            float from = alongX ? Mathf.Min(a.x, b.x) : Mathf.Min(a.z, b.z), to = alongX ? Mathf.Max(a.x, b.x) : Mathf.Max(a.z, b.z);
            float across = alongX ? a.z : a.x, bottom = Mathf.Min(BeamBottom, h - .3f);
            void Part(string name, float t0, float t1, float y0, float y1)
            {
                Vector3 lo = alongX ? new Vector3(t0, y0, across - PillarDepth / 2) : new Vector3(across - PillarDepth / 2, y0, t0);
                Vector3 hi = alongX ? new Vector3(t1, y1, across + PillarDepth / 2) : new Vector3(across + PillarDepth / 2, y1, t1);
                Block(shell, look, parts, name + tag, lo, hi);
            }
            Part("Beam", from, to, bottom, h);
            foreach (var (p0, p1) in Pillars(from, to)) Part("Pillar", p0, p1, 0, bottom);
        }

        /// <summary>Where an arch's pillars stand along it.</summary>
        internal static IEnumerable<(float from, float to)> Pillars(float from, float to)
        {
            yield return (from, from + EndPillar);
            yield return (to - EndPillar, to);
            if (to - from > MiddleOver) yield return ((from + to - MiddlePillar) / 2, (from + to + MiddlePillar) / 2);
        }

        // A floor plan's doors in one wall, in the room's own space.
        private static List<(Vector3 centre, float width, float height)> PlanDoors(RoomPlan plan, string host, Transform shell, SpotInfo spot) =>
            plan == null ? new List<(Vector3, float, float)>() :
            plan.Doors.Where(d => d.Host == host).Select(d => (shell.InverseTransformPoint(new Vector3(d.X, spot.Room.Floor, d.Z)), d.W, d.H)).ToList();

        /// <summary>
        /// A solid wall from a to b (floor points, along x or z), floor to ceiling, with a gap and a lintel at each door. Its
        /// top shows from the overview, so the plan reads as lines from above.
        /// </summary>
        internal static void SolidWall(Transform shell, SceneParts.Look look, SceneParts parts, string name, Vector3 a, Vector3 b, float thickness, float h,
                                       IList<(Vector3 centre, float width, float height)> doors)
        {
            bool alongX = Mathf.Abs(b.x - a.x) >= Mathf.Abs(b.z - a.z);
            float from = alongX ? Mathf.Min(a.x, b.x) : Mathf.Min(a.z, b.z), to = alongX ? Mathf.Max(a.x, b.x) : Mathf.Max(a.z, b.z);
            float across = alongX ? a.z : a.x;
            void Part(float t0, float t1, float y0, float y1)
            {
                if (t1 - t0 < .01f || y1 - y0 < .01f) return;
                Vector3 lo = alongX ? new Vector3(t0, y0, across - thickness / 2) : new Vector3(across - thickness / 2, y0, t0);
                Vector3 hi = alongX ? new Vector3(t1, y1, across + thickness / 2) : new Vector3(across + thickness / 2, y1, t1);
                Block(shell, look, parts, name, lo, hi);
                if (y1 >= h - .001f)
                    Surface(shell, name + " top", look.Wall, new[] { new Vector3(lo.x, h, lo.z), new Vector3(lo.x, h, hi.z), new Vector3(hi.x, h, hi.z), new Vector3(hi.x, h, lo.z) },
                            Vector3.up, p => new Vector2(p.x, p.z) * look.WallUv, Color.white, ShadowCastingMode.Off);
            }
            float t = from;
            foreach (var door in doors.Select(d => (centre: alongX ? d.centre.x : d.centre.z, d.width, d.height)).OrderBy(d => d.centre))
            {
                float g0 = Mathf.Max(t, door.centre - door.width / 2), g1 = Mathf.Min(to, door.centre + door.width / 2);
                if (g1 <= g0) continue;
                Part(t, g0, 0, h);
                Part(g0, g1, Mathf.Min(door.height, h - .1f), h);
                t = g1;
            }
            Part(t, to, 0, h);
        }

        // An upright concrete box from lo to hi: its sides, and its underside if it's off the floor, solid. One-sided like
        // the hideout's own, so from the overview you see past a beam as through the ceilings, and the room reads as one.
        private static void Block(Transform shell, SceneParts.Look look, SceneParts parts, string name, Vector3 lo, Vector3 hi)
        {
            float x0 = lo.x, y0 = lo.y, z0 = lo.z, x1 = hi.x, y1 = hi.y, z1 = hi.z;
            System.Func<Vector3, Vector2> onX = p => new Vector2(p.z, p.y) * look.WallUv, onZ = p => new Vector2(p.x, p.y) * look.WallUv, onY = p => new Vector2(p.x, p.z) * look.WallUv;
            const ShadowCastingMode shadows = ShadowCastingMode.TwoSided;
            Surface(shell, name, look.Wall, new[] { new Vector3(x0, y0, z0), new Vector3(x0, y0, z1), new Vector3(x0, y1, z1), new Vector3(x0, y1, z0) }, Vector3.left, onX, Color.white, shadows);
            Surface(shell, name, look.Wall, new[] { new Vector3(x1, y0, z0), new Vector3(x1, y0, z1), new Vector3(x1, y1, z1), new Vector3(x1, y1, z0) }, Vector3.right, onX, Color.white, shadows);
            Surface(shell, name, look.Wall, new[] { new Vector3(x0, y0, z0), new Vector3(x1, y0, z0), new Vector3(x1, y1, z0), new Vector3(x0, y1, z0) }, Vector3.back, onZ, Color.white, shadows);
            Surface(shell, name, look.Wall, new[] { new Vector3(x0, y0, z1), new Vector3(x1, y0, z1), new Vector3(x1, y1, z1), new Vector3(x0, y1, z1) }, Vector3.forward, onZ, Color.white, shadows);
            if (y0 > .01f)
                Surface(shell, name, look.Wall, new[] { new Vector3(x0, y0, z0), new Vector3(x1, y0, z0), new Vector3(x1, y0, z1), new Vector3(x0, y0, z1) }, Vector3.down, onY, Color.white, shadows);
            Box(shell, parts, name + " collider", (lo + hi) / 2, hi - lo);
        }

        private static void Piece(Transform shell, SceneParts.Look look, SceneParts parts, Side wall, float from, float to, float bottom, float top)
        {
            if (to - from < .01f || top - bottom < .01f) return;
            Surface(shell, wall.Name, look.Wall, new[] { wall.At(from, bottom), wall.At(to, bottom), wall.At(to, top), wall.At(from, top) }, wall.Inward,
                    p => new Vector2(Vector3.Dot(p - wall.Start, wall.Along), p.y) * look.WallUv, Color.white, ShadowCastingMode.TwoSided);
            Vector3 centre = (wall.At(from, bottom) + wall.At(to, top)) / 2 - wall.Inward * (WallCollider / 2);
            Vector3 extent = wall.Along * (to - from) + Vector3.up * (top - bottom) + wall.Inward * WallCollider;
            Box(shell, parts, wall.Name + " collider", centre, new Vector3(Mathf.Abs(extent.x), Mathf.Abs(extent.y), Mathf.Abs(extent.z)));
        }

        // The doorway's sides, top and threshold, across the wall between the two rooms.
        private static void Reveal(Transform shell, SceneParts.Look look, Side wall, float from, float to, float top)
        {
            System.Func<Vector3, Vector2> uv = p => new Vector2(Vector3.Dot(p - wall.Start, wall.Along) + Vector3.Dot(p, wall.Inward), p.y) * look.WallUv;
            Surface(shell, "Doorway side", look.Wall, new[] { wall.At(from, 0), wall.At(from, 0, Gap), wall.At(from, top, Gap), wall.At(from, top) },
                    wall.Along, uv, Color.white, ShadowCastingMode.TwoSided);
            Surface(shell, "Doorway side", look.Wall, new[] { wall.At(to, 0), wall.At(to, 0, Gap), wall.At(to, top, Gap), wall.At(to, top) },
                    -wall.Along, uv, Color.white, ShadowCastingMode.TwoSided);
            Surface(shell, "Doorway top", look.Wall, new[] { wall.At(from, top), wall.At(to, top), wall.At(to, top, Gap), wall.At(from, top, Gap) },
                    Vector3.down, uv, Color.white, ShadowCastingMode.TwoSided);
            Surface(shell, "Doorway floor", look.Floor, new[] { wall.At(from, 0), wall.At(to, 0), wall.At(to, 0, Gap), wall.At(from, 0, Gap) },
                    Vector3.up, p => new Vector2(p.x, p.z) * look.FloorUv, look.FloorColour, ShadowCastingMode.On);
        }

        internal static void Surface(Transform shell, string name, Material material, Vector3[] corners, Vector3 normal,
                                    System.Func<Vector3, Vector2> uv, Color colour, ShadowCastingMode shadows)
        {
            var go = new GameObject("Extension " + name);
            go.transform.SetParent(shell, false);
            var mesh = new Mesh { name = "Extension " + name };
            var uvs = new Vector2[4];
            for (int i = 0; i < 4; i++) uvs[i] = uv(corners[i]);
            // Unity draws a triangle's clockwise side: pick the order whose face looks along the normal.
            bool flip = Vector3.Dot(Vector3.Cross(corners[1] - corners[0], corners[2] - corners[0]), normal) < 0;
            mesh.vertices = corners;
            mesh.uv = uvs;
            mesh.colors = new[] { colour, colour, colour, colour };
            mesh.normals = new[] { normal, normal, normal, normal };
            mesh.triangles = flip ? new[] { 0, 2, 1, 0, 3, 2 } : new[] { 0, 1, 2, 0, 2, 3 };
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = shadows;
        }

        internal static void Box(Transform shell, SceneParts parts, string name, Vector3 centre, Vector3 size)
        {
            var go = new GameObject("Extension " + name) { layer = parts.ColliderLayer };
            go.transform.SetParent(shell, false);
            var box = go.AddComponent<BoxCollider>();
            box.center = centre; box.size = size;
            parts.Bullets?.Add(shell, centre, size);
        }

        // When the hideout has no ceiling lamp to copy: a warm light like the bunker's.
        private static void Bulb(Transform shell, Vector3 at)
        {
            var go = new GameObject("Extension light");
            go.transform.SetParent(shell, false);
            go.transform.position = at;
            var light = go.AddComponent<Light>();
            light.type = LightType.Point; light.range = 7; light.intensity = 1.2f;
            light.color = new Color(1f, .86f, .7f); light.shadows = LightShadows.Soft;
        }
    }
}
