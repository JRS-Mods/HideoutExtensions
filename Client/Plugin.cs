using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using SPTushonka.Reflection.Il2Cpp;
using UnityEngine;

namespace HideoutExtensions
{
    /// <summary>
    /// Hideout Extensions: rooms you build onto the hideout. Each spot (from the server mod) gets a prompt on its wall;
    /// building it takes its materials like a hideout upgrade, then a metal door appears there and leads into a new room.
    /// It also makes the hideout itself lighter to draw (<see cref="Performance"/>).
    /// </summary>
    [BepInPlugin(Id, "JRS-HideoutExtensions", Version)]
    public sealed class Plugin : BasePlugin
    {
        public const string Id = "jrs.hideoutextensions";
        public const string Version = "2.0.0";
        internal static new ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static string Folder;

        public override void Load()
        {
            Log = base.Log;
            Folder = System.IO.Path.GetDirectoryName(typeof(Plugin).Assembly.Location);
            Il2CppInjection.RegisterAll(typeof(Plugin).Assembly, Log);
            Enabled = Config.Bind("General", "Enabled", true,
                "Put room extensions in the hideout. Off: the hideout is left exactly as the game has it (built rooms stay built and come back when it's on).");
            Performance.Bind(Config);
            AreaMover.Bind(Config);
            OverviewZoom.Bind(Config);
            FloorPlanEditor.Bind(Config);
            try { Interaction.Patch(); Runner.Ready = true; }
            catch (Exception e) { Log.LogError("The interaction prompt couldn't be set up, so room extensions are off this session: " + e); }
            try { Extensions.PatchStyle(); }
            catch (Exception e) { Log.LogWarning("The hideout's customization can't be followed as it happens, so it's looked at every second instead: " + e.Message); }
            try { OverviewZoom.Patch(); }
            catch (Exception e) { Log.LogError("The overview's zoom couldn't be extended: " + e); }
            try { HideoutScene.Patch(); }
            catch (Exception e) { Log.LogWarning("The hideout's screen can't be hooked, so it's looked for every couple of seconds instead: " + e.Message); }
            try { Lighting.Patch(); }
            catch (Exception e) { Log.LogError("The light switch couldn't be followed, so the rooms' lamps stay as they are: " + e); }
            AddComponent<Runner>();
            Log.LogInfo($"Hideout Extensions {Version} loaded.");
        }
    }

    /// <summary>The plugin's frames: a BepInEx 6 plugin isn't a component itself.</summary>
    internal sealed class Runner : MonoBehaviour
    {
        internal static bool Ready;

        public Runner(IntPtr pointer) : base(pointer) { }

        private void Update()
        {
            if (Ready) Extensions.Tick(Plugin.Enabled.Value);
            Performance.Tick();
            AreaMover.Tick();
            OverviewZoom.Tick();
            FloorPlanEditor.Tick();
        }

        // Quitting the game with floor plan mode open keeps the plan (if every room can still be reached), as leaving the hideout does.
        private void OnApplicationQuit()
        {
            try { FloorPlanEditor.Close(); }
            catch (Exception e) { Plugin.Log.LogWarning("Saving the floor plan on quit: " + e.Message); }
        }
    }
}
