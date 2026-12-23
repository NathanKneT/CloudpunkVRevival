#if DEV
using System;
using System.Globalization;
using Cinemachine;
using Minigame.Invaders;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CloudpunkVR.VR
{
    /// <summary>Dev command `arcade`.</summary>
    internal static partial class ArcadeView
    {
        private const int Apartment = 11; // build index

        private static string traceTag;
        private static float traceStart, traceEnd, nextTrace, walked;
        private static int cutsAtTrace;
        private static Vector3 lastAnchor;
        private static Picture traced;

        /// <summary>
        /// arcade [info] | stand [side] | play | quit | trace s, each with an optional [label] for its log lines, then
        /// go | fix on|off | aside cm [cm]. go: the apartment, as through its door; stand: Rania 1 m in front of the console, facing it
        /// (side: 80 degrees off), the console turned on if the save hasn't bought it; play: what using the console does,
        /// then `press Action1` starts from its title menu; quit: from any point of the game, its title menu ready for the
        /// next one; fix off: as in 0.4.1; aside: the head right and forward of its tracking, as after a step in the room
        /// (alone resets); trace: how the view moves against the picture.
        /// </summary>
        public static string Dev(string[] a)
        {
            string cmd = a.Length > 1 ? a[1].ToLowerInvariant() : "info";
            string arg = a.Length > 2 ? a[2] : null;
            if (cmd == "fix")
            {
                Off = arg == "off";
                return "the console's view " + (Off ? "off for the run (as in 0.4.1)" : "on");
            }
            if (cmd == "aside")
            {
                float right = Cm(arg), forward = Cm(a.Length > 3 ? a[3] : null);
                VRSession.TestOffset = arg != null ? new Vector3(right, 0f, forward) : (Vector3?)null;
                return $"the head is {right:0.00} m right and {forward:0.00} m forward of its tracking";
            }
            var p = Player.Instance;
            if (p == null) return cmd + " refused: no Rania";
            if (cmd == "go")
            {
                if (InApartment()) return "go refused: already in the apartment";
                if (CameraDriver.Mode != ViewMode.OnFoot || SceneLoader.IsLoading()) return $"go refused: not on foot (view {CameraDriver.Mode}, loading {SceneLoader.IsLoading()})";
                p.ChangeScene(Apartment);
                return "on the way to the apartment";
            }
            var item = Loaded<MinigameInteractableItem>();
            if (item == null) return cmd + " refused: no console in the loaded scenes";
            bool running = MinigameInteractableItem.MinigameActive;
            string label = a.Length > (arg == "side" || cmd == "trace" ? 3 : 2) ? a[a.Length - 1] : "-";
            switch (cmd)
            {
                case "stand":
                    if (running) return "stand refused: a game runs";
                    if (CameraDriver.Mode != ViewMode.OnFoot) return "stand refused: not on foot";
                    if (!Find(item, out var picture, out string why)) return "stand refused: " + why;
                    string bought = TurnOn(item);
                    Vector3 console = item.transform.position;
                    string moved = DevCommands.WalkUpTo(p, console - picture.Look, console);
                    if (arg == "side") CameraDriver.Turn(80f);
                    return $"stand {label}: {moved} In front of the console{(arg == "side" ? ", then turned 80 degrees to the right" : "")}{bought}.";
                case "play":
                    if (running || item.interactionActive) return "play refused: a game runs";
                    if (!item.isActiveAndEnabled) return "play refused: the console is off (`arcade stand` turns it on)";
                    item.OnInteracted();
                    return $"play {label}: console used, game running {MinigameInteractableItem.MinigameActive}";
                case "quit":
                    if (!running) return "quit refused: no game runs";
                    var menu = Loaded<InvadersMainMenu>();
                    if (menu == null) return "quit refused: no mini-game menu";
                    var spawner = Loaded<InvadersEnemySpawner>();
                    bool playing = spawner != null && spawner.gameObject.activeInHierarchy;
                    if (playing) spawner.OnGameOver(); // the end of a lost game: back to its title menu
                    menu.QuitGame();
                    return $"quit {label}: from {(playing ? "a running game" : "the title menu")}, game running {MinigameInteractableItem.MinigameActive}";
                case "trace":
                    float s = arg != null && float.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : 5f;
                    if (!Find(item, out traced, out string missing)) return "trace refused: " + missing;
                    traceTag = label;
                    traceStart = nextTrace = Time.unscaledTime;
                    traceEnd = traceStart + s;
                    cutsAtTrace = CameraDriver.VisibleCuts;
                    lastAnchor = CameraDriver.AnchorPosition;
                    walked = 0f;
                    return $"trace {label}: for {s:0.0} s";
                default:
                    return Info(item, label);
            }
        }

        private static float Cm(string s) => s != null && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v / 100f : 0f;

        /// <summary>Each frame, once the view is placed.</summary>
        public static void Watch()
        {
            if (traceTag == null) return;
            try { Trace(); }
            catch (Exception e) { traceTag = null; Plugin.L.LogWarning("arcade trace stopped: " + e.Message); }
        }

        private static void Trace()
        {
            float now = Time.unscaledTime;
            Vector3 anchor = CameraDriver.AnchorPosition;
            if (!CameraDriver.CutThisFrame) walked += (anchor - lastAnchor).magnitude;
            lastAnchor = anchor;
            int cuts = CameraDriver.VisibleCuts - cutsAtTrace;
            if (now >= nextTrace)
            {
                nextTrace = now + 0.25f;
                Vector3 to = traced.Centre - CameraDriver.HeadWorldPosition;
                Plugin.L.LogInfo($"arcade trace {traceTag}: {now - traceStart:0.00} s, anchor {anchor} heading {CameraDriver.Yaw(CameraDriver.AnchorRotation):0}, eye {to.magnitude:0.00} m from the picture, " +
                                 $"looking {Vector3.Angle(CameraDriver.HeadWorldRotation * Vector3.forward, to):0} deg off its centre, {cuts} blink(s)");
            }
            if (now < traceEnd) return;
            Plugin.L.LogInfo($"arcade trace {traceTag} done: the anchor walked {walked:0.00} m without a blink, {cuts} blink(s)");
            traceTag = null;
        }

        private static string Info(MinigameInteractableItem item, string label)
        {
            var g = Global.Instance;
            var brain = g != null ? g.cameraBrain : null;
            var live = brain != null ? brain.ActiveVirtualCamera : null;
            var vcam = live != null ? live.TryCast<CinemachineVirtualCameraBase>() : null;
            var menu = Loaded<InvadersMainMenu>();
            var spawner = Loaded<InvadersEnemySpawner>();
            string part = menu != null && menu.gameObject.activeInHierarchy ? "title menu" :
                          spawner != null && spawner.gameObject.activeInHierarchy ? $"playing (wave {spawner.curWaveIndex}, live {spawner.waveIsLive}, {spawner.spawnHolder.childCount} spawned)" : "nothing on";
            string pic;
            if (Find(item, out var found, out string why))
            {
                var m = found.Renderer.sharedMaterial;
                var tex = m != null ? m.mainTexture : null;
                pic = $"picture '{found.Renderer.name}' {found.Size.x:0.00} x {found.Size.y:0.00} m at {found.Centre}, texture {(tex != null ? $"{tex.name} {tex.width}x{tex.height}" : "none")} (the game's {found.ShowsGame})";
            }
            else pic = why;
            return $"info {label}: console {(item.isActiveAndEnabled ? "on" : "off")}, game running {MinigameInteractableItem.MinigameActive}, {part}; {pic}; " +
                   $"game's camera {(vcam != null ? "'" + vcam.name + "'" : "none")}, blending {brain != null && brain.IsBlending}; view {(Off ? "off" : stage.ToString())}";
        }

        /// <summary>The console and its parents up to the upgrade's own object, off until bought.</summary>
        private static string TurnOn(MinigameInteractableItem item)
        {
            string on = "";
            for (var t = item.transform; t != null; t = t.parent)
            {
                if (!t.gameObject.activeSelf) { t.gameObject.SetActive(true); on += (on.Length > 0 ? ", " : "; turned on: ") + t.name; }
                if (t.name == "_RETRO_CONSOLE") break;
            }
            return on;
        }

        private static bool InApartment()
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).buildIndex == Apartment) return true;
            return false;
        }

        /// <summary>The first one in a scene, switched off ones too.</summary>
        private static T Loaded<T>() where T : Component
        {
            var all = Resources.FindObjectsOfTypeAll<T>();
            for (int i = 0; i < all.Length; i++)
                if (all[i] != null && all[i].gameObject.scene.IsValid()) return all[i];
            return null;
        }
    }
}
#endif
