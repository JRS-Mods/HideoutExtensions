using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace HideoutExtensions.Tests
{
    /// <summary>The spots the mod ships, as the client reads them: sound data, rooms where they say, and every room reachable.</summary>
    internal static class SpotTests
    {
        private const string Corridor = "6a70e5c0a1b2c3d4e5f60001", South = "6a70e5c0a1b2c3d4e5f60005", North = "6a70e5c0a1b2c3d4e5f60004", Far = "6a70e5c0a1b2c3d4e5f60007";

        [Test]
        private static void EverySpotFileReads()
        {
            List<SpotInfo> spots = Setup.ShippedSpots();
            Assert.Equal(8, spots.Count, "spot files");
            foreach (SpotInfo s in spots)
            {
                Assert.True(Regex.IsMatch(s.Id ?? "", "^[0-9a-f]{24}$"), $"{s.Name}: id is 24 hex characters");
                Assert.False(string.IsNullOrWhiteSpace(s.Name), $"{s.Id}: has a name");
                Assert.True((s.Door != null) != (s.Opening != null), $"{s.Name}: a door or an opening, not both");
                if (s.Door != null) Assert.True(s.Door.Position?.Length == 3 && s.Inside?.Position?.Length == 3, $"{s.Name}: door and inside positions");
                Assert.True(s.Room.Max[0] - s.Room.Min[0] >= 1.5f && s.Room.Max[1] - s.Room.Min[1] >= 1.5f && s.Room.Height >= 2.4f, $"{s.Name}: big enough");
                Assert.True(s.BuildSeconds >= 0, $"{s.Name}: build time");
                Assert.True(s.Requirements.All(r => r.Count >= 1 && Regex.IsMatch(r.Template ?? "", "^[0-9a-f]{24}$")), $"{s.Name}: cost");
            }
            Assert.Equal(spots.Count, spots.Select(s => s.Id).Distinct().Count(), "ids are unique");
        }

        [Test]
        private static void PrerequisitesExistAndNeverLoop()
        {
            List<SpotInfo> spots = Setup.ShippedSpots();
            var byId = spots.ToDictionary(s => s.Id);
            foreach (SpotInfo s in spots)
            {
                var seen = new HashSet<string>();
                for (SpotInfo at = s; at != null; )
                {
                    Assert.True(seen.Add(at.Id), $"{s.Name}: what it needs first goes round in a circle");
                    string first = at.Opening?.From ?? at.After;
                    if (first == null) break;
                    Assert.True(byId.TryGetValue(first, out at), $"{s.Name}: needs {first} first, which isn't a spot");
                }
            }
        }

        [Test]
        private static void RoomsDontOverlap()
        {
            List<SpotInfo> spots = Setup.ShippedSpots();
            for (int i = 0; i < spots.Count; i++)
                for (int j = i + 1; j < spots.Count; j++)
                {
                    RoomInfo a = spots[i].Room, b = spots[j].Room;
                    float x = Mathf.Min(a.Max[0], b.Max[0]) - Mathf.Max(a.Min[0], b.Min[0]), z = Mathf.Min(a.Max[1], b.Max[1]) - Mathf.Max(a.Min[1], b.Min[1]);
                    Assert.False(x > .01f && z > .01f, $"{spots[i].Name} and {spots[j].Name} overlap ({x:0.##} x {z:0.##} m)");
                }
        }

        [Test]
        private static void DoorsComeOutInTheirRoomsWalls()
        {
            foreach (SpotInfo s in Setup.ShippedSpots())
            {
                RoomInfo r = s.Room;
                bool OnOutline(float[] p, float near) =>
                    p[0] >= r.Min[0] - near && p[0] <= r.Max[0] + near && p[2] >= r.Min[1] - near && p[2] <= r.Max[1] + near
                    && Mathf.Min(Mathf.Min(Mathf.Abs(p[0] - r.Min[0]), Mathf.Abs(p[0] - r.Max[0])), Mathf.Min(Mathf.Abs(p[2] - r.Min[1]), Mathf.Abs(p[2] - r.Max[1]))) <= near;
                if (s.Inside != null && r.Style != "existing") Assert.True(OnOutline(s.Inside.Position, .05f), $"{s.Name}: its door's inside is on its own wall");
                foreach (DoorPairInfo more in s.MoreDoors ?? new List<DoorPairInfo>())
                    Assert.True(OnOutline(more.Inside.Position, .05f), $"{s.Name}: another door's inside is on its own wall");
                if (s.Opening != null) Assert.True(OnOutline(s.Opening.Position, .15f), $"{s.Name}: its opening is in its wall");
                foreach (PillarWallInfo arch in r.PillarWalls ?? new List<PillarWallInfo>())
                    Assert.True(arch.From[0] >= r.Min[0] - .01f && arch.To[0] <= r.Max[0] + .01f && arch.From[1] >= r.Min[1] - .01f && arch.To[1] <= r.Max[1] + .01f,
                                $"{s.Name}: its arch is inside it");
            }
        }

        [Test]
        private static void OpeningsAreInTheWallBetweenTheTwoRooms()
        {
            List<SpotInfo> spots = Setup.ShippedSpots();
            foreach (SpotInfo s in spots.Where(x => x.Opening != null))
            {
                RoomInfo from = spots.Single(x => x.Id == s.Opening.From).Room;
                float[] p = s.Opening.Position;
                bool inFrom = p[0] >= from.Min[0] - .15f && p[0] <= from.Max[0] + .15f && p[2] >= from.Min[1] - .15f && p[2] <= from.Max[1] + .15f;
                Assert.True(inFrom, $"{s.Name}: its opening is on the edge of the room it's reached from");
                Vector3 into = Geometry(s.Opening.Facing);
                Vector3 inside = new Vector3(p[0], 0, p[2]) + into * .5f;
                Assert.True(inside.x >= from.Min[0] && inside.x <= from.Max[0] && inside.z >= from.Min[1] && inside.z <= from.Max[1], $"{s.Name}: its opening faces into the room it's reached from");
            }
        }

        // Which way a facing looks, without the engine (0 = +z, 90 = +x).
        private static Vector3 Geometry(float facing) => new Vector3(Mathf.Sin(facing * Mathf.Deg2Rad), 0, Mathf.Cos(facing * Mathf.Deg2Rad));

        // Every room the hideout can get to through the ways laid out now, from the hideout itself.
        private static HashSet<string> Reached()
        {
            var links = Extensions.Connections();
            var reached = new HashSet<string> { "" };
            for (bool more = true; more; )
            {
                more = false;
                foreach (var (_, a, _, b) in links)
                {
                    string x = a ?? "", y = b ?? "";
                    if (reached.Contains(x) && reached.Add(y)) more = true;
                    if (reached.Contains(y) && reached.Add(x)) more = true;
                }
            }
            return reached;
        }

        private static string Problem()
        {
            Setup.Call(typeof(FloorPlanEditor), "Check");
            return (string)Setup.Field(typeof(FloorPlanEditor), "problem");
        }

        [Test]
        private static void EveryRoomCanBeGotToAsItsBuilt()
        {
            List<SpotInfo> spots = Setup.ShippedSpots();
            // Built one at a time, in an order the prerequisites allow: after each, every built room can be got to.
            var order = new List<string>();
            while (order.Count < spots.Count)
            {
                SpotInfo next = spots.First(s => !order.Contains(s.Id) && (s.Opening?.From ?? s.After) is var first && (first == null || order.Contains(first)));
                order.Add(next.Id);
                Setup.Hideout(Setup.ShippedSpots(), order);
                HashSet<string> reached = Reached();
                foreach (string id in order) Assert.True(reached.Contains(id), $"with {order.Count} built, {spots.Single(s => s.Id == id).Name} can't be got to");
                Assert.Null(Problem(), $"the reach check with {order.Count} built");
            }
        }

        [Test]
        private static void WallRightAcrossARoomCutsPartOff()
        {
            List<SpotInfo> spots = Setup.ShippedSpots();
            var wall = new PlanWall { Id = "w1", X0 = 1.6f, Z0 = 26.9f, X1 = 14.4f, Z1 = 26.9f };
            var plans = new Dictionary<string, RoomPlan> { [North] = new RoomPlan { Walls = { wall } } };
            Setup.Hideout(spots, new[] { Corridor, South, North }, plans);
            Assert.NotNull(Problem(), "the far side of the wall has no way in");
            Assert.True(Problem().Contains("Annex north room"), "it says which room");
            plans[North].Doors.Add(new PlanDoor { Id = "d1", Host = "w:w1", X = 5, Z = 26.9f, Facing = 0, Thickness = FloorPlan.WallThickness });
            Assert.Null(Problem(), "a door in the wall lets you through");
        }

        [Test]
        private static void TakingARoomsOnlyDoorOutCutsItOff()
        {
            var plans = new Dictionary<string, RoomPlan> { [North] = new RoomPlan { Removed = { "opening" } } };
            Setup.Hideout(Setup.ShippedSpots(), new[] { Corridor, South, North, Far }, plans);
            Assert.False(Reached().Contains(North), "the north room can't be got to");
            Assert.NotNull(Problem(), "the reach check says so");
        }

        [Test]
        private static void ADoorBetweenTwoRoomsIsAWayIn()
        {
            // The north room's own doorway out, and a door of the plan's in the wall it shares with the south room instead.
            var plans = new Dictionary<string, RoomPlan>
            {
                [North] = new RoomPlan { Removed = { "opening" } },
                [South] = new RoomPlan { Doors = { new PlanDoor { Id = "d1", Host = "s:" + North, Other = North, X = 4, Z = 23.35f, Facing = 0, Thickness = .2f } } },
            };
            Setup.Hideout(Setup.ShippedSpots(), new[] { Corridor, South, North }, plans);
            Assert.True(Reached().Contains(North), "the north room can be got to through the plan's door");
            Assert.Null(Problem(), "the reach check");
        }

        [Test]
        private static void BuiltRoomsOwnDoorsAreListed()
        {
            Setup.Hideout(Setup.ShippedSpots(), new[] { Corridor, South, North });
            var doors = Extensions.OriginalDoors();
            Assert.True(doors.Any(d => d.Owner.Id == South && d.Key == "way:0"), "the south room's door");
            Assert.True(doors.Any(d => d.Owner.Id == North && d.Key == "opening"), "the north room's doorway");
            Assert.False(doors.Any(d => d.Owner.Id == Corridor), "the corridor is the hideout's own space");
            Assert.False(doors.Any(d => d.Removed), "none taken out");
        }

        [Test]
        private static void PrerequisiteLocksUntilBuilt()
        {
            Setup.Hideout(Setup.ShippedSpots(), new[] { Corridor });
            Site south = Extensions.Find(South), north = Extensions.Find(North);
            Assert.Null(south.Locked(), "the south room can be built once the corridor is");
            Assert.True(south.Offered, "and is offered");
            Assert.Equal("Build the Annex south room first", north.Locked(), "the north room waits for the south");
            Assert.False(north.Offered, "and isn't offered");
        }

        [Test]
        private static void DurationsRead()
        {
            Assert.Equal("1 h 30 min", Site.Duration(5400), "hours");
            Assert.Equal("45 min", Site.Duration(2700), "minutes");
            Assert.Equal("10 s", Site.Duration(10), "seconds");
            Assert.Equal("0 s", Site.Duration(-5), "past");
        }
    }
}
