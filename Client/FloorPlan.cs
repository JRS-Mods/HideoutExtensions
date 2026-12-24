using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using UnityEngine;

namespace HideoutExtensions
{
    /// <summary>A wall you've put across a room: floor to ceiling, from one point to another (world x, z), straight along x or z.</summary>
    internal sealed class PlanWall
    {
        public string Id;
        /// <summary>"arch" for an arch (a beam on pillars, open between them); a plain wall otherwise.</summary>
        public string Kind;
        public float X0, Z0, X1, Z1;
        [JsonIgnore] public bool IsArch => Kind == FloorPlan.ArchKeep;
        [JsonIgnore] public float Thickness => IsArch ? Room.PillarDepth : FloorPlan.WallThickness;
        [JsonIgnore] public bool AlongX => Mathf.Abs(X1 - X0) >= Mathf.Abs(Z1 - Z0);
        [JsonIgnore] public Vector2 A => new Vector2(X0, Z0);
        [JsonIgnore] public Vector2 B => new Vector2(X1, Z1);
        public PlanWall Copy() => (PlanWall)MemberwiseClone();
    }

    /// <summary>
    /// A door you've put in a wall: in one of your walls ("w:id"), in an arch made a wall ("a:index"), or in the wall between
    /// this room and another built one ("s:spot id", <see cref="Other"/> that room). <see cref="Facing"/> is the side its leaf
    /// is on (the way it swings); <see cref="Open"/> is a doorway with no door in it.
    /// </summary>
    internal sealed class PlanDoor
    {
        public string Id, Host, Other;
        public float X, Z, Facing, Thickness;
        public bool Open;
        /// <summary>The doorway's size (0: an ordinary door's). An opening (<see cref="Open"/>) is as wide as you stretch it.</summary>
        public float Width, Height;
        /// <summary>
        /// Through the hideout's own walls (<see cref="Host"/> "h"): (X, Y, Z) is the doorway's side on the face it was put on,
        /// <see cref="Facing"/> looks out of that face, and the far side is <see cref="Depth"/> behind it.
        /// </summary>
        public float Y, Depth;
        [JsonIgnore] public float W => Width > 0 ? Width : FloorPlan.DoorWidth;
        [JsonIgnore] public float H => Height > 0 ? Height : FloorPlan.DoorHeight;
        [JsonIgnore] public bool IsThrough => Host == FloorPlan.ThroughHost;
        [JsonIgnore] public Vector3 A => new Vector3(X, Y, Z);
        [JsonIgnore] public Vector3 B => A - Geometry.Forward(Facing) * Depth;
        public PlanDoor Copy() => (PlanDoor)MemberwiseClone();
    }

    /// <summary>How you've laid out one room: what's become of its arches, and your own walls and doors.</summary>
    internal sealed class RoomPlan
    {
        /// <summary>By the arch's place in the spot's pillarWalls: "wall" or "none" (missing: the arch as built).</summary>
        public Dictionary<int, string> Arches = new Dictionary<int, string>();
        public List<PlanWall> Walls = new List<PlanWall>();
        public List<PlanDoor> Doors = new List<PlanDoor>();
        /// <summary>The room's own doors you've taken out: "way:n" (through the hideout's walls), "opening", "link:n".</summary>
        public List<string> Removed = new List<string>();

        public string Arch(int index) => Arches != null && Arches.TryGetValue(index, out string mode) ? mode : FloorPlan.ArchKeep;
        [JsonIgnore] public bool Empty => (Arches == null || Arches.Count == 0) && (Walls == null || Walls.Count == 0) && (Doors == null || Doors.Count == 0) && (Removed == null || Removed.Count == 0);
    }

    /// <summary>
    /// The floor plans of the profile that's playing (BepInEx/config/jrs.hideoutextensions.plan.&lt;profile id&gt;.json):
    /// rooms are built as the spot has them, then changed by these. Also the plan's geometry that the room builder, the
    /// editor and the reach check share.
    /// </summary>
    internal static class FloorPlan
    {
        public const string ArchKeep = "arch", ArchWall = "wall", ArchNone = "none";
        public const float WallThickness = .2f;
        /// <summary>The plan that holds the doors and openings through the hideout's own walls (it's no room's).</summary>
        public const string HideoutKey = "hideout", ThroughHost = "h";
        /// <summary>A wide opening through the hideout's walls stops under the overview's roof and the beams (2.49 m).</summary>
        public const float OpeningTop = 2.45f;

        /// <summary>Doors and openings through the hideout's own walls (from a room or between the hideout's own rooms).</summary>
        public static List<PlanDoor> ThroughDoors => DoorsOf(HideoutKey);

        // What a room with no plan has: nothing (shared, never added to).
        private static readonly List<PlanDoor> noDoors = new List<PlanDoor>();
        private static readonly List<PlanWall> noWalls = new List<PlanWall>();

        /// <summary>A room's planned doors (none if it's as built). Read only.</summary>
        public static List<PlanDoor> DoorsOf(string spotId) => For(spotId)?.Doors ?? noDoors;

        /// <summary>A room's planned walls and arches (none if it's as built). Read only.</summary>
        public static List<PlanWall> WallsOf(string spotId) => For(spotId)?.Walls ?? noWalls;
        public static float DoorWidth => Room.OpeningWidth;
        public static float DoorHeight => Room.OpeningHeight;

        private static Dictionary<string, RoomPlan> plans = new Dictionary<string, RoomPlan>();
        private static string file, profileId;
        private static int lookedFrame = -1;
        // The plan file as last read or written here: written by something else since (another player's plan, in a hideout
        // shared with them), it's read again and the rooms built round it.
        private static readonly FileStamp stamp = new FileStamp();

        /// <summary>
        /// Five times a second while the hideout's up: the plan file read again if something else has written it, and true if the
        /// plans are different now (the rooms are to be built again). Never while the plan's being edited here.
        /// </summary>
        /// <summary>The hideout's gone: the plans are read again on the next visit, even for the same profile (a shared hideout's).</summary>
        internal static void Forget() => profileId = null;

        internal static bool Reread()
        {
            if (raidPlans != null || file == null || FloorPlanEditor.Editing || !stamp.Changed()) return false;
            var read = SaveFile.Read<Dictionary<string, RoomPlan>>(file, "the rooms stay as they are");
            if (read == null && System.IO.File.Exists(file)) return false;
            var fresh = Tidy(read ?? new Dictionary<string, RoomPlan>());
            if (Json.Write(fresh) == Json.Write(plans)) return false;
            plans = fresh;
            Plugin.Log.LogInfo($"Floor plan: changed by someone else; {plans.Count} room plan(s) now.");
            return true;
        }

        // A raid copy of the hideout is laid out as the snapshot it was built from has it (the host's, in co-op), never as the
        // file; the plans in the file are left as they are.
        private static Dictionary<string, RoomPlan> raidPlans;

        /// <summary>The raid copy's plans from its snapshot (null: the playing profile's own, as before snapshots carried them).</summary>
        public static void UseRaidPlans(Dictionary<string, RoomPlan> plans)
        {
            raidPlans = plans;
            if (raidPlans != null) Tidy(raidPlans);
        }

        /// <summary>The playing profile's saved plans, for a raid's snapshot.</summary>
        public static Dictionary<string, RoomPlan> ForRaid()
        {
            Load();
            return Json.Read<Dictionary<string, RoomPlan>>(Json.Write(plans.Where(p => !p.Value.Empty).ToDictionary(p => p.Key, p => p.Value)));
        }

        private static Dictionary<string, RoomPlan> Plans
        {
            get
            {
                if (raidPlans != null) return raidPlans;
                Load();
                return plans;
            }
        }

        // The playing profile's plans, read again when it's another profile (asked once a frame: it's asked a lot).
        private static void Load()
        {
            if (Time.frameCount == lookedFrame && profileId != null) return;
            lookedFrame = Time.frameCount;
            string id = HideoutScene.ProfileId();
            if (string.IsNullOrEmpty(id) || id == profileId) return;
            profileId = id;
            file = HideoutScene.ProfileFile("plan", id);
            plans = Tidy(SaveFile.Read<Dictionary<string, RoomPlan>>(file, "the rooms are as built") ?? new Dictionary<string, RoomPlan>());
            stamp.Took(file);
            Plugin.Log.LogInfo($"Floor plan: {plans.Count} room plan(s) for this profile.");
        }

        // Plans as read (from the file, a snapshot or an undo): none missing, and every list there to add to.
        private static Dictionary<string, RoomPlan> Tidy(Dictionary<string, RoomPlan> all)
        {
            foreach (string id in all.Where(p => p.Value == null).Select(p => p.Key).ToList()) all.Remove(id);
            foreach (RoomPlan plan in all.Values)
            {
                plan.Arches = plan.Arches ?? new Dictionary<int, string>();
                plan.Walls = plan.Walls ?? new List<PlanWall>();
                plan.Doors = plan.Doors ?? new List<PlanDoor>();
                plan.Removed = plan.Removed ?? new List<string>();
            }
            return all;
        }

        /// <summary>A room's plan, or null if it's as built.</summary>
        public static RoomPlan For(string spotId)
        {
            return spotId != null && Plans.TryGetValue(spotId, out RoomPlan plan) && !plan.Empty ? plan : null;
        }

        /// <summary>A room's plan to change (made if there's none).</summary>
        public static RoomPlan Edit(string spotId)
        {
            Load();
            if (!plans.TryGetValue(spotId, out RoomPlan plan)) plans[spotId] = plan = new RoomPlan();
            return plan;
        }

        /// <summary>What a room's built round, for knowing when to build it again.</summary>
        public static string Key(string spotId)
        {
            RoomPlan plan = For(spotId);
            return plan == null ? "" : Json.Write(plan);
        }

        public static string Snapshot() { Load(); return Json.Write(plans); }

        public static void Restore(string snapshot)
        {
            plans = Tidy(Json.Read<Dictionary<string, RoomPlan>>(snapshot) ?? new Dictionary<string, RoomPlan>());
        }

        /// <summary>One of a room's own doors (from its spot) that you've taken out.</summary>
        public static bool IsRemoved(SpotInfo spot, string key) => Editable(spot) && For(spot.Id)?.Removed?.Contains(key) == true;

        public static void Save()
        {
            if (file == null) return;
            try
            {
                foreach (string empty in plans.Where(p => p.Value.Empty).Select(p => p.Key).ToList()) plans.Remove(empty);
                SaveFile.Write(file, Json.Write(plans, true));
                stamp.Took(file);
            }
            catch (Exception e) { Plugin.Log.LogWarning($"Couldn't save {file}: {e.Message}"); }
        }

        public static string NewId() => Guid.NewGuid().ToString("N").Substring(0, 8);

        /// <summary>
        /// The room's own arches become pieces of its plan (an arch, or a wall if it was made one, with its doors), so they move,
        /// stretch and come out like anything you've put in. Nothing changes in the room.
        /// </summary>
        public static void Adopt(SpotInfo spot)
        {
            if (ArchCount(spot) > 0) Adopt(spot, Edit(spot.Id));
        }

        /// <summary>The same, into a plan given.</summary>
        internal static void Adopt(SpotInfo spot, RoomPlan plan)
        {
            for (int i = 0; i < ArchCount(spot); i++)
            {
                string mode = plan.Arch(i);
                if (mode == ArchNone) continue;
                var wall = new PlanWall { Id = NewId(), Kind = mode == ArchWall ? null : ArchKeep, X0 = ArchFrom(spot, i).x, Z0 = ArchFrom(spot, i).y, X1 = ArchTo(spot, i).x, Z1 = ArchTo(spot, i).y };
                plan.Walls.Add(wall);
                foreach (PlanDoor door in plan.Doors.Where(d => d.Host == "a:" + i)) door.Host = "w:" + wall.Id;
                plan.Arches[i] = ArchNone;
            }
        }

        /// <summary>Rooms you can lay out: the mod's own (not a space the hideout's model already has).</summary>
        public static bool Editable(SpotInfo spot) => spot?.Room?.Min != null && spot.Room.Max != null && spot.Room.Style != "existing";

        public static Vector2 Min(SpotInfo spot) => new Vector2(spot.Room.Min[0], spot.Room.Min[1]);
        public static Vector2 Max(SpotInfo spot) => new Vector2(spot.Room.Max[0], spot.Room.Max[1]);

        /// <summary>A straight piece of wall on the floor plan (world x, z): along x or z, at <see cref="Line"/> across.</summary>
        internal sealed class Host
        {
            public string Id, Other;
            public bool AlongX;
            public float Line, From, To, Thickness;
            public Vector2 At(float t) => AlongX ? new Vector2(t, Line) : new Vector2(Line, t);
            public float Along(Vector2 p) => AlongX ? p.x : p.y;
            public float Across(Vector2 p) => AlongX ? p.y : p.x;
        }

        public static Host Segment(string id, Vector2 a, Vector2 b, float thickness, string other = null)
        {
            bool alongX = Mathf.Abs(b.x - a.x) >= Mathf.Abs(b.y - a.y);
            return new Host
            {
                Id = id, Other = other, AlongX = alongX, Thickness = thickness,
                Line = alongX ? a.y : a.x,
                From = alongX ? Mathf.Min(a.x, b.x) : Mathf.Min(a.y, b.y),
                To = alongX ? Mathf.Max(a.x, b.x) : Mathf.Max(a.y, b.y),
            };
        }

        public static Vector2 ArchFrom(SpotInfo spot, int i) => new Vector2(spot.Room.PillarWalls[i].From[0], spot.Room.PillarWalls[i].From[1]);
        public static Vector2 ArchTo(SpotInfo spot, int i) => new Vector2(spot.Room.PillarWalls[i].To[0], spot.Room.PillarWalls[i].To[1]);
        public static int ArchCount(SpotInfo spot) => spot.Room.PillarWalls?.Count ?? 0;

        /// <summary>
        /// Every wall a door can go in, in this room: your walls, its arches made walls, and its sides that another built room
        /// of the mod's own stands against.
        /// </summary>
        public static List<Host> Hosts(SpotInfo spot, RoomPlan plan, IEnumerable<SpotInfo> built)
        {
            var hosts = new List<Host>();
            if (plan != null)
                foreach (PlanWall wall in plan.Walls.Where(w => !w.IsArch))
                    hosts.Add(Segment("w:" + wall.Id, wall.A, wall.B, WallThickness));
            for (int i = 0; i < ArchCount(spot); i++)
                if (plan?.Arch(i) == ArchWall) hosts.Add(Segment("a:" + i, ArchFrom(spot, i), ArchTo(spot, i), Room.PillarDepth));
            Vector2 min = Min(spot), max = Max(spot);
            foreach (SpotInfo other in built)
            {
                if (other == spot || !Editable(other)) continue;
                Vector2 omin = Min(other), omax = Max(other);
                float x0 = Mathf.Max(min.x, omin.x), x1 = Mathf.Min(max.x, omax.x), z0 = Mathf.Max(min.y, omin.y), z1 = Mathf.Min(max.y, omax.y);
                const float near = .5f;
                if (x1 - x0 > DoorWidth + .4f)
                {
                    if (omin.y >= max.y - .01f && omin.y - max.y <= near) hosts.Add(new Host { Id = "s:" + other.Id, Other = other.Id, AlongX = true, Line = (max.y + omin.y) / 2, From = x0, To = x1, Thickness = omin.y - max.y });
                    if (omax.y <= min.y + .01f && min.y - omax.y <= near) hosts.Add(new Host { Id = "s:" + other.Id, Other = other.Id, AlongX = true, Line = (min.y + omax.y) / 2, From = x0, To = x1, Thickness = min.y - omax.y });
                }
                if (z1 - z0 > DoorWidth + .4f)
                {
                    if (omin.x >= max.x - .01f && omin.x - max.x <= near) hosts.Add(new Host { Id = "s:" + other.Id, Other = other.Id, AlongX = false, Line = (max.x + omin.x) / 2, From = z0, To = z1, Thickness = omin.x - max.x });
                    if (omax.x <= min.x + .01f && min.x - omax.x <= near) hosts.Add(new Host { Id = "s:" + other.Id, Other = other.Id, AlongX = false, Line = (min.x + omax.x) / 2, From = z0, To = z1, Thickness = min.x - omax.x });
                }
            }
            return hosts;
        }

        /// <summary>The doors in a host: this room's own, and for a wall shared with another room, those put in from its side.</summary>
        public static IEnumerable<PlanDoor> DoorsIn(SpotInfo spot, Host host)
        {
            RoomPlan plan = For(spot.Id);
            if (plan != null) foreach (PlanDoor door in plan.Doors) if (door.Host == host.Id) yield return door;
            if (host.Other == null) yield break;
            RoomPlan theirs = For(host.Other);
            if (theirs != null) foreach (PlanDoor door in theirs.Doors) if (door.Host == "s:" + spot.Id) yield return door;
        }
    }

    /// <summary>
    /// A room's floor in 10 cm cells, with its arches' pillars, walls you've put in, and arches made walls blocking it (their
    /// doors open): which parts of the room you can get to from where.
    /// </summary>
    internal sealed class PlanGrid
    {
        private const float Cell = .1f;
        private readonly int nx, nz;
        private readonly bool[] blocked;
        private readonly Vector2 origin;
        private int[] regionOf;

        public sealed class Region
        {
            public readonly List<int> Cells = new List<int>();
            public bool Reached;
            public Vector2 Min = new Vector2(float.MaxValue, float.MaxValue), Max = new Vector2(float.MinValue, float.MinValue);
            public float Area => Cells.Count * Cell * Cell;
            public Vector2 Middle;
        }

        public PlanGrid(SpotInfo spot, RoomPlan plan)
        {
            origin = FloorPlan.Min(spot);
            Vector2 size = FloorPlan.Max(spot) - origin;
            nx = Mathf.Max(1, Mathf.CeilToInt(size.x / Cell));
            nz = Mathf.Max(1, Mathf.CeilToInt(size.y / Cell));
            blocked = new bool[nx * nz];
            for (int i = 0; i < FloorPlan.ArchCount(spot); i++)
            {
                string mode = plan?.Arch(i) ?? FloorPlan.ArchKeep;
                if (mode == FloorPlan.ArchNone) continue;
                FloorPlan.Host arch = FloorPlan.Segment("a:" + i, FloorPlan.ArchFrom(spot, i), FloorPlan.ArchTo(spot, i), Room.PillarDepth);
                if (mode == FloorPlan.ArchWall) { Fill(arch, arch.From, arch.To, true); continue; }
                foreach (var (from, to) in Room.Pillars(arch.From, arch.To)) Fill(arch, from, to, true);
            }
            if (plan == null) return;
            foreach (PlanWall wall in plan.Walls)
            {
                FloorPlan.Host line = FloorPlan.Segment("w:" + wall.Id, wall.A, wall.B, wall.Thickness);
                if (!wall.IsArch) { Fill(line, null, null, true); continue; }
                foreach (var (from, to) in Room.Pillars(line.From, line.To)) Fill(line, from, to, true);
            }
            foreach (PlanDoor door in plan.Doors)
            {
                if (door.Host == null || door.Host.StartsWith("s:", StringComparison.Ordinal) || door.IsThrough) continue;
                bool alongX = Geometry.AlongX(door.Facing);   // a door facing along z stands in a wall along x
                var host = new FloorPlan.Host { AlongX = alongX, Line = alongX ? door.Z : door.X, Thickness = Mathf.Max(door.Thickness, FloorPlan.WallThickness) + .1f };
                float t = alongX ? door.X : door.Z;
                Fill(host, t - door.W / 2, t + door.W / 2, false);
            }
        }

        private void Fill(FloorPlan.Host host, float? from, float? to, bool value)
        {
            float t0 = from ?? host.From, t1 = to ?? host.To, half = host.Thickness / 2;
            Vector2 a = host.AlongX ? new Vector2(t0, host.Line - half) : new Vector2(host.Line - half, t0);
            Vector2 b = host.AlongX ? new Vector2(t1, host.Line + half) : new Vector2(host.Line + half, t1);
            // Only the cells whose middles can be in the box (a cell more each way for rounding).
            CellsOver(a, b, out int x0, out int z0, out int x1, out int z1);
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    Vector2 c = Centre(x, z);
                    if (c.x >= a.x && c.x <= b.x && c.y >= a.y && c.y <= b.y) blocked[z * nx + x] = value;
                }
        }

        // The cells from a to b on the floor, a cell's margin round them, kept to the room.
        private void CellsOver(Vector2 a, Vector2 b, out int x0, out int z0, out int x1, out int z1)
        {
            x0 = Mathf.Max(0, Mathf.FloorToInt((a.x - origin.x) / Cell) - 1); x1 = Mathf.Min(nx - 1, Mathf.CeilToInt((b.x - origin.x) / Cell) + 1);
            z0 = Mathf.Max(0, Mathf.FloorToInt((a.y - origin.y) / Cell) - 1); z1 = Mathf.Min(nz - 1, Mathf.CeilToInt((b.y - origin.y) / Cell) + 1);
        }

        // Field by field, here and wherever every cell's gone through: Unity's own vector maths is a call into the game each time.
        private Vector2 Centre(int x, int z) => new Vector2 { x = origin.x + (x + .5f) * Cell, y = origin.y + (z + .5f) * Cell };

        private float SqrDistance(int x, int z, Vector2 to)
        {
            Vector2 c = Centre(x, z);
            return (c.x - to.x) * (c.x - to.x) + (c.y - to.y) * (c.y - to.y);
        }

        public bool Blocked(Vector2 p, float radius)
        {
            CellsOver(p - Vector2.one * radius, p + Vector2.one * radius, out int x0, out int z0, out int x1, out int z1);
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                    if (blocked[z * nx + x] && SqrDistance(x, z, p) <= radius * radius) return true;
            return false;
        }

        private int CellAt(Vector2 p)
        {
            int x = Mathf.Clamp(Mathf.FloorToInt((p.x - origin.x) / Cell), 0, nx - 1), z = Mathf.Clamp(Mathf.FloorToInt((p.y - origin.y) / Cell), 0, nz - 1);
            int best = z * nx + x;
            if (!blocked[best]) return best;
            // Next to a wall: the nearest free cell within half a metre.
            float bestD = float.MaxValue; best = -1;
            for (int dz = -5; dz <= 5; dz++)
                for (int dx = -5; dx <= 5; dx++)
                {
                    int cx = x + dx, cz = z + dz;
                    if (cx < 0 || cz < 0 || cx >= nx || cz >= nz || blocked[cz * nx + cx]) continue;
                    float d = dx * dx + dz * dz;
                    if (d < bestD) { bestD = d; best = cz * nx + cx; }
                }
            return best;
        }

        /// <summary>The room's free floor in pieces you can't walk between, each marked if one of <paramref name="seeds"/> is in it.</summary>
        public List<Region> Regions(IEnumerable<Vector2> seeds)
        {
            var region = new int[blocked.Length];
            var regions = new List<Region>();
            var queue = new Queue<int>();
            for (int start = 0; start < blocked.Length; start++)
            {
                if (blocked[start] || region[start] != 0) continue;
                var r = new Region();
                regions.Add(r);
                region[start] = regions.Count;
                queue.Enqueue(start);
                float sumX = 0, sumZ = 0;
                Vector2 min = r.Min, max = r.Max;
                while (queue.Count > 0)
                {
                    int i = queue.Dequeue();
                    r.Cells.Add(i);
                    Vector2 c = Centre(i % nx, i / nx);
                    sumX += c.x; sumZ += c.y;
                    if (c.x < min.x) min.x = c.x;
                    if (c.y < min.y) min.y = c.y;
                    if (c.x > max.x) max.x = c.x;
                    if (c.y > max.y) max.y = c.y;
                    int x = i % nx, z = i / nx;
                    void Visit(int cx, int cz)
                    {
                        if (cx < 0 || cz < 0 || cx >= nx || cz >= nz) return;
                        int j = cz * nx + cx;
                        if (blocked[j] || region[j] != 0) return;
                        region[j] = regions.Count;
                        queue.Enqueue(j);
                    }
                    Visit(x + 1, z); Visit(x - 1, z); Visit(x, z + 1); Visit(x, z - 1);
                }
                // The middle: the region's own cell nearest its average (an L-shaped room's average can be outside it).
                r.Min = min; r.Max = max;
                var mean = new Vector2(sumX / r.Cells.Count, sumZ / r.Cells.Count);
                int nearest = r.Cells.OrderBy(i => SqrDistance(i % nx, i / nx, mean)).First();
                r.Middle = Centre(nearest % nx, nearest / nx);
            }
            regionOf = region;
            foreach (Vector2 seed in seeds)
            {
                int cell = CellAt(seed);
                if (cell >= 0 && region[cell] > 0) regions[region[cell] - 1].Reached = true;
            }
            return regions;
        }

        /// <summary>Which of the last <see cref="Regions"/> a floor point is in (the nearest free floor to it), or -1.</summary>
        public int RegionAt(Vector2 p)
        {
            if (regionOf == null) return -1;
            int cell = CellAt(p);
            return cell >= 0 ? regionOf[cell] - 1 : -1;
        }

        /// <summary>Where a doorway in the room's outline lets you in: just inside the room from it.</summary>
        public static Vector2 Inside(SpotInfo spot, Vector3 doorway)
        {
            Vector2 min = FloorPlan.Min(spot), max = FloorPlan.Max(spot);
            return new Vector2(Mathf.Clamp(doorway.x, min.x + .3f, max.x - .3f), Mathf.Clamp(doorway.z, min.y + .3f, max.y - .3f));
        }
    }
}
