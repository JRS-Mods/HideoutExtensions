using System;
using System.Collections.Generic;
using EFT.Hideout;
using System.Text.Json.Serialization;
using UnityEngine;

namespace HideoutExtensions
{
    /// <summary>
    /// For other client mods: the room extensions in the hideout, and an event when a built room is in the scene, so a
    /// mod can furnish it. Spots themselves (where, how big, what they cost) come from the server mod: drop a JSON file
    /// in a "hideoutextensions" folder of your own server mod. Reference HideoutExtensions.dll and add
    /// [BepInDependency("jrs.hideoutextensions", BepInDependency.DependencyFlags.SoftDependency)].
    /// </summary>
    public static class HideoutExtensionsApi
    {
        /// <summary>
        /// A built room has been put in the hideout scene. Raised once per room on every hideout visit (the rooms are
        /// rebuilt each time the hideout loads), and when a room finishes building while you're in the hideout. Whatever you add under
        /// <see cref="ExtensionRoom.Root"/> goes when the hideout unloads.
        /// </summary>
        public static event Action<ExtensionRoom> RoomReady;

        /// <summary>
        /// Asked before an area (or another mod's thing) is picked up on the overview to be moved, with its name. Return true to
        /// go ahead now. Return false to hold it: call the action you're given to start the move later (on Unity's main thread;
        /// it does nothing if something else is being moved by then), or never, to not start it. For a hideout shared between
        /// players, so only one of them moves things at a time.
        /// </summary>
        public static Func<string, Action, bool> BeforeMove;

        /// <summary>
        /// Asked before a moved area is put down: its type (as the layout file has it) and the floor point under its icon. Return
        /// why it can't go there (shown to the player), or null. For a mod with its own things in a room.
        /// </summary>
        public static Func<string, Vector3, string> CanPutDown;

        /// <summary>An area or another mod's thing is being moved on the overview right now.</summary>
        public static bool Moving => AreaMover.IsMoving;

        /// <summary>
        /// The area being moved on the overview just now: its type (as the layout file has it) and where it is from its home spot
        /// (metres east and north, degrees turned). False if no area is. For a hideout shared between players, to show the move to
        /// the others as it happens.
        /// </summary>
        public static bool Carrying(out string area, out float x, out float z, out float yaw) => AreaMover.Carrying(out area, out x, out z, out yaw);

        /// <summary>Where the layout has an area (its type), from its home spot: all zero if it hasn't been moved. False if the hideout isn't up.</summary>
        public static bool PlacedAt(string area, out float x, out float z, out float yaw) => AreaMover.PlacedAt(area, out x, out z, out yaw);

        /// <summary>
        /// Another player's move of an area, shown here as it happens (a hideout shared with them): the area (its type) goes where
        /// they have it, from its home spot, and stays there for <paramref name="seconds"/> after the last call, or until the
        /// layout file's read again (their move saved). Nothing's saved here. False if the area isn't in the scene, or it's being
        /// moved here.
        /// </summary>
        public static bool ShowMove(string area, float x, float z, float yaw, float seconds) => AreaMover.ShowMove(area, x, z, yaw, seconds);

        /// <summary>
        /// The layout file or a floor plan has just been written by something else (a hideout shared with them): looked at on the
        /// next frame rather than within a fifth of a second.
        /// </summary>
        public static void LayoutWritten()
        {
            AreaMover.LookNow();
            Extensions.LookNow();
        }

        /// <summary>
        /// The floor point an area stands on (under its icon): where it's been moved to, or will be once the game has given it its
        /// data (early in loading it hasn't been put there yet); where it is if it hasn't been moved. For working out which room
        /// an area is in.
        /// </summary>
        public static Vector3 StandsAt(HideoutArea area) => area == null ? Vector3.zero : AreaMover.StandsAt(area);

        /// <summary>
        /// One of your areas has been put somewhere new (given a room of its own, say): it's at home there now, and where it had
        /// been moved to from its old place is forgotten.
        /// </summary>
        public static void Rehome(HideoutArea area) => AreaMover.Rehome(area);

        /// <summary>Areas have moved: one was put down (or sent back), or the layout was read again because something else wrote it.</summary>
        public static event Action AreasMoved;

        internal static void RaiseAreasMoved()
        {
            try { AreasMoved?.Invoke(); }
            catch (Exception e) { Plugin.Log.LogWarning("After an area moved: " + e.Message); }
        }

        /// <summary>Every spot the server knows of, with its state, as last fetched (empty outside the hideout).</summary>
        public static IReadOnlyList<SpotInfo> Spots => Extensions.SpotList;

        /// <summary>The rooms in the scene right now.</summary>
        public static IReadOnlyList<ExtensionRoom> Rooms => Extensions.RoomList;

        /// <summary>
        /// Lets players move something of yours from the hideout's overview the way they move its areas: right-click its
        /// icon, and <see cref="MovableThing.Root"/> follows the mouse until it's put down (<see cref="MovableThing.Placed"/>
        /// is called; keep it there, and remember it if it should be there next visit) or the move's cancelled (it goes
        /// back). Adding it again with the same icon or root replaces the old one; things whose icon or root is gone are
        /// dropped.
        /// </summary>
        public static void AddMovable(MovableThing thing) => AreaMover.Add(thing);

        /// <summary>No longer movable from the overview.</summary>
        public static void RemoveMovable(MovableThing thing) => AreaMover.Remove(thing);

        /// <summary>
        /// An icon of yours that must never move anything, though it may be a copy of an area's (which would otherwise move
        /// that area): right-clicking it only shows the reason. Gone once the icon is destroyed.
        /// </summary>
        public static void AddUnmovable(GameObject icon, string reason) => AreaMover.AddUnmovable(icon, reason);

        /// <summary>
        /// For a mod that loads the hideout's scene as a raid map (Hideout Siege): the rooms the playing profile has built
        /// and where it has put its areas, as text to keep or send to the other players in the raid. Call it in the raid,
        /// as the map loads.
        /// </summary>
        public static string RaidCopySnapshot() => RaidCopy.Take();

        /// <summary>
        /// Builds a <see cref="RaidCopySnapshot"/> (this player's, or the host's in co-op) into the hideout scene that's loaded
        /// as the raid's map: the built rooms, their doorways cut and doors in, their lamps lit, <see cref="RoomReady"/> raised
        /// for each, and the areas where they were put. Nothing that's only for the hideout (build prompts, the overview,
        /// the rooms' own navmesh). It all goes with the raid.
        /// </summary>
        public static void BuildRaidCopy(string snapshot) => RaidCopy.Build(snapshot);

        /// <summary>
        /// In a raid copy only (after <see cref="BuildRaidCopy"/>): a room of your own, built for this raid alone, given as a
        /// spot's JSON like the server's files (an <c>opening</c> from a built room joins it on, and <c>"open": true</c> leaves
        /// that doorway without a door). It's laid out with the rest straight away, and goes with the raid. Null if it's in,
        /// otherwise why not.
        /// </summary>
        public static string AddRaidRoom(string spotJson) => RaidCopy.AddRoom(spotJson);

        internal static void Raise(ExtensionRoom room)
        {
            if (RoomReady == null) return;
            foreach (Action<ExtensionRoom> handler in RoomReady.GetInvocationList())
            {
                try { handler(room); }
                catch (Exception e) { Plugin.Log.LogError($"A RoomReady handler ({handler.Method.DeclaringType?.FullName}) failed for '{room.Spot.Name}': {e}"); }
            }
        }
    }

    /// <summary>Something another mod lets players move from the overview (see <see cref="HideoutExtensionsApi.AddMovable"/>).</summary>
    public sealed class MovableThing
    {
        /// <summary>What the overview calls it while it's being moved.</summary>
        public string Name { get; set; }
        /// <summary>Its icon on the overview: a right-click on it, or on anything under it, picks it up.</summary>
        public GameObject Icon { get; set; }
        /// <summary>What follows the mouse: its origin goes where the mouse points on the floor, and it turns about it.</summary>
        public Transform Root { get; set; }
        /// <summary>Optional: why it can't go at a position and rotation (it isn't put down there), or null if it can.</summary>
        public Func<Vector3, Quaternion, string> Check { get; set; }
        /// <summary>It's been put down at this position and rotation.</summary>
        public Action<Vector3, Quaternion> Placed { get; set; }
    }

    /// <summary>A built room in the hideout scene.</summary>
    public sealed class ExtensionRoom
    {
        public SpotInfo Spot { get; internal set; }
        /// <summary>
        /// The room's frame: origin on the floor at the room's south-west inside corner (min x, min z), axes as the
        /// hideout's world (+x east, +z north, +y up), no turn. The inside spans 0..Size.x, 0..Size.y, 0..Size.z.
        /// Anything you add under it stays for the visit, even when the room's walls are rebuilt (a neighbour built).
        /// </summary>
        public Transform Root { get; internal set; }
        public Vector3 Size { get; internal set; }
    }

    /// <summary>One spot, as the server mod describes it.</summary>
    public sealed class SpotInfo
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("description")] public string Description { get; set; }
        [JsonPropertyName("room")] public RoomInfo Room { get; set; } = new RoomInfo();
        /// <summary>Entered through a door in one of the hideout's own walls (and back through <see cref="Inside"/>), or null.</summary>
        [JsonPropertyName("door")] public DoorInfo Door { get; set; }
        [JsonPropertyName("inside")] public DoorInfo Inside { get; set; }
        /// <summary>More ways through the hideout's walls into the same room, all cut when it's built.</summary>
        [JsonPropertyName("moreDoors")] public List<DoorPairInfo> MoreDoors { get; set; } = new List<DoorPairInfo>();
        /// <summary>Doorways to other spots' rooms that appear once both rooms are built; neither has to wait for the other.</summary>
        [JsonPropertyName("links")] public List<OpeningInfo> Links { get; set; } = new List<OpeningInfo>();
        /// <summary>Entered through a doorway from another spot's room, or null.</summary>
        [JsonPropertyName("opening")] public OpeningInfo Opening { get; set; }
        /// <summary>Changes to the hideout's own things once this spot is built (moved out of the way, or hidden).</summary>
        [JsonPropertyName("hideoutEdits")] public List<HideoutEditInfo> HideoutEdits { get; set; } = new List<HideoutEditInfo>();
        /// <summary>For a room with a door: the spot that has to be built first (the room the door is in), or null.</summary>
        [JsonPropertyName("after")] public string After { get; set; }
        [JsonPropertyName("requirements")] public List<CostInfo> Requirements { get; set; } = new List<CostInfo>();
        [JsonPropertyName("buildSeconds")] public int BuildSeconds { get; set; }
        /// <summary>Why it can't be built yet, or null.</summary>
        [JsonPropertyName("locked")] public string Locked { get; set; }
        /// <summary>"none", "building" or "built", as the server had it when last asked.</summary>
        [JsonPropertyName("state")] public string State { get; set; }
        [JsonPropertyName("completeAt")] public long CompleteAt { get; set; }
    }

    public sealed class DoorInfo
    {
        /// <summary>On the floor, at the middle of the doorway, in the wall's plane (hideout world coordinates).</summary>
        [JsonPropertyName("position")] public float[] Position { get; set; } = new float[3];
        /// <summary>Degrees about vertical the door's face looks, towards where you stand (0 = +z, 90 = +x).</summary>
        [JsonPropertyName("facing")] public float Facing { get; set; }
        /// <summary>The doorway's size in metres (0 = an ordinary door's). Set on a spot's door, and it counts for the whole way through.</summary>
        [JsonPropertyName("width")] public float Width { get; set; }
        [JsonPropertyName("height")] public float Height { get; set; }
        /// <summary>Once built it's a bare opening, with no door or frame: for joining a room on as part of the room it opens from.</summary>
        [JsonPropertyName("open")] public bool Open { get; set; }
    }

    /// <summary>One more way through a wall: the same as a spot's door and inside.</summary>
    public sealed class DoorPairInfo
    {
        [JsonPropertyName("door")] public DoorInfo Door { get; set; }
        [JsonPropertyName("inside")] public DoorInfo Inside { get; set; }
    }

    /// <summary>A copy of one of the hideout's own objects standing in a room.</summary>
    public sealed class PropInfo
    {
        /// <summary>Its path in the hideout's scene.</summary>
        [JsonPropertyName("path")] public string Path { get; set; }
        /// <summary>Where it stands (hideout world coordinates), unless <see cref="Move"/> is set.</summary>
        [JsonPropertyName("position")] public float[] Position { get; set; }
        [JsonPropertyName("facing")] public float Facing { get; set; }
        /// <summary>Where it stands relative to the original (metres, x y z), turned the same way.</summary>
        [JsonPropertyName("move")] public float[] Move { get; set; }
        /// <summary>A shooting range target that keeps working: hit, it drops and comes back up. Otherwise its scripts are left off.</summary>
        [JsonPropertyName("live")] public bool Live { get; set; }
        /// <summary>A live target: the distance on the range's control that brings it up.</summary>
        [JsonPropertyName("distance")] public int Distance { get; set; }
        /// <summary>A rail target: only its paper target shows, for more than one on a rail.</summary>
        [JsonPropertyName("targetOnly")] public bool TargetOnly { get; set; }
    }

    /// <summary>Distance marks painted across a shooting range: a line over the floor, and the distance on the floor and both walls.</summary>
    public sealed class RangeMarksInfo
    {
        /// <summary>Where distances are measured from, along z.</summary>
        [JsonPropertyName("zero")] public float Zero { get; set; }
        /// <summary>The first mark's distance, the distance between marks, and how many.</summary>
        [JsonPropertyName("first")] public float First { get; set; }
        [JsonPropertyName("step")] public float Step { get; set; }
        [JsonPropertyName("count")] public int Count { get; set; }
        /// <summary>The range's walls, in x.</summary>
        [JsonPropertyName("west")] public float West { get; set; }
        [JsonPropertyName("east")] public float East { get; set; }
        /// <summary>Where the control that picks a distance stands, or null for none.</summary>
        [JsonPropertyName("panel")] public float[] Panel { get; set; }
    }

    public sealed class OpeningInfo
    {
        [JsonPropertyName("from")] public string From { get; set; }
        /// <summary>On the floor at the middle of the doorway, halfway through the wall between the two rooms.</summary>
        [JsonPropertyName("position")] public float[] Position { get; set; } = new float[3];
        /// <summary>Degrees about vertical, pointing into the room it's reached from.</summary>
        [JsonPropertyName("facing")] public float Facing { get; set; }
        /// <summary>Optional: the doorway's size in metres (0 = an ordinary door's).</summary>
        [JsonPropertyName("width")] public float Width { get; set; }
        [JsonPropertyName("height")] public float Height { get; set; }
        /// <summary>Optional: a bare opening, with no door in it.</summary>
        [JsonPropertyName("open")] public bool Open { get; set; }
    }

    /// <summary>The room's inside in hideout world coordinates: floor from min to max (x, z).</summary>
    public sealed class RoomInfo
    {
        [JsonPropertyName("min")] public float[] Min { get; set; } = new float[2];
        [JsonPropertyName("max")] public float[] Max { get; set; } = new float[2];
        [JsonPropertyName("floor")] public float Floor { get; set; }
        [JsonPropertyName("height")] public float Height { get; set; } = 3.1f;
        [JsonPropertyName("lamps")] public int Lamps { get; set; } = 2;
        /// <summary>"hideout": the main hall's paint (the hideout's current style); "basement": the raw concrete of the room
        /// behind the emergency wall; "existing": a space the hideout's own model already has, which only gets lamps.</summary>
        [JsonPropertyName("style")] public string Style { get; set; } = "hideout";
        /// <summary>Pillar walls inside the room (a beam on pillars, like the room behind the emergency wall's).</summary>
        [JsonPropertyName("pillarWalls")] public List<PillarWallInfo> PillarWalls { get; set; } = new List<PillarWallInfo>();
        /// <summary>Plain blocks in the room's walls' material, to cover things that poke into it.</summary>
        [JsonPropertyName("blocks")] public List<BlockInfo> Blocks { get; set; } = new List<BlockInfo>();
        /// <summary>Copies of the hideout's own objects standing in the room.</summary>
        [JsonPropertyName("props")] public List<PropInfo> Props { get; set; } = new List<PropInfo>();
        /// <summary>Distance marks down a shooting range, or null.</summary>
        [JsonPropertyName("rangeMarks")] public RangeMarksInfo RangeMarks { get; set; }
    }

    /// <summary>One of the hideout's own objects, by its path in the scene: moved by <see cref="Move"/> (metres, x y z) or hidden.</summary>
    public sealed class HideoutEditInfo
    {
        [JsonPropertyName("path")] public string Path { get; set; }
        [JsonPropertyName("move")] public float[] Move { get; set; }
        [JsonPropertyName("hide")] public bool Hide { get; set; }
    }

    /// <summary>A box in hideout world coordinates, from min to max (x, y, z).</summary>
    public sealed class BlockInfo
    {
        [JsonPropertyName("min")] public float[] Min { get; set; } = new float[3];
        [JsonPropertyName("max")] public float[] Max { get; set; } = new float[3];
    }

    /// <summary>A pillar wall across a room: from one end to the other on the floor (x, z), along x or z.</summary>
    public sealed class PillarWallInfo
    {
        [JsonPropertyName("from")] public float[] From { get; set; } = new float[2];
        [JsonPropertyName("to")] public float[] To { get; set; } = new float[2];
    }

    public sealed class CostInfo
    {
        [JsonPropertyName("template")] public string Template { get; set; }
        [JsonPropertyName("count")] public int Count { get; set; }
    }
}
