using System;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using EFT;
using EFT.Hideout;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace HideoutExtensions
{
    /// <summary>
    /// The hideout's STYLE object (the root of its walls, floors and ceilings), which everything in the mod waits for,
    /// looked up for all of it in one place. The game keeps its hideout object for the whole session once it has one, so
    /// that alone doesn't mean you're in the hideout: in a raid (a game world that isn't the hideout's) nothing is looked
    /// up at all, and otherwise the scene is searched at most every couple of seconds, and the answer kept until the
    /// hideout unloads.
    /// </summary>
    internal static class HideoutScene
    {
        private static GameObject style;
        private static float next;

        // The hideout's own world, not a raid's. Since 1.3.5 it's no HideoutGameWorld: it's known by its location.
        internal static bool IsHideout(GameWorld world) => world != null && world.LocationId == "hideout";

        internal static bool InRaid => Singleton<GameWorld>.Instantiated && !IsHideout(Singleton<GameWorld>.Instance);

        internal static GameObject Style
        {
            get
            {
                if (style != null) return style;
                if (Time.unscaledTime < next) return null;
                next = Time.unscaledTime + 2;
                if (InRaid || !Singleton<HideoutRepresentation>.Instantiated) return null;
                return style = GameObject.Find("STYLE");
            }
        }

        /// <summary>The camera the game shows the hideout with (its overview's, or your eyes'), or null.</summary>
        internal static Camera Camera
        {
            get
            {
                Camera camera = null;
                try { camera = EFT.CameraControl.CameraManager.Instance.Camera; } catch (System.Exception) { }
                // Compared the engine's way: a camera that's been destroyed is null too.
                return camera != null ? camera : Camera.main;
            }
        }

        /// <summary>The playing profile's id, or null before there is one.</summary>
        internal static string ProfileId()
        {
            try { return TarkovApplication.Exist(out TarkovApplication app) ? app.Session?.Profile?.Id : null; }
            catch (System.Exception) { return null; }
        }

        /// <summary>One of the mod's files for the playing profile, in BepInEx/config: jrs.hideoutextensions.&lt;what&gt;.&lt;profile id&gt;.json.</summary>
        internal static string ProfileFile(string what, string profileId) =>
            System.IO.Path.Combine(BepInEx.Paths.ConfigPath, $"jrs.hideoutextensions.{what}.{profileId}.json");

        // The hideout's screen and its player's owner, handed over by the game when it shows the hideout (the hook below).
        // Searching every loaded object for them every second or two, until you first went into the hideout, was a
        // stutter in the main menu; before the screen has been shown there's nothing to find anyway.
        private static HideoutScreenRear screen;
        private static HideoutPlayerOwner owner;
        private static bool hooked;
        private static float nextScreen;

        internal static void Patch()
        {
            new ShowPatch().Enable();
            hooked = true;
        }

        private sealed class ShowPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.GetDeclaredMethods(typeof(HideoutScreenRear))
                .Find(m => m.Name == nameof(HideoutScreenRear.Show) && m.GetParameters().Length >= 2 && m.GetParameters()[1].ParameterType == typeof(HideoutPlayerOwner));

            [PatchPrefix]
            private static void Prefix(HideoutScreenRear __instance, HideoutPlayerOwner playerOwner)
            {
                screen = __instance;
                if (playerOwner != null) owner = playerOwner;
            }
        }

        /// <summary>The hideout's screen, once the game has shown it (kept, switched off or not), or null.</summary>
        internal static HideoutScreenRear Screen
        {
            get
            {
                // Without the hook (the game changed): the old slow look.
                if (screen == null && !hooked && !InRaid && Time.unscaledTime >= nextScreen) { nextScreen = Time.unscaledTime + 2; screen = UnityEngine.Object.FindAnyObjectByType(Il2CppType.Of<HideoutScreenRear>(), FindObjectsInactive.Include)?.TryCast<HideoutScreenRear>(); }
                return screen;
            }
        }

        /// <summary>The hideout player's owner (overview or first person), once the hideout's been shown, or null.</summary>
        internal static HideoutPlayerOwner Owner
        {
            get
            {
                if (owner == null && !hooked && !InRaid && Time.unscaledTime >= nextScreen) { nextScreen = Time.unscaledTime + 2; owner = UnityEngine.Object.FindAnyObjectByType<HideoutPlayerOwner>(); }
                return owner;
            }
        }

        /// <summary>The hideout's player (you, walking about), or null.</summary>
        internal static HideoutPlayer Player
        {
            get
            {
                HideoutPlayerOwner o = Owner;
                if (o == null) return null;
                try { return o.HideoutPlayer; } catch (System.Exception) { return null; }
            }
        }

        /// <summary>The hideout is on screen: its overview, or walking round it.</summary>
        internal static bool Shown
        {
            get
            {
                if (InRaid) return false;
                var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
                if (IsHideout(world) && world.MainPlayer != null && world.MainPlayer.gameObject.activeInHierarchy) return true;
                HideoutScreenRear shown = Screen;
                return shown != null && shown.isActiveAndEnabled;
            }
        }
    }
}
