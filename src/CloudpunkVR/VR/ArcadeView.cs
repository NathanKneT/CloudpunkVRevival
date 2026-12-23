using System;
using Cinemachine;
using UnityEngine;

namespace CloudpunkVR.VR
{
    /// <summary>
    /// The arcade console in Rania's apartment (MinigameInteractableItem). The game glides its camera to the TV over 2 s
    /// and back, and doesn't know which way the player faces. Here the view cuts to a spot in front of the picture, facing
    /// it, and stays there: only the head (and the turn stick) moves it. On the way out it cuts to Rania's own eyes, where
    /// the game's camera ends up, and waits there until that one is back.
    /// </summary>
    internal static partial class ArcadeView
    {
        private const float Distance = 1.35f;  // m, eyes to picture (the game's own camera sits at 1.0 m)
        private const float GlideBackMax = 3f; // s, the game's glide back takes 2

        private enum Stage { Off, Playing, Leaving, GivenUp }

        /// <summary>What the console shows its games on, and the level direction to look at it.</summary>
        private struct Picture
        {
            public MeshRenderer Renderer;
            public Vector3 Centre, Look;
            public Vector2 Size;
            public bool ShowsGame; // its texture is the mini-game camera's
            public IntPtr GameCamera; // the virtual camera the game glides to
        }

#if DEV
        /// <summary>Dev command `arcade fix off`: as in 0.4.1 for the run.</summary>
        public static bool Off;
#else
        private const bool Off = false;
#endif

        private static Stage stage;
        private static Picture picture;
        private static Vector3 spot;
        private static int placedSpace;
        private static float startedAt, leftAt;
        private static int errors;

        /// <summary>On foot with a console game running: stick and buttons are the game's.</summary>
        public static bool GameOn
        {
            get
            {
                if (Off || CameraDriver.Mode != ViewMode.OnFoot) return false;
                try { return MinigameInteractableItem.MinigameActive; }
                catch (Exception) { return false; }
            }
        }

        /// <summary>
        /// From CameraDriver on foot, after the game's LateUpdates. True: pos and yaw are our spot in front of the picture.
        /// False: the usual path, from Rania's eyes while the game's camera glides back to them.
        /// </summary>
        public static bool Place(bool fresh, ref Vector3 pos, ref float yaw)
        {
            if (fresh || Off) stage = Stage.Off; // back from a menu camera or a vehicle: start over
            bool game = GameOn;
            try
            {
                if (game)
                {
                    if (stage == Stage.Off || stage == Stage.Leaving) return Start(ref pos, ref yaw);
                    if (stage != Stage.Playing) return false;
                    if (picture.Renderer == null) { stage = Stage.GivenUp; return false; } // its scene went away
                    if (Aim(ref yaw)) Plugin.L.LogInfo("Arcade: recentered, in front of the picture again.");
                    pos = spot;
                    return true;
                }
                if (stage == Stage.Playing) Leave();
                else if (stage == Stage.GivenUp) stage = Stage.Off;
                if (stage == Stage.Leaving && !AtHerEyes(ref pos)) stage = Stage.Off;
            }
            catch (Exception e)
            {
                stage = game ? Stage.GivenUp : Stage.Off;
                if (errors++ < 5) Plugin.L.LogWarning("Arcade: the game's own camera is used: " + e);
            }
            return false;
        }

        private static bool Start(ref Vector3 pos, ref float yaw)
        {
            stage = Stage.GivenUp; // unless the picture is found
            var item = RunningItem();
            string why = "no console found";
            if (item == null || !Find(item, out picture, out why))
            {
                if (errors++ < 5) Plugin.L.LogWarning($"Arcade: {why}; the game's own camera is used.");
                return false;
            }
            float before = yaw;
            placedSpace = -1;
            Aim(ref yaw);
            pos = spot;
            stage = Stage.Playing;
            startedAt = Time.unscaledTime;
            CameraDriver.CutView();
            Plugin.L.LogInfo($"Arcade: a game starts, eyes {Distance:0.00} m in front of its picture '{picture.Renderer.name}' ({picture.Size.x:0.00} x {picture.Size.y:0.00} m" +
                             $"{(picture.ShowsGame ? "" : ", its texture isn't the game's")}), heading turned by {Mathf.DeltaAngle(before, yaw):0} deg.");
            return true;
        }

        /// <summary>The picture straight ahead of where the head points now, the eyes on the spot. Again after a recenter.</summary>
        private static bool Aim(ref float yaw)
        {
            int space = CameraDriver.HeadFromCalibration(out float headYaw, out Vector3 headOffset);
            if (space == placedSpace) return false;
            placedSpace = space;
            yaw = Mathf.Atan2(picture.Look.x, picture.Look.z) * Mathf.Rad2Deg - headYaw;
            spot = picture.Centre - picture.Look * Distance - Quaternion.Euler(0f, yaw, 0f) * headOffset
                   - Vector3.up * VRConfig.HeightOffset.Value; // comes back on top of every view
            return true;
        }

        private static void Leave()
        {
            stage = Stage.Leaving;
            leftAt = Time.unscaledTime;
            CameraDriver.CutView();
            Plugin.L.LogInfo($"Arcade: the game ends after {leftAt - startedAt:0} s, back to Rania" +
                             (HerEyes() != null ? "'s eyes while the game's camera glides back." : " with the game's camera (her first-person one is off)."));
        }

        private static Transform HerEyes()
        {
            var p = Player.Instance;
            var eyes = p != null ? p.firstPersonCamera : null;
            return eyes != null && eyes.gameObject.activeInHierarchy ? eyes.transform : null;
        }

        /// <summary>False once the game's camera is back.</summary>
        private static bool AtHerEyes(ref Vector3 pos)
        {
            if (Time.unscaledTime - leftAt > GlideBackMax) return false;
            var g = Global.Instance;
            var brain = g != null ? g.cameraBrain : null;
            var eyes = HerEyes();
            if (brain == null || eyes == null) return false;
            var live = brain.ActiveVirtualCamera;
            bool away = brain.IsBlending || (live != null && live.Pointer == picture.GameCamera);
            if (away) pos = eyes.position;
            return away;
        }

        private static MinigameInteractableItem RunningItem()
        {
            MinigameInteractableItem found = null;
            var all = UnityEngine.Object.FindObjectsOfType<MinigameInteractableItem>();
            for (int i = 0; i < all.Length; i++)
                if (all[i] != null && (found == null || all[i].interactionActive)) found = all[i];
            return found;
        }

        /// <summary>From what the console turns on for a game: the picture, the mini-game's camera, the virtual camera facing it.</summary>
        private static bool Find(MinigameInteractableItem item, out Picture found, out string why)
        {
            found = default;
            var toggled = item.objectsToToggle;
            Camera gameCamera = null;
            CinemachineVirtualCameraBase facing = null;
            for (int i = 0; toggled != null && i < toggled.Length; i++)
            {
                var go = toggled[i];
                if (go == null) continue;
                if (gameCamera == null) gameCamera = go.GetComponent<Camera>();
                if (facing == null) facing = go.GetComponent<CinemachineVirtualCameraBase>();
            }
            var target = gameCamera != null ? gameCamera.targetTexture : null;
            for (int i = 0; toggled != null && i < toggled.Length && !found.ShowsGame; i++)
            {
                var r = toggled[i] != null ? toggled[i].GetComponent<MeshRenderer>() : null;
                if (r == null) continue;
                var m = r.sharedMaterial;
                var tex = m != null ? m.mainTexture : null;
                found.ShowsGame = tex != null && target != null && tex.Pointer == target.Pointer;
                if (found.Renderer == null || found.ShowsGame) found.Renderer = r; // else the first one
            }
            if (found.Renderer == null) { why = $"no picture on '{item.name}'"; return false; }

            var t = found.Renderer.transform;
            var mf = found.Renderer.GetComponent<MeshFilter>();
            var mesh = mf != null ? mf.sharedMesh : null;
            var b = mesh != null ? mesh.bounds : new Bounds(Vector3.zero, Vector3.one);
            Vector3 scale = t.lossyScale;
            found.Centre = t.position + t.rotation * Vector3.Scale(b.center, scale);
            found.Size = new Vector2(Mathf.Abs(b.size.x * scale.x), Mathf.Abs(b.size.y * scale.y));

            found.GameCamera = facing != null ? facing.Pointer : IntPtr.Zero;
            Vector3 look = facing != null ? found.Centre - facing.transform.position : Vector3.zero;
            look.y = 0f;
            if (look.sqrMagnitude < 0.01f) { look = t.forward; look.y = 0f; } // a quad shows to whoever looks along its forward
            if (look.sqrMagnitude < 0.01f) { why = $"no side to look at '{found.Renderer.name}' from"; return false; }
            found.Look = look.normalized;
            why = null;
            return true;
        }
    }
}
