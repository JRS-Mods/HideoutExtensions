using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

namespace HideoutExtensions.Tests
{
    /// <summary>Floor plan mode's rules and the ways it adds: what it lets you put where, and doorways through the hideout's walls.</summary>
    internal static class EditorTests
    {
        private const string Corridor = "6a70e5c0a1b2c3d4e5f60001", South = "6a70e5c0a1b2c3d4e5f60005", North = "6a70e5c0a1b2c3d4e5f60004";

        private static string WallProblem(SpotInfo room, PlanWall wall, List<PlanDoor> doors = null) =>
            (string)Setup.Call(typeof(FloorPlanEditor), "WallProblem", room, wall, doors ?? new List<PlanDoor>());

        private static string Problem()
        {
            Setup.Call(typeof(FloorPlanEditor), "Check");
            return (string)Setup.Field(typeof(FloorPlanEditor), "problem");
        }

        private static SpotInfo Spot(string id) => Extensions.Find(id).Spot;

        [Test]
        private static void WallsKeepClearOfTheRoomsEdgesAndDoorways()
        {
            Setup.Hideout(Setup.ShippedSpots(), new[] { Corridor, South, North });
            SpotInfo north = Spot(North);   // x 1.6..14.4, z 23.45..29.75; its doorway at (11.25, 23.35)
            Assert.Null(WallProblem(north, new PlanWall { Id = "a", X0 = 5, Z0 = 23.45f, X1 = 5, Z1 = 29.75f }), "across the room, clear of its doorway");
            Assert.Equal("Too close to the room's own wall.", WallProblem(north, new PlanWall { Id = "b", X0 = 1.8f, Z0 = 24, X1 = 1.8f, Z1 = 28 }), "hugging the west wall");
            Assert.Equal("Too short.", WallProblem(north, new PlanWall { Id = "c", X0 = 5, Z0 = 25, X1 = 5, Z1 = 25.5f }), "a stub");
            Assert.Equal("It would stand in a doorway.", WallProblem(north, new PlanWall { Id = "d", X0 = 11.25f, Z0 = 23.45f, X1 = 11.25f, Z1 = 27 }), "from the doorway in");
        }

        [Test]
        private static void WallsKeepApart()
        {
            var plans = new Dictionary<string, RoomPlan> { [North] = new RoomPlan { Walls = { new PlanWall { Id = "a", X0 = 5, Z0 = 23.45f, X1 = 5, Z1 = 29.75f } } } };
            Setup.Hideout(Setup.ShippedSpots(), new[] { Corridor, South, North }, plans);
            Assert.Equal("Too close to another wall.", WallProblem(Spot(North), new PlanWall { Id = "b", X0 = 5.4f, Z0 = 24, X1 = 5.4f, Z1 = 28 }), "beside another");
            Assert.Null(WallProblem(Spot(North), new PlanWall { Id = "a", X0 = 5.25f, Z0 = 23.45f, X1 = 5.25f, Z1 = 29.75f }), "a wall isn't too close to itself");
        }

        [Test]
        private static void DoorsKeepApartInTheirWall()
        {
            var wall = new PlanWall { Id = "a", X0 = 5, Z0 = 23.45f, X1 = 5, Z1 = 29.75f };
            var first = new PlanDoor { Id = "d1", Host = "w:a", X = 5, Z = 25, Facing = 90, Thickness = FloorPlan.WallThickness };
            var plans = new Dictionary<string, RoomPlan> { [North] = new RoomPlan { Walls = { wall }, Doors = { first } } };
            Setup.Hideout(Setup.ShippedSpots(), new[] { Corridor, South, North }, plans);
            SpotInfo north = Spot(North);
            FloorPlan.Host host = FloorPlan.Hosts(north, FloorPlan.For(North), Extensions.BuiltSpots).Single(h => h.Id == "w:a");
            string DoorProblem(PlanDoor d) => (string)Setup.Call(typeof(FloorPlanEditor), "DoorProblem", north, host, d, null);
            Assert.Equal("Too close to another door.", DoorProblem(new PlanDoor { Id = "d2", Host = "w:a", X = 5, Z = 26, Facing = 90 }), "a metre along");
            Assert.Null(DoorProblem(new PlanDoor { Id = "d2", Host = "w:a", X = 5, Z = 28, Facing = 90 }), "three metres along");
        }

        [Test]
        private static void ADoorwayThroughTheHideoutsWallIsAWayIn()
        {
            // The north room's own doorway out, and instead one through its west wall from the hideout's side (x 1.0, its far
            // side 0.8 m on in the room), as floor plan mode puts one.
            var through = new PlanDoor { Id = "t1", Host = FloorPlan.ThroughHost, X = 1.0f, Y = 0, Z = 26, Facing = 270, Depth = .8f };
            var plans = new Dictionary<string, RoomPlan>
            {
                [North] = new RoomPlan { Removed = { "opening" } },
                [FloorPlan.HideoutKey] = new RoomPlan { Doors = { through } },
            };
            Setup.Hideout(Setup.ShippedSpots(), new[] { Corridor, South, North }, plans);
            var way = Extensions.Connections().Single(c => c.a == through.A);
            Assert.Null(way.roomA, "it starts in the hideout");
            Assert.Equal(North, way.roomB, "and comes out in the north room");
            Assert.Null(Problem(), "so the north room can still be got to");

            var ways = Extensions.ThroughWays();
            Assert.Equal(1, ways.Count, "one way through");
            Assert.Equal("plan-through-t1", ways[0].Key, "its key");
            Assert.Near(90, ways[0].Inside.Facing, .001f, "the far side looks back the other way");
            Assert.Near(FloorPlan.DoorWidth, ways[0].Door.Width, .001f, "a door's width");
        }

        [Test]
        private static void OpeningsThroughTheHideoutsWallsStopUnderTheBeams()
        {
            var through = new PlanDoor { Id = "t1", Host = FloorPlan.ThroughHost, X = 1, Z = 26, Facing = 270, Depth = .8f, Open = true, Width = 3, Height = 99 };
            Setup.Hideout(Setup.ShippedSpots(), new[] { Corridor }, new Dictionary<string, RoomPlan> { [FloorPlan.HideoutKey] = new RoomPlan { Doors = { through } } });
            Extensions.ThroughWay way = Extensions.ThroughWays().Single();
            Assert.Near(FloorPlan.OpeningTop, way.Door.Height, .001f, "height");
            Assert.Near(3, way.Door.Width, .001f, "width");
            Assert.True(way.Door.Open && way.Name.Contains("opening"), "an opening");
        }

        [Test]
        private static void ArchesBecomePieces()
        {
            SpotInfo north = Setup.ShippedSpots().Single(s => s.Id == North);
            Assert.Equal(1, FloorPlan.ArchCount(north), "the north room has an arch");
            var plan = new RoomPlan { Arches = { [0] = FloorPlan.ArchWall }, Doors = { new PlanDoor { Id = "d", Host = "a:0" } } };
            FloorPlan.Adopt(north, plan);
            PlanWall wall = plan.Walls.Single();
            Assert.False(wall.IsArch, "an arch made a wall is a wall");
            Assert.Equal("w:" + wall.Id, plan.Doors[0].Host, "its door moves into it");
            Assert.Equal(FloorPlan.ArchNone, plan.Arch(0), "the spot's own arch is left out from then on");
            Assert.Near(FloorPlan.ArchFrom(north, 0).x, wall.X0, 0, "where the arch was");

            var asBuilt = new RoomPlan();
            FloorPlan.Adopt(north, asBuilt);
            Assert.True(asBuilt.Walls.Single().IsArch, "an arch as built is an arch piece");
            FloorPlan.Adopt(north, asBuilt);
            Assert.Equal(1, asBuilt.Walls.Count, "adopting again adds nothing");
        }

        [Test]
        private static void RaidSnapshotKeepsEverything()
        {
            var snapshot = new RaidCopy.Snapshot
            {
                Built = { North },
                Areas = { ["Gym"] = new AreaMover.Placement { X = 3, Z = -1, Yaw = 270 } },
                Plans = new Dictionary<string, RoomPlan> { [FloorPlan.HideoutKey] = new RoomPlan { Doors = { new PlanDoor { Id = "t", Host = FloorPlan.ThroughHost, Depth = .5f } } } },
            };
            var back = JsonConvert.DeserializeObject<RaidCopy.Snapshot>(JsonConvert.SerializeObject(snapshot));
            Assert.Equal(North, back.Built.Single(), "built");
            Assert.Near(270, back.Areas["Gym"].Yaw, 0, "area");
            Assert.Near(.5f, back.Plans[FloorPlan.HideoutKey].Doors.Single().Depth, 0, "plan");
            var old = JsonConvert.DeserializeObject<RaidCopy.Snapshot>("{\"built\":[],\"areas\":{}}");
            Assert.Null(old.Plans, "a snapshot from before plans: the profile's own are used");
        }

        [Test]
        private static void OpeningsSizeAndBareOpeningComeFromTheSpot()
        {
            var spot = JsonConvert.DeserializeObject<SpotInfo>("{\"id\":\"x\",\"opening\":{\"from\":\"y\",\"position\":[1,0,2],\"facing\":90,\"width\":3,\"height\":2.4,\"open\":true}}");
            Assert.True(spot.Opening.Open, "open");
            Assert.Near(3, spot.Opening.Width, 0, "width");
            Assert.Near(2.4f, spot.Opening.Height, 1e-6f, "height");
        }
    }
}
