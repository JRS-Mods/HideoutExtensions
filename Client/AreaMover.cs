using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.Hideout;
using Newtonsoft.Json;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace HideoutExtensions
{
    /// <summary>
    /// Moving the hideout's own areas. On the overview, right-click an area's icon and the whole area (everything its
    /// icon highlights, with its lights, click zone, icon and camera view, which all live under the area) follows your
    /// mouse across the floor: R turns it a quarter (15° with Shift), left-click puts it down, right-click puts it back
    /// where it was, Backspace back where the game has it. Other mods' things (a kennel, say) move the same way from
    /// their own icons (<see cref="HideoutExtensionsApi.AddMovable"/>), and they keep where they were put. Where each area stands is kept per
    /// profile, in BepInEx/config/jrs.hideoutextensions.layout.&lt;profile id&gt;.json, and set again every visit; an area
    /// is never put down in (or left in) an annex room that profile hasn't built: it waits where the game has it until the
    /// room is built. The game's distance culling keeps
    /// where things are, so it's told of every move. An area's room lights (its light groups, the ones the light switch
    /// turns on) go with it: most are its own (spotlights on its displays, candles on its shelves); the config can leave them behind.
    /// The spot an area leaves gets the annex rooms' lamps (following the light switch), which go again when it's put back.
    /// </summary>
    internal static partial class AreaMover
    {
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<string> Fixed;
        internal static ConfigEntry<bool> LightsStay;

        internal sealed class Placement { public float X, Z, Yaw; }

        // Where the game put an area this visit: its root's pose, the point on the floor under its icon, and its light
        // groups' poses (they stay there).
        internal sealed class Home
        {
            public Vector3 Position; public Quaternion Rotation; public Vector3 Pivot;
            public readonly List<(Transform group, Vector3 position, Quaternion rotation)> Lights = new List<(Transform, Vector3, Quaternion)>();
            // Its culled parts, found once (a level the game switches on later is found again then).
            public CullingObject[] Culled;
            public int CulledParts = -1;
        }

        private static readonly Dictionary<string, Placement> layout = new Dictionary<string, Placement>();
        private static readonly Dictionary<HideoutArea, Home> homes = new Dictionary<HideoutArea, Home>();
        private static string file, profileId;
        // When the layout file was last read or written here: written since by something else (another player's move, in a
        // hideout shared with them, put here by the mod that shares it), it's read again and the areas go where it has them.
        private static readonly FileStamp stamp = new FileStamp();
        private static GameObject style;
        private static float settleUntil, nextStampLook;

        private static readonly List<MovableThing> things = new List<MovableThing>();
        // The lamps hung where a moved area used to stand.
        private static readonly Dictionary<HideoutArea, GameObject> vacated = new Dictionary<HideoutArea, GameObject>();
        private static float nextVacate, vacateEvery = 2;
        private static List<HideoutArea> areaList;
        // Every moved area has its lamps (or can't have any): nothing to check until something moves again.
        private static bool lampsDone;
        private const float LampSpacing = 3.5f;

        // The move under way: the area or another mod's thing, where it was when picked up, and the screen in front of the game.
        private static HideoutArea moving;
        private static MovableThing thing;
        private static Vector3 thingFrom;
        private static Quaternion thingTurn;
        private static Placement before;
        private static float yaw;
        private static GameObject blocker;
        private static TextMeshProUGUI hint;
        // Where the area being moved is just now (null until the mouse first finds the floor).
        private static Placement shown;
        // Another player's move of an area, shown here as it happens (a hideout shared with them): until when it stays where
        // they have it, not where this game's layout does. Their move saved and read here, it goes where the file says.
        private static readonly Dictionary<HideoutArea, float> shownElsewhere = new Dictionary<HideoutArea, float>();

        internal static void Bind(ConfigFile config)
        {
            Enabled = config.Bind("Moving areas", "Enabled", true, "Right-click an area's icon on the hideout's overview to move the area.");
            Fixed = config.Bind("Moving areas", "Areas that stay put", "EmergencyWall",
                "Areas (by type, comma-separated) that can't be moved. The emergency wall carries the room the annex is built in.");
            // Off by default: an area's light groups are its own (spotlights aimed at its displays, candles on its shelves,
            // bulbs on its cables), so left behind they light nothing and the area arrives without them.
            LightsStay = config.Bind("Moving areas", "Lights stay in the room", false,
                "A moved area leaves its light groups (the ones the light switch turns on) where they were. Most are the area's own (spotlights on its displays, candles on its shelves), so they look out of place without it.");
        }

        // The layout of the profile that's playing, read when its hideout loads (and again if it's another profile's).
        private static bool LoadLayout()
        {
            string id = HideoutScene.ProfileId();
            if (string.IsNullOrEmpty(id)) return false;
            if (id == profileId) return true;
            // Areas the last profile moved go back where the game has them before this one's are put out.
            if (profileId != null && style != null)
            {
                foreach (HideoutArea area in Areas())
                    if (Key(area) != null && area != moving && layout.ContainsKey(Key(area))) Pose(area, HomeOf(area), new Placement());
                // Their lamps go at the next look: with every lamp hung it stopped looking, so a profile that has moved
                // nothing kept the last one's lamps over the areas now home.
                lampsDone = false; vacateEvery = 2; nextVacate = 0;
                reposed.Clear();
            }
            profileId = id;
            layout.Clear();
            file = HideoutScene.ProfileFile("layout", id);
            var read = SaveFile.Read<Dictionary<string, Placement>>(file, "the areas stand where the game has them");
            stamp.Took(file);
            if (read != null)
                foreach (var entry in read)
                    if (entry.Value != null) layout[entry.Key] = entry.Value;
            Plugin.Log.LogInfo($"Area layout: {layout.Count} moved area(s) for this profile{(layout.Count > 0 ? " (" + string.Join(", ", layout.Keys) + ")" : "")}.");
            return true;
        }

        // The layout file was written by something else while the hideout's up: what it has now, put out (an area it no longer has
        // goes back where the game has it). One that can't be read just now is left as it was.
        private static void Reread()
        {
            var read = SaveFile.Read<Dictionary<string, Placement>>(file, "the areas stay where they are");
            if (read == null && File.Exists(file)) return;
            // Someone else's move that was being shown is saved now: where the file has it is where it goes.
            shownElsewhere.Clear();
            var fresh = new Dictionary<string, Placement>();
            if (read != null)
                foreach (var entry in read)
                    if (entry.Value != null) fresh[entry.Key] = entry.Value;
            var changed = new List<string>();
            foreach (string key in layout.Keys.Union(fresh.Keys))
            {
                bool had = layout.TryGetValue(key, out Placement was), has = fresh.TryGetValue(key, out Placement now);
                if (had && has && Mathf.Approximately(was.X, now.X) && Mathf.Approximately(was.Z, now.Z) && Mathf.Approximately(was.Yaw, now.Yaw)) continue;
                changed.Add(key);
            }
            if (changed.Count == 0) return;
            foreach (HideoutArea area in Areas())
            {
                string key = Key(area);
                if (key != null && changed.Contains(key) && !fresh.ContainsKey(key)) Pose(area, HomeOf(area), new Placement());
            }
            layout.Clear();
            foreach (var entry in fresh) layout[entry.Key] = entry.Value;
            reposed.Clear();
            settleUntil = 0;
            PlaceAll();
            LightVacated(true);
            Plugin.Log.LogInfo($"Area layout: changed by someone else ({string.Join(", ", changed)}); the areas are where it has them now.");
            HideoutExtensionsApi.RaiseAreasMoved();
        }

        // Whether a floor point is in an annex room this profile hasn't built (or the rooms aren't known yet; with room
        // extensions switched off, or without the server mod, there are none).
        private static bool InUnbuiltRoom(Vector3 point)
        {
            if (!Extensions.Ready) return !Extensions.Off;
            foreach (SpotInfo spot in Extensions.SpotList)
            {
                if (spot.Room?.Min == null || spot.Room.Max == null) continue;
                if (point.x < spot.Room.Min[0] || point.x > spot.Room.Max[0] || point.z < spot.Room.Min[1] || point.z > spot.Room.Max[1]) continue;
                if (Extensions.Find(spot.Id)?.Current(out _) != Site.State.Built) return true;
            }
            return false;
        }

        // Where an area is put this visit: where it was moved to, unless that's in a room not built (then home).
        private static bool Placed(HideoutArea area, out Placement placement)
        {
            placement = null;
            string key = Key(area);
            if (key == null || !layout.TryGetValue(key, out Placement p)) return false;
            Home home = HomeOf(area);
            if (InUnbuiltRoom(home.Pivot + new Vector3(p.X, 0, p.Z))) return false;
            placement = p;
            return true;
        }

        internal static void Tick()
        {
            if (style == null)
            {
                // The hideout's gone (a raid, or loaded again): its layout's read again on the next visit, even for the same profile
                // (a shared hideout's is always the same one, and it may have changed meanwhile).
                if (homes.Count > 0) { homes.Clear(); vacated.Clear(); reposed.Clear(); areaList = null; Stop(); profileId = null; }
                lampsDone = false; vacateEvery = 2;
                if (!Enabled.Value || (style = HideoutScene.Style) == null) return;
                if (!LoadLayout()) { style = null; return; }   // no profile yet: next time
            }
            try
            {
                // Another profile logged in since the hideout loaded: its own layout.
                // (Five times a second: a shared hideout's other player sees it as soon as it's written here; the file's date is all
                // that's looked at.)
                if (Time.unscaledTime >= nextStampLook && moving == null && thing == null && LoadLayout())
                {
                    nextStampLook = Time.unscaledTime + .2f;
                    if (stamp.Changed()) Reread();
                }
                // The game loads the hideout behind the main menu, but its areas only get their data (and so their type,
                // which is how they're saved) once you go in, which can be any time later; rooms get built, and the game
                // may set an area back. So the moved areas are looked at all the time, not just after loading, and any not
                // where it was put goes there (once the annex rooms are known, so none goes into one that isn't built).
                if (Time.unscaledTime >= settleUntil && (Extensions.Ready || Extensions.Off))
                {
                    settleUntil = Time.unscaledTime + .5f;
                    PlaceAll();
                }
                // Lamps where moved areas stood (once the rooms' parts are there to copy them from).
                // The hideout stays loaded behind every menu, so this mustn't keep searching it: once all are lit it stops,
                // and while some area isn't ready for lamps it looks less and less often.
                if (moving == null && Time.unscaledTime >= nextVacate)
                {
                    LightVacated(false);
                    vacateEvery = lampsDone ? 2 : Mathf.Min(vacateEvery * 2, 30);
                    nextVacate = Time.unscaledTime + vacateEvery;
                }
                if (thing != null) MoveThing();
                else if (moving != null) Move();
                else if (Enabled.Value && Input.GetMouseButtonDown(1) && !FloorPlanEditor.Editing && Overview()) Pick();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Moving an area: " + e);
                Stop();
            }
        }

        private static string Key(HideoutArea area) => area.Data?.Template?.Type.ToString();

        internal static void Add(MovableThing added)
        {
            if (added == null || added.Icon == null || added.Root == null) return;
            things.RemoveAll(t => t == added || t.Icon == null || t.Root == null || t.Icon == added.Icon || t.Root == added.Root);
            things.Add(added);
        }

        internal static void Remove(MovableThing removed) => things.Remove(removed);

        private static readonly Dictionary<GameObject, string> unmovable = new Dictionary<GameObject, string>();
        internal static void AddUnmovable(GameObject icon, string reason) { if (icon != null) unmovable[icon] = reason; }

        // The hideout's areas, searched for once a visit (again only if the hideout replaced one).
        private static List<HideoutArea> Areas()
        {
            if (areaList == null || areaList.Any(a => a == null))
                areaList = style.scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<HideoutArea>(true)).ToList();
            return areaList;
        }

        // Every moved area where it was put (or home while its room isn't built); one already there is left alone, so this
        // costs next to nothing once they're all out.
        private static void PlaceAll()
        {
            bool posed = false;
            foreach (HideoutArea area in Areas())
            {
                if (area == null || area == moving || ShownElsewhere(area)) continue;
                string key = Key(area);
                if (key == null || !layout.ContainsKey(key)) continue;
                Home home = HomeOf(area);
                Placement placement = Placed(area, out Placement p) ? p : new Placement();   // its room isn't built: home
                Target(home, placement, out Vector3 position, out Quaternion rotation);
                if ((area.transform.position - position).sqrMagnitude < 1e-4f && Quaternion.Angle(area.transform.rotation, rotation) < .5f) continue;
                Pose(area, home, placement);
                reposed.TryGetValue(area, out int times);
                reposed[area] = ++times;
                if (times == 1)
                {
                    Plugin.Log.LogInfo($"Area layout: {key} put where it was moved to ({placement.X:0.##}, {placement.Z:0.##} m, {placement.Yaw:0}°).");
                    posed = true;
                }
                else if (times == 10) Plugin.Log.LogWarning($"Area layout: something keeps putting {key} back where the game has it.");
            }
            if (posed) LightVacated(true);
        }

        // How often each area had to be put out this visit.
        private static readonly Dictionary<HideoutArea, int> reposed = new Dictionary<HideoutArea, int>();

        private static void Target(Home home, Placement placement, out Vector3 position, out Quaternion rotation)
        {
            Quaternion turn = Quaternion.Euler(0, placement.Yaw, 0);
            position = home.Pivot + new Vector3(placement.X, 0, placement.Z) + turn * (home.Position - home.Pivot);
            rotation = turn * home.Rotation;
        }

        private static Home HomeOf(HideoutArea area)
        {
            if (homes.TryGetValue(area, out Home home)) return home;
            return homes[area] = NewHome(area);
        }

        private static Home NewHome(HideoutArea area)
        {
            Transform icon = area.AreaIconPoint != null ? area.AreaIconPoint : area.transform;
            var home = new Home { Position = area.transform.position, Rotation = area.transform.rotation, Pivot = new Vector3(icon.position.x, area.transform.position.y, icon.position.z) };
            foreach (Transform group in area.GetComponentsInChildren<Transform>(true).Where(t => t.name == "light_levels"))
                home.Lights.Add((group, group.position, group.rotation));
            return home;
        }

        // ---- the hideout as another mod's raid map -----------------------------------------------------------

        /// <summary>The playing profile's saved layout, read fresh (what this visit has in memory is left alone).</summary>
        internal static Dictionary<string, Placement> SavedLayout()
        {
            var saved = new Dictionary<string, Placement>();
            if (!Enabled.Value) return saved;
            string id = HideoutScene.ProfileId();
            if (string.IsNullOrEmpty(id)) return saved;
            var read = SaveFile.Read<Dictionary<string, Placement>>(HideoutScene.ProfileFile("layout", id), "the raid's copy of the hideout has the game's layout");
            if (read != null)
                foreach (var entry in read)
                    if (entry.Value != null) saved[entry.Key] = entry.Value;
            return saved;
        }

        // An area's type. In a raid copy the areas never get their data, so it's the type the scene gives them.
        internal static string RaidKey(HideoutArea area)
        {
            try { return area.Data?.Template?.Type.ToString() ?? area.AreaTemplate?.Type.ToString(); }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// The hideout's scene loaded as another mod's raid map: every area where <paramref name="placements"/> has it (none
        /// into a room that copy hasn't built), and lamps where it stood. Done once, and none of it kept: the hideout's own
        /// layout and this visit's moves stay as they are. How many areas it moved.
        /// </summary>
        internal static int PlaceRaidCopy(GameObject style, Dictionary<string, Placement> placements)
        {
            if (placements == null || placements.Count == 0) return 0;
            var areas = style.scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<HideoutArea>(true)).ToList();
            var away = new List<(HideoutArea Area, Home Home, string Key)>();
            int posed = 0;
            foreach (HideoutArea area in areas)
            {
                string key = RaidKey(area);
                if (key == null || !placements.TryGetValue(key, out Placement p)) continue;
                Home home = NewHome(area);
                if (InUnbuiltRaidRoom(home.Pivot + new Vector3(p.X, 0, p.Z))) continue;
                Pose(area, home, p);
                posed++;
                if (Mathf.Abs(p.X) > .5f || Mathf.Abs(p.Z) > .5f || Mathf.Abs(Mathf.DeltaAngle(p.Yaw, 0)) > 1) away.Add((area, home, key));
            }
            SceneParts parts = Extensions.Parts;
            if (parts != null)
                foreach (var (area, home, key) in away)
                    try { HangAt(area, home, areas, parts, style.scene, key); }
                    catch (Exception e) { Plugin.Log.LogWarning($"Lamps where {key} stood: {e.Message}"); }
            return posed;
        }

        // In a room of the copy's that isn't built (rooms it knows nothing of are no bar).
        private static bool InUnbuiltRaidRoom(Vector3 point)
        {
            foreach (SpotInfo spot in Extensions.SpotList)
            {
                if (spot.Room?.Min == null || spot.Room.Max == null) continue;
                if (point.x < spot.Room.Min[0] || point.x > spot.Room.Max[0] || point.z < spot.Room.Min[1] || point.z > spot.Room.Max[1]) continue;
                if (Extensions.RaidBuilt == null || !Extensions.RaidBuilt.Contains(spot.Id)) return true;
            }
            return false;
        }

        // The area turned about the point under its icon, and that point moved by the placement.
        private static void Pose(HideoutArea area, Home home, Placement placement)
        {
            Target(home, placement, out Vector3 at, out Quaternion facing);
            area.transform.SetPositionAndRotation(at, facing);
            // Its room lights stay lighting the room (or go along, as the config says).
            foreach (var (group, position, rotation) in home.Lights)
                if (group != null)
                {
                    if (LightsStay.Value) group.SetPositionAndRotation(position, rotation);
                    else
                    {
                        Quaternion moved = area.transform.rotation * Quaternion.Inverse(home.Rotation);
                        group.SetPositionAndRotation(area.transform.position + moved * (position - home.Position), moved * rotation);
                    }
                }
            // The game's culling keeps where its lights and objects are.
            if (CullingManager.Instance != null)
            {
                int parts = area.transform.childCount;
                if (home.Culled == null || (moving != area && !shownElsewhere.ContainsKey(area)) || home.CulledParts != parts)
                {
                    home.Culled = area.GetComponentsInChildren<CullingObject>(true);
                    home.CulledParts = parts;
                }
                foreach (CullingObject culled in home.Culled)
                    if (culled != null) try { CullingManager.Instance.UpdateSphere(culled); } catch (Exception) { }
            }
            Physics.SyncTransforms();
        }

        // The hideout's overview is on screen: not walking about, and not a menu in front (the hideout stays loaded
        // behind every menu, its player in overview mode).
        internal static bool Overview()
        {
            HideoutPlayerOwner owner = HideoutScene.Owner;
            if (owner == null || owner.FirstPersonMode) return false;
            HideoutScreenRear rear = HideoutScene.Screen;
            return rear != null && rear.isActiveAndEnabled;
        }

        // The area whose icon is under the mouse.
        private static void Pick()
        {
            if (EventSystem.current == null) return;
            var hits = new List<RaycastResult>();
            EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = Input.mousePosition }, hits);
            // Another mod's thing first: its icon may be a copy of an area's (the kennel's is the Rest Space's).
            things.RemoveAll(t => t.Icon == null || t.Root == null);
            foreach (GameObject gone in unmovable.Keys.Where(k => k == null).ToList()) unmovable.Remove(gone);
            // Only what's on top counts: an icon behind an open area panel (under the item you right-click to examine in its
            // requirements, say) isn't picked up. The first small piece of UI that isn't an icon stops the look further down.
            // An open area panel (the kennel's too) under the mouse: right-click there is the game's (examining an item).
            if (hits.Any(h => h.gameObject != null && h.gameObject.GetComponentInParent<AreaScreenSubstrate>() != null)) return;
            int top = hits.FindIndex(h => h.gameObject != null && !IsIcon(h.gameObject) && !Huge(h.gameObject));
            if (top >= 0) hits.RemoveRange(top, hits.Count - top);
            MovableThing picked = hits.Where(h => h.gameObject != null)
                .Select(h => things.FirstOrDefault(t => h.gameObject.transform.IsChildOf(t.Icon.transform))).FirstOrDefault(t => t != null);
            // Another mod's icon that moves nothing (a copy of an area's icon for something not yet built, say).
            foreach (GameObject dead in unmovable.Keys.Where(k => k == null).ToList()) unmovable.Remove(dead);
            string refused = hits.Where(h => h.gameObject != null)
                .Select(h => unmovable.FirstOrDefault(u => h.gameObject.transform.IsChildOf(u.Key.transform)).Value).FirstOrDefault(r => r != null);
            if (picked == null && refused != null)
            {
                EFT.Communications.NotificationManager.DisplayWarningNotification(refused);
                return;
            }
            if (picked != null)
            {
                AreaIcon pickedIcon = hits.Select(h => h.gameObject.GetComponentInParent<AreaIcon>()).FirstOrDefault(i => i != null);
                void BeginThing()
                {
                    if (picked.Root == null) return;
                    thing = picked; thingFrom = picked.Root.position; thingTurn = picked.Root.rotation;
                    yaw = picked.Root.eulerAngles.y;
                    Block(pickedIcon, picked.Name ?? picked.Root.name);
                }
                if (MayMove(picked.Name ?? picked.Root.name, BeginThing)) BeginThing();
                return;
            }
            AreaIcon icon = hits.Select(h => h.gameObject != null ? h.gameObject.GetComponentInParent<AreaIcon>() : null).FirstOrDefault(i => i != null && i.Data != null);
            // Not an icon: single things are moved in decor mode.
            if (icon == null) return;
            HideoutArea area = Areas().FirstOrDefault(a => a != null && a.Data != null && a.Data.Template.Type == icon.Data.Template.Type);
            if (area == null) return;
            string key = Key(area);
            if (Fixed.Value.Split(',').Select(s => s.Trim()).Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                EFT.Communications.NotificationManager.DisplayWarningNotification($"{Name(area)} stays where it is (it holds up other things).");
                return;
            }
            void Begin()
            {
                if (area == null) return;
                HomeOf(area);
                moving = area;
                before = layout.TryGetValue(key, out Placement placed) ? new Placement { X = placed.X, Z = placed.Z, Yaw = placed.Yaw } : null;
                yaw = before?.Yaw ?? 0;
                Block(icon, Name(area));
            }
            if (MayMove(Name(area), Begin)) Begin();
        }

        // Whether another mod lets the move start now (a shared hideout: only one player moving things at a time). If it says to
        // wait, it starts the move itself once it can (on the main thread), as long as nothing else is being moved by then.
        private static bool MayMove(string name, Action begin)
        {
            RereadIfChanged();
            var ask = HideoutExtensionsApi.BeforeMove;
            if (ask == null) return true;
            try
            {
                return ask(name, () =>
                {
                    if (moving != null || thing != null || style == null || !Overview()) return;
                    // The wait may have brought someone else's moves: this one starts from them.
                    RereadIfChanged();
                    try { begin(); }
                    catch (Exception e) { Plugin.Log.LogError("Starting a move: " + e); Stop(); }
                });
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Asking whether {name} can be moved: {e.Message}");
                return true;
            }
        }

        // Whether another mod has a reason the area can't be put down there (the floor point under its icon), or null.
        private static string Refused(string key, Vector3 point)
        {
            var ask = HideoutExtensionsApi.CanPutDown;
            if (ask == null) return null;
            try { return ask(key, point); }
            catch (Exception e) { Plugin.Log.LogWarning($"Asking whether {key} can go there: {e.Message}"); return null; }
        }

        /// <summary>Something's being moved on the overview right now.</summary>
        internal static bool IsMoving => moving != null || thing != null;

        // The layout file written by something else since it was read (a shared hideout): read again now, before a move starts from it.
        private static void RereadIfChanged()
        {
            if (moving == null && thing == null && style != null && LoadLayout() && stamp.Changed()) Reread();
        }

        // ---- a move shown to other players, and theirs shown here (a hideout shared with them) ----------------------

        /// <summary>The area being moved just now: its key (its type) and where it is from its home spot. False if none is.</summary>
        internal static bool Carrying(out string key, out float x, out float z, out float turned)
        {
            key = null; x = z = turned = 0;
            if (moving == null || (key = Key(moving)) == null) return false;
            Placement p = shown ?? before ?? new Placement();
            x = p.X; z = p.Z; turned = p.Yaw;
            return true;
        }

        /// <summary>Where this game's layout has an area (its key), from its home spot: all zero if it hasn't been moved.</summary>
        internal static bool PlacedAt(string key, out float x, out float z, out float turned)
        {
            x = z = turned = 0;
            if (key == null || style == null || !LoadLayout()) return false;
            if (layout.TryGetValue(key, out Placement p)) { x = p.X; z = p.Z; turned = p.Yaw; }
            return true;
        }

        /// <summary>
        /// Someone else's move of an area, shown here as it happens: the area goes where they have it, and stays there (not
        /// where this game's layout has it) for <paramref name="seconds"/> after the last call, or until the layout's read again.
        /// False if the area isn't here, or this game is moving it.
        /// </summary>
        internal static bool ShowMove(string key, float x, float z, float turned, float seconds)
        {
            if (key == null || style == null || !Enabled.Value) return false;
            HideoutArea area = Areas().FirstOrDefault(a => a != null && Key(a) == key);
            if (area == null || area == moving) return false;
            shownElsewhere[area] = Time.unscaledTime + seconds;
            Pose(area, HomeOf(area), new Placement { X = x, Z = z, Yaw = turned });
            return true;
        }

        private static bool ShownElsewhere(HideoutArea area)
        {
            if (!shownElsewhere.TryGetValue(area, out float until)) return false;
            if (Time.unscaledTime < until) return true;
            shownElsewhere.Remove(area);
            return false;
        }

        /// <summary>A layout file's just been written by something else: looked at on the next frame, not in a fifth of a second.</summary>
        internal static void LookNow() => nextStampLook = 0;

        /// <summary>
        /// The floor point an area stands on, under its icon: where it's been moved to (or will be put, once the game's given it its
        /// data), or where it is if it hasn't been moved.
        /// </summary>
        internal static Vector3 StandsAt(HideoutArea area)
        {
            // Not kept as its home: the area may not be there yet (another mod's, still being placed).
            Home home = homes.TryGetValue(area, out Home known) ? known : NewHome(area);
            string key = area.Data?.Template?.Type.ToString() ?? (area.AreaTemplate != null ? area.AreaTemplate.Type.ToString() : null);
            // (Early in loading the hideout this is asked before this mod has looked at the scene: the layout's read here if need be.)
            if (key != null && Enabled.Value && LoadLayout() && layout.TryGetValue(key, out Placement p))
            {
                Vector3 moved = home.Pivot + new Vector3(p.X, 0, p.Z);
                if (!Extensions.Ready || !InUnbuiltRoom(moved)) return moved;
            }
            return home.Pivot;
        }

        /// <summary>
        /// Another mod has put one of its areas somewhere new (given it a room of its own, say): it's at home there now, and where it
        /// had been moved to before, which was from its old place, is forgotten (and saved, if it had been moved).
        /// </summary>
        internal static void Rehome(HideoutArea area)
        {
            if (area == null) return;
            if (area == moving) Stop();
            homes.Remove(area);
            reposed.Remove(area);
            string key = Key(area);
            if (key != null && style != null && LoadLayout() && layout.Remove(key))
            {
                Save();
                Plugin.Log.LogInfo($"Area layout: {key} was put somewhere new by another mod; where it had been moved to is forgotten.");
                HideoutExtensionsApi.RaiseAreasMoved();
            }
        }

        private static bool IsIcon(GameObject go)
            => go.GetComponentInParent<AreaIcon>() != null || things.Any(t => go.transform.IsChildOf(t.Icon.transform))
               || unmovable.Keys.Any(k => k != null && go.transform.IsChildOf(k.transform));

        // Full-screen backdrops and the like (wider or taller than 40% of the screen): not in the way.
        private static bool Huge(GameObject go)
        {
            if (!(go.transform is RectTransform r)) return false;
            var corners = new Vector3[4];
            r.GetWorldCorners(corners);
            Canvas canvas = go.GetComponentInParent<Canvas>();
            Camera cam = canvas == null || canvas.rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.rootCanvas.worldCamera;
            Vector2 a = RectTransformUtility.WorldToScreenPoint(cam, corners[0]), b = RectTransformUtility.WorldToScreenPoint(cam, corners[2]);
            return Mathf.Abs(b.x - a.x) > Screen.width * .4f || Mathf.Abs(b.y - a.y) > Screen.height * .4f;
        }

        private static string Name(HideoutArea area)
        {
            try { return area.Data.Template.Name; } catch (Exception) { return Key(area); }
        }

        private static void Move()
        {
            Home home = HomeOf(moving);
            string key = Key(moving);
            // The mouse wheel zooms the overview, so turning is on R: a quarter, or 15° with Shift.
            if (Input.GetKeyDown(KeyCode.R)) yaw += Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) ? 15 : 90;
            yaw = Mathf.Repeat(yaw, 360);

            if (Input.GetKeyDown(KeyCode.Backspace))
            {
                layout.Remove(key);
                Pose(moving, home, new Placement());
                Save();
                Stop();
                LightVacated(true);
                HideoutExtensionsApi.RaiseAreasMoved();
                return;
            }
            if (Input.GetMouseButtonDown(1))
            {
                Pose(moving, home, before ?? new Placement());
                Stop();
                return;
            }

            // Where the mouse points on the hideout's floor.
            Camera camera = HideoutScene.Camera;
            if (camera == null) return;
            Ray ray = MouseRay(camera);
            var floor = new Plane(Vector3.up, new Vector3(0, home.Pivot.y, 0));
            if (!floor.Raycast(ray, out float distance)) return;
            Vector3 at = ray.GetPoint(distance);
            var placement = new Placement { X = at.x - home.Pivot.x, Z = at.z - home.Pivot.z, Yaw = yaw };
            Pose(moving, home, placement);
            shown = placement;

            if (Input.GetMouseButtonDown(0))
            {
                if (InUnbuiltRoom(home.Pivot + new Vector3(placement.X, 0, placement.Z)))
                {
                    EFT.Communications.NotificationManager.DisplayWarningNotification("That room isn't built yet.");
                    return;
                }
                string refused = Refused(key, home.Pivot + new Vector3(placement.X, 0, placement.Z));
                if (refused != null)
                {
                    EFT.Communications.NotificationManager.DisplayWarningNotification(refused);
                    return;
                }
                layout[key] = placement;
                Save();
                Plugin.Log.LogInfo($"Moved {key}: {placement.X:0.##}, {placement.Z:0.##} m, turned {placement.Yaw:0}°.");
                Stop();
                LightVacated(true);
                HideoutExtensionsApi.RaiseAreasMoved();
            }
        }

        // The game can draw the 3D view at a lower resolution than the window (camera pixelRect 1120x584 in a 1904x993 window),
        // so ScreenPointToRay with window pixels points far off. Go through the viewport like OverviewIcons does.
        internal static Ray MouseRay(Camera camera)
        {
            Vector3 mouse = Input.mousePosition;
            return camera.ViewportPointToRay(new Vector3(mouse.x / Screen.width, mouse.y / Screen.height, 0));
        }

        // Another mod's thing: follows the mouse on its own floor; its mod is told where it's put down.
        private static void MoveThing()
        {
            if (thing.Root == null) { Stop(); return; }
            if (Input.GetKeyDown(KeyCode.R)) yaw += Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) ? 15 : 90;
            yaw = Mathf.Repeat(yaw, 360);
            if (Input.GetMouseButtonDown(1) || Input.GetKeyDown(KeyCode.Backspace))
            {
                thing.Root.SetPositionAndRotation(thingFrom, thingTurn);
                Physics.SyncTransforms();
                Stop();
                return;
            }
            Camera camera = HideoutScene.Camera;
            if (camera == null) return;
            Ray ray = MouseRay(camera);
            if (!new Plane(Vector3.up, thingFrom).Raycast(ray, out float distance)) return;
            Vector3 at = ray.GetPoint(distance);
            Quaternion turn = Quaternion.Euler(0, yaw, 0);
            thing.Root.SetPositionAndRotation(at, turn);
            Physics.SyncTransforms();
            if (!Input.GetMouseButtonDown(0)) return;
            string why = null;
            try { why = thing.Check?.Invoke(at, turn); }
            catch (Exception e) { Plugin.Log.LogWarning($"Checking where {thing.Name} can go: {e.Message}"); }
            if (why != null) { EFT.Communications.NotificationManager.DisplayWarningNotification($"{thing.Name} can't go there: {why}"); return; }
            try { thing.Placed?.Invoke(at, turn); }
            catch (Exception e) { Plugin.Log.LogError($"Putting {thing.Name} down: {e}"); }
            Plugin.Log.LogInfo($"Moved {thing.Name} to {at}, turned {yaw:0}°.");
            Stop();
        }

        // ---- lamps where an area stood -------------------------------------------------------------------------

        // Every moved area's old spot gets lamps (again, if anything's moved since: none where an area stands now); an
        // area back home loses them.
        private static void LightVacated(bool again)
        {
            SceneParts parts = Extensions.Parts;
            if (parts == null || style == null) return;
            if (again) { lampsDone = false; vacateEvery = 2; }
            else if (lampsDone && vacated.Values.All(v => v != null)) return;
            // Some areas have no data until the hideout's been set up, which in the menus can be never: they're skipped
            // (and looked at again later), never searched for through the scene again.
            var areas = Areas().Where(a => Key(a) != null).ToList();
            bool waiting = areas.Count == 0 || areas.Count < areaList.Count;
            foreach (HideoutArea area in areas)
            {
                bool away = Placed(area, out Placement p) && (Mathf.Abs(p.X) > .5f || Mathf.Abs(p.Z) > .5f || Mathf.Abs(Mathf.DeltaAngle(p.Yaw, 0)) > 1);
                vacated.TryGetValue(area, out GameObject lamps);
                if (!away || again) { if (lamps != null) UnityEngine.Object.Destroy(lamps); vacated.Remove(area); lamps = null; }
                if (!away || lamps != null) continue;
                try { if (!Hang(area, areas, parts)) waiting = true; }
                catch (Exception e) { Plugin.Log.LogWarning($"Lamps where {Key(area)} stood: {e.Message}"); }
            }
            lampsDone = !waiting;
        }

        // False if the area isn't set up yet (it shows nothing), so it's tried again later.
        private static bool Hang(HideoutArea area, List<HideoutArea> areas, SceneParts parts)
        {
            GameObject holder = HangAt(area, HomeOf(area), areas, parts, style.scene, Key(area));
            if (holder == null) return false;
            vacated[area] = holder;
            return true;
        }

        // Null if the area isn't set up yet (it shows nothing).
        private static GameObject HangAt(HideoutArea area, Home home, List<HideoutArea> areas, SceneParts parts, UnityEngine.SceneManagement.Scene scene, string key)
        {
            if (!Footprint(area, home.Position, home.Rotation, out Rect spot)) return null;
            var taken = areas.Select(a => Footprint(a, a.transform.position, a.transform.rotation, out Rect r) ? r : Rect.zero).Where(r => r.width > 0).ToList();
            var holder = new GameObject("Hideout extensions lamps where " + key + " stood");
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(holder, scene);
            // Down the middle of the old spot, along its longer side, a lamp every few metres (at most four).
            bool alongX = spot.width >= spot.height;
            float length = alongX ? spot.width : spot.height;
            int count = Mathf.Clamp(Mathf.RoundToInt(length / LampSpacing), 1, 4);
            int hung = 0;
            for (int i = 1; i <= count; i++)
            {
                float f = (float)i / (count + 1);
                var at = new Vector3(alongX ? Mathf.Lerp(spot.xMin, spot.xMax, f) : spot.center.x, home.Position.y, alongX ? spot.center.y : Mathf.Lerp(spot.yMin, spot.yMax, f));
                // Not over where an area stands now (this one, or another moved there).
                if (taken.Any(r => r.Contains(new Vector2(at.x, at.z)))) continue;
                float ceiling = Ceiling(at);
                Transform tube = parts.Tube(holder.transform, at, alongX ? 90 : 0, ceiling), bulb = parts.Bulb(holder.transform, at, ceiling);
                if (tube != null || bulb != null) { Lighting.Add(tube, bulb); hung++; }
            }
            if (hung > 0) Plugin.Log.LogInfo($"{hung} lamp(s) hung where {key} stood.");
            return holder;
        }

        // Where an area's things stand on the floor (x, z) at a pose, from its shown models (not its lights); false if
        // it shows nothing yet.
        private static bool Footprint(HideoutArea area, Vector3 position, Quaternion rotation, out Rect rect)
        {
            rect = Rect.zero;
            Transform root = area.transform;
            bool any = false;
            Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>())
            {
                if (!r.enabled || !(r is MeshRenderer || r is SkinnedMeshRenderer) || IsLight(r.transform, root)) continue;
                Bounds b = r.bounds;
                if (b.size.x > 12 || b.size.z > 12) continue;   // paint or decals over a whole room
                for (int i = 0; i < 8; i++)
                {
                    Vector3 local = root.InverseTransformPoint(b.center + Vector3.Scale(b.extents, Geometry.Corner(i)));
                    min = Vector3.Min(min, local); max = Vector3.Max(max, local);
                }
                any = true;
            }
            if (!any) return false;
            var pose = Matrix4x4.TRS(position, rotation, root.lossyScale);
            float x0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, z1 = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                Vector3 w = pose.MultiplyPoint3x4(new Vector3((i & 1) == 0 ? min.x : max.x, 0, (i & 2) == 0 ? min.z : max.z));
                x0 = Mathf.Min(x0, w.x); x1 = Mathf.Max(x1, w.x); z0 = Mathf.Min(z0, w.z); z1 = Mathf.Max(z1, w.z);
            }
            rect = Rect.MinMaxRect(x0, z0, x1, z1);
            return rect.width > .3f && rect.height > .3f;
        }

        private static bool IsLight(Transform t, Transform root)
        {
            for (; t != null && t != root; t = t.parent) if (t.name == "light_levels") return true;
            return false;
        }

        // How high the ceiling is over a floor point (the hideout's own colliders), or the bunker's usual 3.1 m.
        private static float Ceiling(Vector3 floor)
        {
            foreach (RaycastHit hit in Physics.RaycastAll(floor + Vector3.up * .5f, Vector3.up, 6, ~0, QueryTriggerInteraction.Ignore).OrderBy(h => h.distance))
                if (hit.collider.GetComponentInParent<HideoutArea>() == null && hit.point.y - floor.y > 2.2f) return hit.point.y - floor.y;
            return 3.1f;
        }

        private static void Save()
        {
            if (file == null) return;
            SaveFile.Write(file, JsonConvert.SerializeObject(layout, Formatting.Indented));
            stamp.Took(file);
        }

        // A see-through screen over the game while an area's being moved, so its clicks don't select or open anything,
        // and what the keys do.
        private static void Block(AreaIcon icon, string name)
        {
            blocker = Ui.Overlay("Hideout extensions area mover", 30);
            hint = Ui.Hint(blocker.transform);
            if (icon != null && icon._currentAreaLevel != null) hint.font = icon._currentAreaLevel.font;
            hint.text = $"<b>MOVING {name.ToUpperInvariant()}</b>\nClick: put down · R: turn (Shift+R: 15°) · Right-click: cancel · Backspace: the game's spot";
        }

        private static void Stop()
        {
            moving = null; before = null; thing = null; shown = null;
            if (blocker != null) UnityEngine.Object.Destroy(blocker);
            blocker = null; hint = null;
        }
    }
}
