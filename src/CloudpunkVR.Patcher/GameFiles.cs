using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace CloudpunkVR.Patcher
{
    /// <summary>
    /// The two files of Cloudpunk_Data a VR start changes, and the way back. The game's own versions are kept next to
    /// them as *.cloudpunkvr-original. Plain file work without BepInEx or Unity, so it can be tried on copies.
    /// </summary>
    public static class GameFiles
    {
        private const string Managers = "globalgamemanagers", BootConfig = "boot.config";
        private const string BackupSuffix = ".cloudpunkvr-original";
        private const string Device = "OpenVR";
        private const int MaxWaitMs = 3000; // the work takes milliseconds

        /// <summary>VR start, from the preloader.</summary>
        public static void PatchForVr(string dataDir, Action<string> info, Action<string> message) => InTurn(dataDir, _ =>
        {
            PatchGlobalGameManagers(Path.Combine(dataDir, Managers), info, message);
            PatchBootConfig(Path.Combine(dataDir, BootConfig), true, info);
        });

        /// <summary>
        /// Flat start: undoes a VR start that never got to PutBackAtQuit. False if globalgamemanagers had to stay the VR one.
        /// </summary>
        public static bool RestoreForFlat(string dataDir, Action<string> info, Action<string> warning)
        {
            bool original = true;
            InTurn(dataDir, _ =>
            {
                original = Restore(Path.Combine(dataDir, Managers), warning);
                PatchBootConfig(Path.Combine(dataDir, BootConfig), false, info);
            });
            return original;
        }

        /// <summary>
        /// The game closes after a VR start: its own files back, so it's a normal game again if the mod gets removed.
        /// Anything unclear and the files stay, as after a crash; the next start copes with both. Never throws.
        /// </summary>
        public static void PutBackAtQuit(string dataDir, Action<string> log) => InTurn(dataDir, mine =>
        {
            string name = "game files";
            try
            {
                // a game that is starting has chosen VR or flat and may not have read the files yet
                if (!mine || AnotherGameRuns()) throw new IOException("another launch is using them");
                // this one first: if it has to stay, boot.config stays with it
                name = Managers;
                PutBack(Path.Combine(dataDir, name), file => GlobalGameManagersPatch.AddDevice(file, Device).Patched);
                name = BootConfig;
                PutBack(Path.Combine(dataDir, name), file => WithVrEnabled(file, true));
                log("Game closing: its own globalgamemanagers and boot.config are back.");
            }
            catch (Exception e) { log($"Game closing: {name} left as is ({e.Message.TrimEnd('.')})."); }
        });

        private static void PatchGlobalGameManagers(string path, Action<string> info, Action<string> message)
        {
            byte[] current = File.ReadAllBytes(path);
            var result = GlobalGameManagersPatch.AddDevice(current, Device);
            if (result.AlreadyPatched)
            {
                info("globalgamemanagers already lists OpenVR.");
                return;
            }

            // unpatched means it's the game's own file (fresh install, Steam update or put back at quit), back it up
            BackUp(path, current);
            Replace(path, result.Patched);
            message($"Enabled Unity's OpenVR support in globalgamemanagers (was: [{string.Join(", ", result.DevicesBefore)}]). Original saved as {Path.GetFileName(path + BackupSuffix)}.");
        }

        /// <summary>False if the file lists OpenVR and there's no good copy to put back.</summary>
        private static bool Restore(string path, Action<string> warning)
        {
            string backup = path + BackupSuffix;
            try
            {
                if (!GlobalGameManagersPatch.ReadDevices(File.ReadAllBytes(path)).Contains(Device)) return true; // the original is already there
            }
            catch (Exception) when (!File.Exists(backup)) { return true; } // never changed by us, whatever it is
            byte[] original = ReadCopy(backup);
            if (original == null)
            {
                warning("globalgamemanagers still lists OpenVR: the kept original is missing or damaged. Steam > Cloudpunk > Properties > Installed Files > Verify integrity gets it back.");
                return false;
            }
            Replace(path, original);
            return true;
        }

        /// <summary>The kept globalgamemanagers, or null if it's no good: a power cut can leave it cut short or NUL, wholly or at the end.</summary>
        private static byte[] ReadCopy(string backup)
        {
            try
            {
                byte[] copy = File.ReadAllBytes(backup);
                // ReadDevices throws on most damage, but a NUL end still parses
                bool good = !GlobalGameManagersPatch.ReadDevices(copy).Contains(Device) && copy.Skip(copy.Length - 512).Any(b => b != 0);
                return good ? copy : null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>The "vr-enabled" line of boot.config, set as in 0.4.0. Not confirmed that this Unity version uses it.</summary>
        private static void PatchBootConfig(string path, bool enable, Action<string> info)
        {
            if (!File.Exists(path)) return;
            byte[] current = File.ReadAllBytes(path);
            byte[] patched = WithVrEnabled(current, enable);
            if (patched == null) return;
            // not enabled yet: the game's own file (a flat start only turns it back to 0), so the backup follows game updates
            if (enable) BackUp(path, current);
            Replace(path, patched);
            info("boot.config: vr-enabled=" + (enable ? "1" : "0"));
        }

        /// <summary>boot.config with the line set, or null if it already is.</summary>
        private static byte[] WithVrEnabled(byte[] file, bool enable)
        {
            using var reader = new StreamReader(new MemoryStream(file)); // drops a BOM, like File.ReadAllText
            string text = reader.ReadToEnd();
            string want = enable ? "vr-enabled=1" : "vr-enabled=0";
            string other = enable ? "vr-enabled=0" : "vr-enabled=1";
            if (text.Contains(want)) return null;
            return Encoding.UTF8.GetBytes(text.Contains(other) ? text.Replace(other, want) : text.TrimEnd('\r', '\n') + "\n" + want + "\n");
        }

        /// <summary>The kept original, only over the exact file our patch makes from it: not over a game update or someone's edit.</summary>
        private static void PutBack(string path, Func<byte[], byte[]> patch)
        {
            string backup = path + BackupSuffix;
            if (!File.Exists(backup)) throw new IOException("no copy of the original");
            byte[] original = File.ReadAllBytes(backup);
            byte[] patched = null;
            try { patched = patch(original); }
            catch (Exception) { } // a damaged copy
            if (patched == null || !Same(patched, File.ReadAllBytes(path))) throw new IOException("not what the mod made from the kept original");
            Replace(path, original, atQuit: true);
        }

        private static void BackUp(string path, byte[] original)
        {
            string backup = path + BackupSuffix;
            if (!File.Exists(backup) || !Same(File.ReadAllBytes(backup), original)) Replace(backup, original);
        }

        private static bool Same(byte[] a, byte[] b) => a.AsSpan().SequenceEqual(b);

        /// <summary>
        /// Swaps in new content through a temp file: a crash leaves the old file or the new one, never half of it. If the
        /// file is held open (antivirus, a second game), a start writes into it like 0.4.0 did, so it works wherever that
        /// did. At quit never: a kill halfway would leave a broken game, and leaving the file as it is does no harm.
        /// </summary>
        private static void Replace(string path, byte[] bytes, bool atQuit = false)
        {
            string tmp = path + ".cloudpunkvr-tmp";
            try
            {
                File.WriteAllBytes(tmp, bytes);
                try
                {
                    // on the disk before the swap, in case the PC goes down
                    using var s = File.OpenWrite(tmp);
                    s.Flush(true);
                }
                catch (Exception) { } // a drive that can't: no worse than without
                if (atQuit && RenameOver(tmp, path)) return;
                try { File.Move(tmp, path, true); }
                catch (Exception) when (!atQuit) { File.Copy(tmp, path, true); }
            }
            finally
            {
                try { File.Delete(tmp); } // already gone after a swap
                catch (Exception) { }
            }
        }

        /// <summary>
        /// A rename that also replaces a file held open with delete sharing, which File.Move can't. The holder keeps
        /// reading the old one. False if refused or unknown here (older Windows, Wine, not NTFS).
        /// </summary>
        private static bool RenameOver(string from, string to)
        {
            const uint Delete = 0x10000, ShareAll = 7, OpenExisting = 3;
            const int RenameInfoEx = 22, ReplaceIfExists = 1, PosixSemantics = 2;
            using var file = CreateFileW(from, Delete, ShareAll, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (file.IsInvalid) return false;
            // FILE_RENAME_INFO, 64-bit: flags at 0, no root folder at 8, name length at 16, name at 20
            byte[] name = Encoding.Unicode.GetBytes(Path.GetFullPath(to));
            byte[] info = new byte[20 + name.Length + 2];
            info[0] = ReplaceIfExists | PosixSemantics;
            BitConverter.GetBytes(name.Length).CopyTo(info, 16);
            name.CopyTo(info, 20);
            return SetFileInformationByHandle(file, RenameInfoEx, info, info.Length);
        }

        [DllImport("kernel32", CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32")]
        private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, byte[] info, int size);

        /// <summary>
        /// One launch at a time per game folder, so a game that starts while another closes finds the files settled.
        /// work gets false if the turn never came: a start goes on anyway, as it must.
        /// </summary>
        private static void InTurn(string dataDir, Action<bool> work)
        {
            Mutex mutex = null;
            bool mine = false;
            try
            {
                try
                {
                    // a mutex name can't hold backslashes
                    string folder = Path.GetFullPath(dataDir).TrimEnd('\\', '/').ToUpperInvariant();
                    mutex = new Mutex(false, "CloudpunkVR-" + folder.Replace('\\', '/'));
                    mine = mutex.WaitOne(MaxWaitMs);
                }
                catch (AbandonedMutexException) { mine = true; } // the other game was killed in its turn
                catch (Exception) { } // not ours to open (the other game runs as administrator) or a name too long
                work(mine);
            }
            finally
            {
                if (mine) mutex.ReleaseMutex();
                mutex?.Dispose();
            }
        }

        private static bool AnotherGameRuns()
        {
            using var me = Process.GetCurrentProcess();
            return Process.GetProcessesByName(me.ProcessName).Any(p => p.Id != me.Id);
        }
    }
}
