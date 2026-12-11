using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

[assembly: AssemblyTitle("Antigravity local patch")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]

namespace AntigravityLocalPatch
{
    [DataContract]
    public sealed class Profile
    {
        [DataMember(Name = "version")] public string Version;
        [DataMember(Name = "size")] public long Size;
        [DataMember(Name = "original_sha256")] public string OriginalHash;
        [DataMember(Name = "patched_sha256")] public string PatchedHash;
        [DataMember(Name = "replacements")] public int Replacements;
    }

    public sealed class Inspection
    {
        public string Hash;
        public string State;
        public Profile Profile;
    }

    // This tool only rewrites a file whose complete original hash is approved.
    // It does not discover a safe patch from the presence of a string alone.
    public sealed class PatchEngine
    {
        public readonly string Target;
        public readonly string StateRoot;
        private readonly Profile[] profiles;

        public PatchEngine(string target, string stateRoot, Profile[] approved)
        {
            Target = Path.GetFullPath(target);
            StateRoot = Path.GetFullPath(stateRoot);
            profiles = approved;
            if (profiles == null || profiles.Length == 0) throw new Exception("No approved profiles.");
            foreach (Profile p in profiles)
            {
                if (!ValidHash(p.OriginalHash) || !ValidHash(p.PatchedHash) ||
                    p.OriginalHash == p.PatchedHash || p.Size <= 0 || p.Replacements <= 0)
                    throw new Exception("Invalid approved profile.");
            }
        }

        private static bool ValidHash(string s)
        {
            if (s == null || s.Length != 64) return false;
            foreach (char c in s) if (!Uri.IsHexDigit(c)) return false;
            return true;
        }

        public static string Hash(byte[] bytes)
        {
            using (SHA256 h = SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        public static string FileHash(string path)
        {
            using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (SHA256 h = SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
        }

        public static int RewriteEligibility(byte[] bytes)
        {
            byte[] needle = Encoding.ASCII.GetBytes("ineligible");
            byte[] replacement = Encoding.ASCII.GetBytes("inexigible");
            int count = 0;
            for (int i = 0; i <= bytes.Length - needle.Length; i++)
            {
                if (bytes[i] != needle[0]) continue;
                int j = 1;
                while (j < needle.Length && bytes[i + j] == needle[j]) j++;
                if (j != needle.Length) continue;
                Buffer.BlockCopy(replacement, 0, bytes, i, replacement.Length);
                count++;
                i += needle.Length - 1;
            }
            return count;
        }

        public Inspection Inspect()
        {
            string hash = FileHash(Target);
            long size = new FileInfo(Target).Length;
            foreach (Profile p in profiles)
            {
                if (size != p.Size) continue;
                if (String.Equals(hash, p.OriginalHash, StringComparison.OrdinalIgnoreCase))
                    return new Inspection { Hash = hash, State = "clean", Profile = p };
                if (String.Equals(hash, p.PatchedHash, StringComparison.OrdinalIgnoreCase))
                    return new Inspection { Hash = hash, State = "patched", Profile = p };
            }
            return new Inspection { Hash = hash, State = "unsupported" };
        }

        public string BackupPath(Profile p)
        {
            string installId = Hash(Encoding.UTF8.GetBytes(Target.ToUpperInvariant())).Substring(0, 20);
            return Path.Combine(StateRoot, installId, p.OriginalHash.ToLowerInvariant(), "language_server.exe");
        }

        private static void WriteNew(string path, byte[] bytes)
        {
            using (FileStream f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                f.Write(bytes, 0, bytes.Length);
                f.Flush(true);
            }
        }

        private void SaveBackup(Profile p, byte[] original)
        {
            string backup = BackupPath(p);
            if (File.Exists(backup))
            {
                if (FileHash(backup) != p.OriginalHash.ToLowerInvariant())
                    throw new Exception("Existing backup is damaged. Nothing was patched: " + backup);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(backup));
            string temp = backup + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                WriteNew(temp, original);
                if (FileHash(temp) != p.OriginalHash.ToLowerInvariant()) throw new Exception("Backup verification failed.");
                File.Move(temp, backup);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        // The displaced file is retained until its hash confirms that no updater
        // replaced the target between the final check and the atomic replacement.
        private void ReplaceVerified(byte[] bytes, string before, string after)
        {
            string token = Guid.NewGuid().ToString("N");
            string temp = Target + ".local-patch-" + token + ".tmp";
            string displaced = Target + ".local-patch-" + token + ".previous";
            try
            {
                WriteNew(temp, bytes);
                if (FileHash(temp) != after || FileHash(Target) != before)
                    throw new Exception("File changed during preparation. Close Antigravity and its updater, then retry.");
                File.Replace(temp, Target, displaced);
                if (FileHash(displaced) != before)
                {
                    if (FileHash(Target) == after)
                        File.Replace(displaced, Target, temp);
                    throw new Exception("Concurrent update detected. Recovery files, if any, are beside: " + Target);
                }
                if (FileHash(Target) != after)
                    throw new Exception("Post-write verification failed. Recovery copy retained: " + displaced);
                File.Delete(displaced);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public string Change(bool restore)
        {
            string id = Hash(Encoding.UTF8.GetBytes(Target.ToUpperInvariant())).Substring(0, 24);
            using (Mutex mutex = new Mutex(false, "Local\\AntigravityLocalPatch_" + id))
            {
                bool acquired = false;
                try
                {
                    try { acquired = mutex.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired) throw new Exception("Another patch operation is running.");
                    Inspection current = Inspect();
                    if (current.State == "unsupported")
                        throw new Exception("Unsupported or modified binary. No changes made. SHA256: " + current.Hash);
                    if ((!restore && current.State == "patched") || (restore && current.State == "clean"))
                        return "Already " + current.State + "; no changes made.";
                    Profile p = current.Profile;
                    byte[] data;
                    string desired;
                    if (restore)
                    {
                        string backup = BackupPath(p);
                        data = File.ReadAllBytes(backup);
                        desired = p.OriginalHash.ToLowerInvariant();
                        if (Hash(data) != desired) throw new Exception("Backup verification failed. Nothing was restored.");
                    }
                    else
                    {
                        data = File.ReadAllBytes(Target);
                        if (Hash(data) != current.Hash) throw new Exception("Target changed. Retry after the updater finishes.");
                        byte[] patched = (byte[])data.Clone();
                        int count = RewriteEligibility(patched);
                        desired = p.PatchedHash.ToLowerInvariant();
                        if (count != p.Replacements || Hash(patched) != desired)
                            throw new Exception("Patch does not match the approved profile. Nothing was patched.");
                        SaveBackup(p, data);
                        data = patched;
                    }
                    ReplaceVerified(data, current.Hash, desired);
                    return restore ? "Original file restored and verified." : "Patch applied and verified. Backup: " + BackupPath(p);
                }
                finally { if (acquired) mutex.ReleaseMutex(); }
            }
        }
    }

    internal static class Program
    {
        private static string Quote(string s)
        {
            if (s.IndexOf('"') >= 0) throw new Exception("Invalid quote in path.");
            return "\"" + s.TrimEnd('\\') + "\"";
        }

        private static void EnsureClosed(string install)
        {
            foreach (string name in new[] { "Antigravity", "language_server" })
            foreach (Process process in Process.GetProcessesByName(name))
            using (process)
            {
                string path;
                try { path = process.MainModule.FileName; }
                catch { throw new Exception("Cannot check a running " + name + ". Close Antigravity before changing files."); }
                if (path.StartsWith(install.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                    throw new Exception("Close Antigravity completely, including its background processes, and retry.");
            }
        }

        private static void Shortcut(string install)
        {
            string exe = Assembly.GetExecutingAssembly().Location;
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Antigravity (local patch).lnk");
            if (File.Exists(path)) throw new Exception("Shortcut already exists. Keep it, or remove it manually before recreating: " + path);
            object shell = null, link = null;
            try
            {
                Type type = Type.GetTypeFromProgID("WScript.Shell", true);
                shell = Activator.CreateInstance(type);
                link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
                Type lt = link.GetType();
                lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { exe });
                lt.InvokeMember("Arguments", BindingFlags.SetProperty, null, link, new object[] { "launch --install-dir " + Quote(install) });
                lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { Path.GetDirectoryName(exe) });
                lt.InvokeMember("IconLocation", BindingFlags.SetProperty, null, link, new object[] { Path.Combine(install, "Antigravity.exe") + ",0" });
                lt.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { "Verify the approved local patch, then launch Antigravity." });
                lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, new object[0]);
                Console.WriteLine("Shortcut created: " + path);
            }
            finally
            {
                if (link != null) Marshal.FinalReleaseComObject(link);
                if (shell != null) Marshal.FinalReleaseComObject(shell);
            }
        }

        private static int Main(string[] args)
        {
            string command = args.Length == 0 ? "status" : args[0].ToLowerInvariant();
            try
            {
                if (command == "measure")
                {
                    if (args.Length != 3) throw new Exception("Usage: measure BINARY VERSION (read-only; produces a candidate profile).");
                    byte[] data = File.ReadAllBytes(args[1]);
                    string original = PatchEngine.Hash(data);
                    int count = PatchEngine.RewriteEligibility(data);
                    Profile candidate = new Profile { Version = args[2], Size = data.LongLength,
                        OriginalHash = original, PatchedHash = PatchEngine.Hash(data), Replacements = count };
                    new DataContractJsonSerializer(typeof(Profile[])).WriteObject(Console.OpenStandardOutput(), new[] { candidate });
                    return 0;
                }
                string install = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "antigravity");
                for (int i = 1; i < args.Length; i++)
                {
                    if (args[i] != "--install-dir" || i + 1 >= args.Length) throw new Exception("Expected --install-dir PATH.");
                    install = args[++i];
                }
                install = Path.GetFullPath(install);
                if (command == "help" || command == "--help")
                {
                    Console.WriteLine("antigravity-local-patch.exe status|apply|restore|launch|shortcut [--install-dir PATH]");
                    Console.WriteLine("Maintainer: measure BINARY VERSION (candidate profile only; never writes the binary).");
                    return 0;
                }
                if (!File.Exists(Path.Combine(install, "Antigravity.exe"))) throw new Exception("Antigravity.exe not found in: " + install);
                if (command == "shortcut") { Shortcut(install); return 0; }
                string profileFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "profiles.json");
                Profile[] profiles;
                using (FileStream f = File.OpenRead(profileFile))
                    profiles = (Profile[])new DataContractJsonSerializer(typeof(Profile[])).ReadObject(f);
                PatchEngine engine = new PatchEngine(Path.Combine(install, "resources", "bin", "language_server.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AntigravityLocalPatch", "backups"), profiles);
                Inspection state = engine.Inspect();
                if (command == "status")
                {
                    Console.WriteLine("State: " + state.State + "\nTarget: " + engine.Target + "\nSHA256: " + state.Hash);
                    if (state.Profile != null) Console.WriteLine("Approved version: " + state.Profile.Version + "\nBackup: " + engine.BackupPath(state.Profile));
                    return state.State == "unsupported" ? 2 : 0;
                }
                if (command != "apply" && command != "restore" && command != "launch") throw new Exception("Unknown command. Run with help.");
                bool willWrite = command == "restore" ? state.State == "patched" : state.State == "clean";
                if (willWrite) EnsureClosed(install);
                Console.WriteLine(engine.Change(command == "restore"));
                if (command == "launch") Process.Start(new ProcessStartInfo(Path.Combine(install, "Antigravity.exe")) { WorkingDirectory = install, UseShellExecute = true });
                return 0;
            }
            catch (Exception e)
            {
                string message = e is IOException ? e.Message + " Close Antigravity and its updater, then retry." : e.Message;
                Console.Error.WriteLine(message);
                if (command == "launch") System.Windows.Forms.MessageBox.Show(message, "Antigravity local patch");
                return 1;
            }
        }
    }
}
