# Changelog

## Unreleased

Requires SPT 5.0.x: this version doesn't load on SPT 4.1.x. Install both the client and server parts.

### Changed

- Ported to SPT 5.0 (IL2CPP, BepInEx 6, .NET 10). The room, floor plan, area layout and settings files are in the same format as before.
- For other mods: the names and signatures in `HideoutExtensionsApi` are the same, but a client mod that uses them has to be rebuilt for SPT 5.0.

## 2.0.0

Needs SPT 4.1.x. Install over 1.5.0 (client and server) and restart the SPT server; your rooms, floor plans and moved areas carry over.

### Fixed

- **Building a room or an area could take whole stacks of its materials.** With a mod that stacks building materials (bolts, wires, nails and so on), a cost of 3 took the whole stack of 25 or 30 from your stash. Only what it costs is taken now, from rooms and from every area's builds and upgrades (the game's, and other mods' such as Hideout Last Stand's). The game itself only ever took part of a stack of money.
- **Rooms stayed dark after changing the hideout's lights to tubes.** A room's lamps copied while the hideout's tubes were off never switched on. They come on with the rest now.
- **Tube lamps in rooms floated at chest height.** Fine at first, then hanging in mid-air: the lamp was fitted to the ceiling by its lights' shapes, which reach well above the tube while it's lit. It's fitted by the lamp itself now.

## 1.5.0

Needs SPT 4.1.x (made on 4.1.6). Install over 1.4.0 (client and server) and restart the SPT server; your rooms, floor plans and moved areas carry over.

### Added

- **For a hideout shared between players** (Tushonka: Hideout Last Stand 1.0.0's Shared Hideout uses all of this): when the area layout or a floor plan is written by something else while the hideout's up, it's read again within a fifth of a second and the areas and rooms go where it has them, without loading the hideout again. Nothing's saved back.
- **New for other mods** in `HideoutExtensionsApi`: `BeforeMove` (hold a move until it's this player's turn), `CanPutDown` (a reason an area can't go somewhere), `Moving`, `Carrying` and `ShowMove` (show another player's move as it happens), `PlacedAt`, `StandsAt` (the floor point an area stands on, even before it's been put there), `Rehome` (an area put somewhere new is at home there), `LayoutWritten` and the `AreasMoved` event.

### Changed

- **Room doors swing into their rooms**, as the hideout's own doors do (the Emergency Wall's opens into the gym): a room's door sits in the room's face of the wall, and the door between two rooms opens into the newer one.
- **The South wing and the West hall no longer need the Emergency Wall at level 6.** They don't go near the gym. The annex corridor and the East hall still do.

### Fixed

- A layout or floor plan read again after the hideout was gone (a raid, or loaded once more) is always read fresh on the next visit, even for the same profile.

## 1.4.0

Needs SPT 4.1.x (made on 4.1.6). Install over 1.3.0 (client and server) and restart the SPT server; your rooms and the places you moved areas to carry over.


### Added

- **Floor plan mode: lay out your built rooms yourself.** Open it from the new button at the top right of the overview (or F7, setting *Floor plan > Open key*):
  - Drag a **wall**, **door**, **arch** or **opening** from the panel onto a room. Walls snap to the grid and run floor to ceiling, and a wall you drag moves with the mouse.
  - Drag a piece to move it, or click it for its handles: arrows move it, the end handles stretch it (an opening too). R turns it (or flips which way a door swings), Delete takes it out, and a wall can be swapped for an arch and back.
  - The arches between rooms are pieces too: fill one with a wall, put a door in it, or take it out to make two rooms one big room.
  - **Doors and openings go in any wall, the hideout's own included.** Put a door from a room into the middle of the shooting range, or between two of the hideout's own rooms. The wall is cut for real, and anything standing in the doorway is moved out of the way. Your rooms' own doors can be taken out as well.
  - **Knock walls through.** Click any wall and press Delete: the wall between two rooms opens up, and the hideout's walls open as far as they can without touching the structure. Pillars, corners and the rock behind the bunker's outer walls stay.
  - Ctrl for fine steps, Ctrl+Z to undo, Enter when you're done. It's free and builds instantly.
  - **Every room has to stay reachable.** If a change would shut a room off from the rest of the hideout, it says so and won't save it until there's a way in again.
  - **Your floor plan goes into Tushonka: Hideout Last Stand too**: your walls, doors and openings, and the doorways you've cut through the hideout's walls. In co-op everyone gets the host's.
  - Your plan is kept per profile (`BepInEx/config/jrs.hideoutextensions.plan.<profile id>.json`), and the navmesh follows it, so anything that walks your rooms (the K9 Companion dog, say) finds its way round your walls and through your doors.

### Fixed

- **The rooms' lights shone from chest height, not the ceiling.** The lamps are copies of the shooting range's, whose light sits more than a metre under the fitting to reach down from the range's high ceiling. Under a room's 3 m ceiling that put the light at chest height. Each lamp's light now sits just under its fitting.
- **Stutters in the main menu before you'd been into the hideout.** Until the hideout had been on screen once, the mod searched every object the game had loaded for the hideout's screen and its icons, every second or two. The game now hands the screen over when it shows the hideout, and nothing is searched before then.
- **Memory leaked every time the rooms were laid out again** (every floor plan change, every build), and two pictures leaked on every hideout load.
- **Switching profiles could leave the last profile's lamps hanging** where its moved areas had stood.
- A room that failed to set up no longer leaves its doorway changes behind in the hideout.
- **Moved areas went back to the game's spot after a restart.** Where you'd put them was saved, but it was only put back for a few seconds after the hideout loaded. The game loads the hideout behind the main menu, long before you go in, so the moment had passed. Moved areas are now put back whenever they're ready, and an area waiting on a room that isn't built yet moves in once you build it.
- **Things standing in a doorway are no longer sliced in half.** Only the hideout's structure (walls, the overview's roof, room shells) is cut for a doorway now. A crate, tyre or barrel standing right in the opening is hidden whole, and one that only touches its edge is left alone.
- **Saving can't leave a broken file.** The area layout and floor plans are written to a temporary file first and then swapped in, so quitting mid-save can't wipe them. A file that can't be read is kept as `.bad` instead of being saved over.
- **Quitting the game with floor plan mode open keeps your changes** (as long as every room can still be reached), the same as leaving the hideout does.
- Switching profiles puts the last profile's moved areas back before the new profile's layout is loaded.
- Right-clicking to cancel in floor plan mode no longer picks up the area whose icon happens to be under the mouse.
- **For modders:** an `opening` (or a `link`) in a spot file now really takes `width`, `height` and `"open": true`. The server dropped them before, so only rooms added with `AddRaidRoom` had them.

## 1.3.0

Needs SPT 4.1.x (made on 4.1.6). Install over 1.2.0; your rooms and the places you moved areas to carry over. Nothing changed on the server.

### Added

- **Your rooms and layout in Tushonka: Hideout Last Stand.** The siege loads the hideout as a raid map, and now it has your built rooms (doorways cut, doors in, lamps lit) and your areas where you moved them. In co-op everyone gets the host's.
- **For modders:** `HideoutExtensionsApi.RaidCopySnapshot()` and `BuildRaidCopy(snapshot)` put a player's rooms and layout into any raid that loads the hideout's scene, and `AddRaidRoom(spotJson)` adds a room of your own to that copy. See "The hideout as a raid map" in the README.
- **Openings** (a room reached from another) can be a bare doorway with no door (`"open": true`) and any size (`width`, `height`).

### Fixed

- **One doorway that can't be cut no longer makes every room's doors teleport.** Each room's doorway through the hideout's walls is cut on its own: if one can't be (something in the way the cut can't open), only that room's doors teleport, and the rest are real doorways.
- **Things you've placed with Hideout Interiors don't stop a doorway being cut.** It's cut anyway, and the log names what's standing in it so you know what to move.
- **Right-clicking in an area's panel picked up the area behind it to move.** Right-click examines a requirement's item, and an area icon underneath the panel was picked up at the same time. Only an icon that's on top is picked up now.
- A room's old walls and doors are gone the moment it's rebuilt, not at the end of the frame: anything checking the room straight after a doorway was added (as the siege does when it walks the floor) found the old wall still across it.

## 1.2.0

Needs SPT 4.1.x (made on 4.1.6). Install over 1.1.0 and restart the SPT server; your rooms and the places you moved areas to carry over. Works alongside Fika 2.4 (the hideout is your own; nothing about it is shared in co-op).

![Every room built, seen from the overview zoomed all the way out: the range extension on the left, the annex, the halls and the south wing](https://raw.githubusercontent.com/JRS-Mods/HideoutExtensions/main/images/full-hideout.jpg)

### Added

- **Five new parts of the hideout to build**, each on its own:
  - **Annex far room**: the annex's fourth room, through a door in the north room's back wall.
  - **East hall** (12.5 x 12.5 m): knocks out the east walls of the gym and the mannequin room, leaving two wide openings.
  - **South wing** (18 x 16 m): a door in the long room's end wall, between the air filter and the heating.
  - **West hall** (10.5 x 37 m): a door beside the stash where the tall safe stood; one long room behind the main hall and down the side of the range.
  - **Range extension** (9 x 40 m): breaks out the range's end wall and carries the range on to about 89 m, with distance marks every 10 m and a row of poppers and paper targets at each. It's there from the start: nothing to build.
- **TARGET DISTANCE sign** on the range's firing line: look at it and pick a distance from your interact prompt; only that row stands. Targets take bullet holes, drop when hit and come back up after a few seconds.
- **Zoom out further on the overview.** Once the game's own zoom is all the way out, scrolling out backs the camera away (up to 80 m by default, setting *Overview camera > Extra zoom out (m)*), so the whole hideout fits on screen. The fog thins to match, and goes back when you zoom in.
- **Rooms are lit evenly**: lamps in rows across the whole room (and in front of each target row on the range), following the hideout's light switch.
- **The rooms' walls stop bullets.**
- For modders, new spot fields: `built` (a room that's there from the start), `links`, `props` (copies of the hideout's things, live targets too), door `width`, `height` and `open`. See *For modders* in the README.

### Also out now

- **Hideout Interiors**, a separate mod for moving the hideout's single things (a box, a shelf, a lamp), giving them to other areas, hiding them and decorating with copies. It works with or without Hideout Extensions; things you give to an area move with it when you move the area here.

### Changed

- **Shorter builds:** the annex corridor 1 h, south room 45 min, north room 1 h (they were 4, 3 and 5 hours); the new rooms 1 to 2.5 h.

### Fixed

- **A moved area stays under the mouse.** Picked up from its icon, an area could sit far from the cursor when the game draws the 3D view at a lower resolution than the window.
- **Room icons on the overview** sit where they belong at any render scale.
- **Doors through the hideout's walls stay open after a restart.** The game puts its customized walls in after the rooms are laid out, so a doorway could stand solid until something was built; it's cut again when the walls change.
- **The west hall's door opens from any angle.** The stash's OPEN STASH prompt zone stood over it; areas' prompt zones are now cut round every door.
- **Less freezing while rooms are built.** Starting or finishing a build rebuilt every room's walls and lamps and the rooms' navmesh in one go; now only the rooms whose doorways changed are rebuilt, and the navmesh is built in the background and only when the rooms change.
- **No small hitch every couple of seconds** from checking the hideout's walls and customization: it's checked when the game actually changes them.
- The overview's camera reaches the far rooms, and the areas they open off stay drawn from inside them.

## 1.1.0

Needs SPT 4.1.x. Install over 1.0.0; your rooms and the places you moved areas to carry over.

### Fixed

- **Stutter every 2 seconds in the menus** (stash, traders and the rest), reported with 1.0.0. The hideout stays loaded behind the menus, and two jobs kept searching it:
  - The lamps hung where a moved area used to stand: the check for whether every moved area had its lamps never came out as done, and it searched the whole hideout scene again every 2 seconds while some areas weren't set up (as they aren't in the menus). It now looks the areas up once a visit, stops once every moved area is lit, and otherwise checks less and less often.
  - Setting up the rooms: the search through the hideout for what rooms are made of now happens once per hideout. If something else removes the rooms while the hideout is still loaded, they're set up again when you next open the hideout instead of every 2 seconds (the log says so once), and a setup that keeps failing is tried less and less often.

If you still see a regular stutter in the menus with 1.1.0, please report it with your `BepInEx/LogOutput.log`.

## 1.0.0

First release.
