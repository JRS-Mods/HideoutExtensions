using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP.Configuration;
using EFT.Communications;
using EFT.Hideout;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace HideoutExtensions
{
    /// <summary>
    /// Floor plan mode, on the hideout's overview (the FLOOR PLAN button, or its key): lay out the built rooms yourself, the
    /// way decor mode places things. Drag a wall, door or arch from the panel onto a room; click a piece to select it, then
    /// its arrows move it, the handles at its ends stretch it, R turns it (a door: which way it swings) and Delete takes it
    /// out. Free and at once: the room is built again as you go. Done saves it, Cancel puts it back as it was; a part of a
    /// room you couldn't get into stops Done until it has a door.
    /// </summary>
    internal static class FloorPlanEditor
    {
        internal static ConfigEntry<KeyboardShortcut> OpenKey;

        private enum Piece { Wall, Door, Arch, Opening }
        private enum Handle { None, MoveX, MoveZ, Slide, EndA, EndB, Free }

        private static bool editing;
        private static string atOpen, status, problem;
        private static readonly List<string> undo = new List<string>();
        private static GameObject ui;
        private static RectTransform panel;
        private static TextMeshProUGUI hint;
        private static readonly Dictionary<Piece, RectTransform> pieceButtons = new Dictionary<Piece, RectTransform>();
        private static readonly List<(float floor, Vector2 min, Vector2 max)> darkAreas = new List<(float, Vector2, Vector2)>();

        // What's selected: a wall or arch, or a door, and the room whose plan has it.
        private static SpotInfo selRoom;
        private static PlanWall selWall;
        private static PlanDoor selDoor;
        // Or one of a room's own doors (its spot's): by its room and key.
        private static string selOriginalRoom, selOriginalKey;
        // Or a door or opening through the hideout's own walls (no room's).
        private static PlanDoor selThrough;
        // Or a whole wall, to knock through: the hideout's (or a room's outer wall), or the wall between two built rooms.
        private sealed class Span
        {
            public HideoutWalls.Through At;   // the hideout's: where it was clicked, and how far the same wall goes either way
            public float From, To;
            public SpotInfo Room; public FloorPlan.Host Host;   // between two rooms
        }
        private static Span selSpan;
        private static List<Extensions.OriginalDoor> originals = new List<Extensions.OriginalDoor>();

        // A piece being put in from the panel: carried while the mouse is held (or, after a click on its button, until the next click).
        private static Piece? placing;
        private static bool placeByDrag, placeTurned;

        // A handle being dragged: where the gizmo stood, the line it moves along, and the piece and its doors as they were.
        private static Handle hot, dragging;
        private static Vector3 dragOrigin, dragAxis;
        private static float dragFrom;
        private static PlanWall wallStart;
        private static PlanDoor doorStart;
        private static List<PlanDoor> doorsStart = new List<PlanDoor>();
        // A press on a piece: it becomes a drag once the mouse has moved a few pixels (else it was a click to select).
        private static bool pressing;
        private static Vector2 pressMouse, pressFloor;
        // The piece's own walls, switched off while a copy of it is carried.
        private static readonly List<Renderer> hiddenPiece = new List<Renderer>();
        // The rooms you can lay out, looked for twice a second while floor plan mode is closed.
        private static List<SpotInfo> roomsSeen = new List<SpotInfo>();
        private static float nextRooms;
        private static ComplementaryButton button;
        private static HideoutScreenOverlay overlay;
        private static float nextButtonLook;
        private const string ButtonName = "Hideout extensions floor plan button";

        private const float Grid = .25f, Fine = .05f, MinWall = .8f, WallLength = 3, ArchLength = 4;
        private static readonly Color Ok = new Color(.9f, .85f, .65f, .45f), Bad = new Color(.9f, .25f, .2f, .5f),
                                      Selected = new Color(1f, .68f, .2f, .35f), Hovered = new Color(1f, 1f, .95f, .14f), Carried = new Color(.92f, .88f, .76f, .7f), Gone = new Color(.9f, .3f, .2f, .16f), Dark = new Color(.9f, .2f, .15f, .22f),
                                      AxisX = new Color(.95f, .2f, .2f, .95f), AxisZ = new Color(.25f, .45f, 1f, .95f),
                                      AxisSlide = new Color(.25f, .9f, .25f, .95f), EndColour = new Color(.95f, .95f, .9f, .95f), Hot = new Color(1f, .9f, .2f, 1f);

        internal static void Bind(ConfigFile config)
        {
            OpenKey = config.Bind("Floor plan", "Open key", new KeyboardShortcut(KeyCode.F7),
                "On the hideout's overview: opens floor plan mode (the FLOOR PLAN button does too), to put your own walls, doors and arches in the built rooms.");
        }

        internal static void Tick()
        {
            try
            {
                if (!editing)
                {
                    if (Time.unscaledTime >= nextRooms)
                    {
                        nextRooms = Time.unscaledTime + .5f;
                        bool seen = Extensions.Ready && !Extensions.InRaidCopy && AreaMover.Overview();
                        roomsSeen = seen ? Extensions.BuiltSpots.Where(FloorPlan.Editable).ToList() : new List<SpotInfo>();
                        Entry(roomsSeen.Count > 0);
                    }
                    if (roomsSeen.Count > 0 && OpenKey.Value.IsDown()) Open();
                    return;
                }
                bool overview = Extensions.Ready && !Extensions.InRaidCopy && AreaMover.Overview();
                List<SpotInfo> rooms = overview ? Extensions.BuiltSpots.Where(FloorPlan.Editable).ToList() : new List<SpotInfo>();
                if (rooms.Count == 0) { Leave(); return; }
                Edit(rooms);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Floor plan: " + e);
                if (editing) Cancel();
            }
        }

        // ---- Opening and closing ----

        private static void Open()
        {
            // Written by someone else since it was last looked at (a shared hideout): edited as it is now, not as it was.
            Extensions.RereadPlans();
            editing = true;
            atOpen = FloorPlan.Snapshot();
            undo.Clear();
            Deselect(); placing = null; dragging = Handle.None; status = null; pressing = false;
            Extensions.PlanEditing = true;
            // The rooms' own arches become pieces you can move, stretch, make walls of, or take out.
            foreach (SpotInfo room in Extensions.BuiltSpots.Where(FloorPlan.Editable)) FloorPlan.Adopt(room);
            button?.SetSelectedStatus(true);
            MakeUi();
            Changed();
        }

        private static void Done()
        {
            if (problem != null) { NotificationManager.DisplayWarningNotification(problem); return; }
            FloorPlan.Save();
            Teardown();
            Extensions.Replan();
            NotificationManager.DisplayMessageNotification("Floor plan saved.");
        }

        private static void Cancel()
        {
            if (atOpen != null) FloorPlan.Restore(atOpen);
            Teardown();
            Extensions.Replan();
        }

        // The overview was left with floor plan mode open: kept if every part of every room can be reached, else as it was.
        private static void Leave()
        {
            if (problem == null) { FloorPlan.Save(); Teardown(); Extensions.Replan(); return; }
            NotificationManager.DisplayWarningNotification("Floor plan: " + problem + " The changes were undone.");
            Cancel();
        }

        /// <summary>The hideout's gone: floor plan mode with it (kept if it was good, else as it was).</summary>
        internal static void Close()
        {
            if (!editing) return;
            if (problem == null) FloorPlan.Save();
            else if (atOpen != null) FloorPlan.Restore(atOpen);
            Teardown();
        }

        private static void Teardown()
        {
            editing = false; atOpen = null; problem = null; status = null;
            Extensions.PlanEditing = false;
            ShowPiece();
            placing = null; dragging = Handle.None; hot = Handle.None; pressing = false;
            button?.SetSelectedStatus(false);
            nextRooms = 0;
            Deselect();
            undo.Clear(); darkAreas.Clear(); links = null;
            HideoutWalls.Forget();
            if (ui != null) UnityEngine.Object.Destroy(ui);
            ui = null; panel = null; hint = null; pieceButtons.Clear();
            Boxes.Clear();
        }

        private static void Push()
        {
            undo.Add(FloorPlan.Snapshot());
            if (undo.Count > 50) undo.RemoveAt(0);
        }

        private static void Undo()
        {
            if (undo.Count == 0) return;
            FloorPlan.Restore(undo[undo.Count - 1]);
            undo.RemoveAt(undo.Count - 1);
            Deselect();
            Changed();
        }

        private static void Changed()
        {
            throughProblems.Clear();
            throughKey = null;
            Extensions.Replan();
            HideoutWalls.Forget();
            Check();
        }

        /// <summary>Floor plan mode is open.</summary>
        internal static bool Editing => editing;

        // Every way between two places as last laid out (asked every frame a wall's carried; it only changes with the plan).
        private static List<(Vector3 a, string roomA, Vector3 b, string roomB)> links;
        private static List<(Vector3 a, string roomA, Vector3 b, string roomB)> Links => links ?? (links = Extensions.Connections());

        private static void Deselect() { selRoom = null; selWall = null; selDoor = null; selOriginalRoom = null; selOriginalKey = null; selThrough = null; selSpan = null; }

        private static Extensions.OriginalDoor SelectedOriginal =>
            selOriginalKey == null ? null : originals.FirstOrDefault(o => o.Owner.Id == selOriginalRoom && o.Key == selOriginalKey);

        // Every part of every room can be got to from the hideout: the rooms' floors split by their walls, joined by every
        // door and doorway as laid out now (the rooms' own, unless taken out, and yours), walked from the hideout itself.
        private static void Check()
        {
            problem = null;
            darkAreas.Clear();
            links = null;
            originals = Extensions.OriginalDoors();
            List<SpotInfo> built = Extensions.BuiltSpots;
            var floors = new Dictionary<string, (SpotInfo room, PlanGrid grid, List<PlanGrid.Region> regions, int first)>();
            int count = 0;
            foreach (SpotInfo room in built)
            {
                if (FloorPlan.Editable(room))
                {
                    var grid = new PlanGrid(room, FloorPlan.For(room.Id));
                    List<PlanGrid.Region> regions = grid.Regions(new Vector2[0]);
                    floors[room.Id] = (room, grid, regions, count);
                    count += regions.Count;
                }
                else floors[room.Id] = (room, null, null, count++);
            }
            int hideout = count++;
            var next = new List<int>[count];
            for (int i = 0; i < count; i++) next[i] = new List<int>();
            int Node(string id, Vector3 at)
            {
                if (id == null) return hideout;
                if (!floors.TryGetValue(id, out var f)) return -1;
                if (f.grid == null) return f.first;
                int region = f.grid.RegionAt(PlanGrid.Inside(f.room, at));
                return region < 0 ? -1 : f.first + region;
            }
            // Rooms with a way in as built (only those can be cut off by taking one out).
            var reachable = new HashSet<string>(originals.Select(o => o.Owner.Id));
            foreach (var (a, roomA, b, roomB) in Links)
            {
                if (roomA != null) reachable.Add(roomA);
                if (roomB != null) reachable.Add(roomB);
                int na = Node(roomA, a), nb = Node(roomB, b);
                if (na < 0 || nb < 0) continue;
                next[na].Add(nb); next[nb].Add(na);
            }
            var reached = new bool[count];
            var queue = new Queue<int>();
            reached[hideout] = true; queue.Enqueue(hideout);
            while (queue.Count > 0) foreach (int n in next[queue.Dequeue()]) if (!reached[n]) { reached[n] = true; queue.Enqueue(n); }

            foreach (var f in floors.Values)
            {
                if (f.grid == null || !reachable.Contains(f.room.Id)) continue;
                for (int i = 0; i < f.regions.Count; i++)
                {
                    PlanGrid.Region region = f.regions[i];
                    if (reached[f.first + i] || region.Area < .5f) continue;
                    darkAreas.Add((f.room.Room.Floor, region.Min, region.Max));
                    if (problem == null) problem = $"Part of the {f.room.Name} has no way in: give it a door, or undo.";
                }
            }
        }

        // The ways into a room as laid out now: its doorways, and the inner side of its doors through the hideout's walls.
        private static List<Vector3> Entrances(SpotInfo room)
        {
            var list = new List<Vector3>();
            if (Extensions.RoomDoorways.TryGetValue(room.Id, out List<Doorway> doorways)) list.AddRange(doorways.Select(d => d.Centre));
            foreach (var (a, roomA, b, roomB) in Links)
            {
                if (roomA == room.Id) list.Add(a);
                if (roomB == room.Id) list.Add(b);
            }
            return list;
        }

        // ---- Each frame ----

        private static void Edit(List<SpotInfo> rooms)
        {
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            if (ctrl && Input.GetKeyDown(KeyCode.Z) && dragging == Handle.None) { Undo(); return; }
            if ((Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) && dragging == Handle.None) { Done(); return; }

            Camera camera = ViewCamera();
            if (camera == null) return;
            Ray ray = AreaMover.MouseRay(camera);
            bool overPanel = OverPanel();
            status = null;

            Boxes.Begin();
            foreach (var dark in darkAreas)
                Boxes.Add(new Vector3((dark.min.x + dark.max.x) / 2, dark.floor + .03f, (dark.min.y + dark.max.y) / 2),
                          new Vector3(dark.max.x - dark.min.x + .1f, .04f, dark.max.y - dark.min.y + .1f), Dark, false);

            // A piece's button pressed: carry a new one of it.
            if (Input.GetMouseButtonDown(0) && dragging == Handle.None)
                foreach (var button in pieceButtons)
                    if (RectTransformUtility.RectangleContainsScreenPoint(button.Value, Input.mousePosition, null))
                    {
                        placing = button.Key; placeByDrag = true; placeTurned = false;
                        Deselect();
                    }

            if (placing != null) Place(ray, rooms, overPanel);
            else if (dragging != Handle.None) DragHandle(ray, ctrl);
            else
            {
                hot = overPanel ? Handle.None : HandleUnderMouse(camera);
                if (!overPanel && Input.GetMouseButtonDown(0))
                {
                    if (hot != Handle.None) StartDrag(ray, hot);
                    else
                    {
                        // A press on a piece selects it, and dragging it carries it.
                        Select(ray, rooms);
                        pressing = selWall != null || selDoor != null || selThrough != null;
                        pressMouse = Input.mousePosition;
                        if (pressing) OnFloor(ray, selThrough != null ? selThrough.Y : selRoom.Room.Floor, out pressFloor);
                    }
                }
                if (pressing && !Input.GetMouseButton(0)) pressing = false;
                if (pressing && ((Vector2)Input.mousePosition - pressMouse).magnitude > 6 * Screen.height / 1080f)
                {
                    pressing = false;
                    StartDrag(ray, selDoor != null || selThrough != null ? Handle.Slide : Handle.Free);
                }
                if (dragging == Handle.None)
                {
                    if (Input.GetKeyDown(KeyCode.R)) Turn();
                    if (Input.GetKeyDown(KeyCode.Delete) || Input.GetKeyDown(KeyCode.Backspace)) Delete();
                    if (!overPanel && hot == Handle.None) Hover(ray, rooms);
                    DrawSelection(camera);
                }
            }
            Boxes.End();
            Hint();
        }

        // ---- Putting a new piece in ----

        private static void Place(Ray ray, List<SpotInfo> rooms, bool overPanel)
        {
            if (Input.GetMouseButtonDown(1) || Input.GetKeyDown(KeyCode.Escape)) { placing = null; return; }
            if (Input.GetKeyDown(KeyCode.R)) placeTurned = !placeTurned;
            bool release = placeByDrag ? Input.GetMouseButtonUp(0) : Input.GetMouseButtonDown(0);
            // Let go on the panel: it was a click on the button, so the next click on a room puts it down.
            if (release && overPanel && placeByDrag) { placeByDrag = false; return; }
            Vector2 p = default;
            if (placing == Piece.Door || placing == Piece.Opening)
            {
                if (overPanel) { status = "Drop it on any wall."; return; }
                PlaceDoor(ray, rooms, placing == Piece.Opening, release);
                return;
            }
            SpotInfo room = overPanel ? null : RoomAt(ray, rooms, out p);
            if (room == null) { status = "Drop it in a built room."; return; }

            bool arch = placing == Piece.Arch;
            PlanWall wall = NewWall(room, p, arch ? ArchLength : WallLength, !placeTurned, arch);
            string problemWall = WallProblem(room, wall, new List<PlanDoor>());
            status = problemWall ?? "R: turn it";
            WallBox(room, wall, problemWall == null ? Ok : Bad, 0);
            if (!release) return;
            if (problemWall != null) { NotificationManager.DisplayWarningNotification(problemWall); return; }
            Push();
            FloorPlan.Edit(room.Id).Walls.Add(wall);
            placing = null;
            selRoom = room; selWall = wall;
            Changed();
        }

        // A new wall or arch of about this length, centred on p, its ends caught on the walls it reaches.
        private static PlanWall NewWall(SpotInfo room, Vector2 p, float length, bool alongX, bool arch)
        {
            Vector2 min = FloorPlan.Min(room), max = FloorPlan.Max(room);
            Vector2 c = Snap(p, Grid);
            float lo = alongX ? min.x : min.y, hi = alongX ? max.x : max.y;
            length = Mathf.Min(length, hi - lo);
            float centre = Mathf.Clamp(alongX ? c.x : c.y, lo + length / 2, hi - length / 2);
            float line = alongX ? c.y : c.x;
            var stops = Stops(room, FloorPlan.For(room.Id), alongX, line, null);
            float t0 = Mathf.Clamp(Catch(centre - length / 2, stops, .5f), lo, hi), t1 = Mathf.Clamp(Catch(centre + length / 2, stops, .5f), lo, hi);
            return Wall(FloorPlan.NewId(), arch, alongX, line, t0, t1);
        }

        private static PlanWall Wall(string id, bool arch, bool alongX, float line, float t0, float t1) => alongX
            ? new PlanWall { Id = id, Kind = arch ? FloorPlan.ArchKeep : null, X0 = t0, Z0 = line, X1 = t1, Z1 = line }
            : new PlanWall { Id = id, Kind = arch ? FloorPlan.ArchKeep : null, X0 = line, Z0 = t0, X1 = line, Z1 = t1 };

        private const float OpeningWidth = 2f, MinOpening = 1.05f;

        // The wall the mouse is on, of the rooms' plans (your walls, arches made walls, the wall between two rooms): the
        // mouse's ray against each wall's own upright face, so it's the wall you see under the mouse, from any angle (the
        // floor under the mouse is well behind a wall when the overview looks down at it). The nearest along the ray.
        private static bool HostUnderMouse(Ray ray, List<SpotInfo> rooms, out SpotInfo room, out FloorPlan.Host host, out float t, out float distance)
        {
            room = null; host = null; t = 0; distance = float.MaxValue;
            List<SpotInfo> built = Extensions.BuiltSpots;
            foreach (SpotInfo r in rooms)
                foreach (FloorPlan.Host h in FloorPlan.Hosts(r, FloorPlan.For(r.Id), built))
                {
                    var plane = new Plane(h.AlongX ? Vector3.forward : Vector3.right, h.AlongX ? new Vector3(0, 0, h.Line) : new Vector3(h.Line, 0, 0));
                    if (!plane.Raycast(ray, out float d) || d >= distance) continue;
                    Vector3 at = ray.GetPoint(d);
                    float along = h.AlongX ? at.x : at.z;
                    if (at.y < r.Room.Floor - .1f || at.y > r.Room.Floor + r.Room.Height + .3f || along < h.From - .1f || along > h.To + .1f) continue;
                    room = r; host = h; t = along; distance = d;
                }
            return host != null;
        }

        // A door (or opening) in a plan wall at t along it, its leaf on the side the camera's on.
        private static PlanDoor DoorIn(FloorPlan.Host host, float t, Vector3 camera, bool open)
        {
            float w = open ? Mathf.Min(OpeningWidth, host.To - host.From - .3f) : FloorPlan.DoorWidth;
            t = Mathf.Clamp(Round(t, Grid), host.From + w / 2 + .15f, host.To - w / 2 - .15f);
            Vector2 c = host.At(t);
            float across = host.AlongX ? camera.z : camera.x;
            return new PlanDoor
            {
                Id = FloorPlan.NewId(), Host = host.Id, Other = host.Other, X = c.x, Z = c.y, Thickness = host.Thickness, Open = open,
                Width = open ? w : 0, Height = open ? 99 : 0,
                Facing = host.AlongX ? (across >= host.Line ? 0 : 180) : (across >= host.Line ? 90 : 270),
            };
        }

        // The hideout's wall (or a room's outer wall) the mouse is on, and the way through it there, remembered while the
        // mouse stays on the same spot of it (looking through a wall takes a few dozen rays).
        private static string throughKey, throughWhy;
        private static HideoutWalls.Through throughAt;
        private static float throughDistance;
        private static bool ThroughUnderMouse(Ray ray, out HideoutWalls.Through at, out float distance, out string why)
        {
            at = null; why = null; distance = float.MaxValue;
            if (!HideoutWalls.Pick(ray, Extensions.RootTransform, out Vector3 face, out float facing, out float floor)) { throughKey = null; return false; }
            // Snapped along the wall to the grid.
            Vector3 along = Geometry.Along(facing);
            float s = Round(Vector3.Dot(face, along), Grid);
            face += along * (s - Vector3.Dot(face, along));
            string key = $"{face.x:0.00},{face.z:0.00},{facing:0},{floor:0.00}";
            if (key != throughKey)
            {
                throughKey = key;
                throughAt = HideoutWalls.Probe(face, facing, Extensions.RootTransform, Extensions.BuiltSpots, out throughWhy);
                throughDistance = Vector3.Distance(ray.origin, face + Vector3.up * 1.2f);
            }
            at = throughAt; why = throughWhy; distance = throughDistance;
            return true;
        }

        private static void PlaceDoor(Ray ray, List<SpotInfo> rooms, bool open, bool release)
        {
            Camera camera = ViewCamera();
            bool onHost = HostUnderMouse(ray, rooms, out SpotInfo room, out FloorPlan.Host host, out float t, out float hostDistance);
            bool onWall = ThroughUnderMouse(ray, out HideoutWalls.Through at, out float wallDistance, out string wallWhy);
            // One of the rooms' plan walls, unless a wall of the hideout's is clearly nearer the mouse.
            if (onHost && (!onWall || hostDistance <= wallDistance + .5f))
            {
                PlanDoor door = DoorIn(host, t, camera.transform.position, open);
                string why = DoorProblem(room, host, door, null);
                status = why ?? (open ? "An opening: stretch it by its ends once it's in" : "R after: swing it the other way");
                DoorBox(room, door, why == null ? Ok : Bad, !open);
                if (!release) return;
                if (why != null) { NotificationManager.DisplayWarningNotification(why); return; }
                Push();
                FloorPlan.Edit(room.Id).Doors.Add(door);
                placing = null;
                selRoom = room; selDoor = door;
                Changed();
                return;
            }
            if (!onWall) { status = "Drop it on any wall: yours, a room's, or the hideout's own."; return; }
            if (at == null)
            {
                status = wallWhy;
                if (release) NotificationManager.DisplayWarningNotification(wallWhy);
                return;
            }
            PlanDoor through = NewThrough(at, open ? OpeningWidth : FloorPlan.DoorWidth, open);
            string problem = ThroughProblem(through, null);
            // An opening too wide for the stretch of wall it's on: as wide as fits.
            if (problem != null && open)
            {
                for (float w = OpeningWidth - .25f; w >= MinOpening - .001f && problem != null; w -= .25f)
                {
                    through.Width = w;
                    problem = ThroughProblem(through, null);
                }
            }
            status = problem ?? (open ? "An opening through the wall: stretch it by its ends once it's in" : "A door through the wall · R after: put it on the other side");
            ThroughBox(through, problem == null ? Ok : Bad, !open);
            if (!release) return;
            if (problem != null) { NotificationManager.DisplayWarningNotification(problem); return; }
            Push();
            FloorPlan.Edit(FloorPlan.HideoutKey).Doors.Add(through);
            placing = null;
            selThrough = through;
            Changed();
        }

        private static PlanDoor NewThrough(HideoutWalls.Through at, float width, bool open) => new PlanDoor
        {
            Id = FloorPlan.NewId(), Host = FloorPlan.ThroughHost, X = at.A.x, Y = at.A.y, Z = at.A.z, Facing = at.Facing, Depth = at.Depth,
            Open = open, Width = width, Height = open ? FloorPlan.OpeningTop : 0,
        };

        // What's wrong with a door or opening through the hideout's walls here, or null.
        // Asked every frame while one's carried or dragged: the answer's kept until the plan changes.
        private static readonly Dictionary<string, string> throughProblems = new Dictionary<string, string>();

        private static string ThroughProblem(PlanDoor door, string self)
        {
            string key = $"{door.X:0.000},{door.Y:0.00},{door.Z:0.000},{door.Facing:0},{door.Depth:0.000},{door.W:0.000},{self}";
            if (throughProblems.TryGetValue(key, out string known)) return known;
            if (throughProblems.Count > 500) throughProblems.Clear();
            return throughProblems[key] = ThroughProblemNow(door, self);
        }

        private static string ThroughProblemNow(PlanDoor door, string self)
        {
            if (door.W < MinOpening - .001f) return "Too narrow for a doorway.";
            var at = new HideoutWalls.Through { A = door.A, B = door.B, Facing = door.Facing };
            string why = HideoutWalls.Fits(at, door.W, Extensions.RootTransform, Extensions.BuiltSpots);
            if (why != null) return why;
            Bounds mine = ThroughBounds(door, -.05f);
            mine.Expand(new Vector3(.4f, 0, .4f));
            foreach (PlanDoor other in FloorPlan.ThroughDoors)
                if (other.Id != self && other != door && ThroughBounds(other, 0).Intersects(mine)) return "Too close to another doorway.";
            foreach (Extensions.OriginalDoor original in originals)
                if (!original.Removed && OriginalBounds(original).Intersects(mine)) return "There's a doorway there already.";
            // A floor plan wall standing against it in a room.
            foreach (SpotInfo room in Extensions.BuiltSpots.Where(FloorPlan.Editable))
                foreach (FloorPlan.Host line in Lines(room, FloorPlan.For(room.Id)))
                {
                    var b = new Bounds(new Vector3(line.AlongX ? (line.From + line.To) / 2 : line.Line, room.Room.Floor + 1, line.AlongX ? line.Line : (line.From + line.To) / 2),
                                       line.AlongX ? new Vector3(line.To - line.From, 2, line.Thickness + .2f) : new Vector3(line.Thickness + .2f, 2, line.To - line.From));
                    if (b.Intersects(ThroughBounds(door, 0))) return "A wall you've put in meets it there.";
                }
            return null;
        }

        private static Bounds ThroughBounds(PlanDoor door, float grow)
        {
            Vector3 a = door.A, b = door.B;
            float h = door.Open ? Mathf.Min(door.Height > 0 ? door.Height : FloorPlan.OpeningTop, FloorPlan.OpeningTop) : door.H;
            bool alongX = Geometry.AlongX(door.Facing);
            float depth = Mathf.Max(door.Depth, .1f) + .1f;
            Vector3 size = alongX ? new Vector3(door.W, h, depth) : new Vector3(depth, h, door.W);
            return new Bounds((a + b) / 2 + Vector3.up * h / 2, size + Vector3.one * grow * 2);
        }

        private static void ThroughBox(PlanDoor door, Color colour, bool swing)
        {
            Bounds b = ThroughBounds(door, 0);
            Boxes.Add(b.center, b.size, colour, false);
            if (!swing) return;
            Boxes.Add(door.A + Geometry.Forward(door.Facing) * .45f + Vector3.up * .04f, new Vector3(.3f, .06f, .3f), colour, false);
        }

        // ---- Selecting ----

        private static void Select(Ray ray, List<SpotInfo> rooms)
        {
            Deselect();
            float best = float.MaxValue;
            // Doors first: they stand in walls, so a click on one is meant for it.
            foreach (SpotInfo room in rooms)
                foreach (PlanDoor door in FloorPlan.DoorsOf(room.Id))
                    if (DoorBounds(room, door).IntersectRay(ray, out float d) && d < best) { best = d; selRoom = room; selDoor = door; }
            foreach (PlanDoor door in FloorPlan.ThroughDoors)
                if (ThroughBounds(door, .05f).IntersectRay(ray, out float d) && d < best) { best = d; selRoom = null; selDoor = null; selThrough = door; }
            if (selDoor != null || selThrough != null) return;
            foreach (Extensions.OriginalDoor original in originals)
                if (OriginalBounds(original).IntersectRay(ray, out float d) && d < best) { best = d; selRoom = original.Owner; selOriginalRoom = original.Owner.Id; selOriginalKey = original.Key; }
            if (selOriginalKey != null) return;
            foreach (SpotInfo room in rooms)
                foreach (PlanWall wall in FloorPlan.WallsOf(room.Id))
                    if (WallBounds(room, wall, .15f).IntersectRay(ray, out float d) && d < best) { best = d; selRoom = room; selWall = wall; }
            if (selWall != null) return;
            // A whole wall, to knock through: between two rooms, or the hideout's own (or a room's outer wall).
            bool onHost = HostUnderMouse(ray, rooms, out SpotInfo hostRoom, out FloorPlan.Host host, out _, out float hostDistance);
            bool onWall = ThroughUnderMouse(ray, out HideoutWalls.Through at, out float wallDistance, out string why);
            if (onHost && host.Id.StartsWith("s:", StringComparison.Ordinal) && (!onWall || hostDistance <= wallDistance + .5f))
            {
                selSpan = new Span { Room = hostRoom, Host = host, From = host.From, To = host.To };
                return;
            }
            if (!onWall || (onHost && hostDistance < wallDistance - .5f)) return;
            if (at == null) { NotificationManager.DisplayWarningNotification(why); return; }
            var (from, to) = HideoutWalls.Span(at.A, at.Facing, at, Extensions.RootTransform, Extensions.BuiltSpots);
            selSpan = new Span { At = at, From = from, To = to };
        }

        // The stretch of a whole wall that can be knocked through, as a doorway's box: (centre on the floor, width, how deep).
        private static PlanDoor SpanOpening(Span span)
        {
            if (span.Host != null)
            {
                float w = span.To - span.From - .3f;
                Vector2 c = span.Host.At((span.From + span.To) / 2);
                Camera camera = ViewCamera();
                PlanDoor door = DoorIn(span.Host, (span.From + span.To) / 2, camera != null ? camera.transform.position : Vector3.zero, true);
                door.X = c.x; door.Z = c.y; door.Width = w;
                return door;
            }
            Vector3 along = Geometry.Along(span.At.Facing);
            float trim = .15f;
            float from = span.From + trim, to = span.To - trim;
            var at = new HideoutWalls.Through { A = span.At.A + along * ((from + to) / 2), B = span.At.B + along * ((from + to) / 2), Facing = span.At.Facing };
            return NewThrough(at, to - from, true);
        }

        private static Bounds OriginalBounds(Extensions.OriginalDoor door)
        {
            bool alongX = Geometry.AlongX(door.Facing);
            Vector3 size = alongX ? new Vector3(door.Width, door.Height, door.Depth) : new Vector3(door.Depth, door.Height, door.Width);
            return new Bounds(door.Centre + Vector3.up * door.Height / 2, size + Vector3.one * .1f);
        }

        // A faint outline on what a click would select.
        private static void Hover(Ray ray, List<SpotInfo> rooms)
        {
            SpotInfo hitRoom = null; PlanWall hitWall = null; PlanDoor hitDoor = null;
            float best = float.MaxValue;
            foreach (SpotInfo room in rooms)
                foreach (PlanDoor door in FloorPlan.DoorsOf(room.Id))
                    if (DoorBounds(room, door).IntersectRay(ray, out float d) && d < best) { best = d; hitRoom = room; hitDoor = door; }
            if (hitDoor == null)
                foreach (SpotInfo room in rooms)
                    foreach (PlanWall wall in FloorPlan.WallsOf(room.Id))
                        if (WallBounds(room, wall, .15f).IntersectRay(ray, out float d) && d < best) { best = d; hitRoom = room; hitWall = wall; }
            PlanDoor hitThrough = null;
            foreach (PlanDoor door in FloorPlan.ThroughDoors)
                if (ThroughBounds(door, .05f).IntersectRay(ray, out float d) && d < best) { best = d; hitThrough = door; hitDoor = null; hitWall = null; }
            if (hitThrough != null) { if (hitThrough != selThrough) ThroughBox(hitThrough, Hovered, false); return; }
            if (hitDoor == null)
            {
                Extensions.OriginalDoor original = originals.FirstOrDefault(o => OriginalBounds(o).IntersectRay(ray, out float d) && d <= best);
                if (original != null)
                {
                    if (original.Key != selOriginalKey || original.Owner.Id != selOriginalRoom) { Bounds b = OriginalBounds(original); Boxes.Add(b.center, b.size, Hovered, false); }
                    return;
                }
            }
            if (hitDoor != null && hitDoor != selDoor) DoorBox(hitRoom, hitDoor, Hovered, false);
            else if (hitWall != null && hitWall != selWall) WallBox(hitRoom, hitWall, Hovered, .04f);
            else if (hitDoor == null && hitWall == null && HideoutWalls.Pick(ray, Extensions.RootTransform, out Vector3 face, out float facing, out float floor))
            {
                // Any other wall: a click picks it, to knock through.
                bool alongX = Geometry.AlongX(facing);
                Boxes.Add(face + Vector3.up * 1.2f + Geometry.Forward(facing) * .03f, alongX ? new Vector3(1, 2.4f, .06f) : new Vector3(.06f, 2.4f, 1), Hovered, false);
            }
        }

        private static void DrawSelection(Camera camera)
        {
            // The rooms' own doors you've taken out, faintly, so you can find them to put back.
            foreach (Extensions.OriginalDoor gone in originals.Where(o => o.Removed)) { Bounds b = OriginalBounds(gone); Boxes.Add(b.center, b.size, Gone, false); }
            if (selSpan != null)
            {
                PlanDoor whole = SpanOpening(selSpan);
                if (selSpan.Host != null) DoorBox(selSpan.Room, whole, Selected, false);
                else ThroughBox(whole, Selected, false);
                status = whole.W < MinOpening ? "A wall · there's no stretch of it you can knock through here (pillars or corners hold the hideout up)"
                                              : $"A wall · Delete: knock it through, {whole.W:0.#} m (as far as it goes without touching the structure) · or drop a DOOR or OPENING on it";
                return;
            }
            if (selThrough != null)
            {
                ThroughBox(selThrough, Selected, !selThrough.Open);
                bool uncut = Extensions.UncutThrough.Contains(selThrough.Id);
                status = (uncut ? "<color=#e0705a>Couldn't be cut (see the log): it moves you through</color> · " : "")
                       + (selThrough.Open ? "Drag: slide along the wall · end blocks: stretch · Delete: wall it up again"
                                          : "Drag: slide along the wall · R: put the door on the other side · Delete: wall it up again");
                GizmoDraw(camera);
                return;
            }
            if (selRoom == null) return;
            Extensions.OriginalDoor original = SelectedOriginal;
            if (original != null)
            {
                Bounds b = OriginalBounds(original);
                Boxes.Add(b.center, b.size + Vector3.one * .06f, Selected, false);
                status = original.Removed ? $"The {original.Owner.Name}'s own door, taken out · Delete: put it back"
                                          : $"The {original.Owner.Name}'s own door · Delete: take it out (once there's another way in)";
                return;
            }
            if (selWall != null)
            {
                WallBox(selRoom, selWall, Selected, .06f);
                status = "Drag: move · arrows: move one way · end blocks: stretch · R: turn · Delete: take it out";
            }
            else if (selDoor != null)
            {
                DoorBox(selRoom, selDoor, Selected, !selDoor.Open);
                status = selDoor.Open ? "Drag: slide along the wall · end blocks: stretch · Delete: wall it up again"
                                      : "Drag: slide along the wall · R: swing the other way · Delete: take it out";
            }
            GizmoDraw(camera);
        }

        // ---- The gizmo ----

        private static float GizmoSize(Camera camera, Vector3 at) => Mathf.Clamp(Vector3.Distance(camera.transform.position, at) * .055f, .2f, 6f);

        // Where the gizmo stands and its handles: (handle, start, end) for arrows, (handle, point, point) for the end handles.
        private static List<(Handle handle, Vector3 a, Vector3 b)> Handles(Camera camera, out Vector3 origin)
        {
            var list = new List<(Handle, Vector3, Vector3)>();
            origin = default;
            if (selRoom == null && selThrough == null) return list;
            if (selWall != null)
            {
                float top = selRoom.Room.Floor + selRoom.Room.Height + .05f;
                origin = new Vector3((selWall.X0 + selWall.X1) / 2, top, (selWall.Z0 + selWall.Z1) / 2);
                float s = GizmoSize(camera, origin);
                list.Add((Handle.MoveX, origin, origin + Vector3.right * s));
                list.Add((Handle.MoveZ, origin, origin + Vector3.forward * s));
                list.Add((Handle.EndA, new Vector3(selWall.X0, top, selWall.Z0), new Vector3(selWall.X0, top, selWall.Z0)));
                list.Add((Handle.EndB, new Vector3(selWall.X1, top, selWall.Z1), new Vector3(selWall.X1, top, selWall.Z1)));
            }
            else if (selDoor != null || selThrough != null)
            {
                PlanDoor door = selDoor ?? selThrough;
                Vector3 centre = selThrough != null ? (selThrough.A + selThrough.B) / 2 : new Vector3(door.X, selRoom.Room.Floor, door.Z);
                float top = selThrough != null ? ThroughBounds(selThrough, 0).max.y : DoorBounds(selRoom, door).max.y;
                origin = new Vector3(centre.x, top + .15f, centre.z);
                float s = GizmoSize(camera, origin);
                Vector3 along = Geometry.AlongX(door.Facing) ? Vector3.right : Vector3.forward;
                list.Add((Handle.Slide, origin - along * s, origin + along * s));
                // An opening's ends stretch it.
                if (door.Open)
                {
                    list.Add((Handle.EndA, origin - along * (door.W / 2), origin - along * (door.W / 2)));
                    list.Add((Handle.EndB, origin + along * (door.W / 2), origin + along * (door.W / 2)));
                }
            }
            return list;
        }

        private static void GizmoDraw(Camera camera)
        {
            foreach (var (handle, a, b) in Handles(camera, out Vector3 origin))
            {
                float s = GizmoSize(camera, origin);
                Color colour = handle == hot || handle == dragging ? Hot
                             : handle == Handle.MoveX ? AxisX : handle == Handle.MoveZ ? AxisZ : handle == Handle.Slide ? AxisSlide : EndColour;
                if (handle == Handle.EndA || handle == Handle.EndB) { Boxes.Add(a, Vector3.one * .16f * s, colour, true); continue; }
                Vector3 way = b - a;
                Vector3 thin = new Vector3(Mathf.Abs(way.x) > .001f ? way.magnitude : .045f * s, .045f * s, Mathf.Abs(way.z) > .001f ? way.magnitude : .045f * s);
                Boxes.Add((a + b) / 2, thin, colour, true);
                Boxes.Add(b, Vector3.one * .12f * s, colour, true);
                if (handle == Handle.Slide) Boxes.Add(a, Vector3.one * .12f * s, colour, true);
            }
        }

        private static Handle HandleUnderMouse(Camera camera)
        {
            Vector2 mouse = Input.mousePosition;
            float reach = 14 * Screen.height / 1080f, best = reach;
            Handle found = Handle.None;
            foreach (var (handle, a, b) in Handles(camera, out _))
            {
                if (!Screen2(camera, a, out Vector2 sa) || !Screen2(camera, b, out Vector2 sb)) continue;
                float gap = SegmentGap(mouse, sa, sb);
                // The ends are blocks, a little easier to catch than a line.
                if (handle == Handle.EndA || handle == Handle.EndB) gap -= 4 * Screen.height / 1080f;
                if (gap < best) { best = gap; found = handle; }
            }
            return found;
        }

        private static void StartDrag(Ray ray, Handle handle)
        {
            if (selRoom == null && selThrough == null) return;
            Camera camera = ViewCamera();
            var handles = Handles(camera, out Vector3 origin);
            if (handle == Handle.Free)
            {
                if (selWall == null) return;
                dragOrigin = origin;
            }
            else
            {
                var found = handles.FirstOrDefault(h => h.handle == handle);
                if (found.handle != handle) return;
                PlanDoor door = selDoor ?? selThrough;
                Vector3 doorAxis = door != null && Geometry.AlongX(door.Facing) ? Vector3.right : Vector3.forward;
                dragAxis = handle == Handle.MoveX ? Vector3.right : handle == Handle.MoveZ ? Vector3.forward
                         : handle == Handle.Slide ? (found.b - found.a).normalized
                         : door != null ? doorAxis
                         : selWall.AlongX ? Vector3.right : Vector3.forward;
                dragOrigin = handle == Handle.EndA || handle == Handle.EndB ? found.a : origin;
                if (!AlongAxis(ray, dragOrigin, dragAxis, out dragFrom)) return;
            }
            dragging = handle;
            wallStart = selWall?.Copy();
            doorStart = (selDoor ?? selThrough)?.Copy();
            doorsStart = selWall == null ? new List<PlanDoor>() : DoorsOf(selRoom, selWall).Select(d => d.Copy()).ToList();
            if (selWall != null) HidePiece(selWall.Id);
        }

        // The piece's own walls off while its copy is carried (the copy shows where it'll go).
        private static void HidePiece(string id)
        {
            ShowPiece();
            Transform root = Extensions.RootTransform;
            if (root == null) return;
            string tag = "#" + id;
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>())
                if (r.enabled && r.name.Contains(tag)) { r.enabled = false; hiddenPiece.Add(r); }
        }

        private static void ShowPiece()
        {
            foreach (Renderer r in hiddenPiece) if (r != null) r.enabled = true;
            hiddenPiece.Clear();
        }

        private static void EndDrag()
        {
            dragging = Handle.None;
            ClearPreview();
            ShowPiece();
        }

        // A copy of the wall being dragged, built as the room builds its walls, where it would stand now (built again only
        // when that changes, a grid step at a time). The room's own copy of it is hidden meanwhile.
        private static GameObject preview;
        private static string previewKey;

        private static void Preview(SpotInfo room, PlanWall wall, List<PlanDoor> doors)
        {
            string key = $"{wall.X0:0.00},{wall.Z0:0.00},{wall.X1:0.00},{wall.Z1:0.00},{wall.Kind}|" + string.Join(";", doors.Select(d => $"{d.X:0.00},{d.Z:0.00},{d.W:0.00}"));
            if (key == previewKey && preview != null) return;
            ClearPreview();
            previewKey = key;
            SceneParts parts = Extensions.Parts;
            Transform root = Extensions.RootTransform;
            if (parts == null || root == null) return;
            try
            {
                preview = new GameObject("Hideout extensions floor plan preview");
                preview.transform.SetParent(root, false);
                preview.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                SceneParts.Look look = parts.For(room.Room.Style);
                float floor = room.Room.Floor, h = room.Room.Height;
                var a = new Vector3(wall.X0, floor, wall.Z0);
                var b = new Vector3(wall.X1, floor, wall.Z1);
                if (wall.IsArch) Room.PillarWall(preview.transform, look, parts, a, b, h);
                else Room.SolidWall(preview.transform, look, parts, "Preview wall", a, b, FloorPlan.WallThickness, h,
                                    doors.Select(d => (new Vector3(d.X, floor, d.Z), d.W, d.H)).ToList());
                // Only to look at: nothing stands in its way or stops a bullet.
                foreach (Collider c in preview.GetComponentsInChildren<Collider>(true)) c.enabled = false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Floor plan: the wall being moved couldn't be shown: " + e.Message);
                ClearPreview();
            }
        }

        private static void ClearPreview()
        {
            if (preview != null) { preview.SetActive(false); UnityEngine.Object.Destroy(preview); }
            preview = null; previewKey = null;
        }

        private static void DragHandle(Ray ray, bool fine)
        {
            if (Input.GetMouseButtonDown(1) || (selRoom == null && selThrough == null)) { EndDrag(); return; }
            float step = fine ? Fine : Grid;
            float delta = 0;
            Vector2 free = Vector2.zero;
            if (dragging == Handle.Free)
            {
                if (OnFloor(ray, selRoom.Room.Floor, out Vector2 now)) free = Snap(now - pressFloor, step);
            }
            else
            {
                if (!AlongAxis(ray, dragOrigin, dragAxis, out float along)) along = dragFrom;
                delta = Mathf.Round((along - dragFrom) / step) * step;
            }
            string why;

            // A door or opening: slid along its wall, or an opening stretched by one end (the other stays put).
            if (selDoor != null || selThrough != null)
            {
                PlanDoor moved = doorStart.Copy();
                bool slide = dragging == Handle.Slide;
                float sign = dragging == Handle.EndA ? -1 : 1;
                if (selThrough != null)
                {
                    float shift = slide ? delta : delta / 2;
                    if (!slide)
                    {
                        float width = Mathf.Max(MinOpening, doorStart.W + sign * delta);
                        shift = sign * (width - doorStart.W) / 2;
                        moved.Width = width;
                    }
                    Vector3 move = dragAxis * shift;
                    moved.X += move.x; moved.Z += move.z;
                    // Slid to where the wall's another thickness: as deep as it is there.
                    if (slide && HideoutWalls.DepthAt(moved.A, moved.Facing, Extensions.RootTransform, Extensions.BuiltSpots) is float deep) moved.Depth = deep;
                    why = ThroughProblem(moved, selThrough.Id);
                    status = why;
                    ThroughBox(moved, why == null ? Ok : Bad, !moved.Open);
                }
                else
                {
                    FloorPlan.Host host = HostOf(selRoom, selDoor);
                    if (host != null)
                    {
                        float t0 = host.Along(new Vector2(doorStart.X, doorStart.Z)), w = doorStart.W, t = t0;
                        if (slide) t = t0 + delta;
                        else
                        {
                            w = Mathf.Clamp(doorStart.W + sign * delta, MinOpening, host.To - host.From - .3f);
                            t = t0 + sign * (w - doorStart.W) / 2;
                            moved.Width = w;
                        }
                        t = Mathf.Clamp(t, host.From + w / 2 + .15f, host.To - w / 2 - .15f);
                        Vector2 c = host.At(t);
                        moved.X = c.x; moved.Z = c.y;
                    }
                    why = host == null ? "Its wall is gone." : DoorProblem(selRoom, host, moved, selDoor.Id);
                    status = why;
                    DoorBox(selRoom, moved, why == null ? Ok : Bad, !moved.Open);
                }
                GizmoDraw(ViewCamera());
                if (!Input.GetMouseButtonUp(0)) return;
                EndDrag();
                if (why != null) { NotificationManager.DisplayWarningNotification(why); return; }
                PlanDoor target = selDoor ?? selThrough;
                if (Mathf.Abs(moved.X - target.X) < .001f && Mathf.Abs(moved.Z - target.Z) < .001f && Mathf.Abs(moved.Width - target.Width) < .001f) return;
                Push();
                target.X = moved.X; target.Z = moved.Z; target.Width = moved.Width; target.Depth = moved.Depth;
                Changed();
                return;
            }
            Vector2 min = FloorPlan.Min(selRoom), max = FloorPlan.Max(selRoom);

            PlanWall wall = wallStart.Copy();
            var doors = doorsStart.Select(d => d.Copy()).ToList();
            if (dragging == Handle.MoveX || dragging == Handle.MoveZ || dragging == Handle.Free)
            {
                Vector2 shift = dragging == Handle.Free ? free : dragging == Handle.MoveX ? new Vector2(delta, 0) : new Vector2(0, delta);
                // Kept in the room: as far as it can go.
                float x0 = Mathf.Min(wall.X0, wall.X1) + shift.x, x1 = Mathf.Max(wall.X0, wall.X1) + shift.x, z0 = Mathf.Min(wall.Z0, wall.Z1) + shift.y, z1 = Mathf.Max(wall.Z0, wall.Z1) + shift.y;
                if (x0 < min.x) shift.x += min.x - x0; if (x1 > max.x) shift.x -= x1 - max.x;
                if (z0 < min.y) shift.y += min.y - z0; if (z1 > max.y) shift.y -= z1 - max.y;
                wall.X0 += shift.x; wall.X1 += shift.x; wall.Z0 += shift.y; wall.Z1 += shift.y;
                foreach (PlanDoor d in doors) { d.X += shift.x; d.Z += shift.y; }
            }
            else
            {
                // Stretched by one end: caught on the walls it reaches, kept in the room, never shorter than a stub.
                bool alongX = wall.AlongX;
                float line = alongX ? wall.Z0 : wall.X0;
                float lo = alongX ? min.x : min.y, hi = alongX ? max.x : max.y;
                var stops = Stops(selRoom, FloorPlan.For(selRoom.Id), alongX, line, wall.Id);
                bool a = dragging == Handle.EndA;
                float end = (a ? (alongX ? wall.X0 : wall.Z0) : (alongX ? wall.X1 : wall.Z1)) + delta;
                end = Mathf.Clamp(fine ? end : Catch(end, stops, .4f), lo, hi);
                float other = a ? (alongX ? wall.X1 : wall.Z1) : (alongX ? wall.X0 : wall.Z0);
                if (Mathf.Abs(end - other) < MinWall) end = other + Mathf.Sign(end - other == 0 ? (a ? -1 : 1) : end - other) * MinWall;
                if (alongX) { if (a) wall.X0 = end; else wall.X1 = end; }
                else { if (a) wall.Z0 = end; else wall.Z1 = end; }
            }
            why = WallProblem(selRoom, wall, doors);
            status = why;
            // The wall itself goes with the mouse (built where it would stand), with a tint over it if it can't go there.
            Preview(selRoom, wall, doors);
            WallBox(selRoom, wall, why == null ? Hovered : Bad, 0);
            foreach (PlanDoor d in doors) DoorBox(selRoom, d, why == null ? Ok : Bad, false);
            GizmoDraw(ViewCamera());
            if (!Input.GetMouseButtonUp(0)) return;
            EndDrag();
            if (why != null) { NotificationManager.DisplayWarningNotification(why); return; }
            if (Mathf.Abs(wall.X0 - selWall.X0) < .001f && Mathf.Abs(wall.Z0 - selWall.Z0) < .001f && Mathf.Abs(wall.X1 - selWall.X1) < .001f && Mathf.Abs(wall.Z1 - selWall.Z1) < .001f) return;
            Push();
            selWall.X0 = wall.X0; selWall.Z0 = wall.Z0; selWall.X1 = wall.X1; selWall.Z1 = wall.Z1;
            foreach (PlanDoor d in DoorsOf(selRoom, selWall))
            {
                PlanDoor now = doors.FirstOrDefault(n => n.Id == d.Id);
                if (now != null) { d.X = now.X; d.Z = now.Z; }
            }
            Changed();
        }

        // ---- Turn, swap, delete ----

        private static void Turn()
        {
            if (selThrough != null)
            {
                if (selThrough.Open) return;
                // The door to the wall's other face: its far side becomes the side it's on.
                Push();
                Vector3 far = selThrough.B;
                selThrough.X = far.x; selThrough.Y = far.y; selThrough.Z = far.z;
                selThrough.Facing = Mathf.Repeat(selThrough.Facing + 180, 360);
                Changed();
                return;
            }
            if (selRoom == null || selOriginalKey != null) return;
            if (selDoor != null)
            {
                if (selDoor.Open) return;
                Push();
                selDoor.Facing = Mathf.Repeat(selDoor.Facing + 180, 360);
                Changed();
                return;
            }
            if (selWall == null) return;
            // A quarter turn about its middle, its doors with it.
            Vector2 c = (selWall.A + selWall.B) / 2;
            Vector2 Rotate(Vector2 v) => c + new Vector2(-(v.y - c.y), v.x - c.x);
            PlanWall wall = selWall.Copy();
            Vector2 a = Rotate(selWall.A), b = Rotate(selWall.B);
            Vector2 min = FloorPlan.Min(selRoom), max = FloorPlan.Max(selRoom);
            // Longer than the room is across that way: as long as it can be.
            a = Vector2.Max(min, Vector2.Min(max, a)); b = Vector2.Max(min, Vector2.Min(max, b));
            wall.X0 = a.x; wall.Z0 = a.y; wall.X1 = b.x; wall.Z1 = b.y;
            var doors = DoorsOf(selRoom, selWall).Select(d => d.Copy()).ToList();
            foreach (PlanDoor d in doors)
            {
                Vector2 p = Rotate(new Vector2(d.X, d.Z));
                d.X = p.x; d.Z = p.y; d.Facing = Mathf.Repeat(d.Facing + 270, 360);
            }
            string why = WallProblem(selRoom, wall, doors);
            if (why != null) { NotificationManager.DisplayWarningNotification("It can't turn there: " + why); return; }
            Push();
            selWall.X0 = wall.X0; selWall.Z0 = wall.Z0; selWall.X1 = wall.X1; selWall.Z1 = wall.Z1;
            foreach (PlanDoor d in DoorsOf(selRoom, selWall))
            {
                PlanDoor now = doors.First(n => n.Id == d.Id);
                d.X = now.X; d.Z = now.Z; d.Facing = now.Facing;
            }
            Changed();
        }

        private static void Swap()
        {
            if (selRoom == null || selWall == null) { NotificationManager.DisplayWarningNotification("Select a wall or an arch first."); return; }
            if (!selWall.IsArch && DoorsOf(selRoom, selWall).Any()) { NotificationManager.DisplayWarningNotification("Take its doors out first: an arch has none."); return; }
            PlanWall swapped = selWall.Copy();
            swapped.Kind = selWall.IsArch ? null : FloorPlan.ArchKeep;
            string why = WallProblem(selRoom, swapped, new List<PlanDoor>());
            if (why != null) { NotificationManager.DisplayWarningNotification(why); return; }
            Push();
            selWall.Kind = swapped.Kind;
            Changed();
        }

        private static void Delete()
        {
            if (selThrough != null)
            {
                Push();
                FloorPlan.Edit(FloorPlan.HideoutKey).Doors.RemoveAll(d => d.Id == selThrough.Id);
                Deselect();
                Changed();
                return;
            }
            if (selSpan != null)
            {
                // A whole wall knocked through: as wide as the same wall goes (never through a pillar or corner).
                PlanDoor whole = SpanOpening(selSpan);
                if (whole.W < MinOpening) { NotificationManager.DisplayWarningNotification("There's no stretch of that wall to knock through: pillars or corners hold the hideout up there."); return; }
                string why = selSpan.Host != null ? DoorProblem(selSpan.Room, selSpan.Host, whole, null) : ThroughProblem(whole, null);
                if (why != null) { NotificationManager.DisplayWarningNotification(why); return; }
                Push();
                if (selSpan.Host != null) FloorPlan.Edit(selSpan.Room.Id).Doors.Add(whole);
                else FloorPlan.Edit(FloorPlan.HideoutKey).Doors.Add(whole);
                SpotInfo room = selSpan.Room;
                Deselect();
                if (whole.IsThrough) selThrough = whole; else { selRoom = room; selDoor = whole; }
                Changed();
                return;
            }
            if (selRoom == null) return;
            Extensions.OriginalDoor original = SelectedOriginal;
            if (original != null)
            {
                Push();
                RoomPlan plan = FloorPlan.Edit(original.Owner.Id);
                if (original.Removed) plan.Removed.Remove(original.Key);
                else plan.Removed.Add(original.Key);
                string room = selOriginalRoom, key = selOriginalKey;
                Changed();
                // Still selected, to put back at once if that was a mistake.
                selRoom = original.Owner; selOriginalRoom = room; selOriginalKey = key;
                return;
            }
            Push();
            if (selDoor != null)
                foreach (SpotInfo room in Extensions.BuiltSpots) FloorPlan.For(room.Id)?.Doors.RemoveAll(d => d.Id == selDoor.Id);
            else if (selWall != null)
            {
                RoomPlan plan = FloorPlan.Edit(selRoom.Id);
                plan.Walls.Remove(selWall);
                plan.Doors.RemoveAll(d => d.Host == "w:" + selWall.Id);
            }
            Deselect();
            Changed();
        }

        // ---- Rules ----

        // What's wrong with a wall or arch standing here (with these doors in it), or null.
        private static string WallProblem(SpotInfo room, PlanWall wall, List<PlanDoor> doors)
        {
            RoomPlan plan = FloorPlan.For(room.Id);
            Vector2 min = FloorPlan.Min(room), max = FloorPlan.Max(room);
            bool alongX = wall.AlongX;
            float line = alongX ? wall.Z0 : wall.X0;
            float t0 = alongX ? Mathf.Min(wall.X0, wall.X1) : Mathf.Min(wall.Z0, wall.Z1), t1 = alongX ? Mathf.Max(wall.X0, wall.X1) : Mathf.Max(wall.Z0, wall.Z1);
            float acrossLo = alongX ? min.y : min.x, acrossHi = alongX ? max.y : max.x;
            if (t1 - t0 < MinWall - .01f) return "Too short.";
            if (line - acrossLo < .5f || acrossHi - line < .5f) return "Too close to the room's own wall.";
            if (Lines(room, plan).Any(h => h.Id != "w:" + wall.Id && h.AlongX == alongX && Mathf.Abs(h.Line - line) < .6f && h.To > t0 + .1f && h.From < t1 - .1f))
                return "Too close to another wall.";
            var own = new HashSet<string>(doors.Select(d => d.Id));
            if (Entrances(room).Any(e => Distance(new Vector2(e.x, e.z), wall.A, wall.B) < .9f)) return "It would stand in a doorway.";
            if (AllDoors(room).Any(d => !own.Contains(d.Id) && d.Host != "w:" + wall.Id && Distance(new Vector2(d.X, d.Z), wall.A, wall.B) < .8f)) return "It would block a door.";
            float w = FloorPlan.DoorWidth;
            foreach (PlanDoor d in doors)
            {
                float t = alongX ? d.X : d.Z;
                if (t < t0 + w / 2 + .1f || t > t1 - w / 2 - .1f) return "Its door wouldn't fit: move the door first.";
            }
            return null;
        }

        private static string DoorProblem(SpotInfo room, FloorPlan.Host host, PlanDoor door, string self)
        {
            float w = door.W;
            if (host.To - host.From < w + .3f - .001f) return "That wall's too short for a door.";
            float t = host.Along(new Vector2(door.X, door.Z));
            if (FloorPlan.DoorsIn(room, host).Any(d => d.Id != self && d.Id != door.Id && Mathf.Abs(host.Along(new Vector2(d.X, d.Z)) - t) < (w + d.W) / 2 + .25f)) return "Too close to another door.";
            var rooms = new List<SpotInfo> { room };
            if (host.Other != null && Extensions.Find(host.Other)?.Spot is SpotInfo other) rooms.Add(other);
            foreach (SpotInfo r in rooms)
                foreach (FloorPlan.Host across in Lines(r, FloorPlan.For(r.Id)).Where(l => l.AlongX != host.AlongX && l.Id != host.Id))
                    if (Mathf.Abs(across.Line - t) < w / 2 + across.Thickness / 2 + .15f && host.Line >= across.From - .3f && host.Line <= across.To + .3f)
                        return "A wall meets it there.";
            var c = new Vector2(door.X, door.Z);
            var planned = AllDoors(room);
            if (Entrances(room).Any(e => (new Vector2(e.x, e.z) - c).magnitude < w + .3f && !planned.Any(d => Mathf.Abs(d.X - e.x) < .01f && Mathf.Abs(d.Z - e.z) < .01f)))
                return "There's a doorway there already.";
            return null;
        }

        // Where a wall along this way at `line` would meet a wall across it: the room's own ends, and your walls and arches.
        private static List<float> Stops(SpotInfo room, RoomPlan plan, bool alongX, float line, string self)
        {
            Vector2 min = FloorPlan.Min(room), max = FloorPlan.Max(room);
            var stops = new List<float> { alongX ? min.x : min.y, alongX ? max.x : max.y };
            foreach (FloorPlan.Host across in Lines(room, plan).Where(h => h.AlongX != alongX && h.Id != "w:" + self))
                if (line >= across.From - .05f && line <= across.To + .05f) stops.Add(across.Line);
            return stops;
        }

        private static float Catch(float t, List<float> stops, float reach)
        {
            float best = t, bestD = reach;
            foreach (float s in stops) if (Mathf.Abs(s - t) < bestD) { bestD = Mathf.Abs(s - t); best = s; }
            return best;
        }

        // Your walls and arches, and any of the room's own arches still standing.
        private static IEnumerable<FloorPlan.Host> Lines(SpotInfo room, RoomPlan plan)
        {
            if (plan != null)
                foreach (PlanWall w in plan.Walls) yield return FloorPlan.Segment("w:" + w.Id, w.A, w.B, w.Thickness);
            for (int i = 0; i < FloorPlan.ArchCount(room); i++)
                if ((plan?.Arch(i) ?? FloorPlan.ArchKeep) != FloorPlan.ArchNone)
                    yield return FloorPlan.Segment("a:" + i, FloorPlan.ArchFrom(room, i), FloorPlan.ArchTo(room, i), Room.PillarDepth);
        }

        private static IEnumerable<PlanDoor> DoorsOf(SpotInfo room, PlanWall wall) =>
            FloorPlan.DoorsOf(room.Id).Where(d => d.Host == "w:" + wall.Id);

        private static FloorPlan.Host HostOf(SpotInfo room, PlanDoor door) =>
            FloorPlan.Hosts(room, FloorPlan.For(room.Id), Extensions.BuiltSpots).FirstOrDefault(h => h.Id == door.Host);

        // This room's floor plan doors, and the other rooms' in the wall it shares with them.
        private static List<PlanDoor> AllDoors(SpotInfo room)
        {
            var list = new List<PlanDoor>(FloorPlan.DoorsOf(room.Id));
            foreach (SpotInfo other in Extensions.BuiltSpots.Where(s => s != room))
                list.AddRange(FloorPlan.DoorsOf(other.Id).Where(d => d.Other == room.Id));
            return list;
        }

        // ---- Shapes ----

        private static Bounds WallBounds(SpotInfo room, PlanWall wall, float grow)
        {
            float h = room.Room.Height, length = wall.AlongX ? Mathf.Abs(wall.X1 - wall.X0) : Mathf.Abs(wall.Z1 - wall.Z0), thick = wall.Thickness + grow * 2;
            var centre = new Vector3((wall.X0 + wall.X1) / 2, room.Room.Floor + h / 2, (wall.Z0 + wall.Z1) / 2);
            return new Bounds(centre, wall.AlongX ? new Vector3(length + grow * 2, h + grow * 2, thick) : new Vector3(thick, h + grow * 2, length + grow * 2));
        }

        private static Bounds DoorBounds(SpotInfo room, PlanDoor door)
        {
            float h = Mathf.Min(door.H, room.Room.Height - .1f), w = door.W, depth = Mathf.Max(door.Thickness, .2f) + .3f;
            bool alongX = Geometry.AlongX(door.Facing);
            return new Bounds(new Vector3(door.X, room.Room.Floor + h / 2, door.Z), alongX ? new Vector3(w, h, depth) : new Vector3(depth, h, w));
        }

        private static void WallBox(SpotInfo room, PlanWall wall, Color colour, float grow)
        {
            Bounds b = WallBounds(room, wall, grow);
            Boxes.Add(b.center, b.size + (grow == 0 ? new Vector3(.02f, .02f, .02f) : Vector3.zero), colour, false);
        }

        private static void DoorBox(SpotInfo room, PlanDoor door, Color colour, bool swing)
        {
            Bounds b = DoorBounds(room, door);
            Boxes.Add(b.center, b.size, colour, false);
            if (!swing) return;
            // A mark on the floor on the side it swings to.
            Vector3 way = Geometry.Forward(door.Facing) * (door.Thickness / 2 + .45f);
            Boxes.Add(new Vector3(door.X, room.Room.Floor + .04f, door.Z) + way, new Vector3(.3f, .06f, .3f), colour, false);
        }

        // ---- Helpers ----

        private static Camera ViewCamera() => HideoutScene.Camera;

        private static float Round(float v, float step) => Mathf.Round(v / step) * step;
        private static Vector2 Snap(Vector2 p, float step) => new Vector2(Round(p.x, step), Round(p.y, step));

        private static bool OnFloor(Ray ray, float floor, out Vector2 p)
        {
            p = default;
            if (!new Plane(Vector3.up, new Vector3(0, floor, 0)).Raycast(ray, out float distance)) return false;
            Vector3 hit = ray.GetPoint(distance);
            p = new Vector2(hit.x, hit.z);
            return true;
        }

        private static SpotInfo RoomAt(Ray ray, List<SpotInfo> rooms, out Vector2 p)
        {
            p = default;
            foreach (SpotInfo room in rooms)
            {
                if (!OnFloor(ray, room.Room.Floor, out Vector2 q)) continue;
                Vector2 min = FloorPlan.Min(room) - Vector2.one * .25f, max = FloorPlan.Max(room) + Vector2.one * .25f;
                if (q.x < min.x || q.y < min.y || q.x > max.x || q.y > max.y) continue;
                p = q;
                return room;
            }
            return null;
        }

        private static float Distance(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float t = ab.sqrMagnitude < 1e-6f ? 0 : Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
            return (a + ab * t - p).magnitude;
        }

        // How far along a line through `origin` the mouse is: the point on it nearest the mouse's ray.
        private static bool AlongAxis(Ray ray, Vector3 origin, Vector3 axis, out float along)
        {
            along = 0;
            Vector3 u = axis, v = ray.direction, w = origin - ray.origin;
            float b = Vector3.Dot(u, v), d = Vector3.Dot(u, w), e = Vector3.Dot(v, w);
            float denominator = 1 - b * b;
            if (Mathf.Abs(denominator) < 1e-4f) return false;
            along = (b * e - d) / denominator;
            return true;
        }

        private static bool Screen2(Camera camera, Vector3 world, out Vector2 screen)
        {
            Vector3 v = camera.WorldToViewportPoint(world);
            screen = new Vector2(v.x * Screen.width, v.y * Screen.height);
            return v.z > 0;
        }

        private static float SegmentGap(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float t = ab.sqrMagnitude < 1 ? 0 : Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
            return Vector2.Distance(p, a + ab * t);
        }

        private static bool OverPanel() => panel != null && RectTransformUtility.RectangleContainsScreenPoint(panel, Input.mousePosition, null);

        private static void Hint()
        {
            if (hint == null) return;
            string help = placing == Piece.Door ? "Drop the door on any wall, the hideout's too · it opens towards you · Right-click: cancel"
                        : placing == Piece.Opening ? "Drop the opening on any wall, the hideout's too · Right-click: cancel"
                        : placing != null ? "Drop it in a room · R: turn · Right-click: cancel"
                        : dragging != Handle.None ? "Let go to put it there · Right-click: cancel"
                        : "Drag a piece onto a room or wall · Drag a piece to move it · Click a wall, then Delete, to knock it through";
            string second = problem != null ? $"<color=#e0705a>{problem}</color>"
                          : status != null ? $"<color=#d9b26a>{status}</color>"
                          : "Ctrl: fine steps · Ctrl+Z: undo · Enter: done";
            hint.text = $"<b>FLOOR PLAN</b> · {help}\n{second}";
        }

        // ---- UI ----





        private static RectTransform Button(Transform parent, string text, Vector2 at, Vector2 size, Action click)
        {
            RectTransform rect = Ui.Rect(parent, text, new Vector2(.5f, 1), at, size);
            var image = rect.gameObject.AddComponent<Image>();
            image.color = Ui.ButtonColour;
            var button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            if (click != null) button.onClick.AddListener(() => click());
            Ui.Label(rect, text, 17);
            return rect;
        }

        private static void Heading(Transform parent, string text, float y)
        {
            RectTransform rect = Ui.Rect(parent, text, new Vector2(.5f, 1), new Vector2(0, y), new Vector2(180, 24));
            Ui.Label(rect, $"<color=#a8a69a>{text}</color>", 15);
        }

        // The floor plan button: a copy of the overview's customization button (its look, tooltip and sounds) with the
        // floor plan picture, at the top right, shown while the overview's own buttons are and there's a built room to lay out.
        private static void Entry(bool shown)
        {
            if (button != null)
            {
                bool show = shown && overlay != null && overlay._customizationButton != null && overlay._customizationButton.gameObject.activeSelf;
                if (button.gameObject.activeSelf != show) button.gameObject.SetActive(show);
                return;
            }
            if (!shown || Time.unscaledTime < nextButtonLook) return;
            nextButtonLook = Time.unscaledTime + 1;
            if (overlay == null) overlay = UnityEngine.Object.FindObjectOfType<HideoutScreenOverlay>();
            ComplementaryButton custom = overlay != null ? overlay._customizationButton : null;
            if (custom == null || !custom.gameObject.activeInHierarchy) return;
            try
            {
                // The overview's screen outlives a hideout visit: the button from the last one is still there.
                Transform there = overlay.transform.Find(ButtonName);
                GameObject go = there != null ? there.gameObject : UnityEngine.Object.Instantiate(custom.gameObject, overlay.transform);
                go.name = ButtonName;
                var rect = (RectTransform)go.transform;
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(1, 1);
                rect.anchoredPosition = new Vector2(-36, -96);
                button = go.GetComponent<ComplementaryButton>();
                Sprite icon = Ui.Picture("floorplan_icon.png", custom._defaultIcon);
                if (icon != null)
                {
                    button._defaultIcon = icon; button._selectedIcon = icon;
                    if (button._icon != null) button._icon.sprite = icon;
                }
                button.Show(_ => { if (editing) Done(); else if (roomsSeen.Count > 0) Open(); });
                button.SetTooltipMessages(() => "Floor plan: walls, doors and arches", () => "Floor plan: walls, doors and arches");
                button.SetSelectedStatus(editing);
                go.SetActive(shown && custom.gameObject.activeSelf);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("The floor plan button couldn't be put in (F7 still opens it): " + e.Message);
                button = null;
                nextButtonLook = Time.unscaledTime + 30;
            }
        }


        // A see-through screen over the game (so clicks don't select its areas), the hint along the top, and the panel on the left.
        private static void MakeUi()
        {
            ui = Ui.Overlay("Hideout extensions floor plan", 31);
            hint = Ui.Hint(ui.transform);

            panel = Ui.Rect(ui.transform, "Panel", new Vector2(0, .5f), new Vector2(130, 326), new Vector2(200, 652));
            var back = panel.gameObject.AddComponent<Image>();
            back.color = Ui.Panel;
            float y = -14;
            Heading(panel, "FLOOR PLAN", y); y -= 36;
            Heading(panel, "Drag onto a room or wall", y); y -= 28;
            pieceButtons[Piece.Wall] = Button(panel, "WALL", new Vector2(0, y), new Vector2(170, 44), null); y -= 52;
            pieceButtons[Piece.Door] = Button(panel, "DOOR", new Vector2(0, y), new Vector2(170, 44), null); y -= 52;
            pieceButtons[Piece.Arch] = Button(panel, "ARCH", new Vector2(0, y), new Vector2(170, 44), null); y -= 52;
            pieceButtons[Piece.Opening] = Button(panel, "OPENING", new Vector2(0, y), new Vector2(170, 44), null); y -= 62;
            Heading(panel, "Selected", y); y -= 28;
            Button(panel, "TURN  (R)", new Vector2(0, y), new Vector2(170, 40), Turn); y -= 48;
            Button(panel, "WALL / ARCH", new Vector2(0, y), new Vector2(170, 40), Swap); y -= 48;
            Button(panel, "DELETE  (Del)", new Vector2(0, y), new Vector2(170, 40), Delete); y -= 62;
            Button(panel, "UNDO", new Vector2(0, y), new Vector2(170, 40), Undo); y -= 48;
            Button(panel, "CANCEL", new Vector2(-44, y), new Vector2(82, 40), Cancel);
            Button(panel, "DONE", new Vector2(44, y), new Vector2(82, 40), Done);
            Hint();
        }

        /// <summary>See-through boxes in the hideout: what you're about to do, the selection, and the gizmo (drawn over everything).</summary>
        private static class Boxes
        {
            private static readonly List<MeshRenderer> pool = new List<MeshRenderer>();
            private static int used;
            private static Material inScene, onTop;
            private static Mesh cube;
            private static MaterialPropertyBlock block;

            public static void Begin() => used = 0;

            public static void Add(Vector3 centre, Vector3 size, Color colour, bool top)
            {
                if (!Ready()) return;
                if (used == pool.Count || pool[used] == null)
                {
                    var go = new GameObject("Hideout extensions floor plan mark");
                    go.AddComponent<MeshFilter>().sharedMesh = cube;
                    var r = go.AddComponent<MeshRenderer>();
                    r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    r.receiveShadows = false;
                    if (used == pool.Count) pool.Add(r); else pool[used] = r;
                }
                MeshRenderer box = pool[used++];
                box.sharedMaterial = top ? onTop : inScene;
                box.gameObject.SetActive(true);
                box.transform.position = centre;
                box.transform.localScale = size;
                block.SetColor("_Color", colour);
                box.SetPropertyBlock(block);
            }

            public static void End()
            {
                for (int i = used; i < pool.Count; i++) if (pool[i] != null) pool[i].gameObject.SetActive(false);
            }

            public static void Clear()
            {
                foreach (MeshRenderer r in pool) if (r != null) UnityEngine.Object.Destroy(r.gameObject);
                pool.Clear(); used = 0;
            }

            private static Material Make(Shader shader, UnityEngine.Rendering.CompareFunction test, int queue)
            {
                var material = new Material(shader) { renderQueue = queue };
                material.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                material.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                material.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
                material.SetInt("_ZWrite", 0);
                material.SetInt("_ZTest", (int)test);
                return material;
            }

            private static bool Ready()
            {
                if (inScene != null && onTop != null && cube != null) return true;
                Shader shader = Shader.Find("Hidden/Internal-Colored");
                if (shader == null) return false;
                inScene = Make(shader, UnityEngine.Rendering.CompareFunction.LessEqual, 3100);
                onTop = Make(shader, UnityEngine.Rendering.CompareFunction.Always, 5000);
                block = new MaterialPropertyBlock();
                cube = new Mesh { name = "Floor plan mark" };
                var v = new List<Vector3>();
                var tris = new List<int>();
                // Six faces of a unit cube, four corners each.
                foreach (Vector3 n in new[] { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back })
                {
                    Vector3 u = n.y != 0 ? Vector3.right : Vector3.up, w = Vector3.Cross(n, u);
                    int start = v.Count;
                    v.Add((n - u - w) / 2); v.Add((n + u - w) / 2); v.Add((n + u + w) / 2); v.Add((n - u + w) / 2);
                    tris.AddRange(new[] { start, start + 1, start + 2, start, start + 2, start + 3 });
                }
                cube.SetVertices(v.ToArray());
                cube.SetTriangles(tris.ToArray(), 0);
                cube.SetColors(Enumerable.Repeat(Color.white, v.Count).ToArray());
                cube.RecalculateNormals();
                cube.RecalculateBounds();
                return true;
            }
        }
    }
}
