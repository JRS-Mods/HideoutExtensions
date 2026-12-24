using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;

namespace HideoutExtensions.Tests
{
    /// <summary>The client's static state set up for a test: a log, the spots, built rooms and floor plans, with no game.</summary>
    internal static class Setup
    {
        public static readonly List<string> Logged = new List<string>();

        private sealed class Listener : ILogListener
        {
            public LogLevel LogLevelFilter => LogLevel.All;
            public void LogEvent(object sender, LogEventArgs e) => Logged.Add($"{e.Level}: {e.Data}");
            public void Dispose() { }
        }

        public static void Init()
        {
            Plugin.Log = Logger.CreateLogSource("tests");
            Logger.Listeners.Add(new Listener());
        }

        /// <summary>The mod's folder (Tests\bin\Release is three below it).</summary>
        public static string Root => Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", ".."));

        /// <summary>Every spot file the mod ships, read as the client reads the server's answer.</summary>
        public static List<SpotInfo> ShippedSpots() =>
            Directory.GetFiles(Path.Combine(Root, "spots"), "*.json").OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => Json.Read<SpotInfo>(File.ReadAllText(f))).ToList();

        private static IList Sites => (IList)Field(typeof(Extensions), "sites");

        public static void Reset()
        {
            Logged.Clear();
            Sites.Clear();
            Extensions.SpotList.Clear();
            Extensions.RoomList.Clear();
            Extensions.RoomDoorways.Clear();
            Extensions.RaidBuilt = null;
            FloorPlan.UseRaidPlans(null);
            // Floor plan mode keeps the ways between rooms until the plan changes.
            typeof(FloorPlanEditor).GetField("links", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, null);
        }

        /// <summary>
        /// A hideout with these spots, <paramref name="built"/> of them built, and these floor plans. It goes through the raid
        /// copy's state (what's built, and plans from a snapshot), the one way in that needs neither the game's profile nor a frame.
        /// </summary>
        public static void Hideout(IEnumerable<SpotInfo> spots, IEnumerable<string> built, Dictionary<string, RoomPlan> plans = null)
        {
            Reset();
            Extensions.RaidBuilt = new HashSet<string>(built);
            foreach (SpotInfo spot in spots)
            {
                Extensions.SpotList.Add(spot);
                Sites.Add(new Site(spot));
            }
            // Built rooms count once they're laid out, which needs the scene: a room without its frame stands in.
            foreach (Site site in Sites)
                if (site.Update() && site.Phase == Site.State.Built) site.Room = new ExtensionRoom { Spot = site.Spot };
            FloorPlan.UseRaidPlans(plans ?? new Dictionary<string, RoomPlan>());
        }

        /// <summary>A plain room of the mod's own (no doors), min to max on the floor.</summary>
        public static SpotInfo RoomSpot(string id, float x0, float z0, float x1, float z1) => new SpotInfo
        {
            Id = id, Name = "Room " + id,
            Room = new RoomInfo { Min = new[] { x0, z0 }, Max = new[] { x1, z1 }, Floor = 0, Height = 3.1f },
        };

        public static object Field(Type type, string name) =>
            type.GetField(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).GetValue(null);

        public static object Call(Type type, string name, params object[] args)
        {
            try { return type.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).Invoke(null, args); }
            catch (TargetInvocationException e) { throw e.InnerException; }
        }
    }
}
