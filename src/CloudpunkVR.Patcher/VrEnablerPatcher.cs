using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Preloader.Core.Patching;

namespace CloudpunkVR.Patcher
{
    public enum StartMode { Auto, Always, Never }

    /// <summary>
    /// Preloader: picks VR or flat before Unity reads its VR settings. VR enables Unity's OpenVR support and deploys
    /// openvr_api.dll, flat restores the originals. Passes the choice to the plugin via CLOUDPUNKVR_START, and after a
    /// VR start the way back to the original files via CLOUDPUNKVR_AT_QUIT.
    /// </summary>
    [PatcherPluginInfo("com.cloudpunkvr.patcher", "Cloudpunk VR enabler", "0.4.1")]
    public class VrEnablerPatcher : BasePatcher
    {
        public const string DecisionVariable = "CLOUDPUNKVR_START";
        public const string AtQuitData = "CLOUDPUNKVR_AT_QUIT";

        public override void Initialize()
        {
#if DEV
            // before the settings are read: undo what a crashed test run left in the cfg
            TestSettings.PutBackIfLeft(Log);
#endif
            try
            {
                var cfg = new ConfigFile(Path.Combine(Paths.ConfigPath, "CloudpunkVR.cfg"), true);
                var mode = cfg.Bind("General", "StartInVR", StartMode.Auto,
                    "Auto: VR when SteamVR is already running, otherwise the game starts on the monitor. Always: VR at every launch (starts SteamVR). Never: flat, without uninstalling. --vr or --novr in Steam's launch options override this for one launch.").Value;

                string reason;
                bool vr = Decide(mode, out reason);
                Environment.SetEnvironmentVariable(DecisionVariable, (vr ? "vr:" : "flat:") + reason);

                string dataDir = Path.Combine(Paths.GameRootPath, Paths.ProcessName + "_Data");

                if (vr)
                {
                    AppDomain.CurrentDomain.SetData(AtQuitData, (Action)(() => PutBackAtQuit(dataDir)));
                    DeployOpenVrRuntime(dataDir);
                    GameFiles.PatchForVr(dataDir, Log.LogInfo, Log.LogMessage);
                    Log.LogMessage($"Starting in VR ({reason}).");
                }
                else
                {
                    bool original = GameFiles.RestoreForFlat(dataDir, Log.LogInfo, Log.LogWarning);
                    Log.LogMessage($"Starting flat ({reason}): " + (original ? "original game files in place." : "globalgamemanagers is still the VR one."));
                }
            }
            catch (Exception e)
            {
                Log.LogError("Could not prepare the game for VR: " + e);
            }
        }

        /// <summary>Called by the plugin (VRManager) as the game closes.</summary>
        private void PutBackAtQuit(string dataDir)
        {
            GameFiles.PutBackAtQuit(dataDir, Log.LogMessage);
            // BepInEx writes its log out every 2 s, the process may not last that long
            foreach (var disk in Logger.Listeners.OfType<DiskLogListener>()) disk.LogWriter?.Flush();
        }

        private static bool Decide(StartMode mode, out string reason)
        {
            // the hosted .NET runtime's args don't carry the game's command line
            string line = " " + Marshal.PtrToStringUni(GetCommandLineW()) + " ";
            if (System.Text.RegularExpressions.Regex.IsMatch(line, @"\s--novr\s", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) { reason = "--novr"; return false; }
            if (System.Text.RegularExpressions.Regex.IsMatch(line, @"\s--vr\s", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) { reason = "--vr"; return true; }
            switch (mode)
            {
                case StartMode.Always: reason = "StartInVR = Always"; return true;
                case StartMode.Never: reason = "StartInVR = Never"; return false;
                default:
                    bool running = IsRunning("vrserver") || IsRunning("vrmonitor");
                    reason = running ? "SteamVR is running" : "SteamVR is not running";
                    return running;
            }
        }

        [DllImport("kernel32", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetCommandLineW();

        private static bool IsRunning(string process)
        {
            try { return System.Diagnostics.Process.GetProcessesByName(process).Length > 0; }
            catch (Exception) { return false; }
        }

        private void DeployOpenVrRuntime(string dataDir)
        {
            string source = Path.Combine(Paths.PluginPath, "CloudpunkVR", "openvr_api.dll");
            string target = Path.Combine(dataDir, "Plugins", "openvr_api.dll");
            if (!File.Exists(source))
            {
                Log.LogWarning("openvr_api.dll missing from BepInEx/plugins/CloudpunkVR; Unity cannot start OpenVR.");
                return;
            }
            if (File.Exists(target) && Hash(target) == Hash(source)) return;
            File.Copy(source, target, true);
            Log.LogInfo("Copied openvr_api.dll to " + target);
        }

        private static string Hash(string path)
        {
            using var sha = SHA256.Create();
            using var s = File.OpenRead(path);
            return string.Concat(sha.ComputeHash(s).Select(b => b.ToString("x2")));
        }
    }
}
