using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

namespace HideoutExtensions.Tests
{
    /// <summary>The floor plan's data and geometry: plans, the walls a door can go in, and a room's floor split by its walls.</summary>
    internal static class FloorPlanTests
    {
        // A 10 x 6 m room at the origin, and one beside it to the east across a 0.2 m wall.
        private static SpotInfo A => Setup.RoomSpot("aaaaaaaaaaaaaaaaaaaaaaaa", 0, 0, 10, 6);
        private static SpotInfo B => Setup.RoomSpot("bbbbbbbbbbbbbbbbbbbbbbbb", 10.2f, 0, 16, 6);

        private static PlanWall WallAcrossX(string id, float x) => new PlanWall { Id = id, X0 = x, Z0 = 0, X1 = x, Z1 = 6 };

        [Test]
        private static void EmptyRoomIsOneRegion()
        {
            var regions = new PlanGrid(A, null).Regions(new[] { new Vector2(5, 3) });
            Assert.Equal(1, regions.Count, "regions");
            Assert.Near(60, regions[0].Area, .5f, "area");
            Assert.True(regions[0].Reached, "seeded");
        }

        [Test]
        private static void WallRightAcrossSplitsTheRoom()
        {
            var plan = new RoomPlan { Walls = { WallAcrossX("w1", 4) } };
            var grid = new PlanGrid(A, plan);
            var regions = grid.Regions(new[] { new Vector2(1, 3) });
            Assert.Equal(2, regions.Count, "regions");
            Assert.Equal(1, regions.Count(r => r.Reached), "only the seeded side is reached");
            Assert.True(grid.RegionAt(new Vector2(1, 3)) != grid.RegionAt(new Vector2(8, 3)), "the two sides are apart");
        }

        [Test]
        private static void DoorInTheWallJoinsTheSides()
        {
            var plan = new RoomPlan
            {
                Walls = { WallAcrossX("w1", 4) },
                Doors = { new PlanDoor { Id = "d1", Host = "w:w1", X = 4, Z = 3, Facing = 90, Thickness = FloorPlan.WallThickness } },
            };
            Assert.Equal(1, new PlanGrid(A, plan).Regions(new Vector2[0]).Count, "regions");
        }

        [Test]
        private static void ShortWallLeavesTheRoomWhole()
        {
            var plan = new RoomPlan { Walls = { new PlanWall { Id = "w1", X0 = 4, Z0 = 0, X1 = 4, Z1 = 4 } } };
            Assert.Equal(1, new PlanGrid(A, plan).Regions(new Vector2[0]).Count, "regions");
        }

        [Test]
        private static void ArchesAsBuiltMadeWallsAndRemoved()
        {
            SpotInfo room = A;
            room.Room.PillarWalls = new List<PillarWallInfo> { new PillarWallInfo { From = new[] { 0f, 3 }, To = new[] { 10f, 3 } } };
            Assert.Equal(1, new PlanGrid(room, null).Regions(new Vector2[0]).Count, "an arch is open between its pillars");
            var walled = new RoomPlan { Arches = { [0] = FloorPlan.ArchWall } };
            Assert.Equal(2, new PlanGrid(room, walled).Regions(new Vector2[0]).Count, "an arch made a wall splits the room");
            walled.Doors.Add(new PlanDoor { Id = "d", Host = "a:0", X = 5, Z = 3, Facing = 0, Thickness = Room.PillarDepth });
            Assert.Equal(1, new PlanGrid(room, walled).Regions(new Vector2[0]).Count, "a door in it joins them");
            var gone = new RoomPlan { Arches = { [0] = FloorPlan.ArchNone } };
            Assert.Equal(1, new PlanGrid(room, gone).Regions(new Vector2[0]).Count, "a removed arch");
        }

        [Test]
        private static void ArchPieceIsOpen()
        {
            var plan = new RoomPlan { Walls = { new PlanWall { Id = "w1", Kind = FloorPlan.ArchKeep, X0 = 0, Z0 = 3, X1 = 10, Z1 = 3 } } };
            Assert.Equal(1, new PlanGrid(A, plan).Regions(new Vector2[0]).Count, "regions");
        }

        [Test]
        private static void PointInAWallBelongsToTheNearestFloor()
        {
            var grid = new PlanGrid(A, new RoomPlan { Walls = { WallAcrossX("w1", 4) } });
            grid.Regions(new Vector2[0]);
            Assert.True(grid.RegionAt(new Vector2(4, 3)) >= 0, "a point in the wall finds floor beside it");
            Assert.True(grid.Blocked(new Vector2(4, 3), .1f), "the wall's middle is blocked");
            Assert.False(grid.Blocked(new Vector2(2, 3), .35f), "open floor isn't");
        }

        [Test]
        private static void DoorwayInsideIsJustInTheRoom()
        {
            Vector2 p = PlanGrid.Inside(A, new Vector3(10.1f, 0, 3));
            Assert.Near(9.7f, p.x, .001f, "x");
            Assert.Near(3, p.y, .001f, "z");
        }

        [Test]
        private static void PillarsStandAtTheEndsAndMiddleOfALongArch()
        {
            var shortArch = Room.Pillars(0, 6).ToList();
            Assert.Equal(2, shortArch.Count, "a short arch's pillars");
            var longArch = Room.Pillars(0, 12).ToList();
            Assert.Equal(3, longArch.Count, "a long arch's pillars");
            Assert.Near(6, (longArch[2].from + longArch[2].to) / 2, .001f, "the middle one is in the middle");
        }

        [Test]
        private static void SharedWallIsAHostFromBothSides()
        {
            Setup.Hideout(new[] { A, B }, new[] { A.Id, B.Id });
            SpotInfo a = Extensions.SpotList[0], b = Extensions.SpotList[1];
            var fromA = FloorPlan.Hosts(a, null, Extensions.BuiltSpots).Single();
            var fromB = FloorPlan.Hosts(b, null, Extensions.BuiltSpots).Single();
            Assert.Equal("s:" + b.Id, fromA.Id, "A's host names B");
            Assert.Equal("s:" + a.Id, fromB.Id, "B's host names A");
            Assert.False(fromA.AlongX, "the wall runs along z");
            Assert.Near(10.1f, fromA.Line, .001f, "halfway across the gap");
            Assert.Near(.2f, fromA.Thickness, .001f, "as thick as the gap");
        }

        [Test]
        private static void RoomsApartShareNoWall()
        {
            SpotInfo far = Setup.RoomSpot("cccccccccccccccccccccccc", 11, 0, 16, 6);
            SpotInfo stub = Setup.RoomSpot("dddddddddddddddddddddddd", 0, 6.2f, 1.2f, 9);
            Setup.Hideout(new[] { A, far, stub }, new[] { A.Id, far.Id, stub.Id });
            Assert.Equal(0, FloorPlan.Hosts(Extensions.SpotList[0], null, Extensions.BuiltSpots).Count, "a metre apart, or too little of a wall shared for a door");
        }

        [Test]
        private static void HostsAreYourWallsAndArchesMadeWalls()
        {
            SpotInfo room = A;
            room.Room.PillarWalls = new List<PillarWallInfo> { new PillarWallInfo { From = new[] { 0f, 3 }, To = new[] { 10f, 3 } } };
            var plan = new RoomPlan
            {
                Arches = { [0] = FloorPlan.ArchWall },
                Walls = { WallAcrossX("w1", 4), new PlanWall { Id = "w2", Kind = FloorPlan.ArchKeep, X0 = 7, Z0 = 0, X1 = 7, Z1 = 3 } },
            };
            var ids = FloorPlan.Hosts(room, plan, new SpotInfo[0]).Select(h => h.Id).OrderBy(i => i).ToList();
            Assert.Equal("a:0,w:w1", string.Join(",", ids), "hosts (an arch piece has no doors)");
        }

        [Test]
        private static void DoorsInASharedWallCountFromEitherRoom()
        {
            var plans = new Dictionary<string, RoomPlan>
            {
                [A.Id] = new RoomPlan { Doors = { new PlanDoor { Id = "d1", Host = "s:" + B.Id, Other = B.Id, X = 10.1f, Z = 3, Facing = 90, Thickness = .2f } } },
            };
            Setup.Hideout(new[] { A, B }, new[] { A.Id, B.Id }, plans);
            SpotInfo b = Extensions.SpotList[1];
            FloorPlan.Host host = FloorPlan.Hosts(b, FloorPlan.For(b.Id), Extensions.BuiltSpots).Single();
            Assert.Equal("d1", FloorPlan.DoorsIn(b, host).Single().Id, "B sees A's door in their wall");
        }

        [Test]
        private static void EmptyPlanIsAsBuilt()
        {
            Setup.Hideout(new[] { A }, new[] { A.Id }, new Dictionary<string, RoomPlan> { [A.Id] = new RoomPlan() });
            Assert.Null(FloorPlan.For(A.Id), "an empty plan");
            Assert.Equal("", FloorPlan.Key(A.Id), "nothing to build the room round");
        }

        [Test]
        private static void OnlyTheModsOwnRoomsAreLaidOut()
        {
            SpotInfo existing = A;
            existing.Room.Style = "existing";
            Assert.False(FloorPlan.Editable(existing), "a space the hideout already has");
            Assert.True(FloorPlan.Editable(A), "a room of the mod's");
            Setup.Hideout(new[] { existing }, new[] { existing.Id }, new Dictionary<string, RoomPlan> { [existing.Id] = new RoomPlan { Removed = { "way:0" } } });
            Assert.False(FloorPlan.IsRemoved(existing, "way:0"), "its doors can't be taken out");
        }

        [Test]
        private static void SnapshotPlansAreMadeWhole()
        {
            var plans = JsonConvert.DeserializeObject<Dictionary<string, RoomPlan>>("{\"a\":{\"Arches\":null,\"Walls\":null,\"Doors\":null,\"Removed\":null},\"b\":null}");
            FloorPlan.UseRaidPlans(plans);
            Assert.False(plans.ContainsKey("b"), "a missing plan is dropped");
            Assert.NotNull(plans["a"].Walls, "walls");
            Assert.NotNull(plans["a"].Doors, "doors");
            Assert.NotNull(plans["a"].Arches, "arches");
            Assert.NotNull(plans["a"].Removed, "removed");
        }

        [Test]
        private static void PlanSurvivesJson()
        {
            var plan = new RoomPlan
            {
                Arches = { [1] = FloorPlan.ArchWall },
                Walls = { new PlanWall { Id = "w", Kind = FloorPlan.ArchKeep, X0 = 1, Z0 = 2, X1 = 3, Z1 = 2 } },
                Doors = { new PlanDoor { Id = "d", Host = FloorPlan.ThroughHost, X = 1, Y = .5f, Z = 2, Facing = 270, Depth = .6f, Open = true, Width = 3 } },
                Removed = { "opening" },
            };
            var back = JsonConvert.DeserializeObject<RoomPlan>(JsonConvert.SerializeObject(plan));
            Assert.Equal(FloorPlan.ArchWall, back.Arch(1), "arch");
            Assert.Equal(FloorPlan.ArchKeep, back.Arch(0), "an arch not in the plan stands as built");
            Assert.True(back.Walls[0].IsArch, "arch piece");
            Assert.True(back.Doors[0].IsThrough && back.Doors[0].Open, "through opening");
            Assert.Near(3, back.Doors[0].W, 0, "width");
            Assert.Near(FloorPlan.DoorHeight, new PlanDoor().H, 0, "a door's height when none is given");
            Assert.Equal("opening", back.Removed.Single(), "removed");
            Assert.False(JsonConvert.SerializeObject(plan).Contains("IsArch"), "derived values aren't saved");
        }
    }
}
