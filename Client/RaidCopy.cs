using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

namespace HideoutExtensions
{
    /// <summary>
    /// The hideout as another mod's raid map (Hideout Siege loads the hideout's scene as a raid): what a profile has done
    /// to its hideout, as text (so the host of a co-op raid can send it to the others), and that built into the raid's
    /// scene. Nothing here touches the hideout itself: its rooms, its layout and its visit stay as they are.
    /// </summary>
    internal static class RaidCopy
    {
        internal sealed class Snapshot
        {
            [JsonProperty("built")] public List<string> Built = new List<string>();
            [JsonProperty("areas")] public Dictionary<string, AreaMover.Placement> Areas = new Dictionary<string, AreaMover.Placement>();
            /// <summary>The floor plan: walls, doors and openings in the rooms, and through the hideout's own walls. Missing
            /// (a snapshot from before 1.4): the playing profile's own.</summary>
            [JsonProperty("plans")] public Dictionary<string, RoomPlan> Plans;
        }

        /// <summary>The playing profile's built rooms and moved areas.</summary>
        internal static string Take()
        {
            var snapshot = new Snapshot();
            try
            {
                if (Plugin.Enabled.Value)
                {
                    foreach (SpotInfo spot in Extensions.Fetch()?.Spots ?? new List<SpotInfo>())
                        if (Site.BuiltNow(spot)) snapshot.Built.Add(spot.Id);
                }
                snapshot.Areas = AreaMover.SavedLayout();
                if (Plugin.Enabled.Value) snapshot.Plans = FloorPlan.ForRaid();
            }
            catch (Exception e) { Plugin.Log.LogError("Couldn't take the hideout's rooms and layout for a raid: " + e); }
            Plugin.Log.LogInfo($"Hideout for a raid: {snapshot.Built.Count} room(s) built, {snapshot.Areas.Count} area(s) moved, " +
                               $"{snapshot.Plans?.Count ?? 0} floor plan(s), {(snapshot.Plans != null && snapshot.Plans.TryGetValue(FloorPlan.HideoutKey, out RoomPlan through) ? through.Doors.Count : 0)} doorway(s) through the hideout's walls.");
            return JsonConvert.SerializeObject(snapshot);
        }

        internal static string AddRoom(string json)
        {
            try
            {
                SpotInfo spot = JsonConvert.DeserializeObject<SpotInfo>(json);
                return Extensions.AddRaidRoom(spot);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Couldn't put a raid's room in: " + e);
                return e.Message;
            }
        }

        /// <summary>A <see cref="Take"/> built into the hideout scene that's loaded as the raid's map.</summary>
        internal static void Build(string json)
        {
            try
            {
                Snapshot snapshot = string.IsNullOrEmpty(json) ? new Snapshot() : JsonConvert.DeserializeObject<Snapshot>(json) ?? new Snapshot();
                GameObject style = GameObject.Find("STYLE");
                if (style == null || style.transform.Find("Wall") == null)
                {
                    Plugin.Log.LogWarning("No hideout in this raid's scene to build the rooms into.");
                    return;
                }
                bool rooms = !Plugin.Enabled.Value || Extensions.SetUpRaidCopy(style, snapshot.Built, snapshot.Plans);
                int moved = AreaMover.PlaceRaidCopy(style, snapshot.Areas);
                Physics.SyncTransforms();
                Plugin.Log.LogInfo($"The raid's copy of the hideout: {(rooms ? Extensions.RoomList.Count + " room(s) put in" : "no rooms (see above)")}, {moved} area(s) moved.");
            }
            catch (Exception e) { Plugin.Log.LogError("Couldn't build the hideout's rooms and layout into the raid: " + e); }
        }
    }
}
