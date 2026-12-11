using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;

namespace AntigravityLocalPatch
{
    internal sealed class Fixture : IDisposable
    {
        public readonly string Root;
        public readonly string Target;
        public readonly byte[] Original;
        public readonly Profile Profile;
        public readonly PatchEngine Engine;

        public Fixture(byte[] original = null, Profile[] profiles = null)
        {
            Root = Path.Combine(Path.GetTempPath(), "AntigravityLocalPatchTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            Target = Path.Combine(Root, "language_server.exe");
            Original = original ?? Encoding.ASCII.GetBytes("MZ fixture\0ineligible\0ineligible_tiers\0https_proxy\0tail");
            File.WriteAllBytes(Target, Original);
            byte[] patched = (byte[])Original.Clone();
            int count = PatchEngine.RewriteEligibility(patched);
            Profile = new Profile { Version = "fixture", Size = Original.Length, OriginalHash = PatchEngine.Hash(Original),
                PatchedHash = PatchEngine.Hash(patched), Replacements = count };
            Engine = new PatchEngine(Target, Path.Combine(Root, "backups"), profiles ?? new[] { Profile });
        }

        public void Dispose()
        {
            // Only remove this exact generated test root, directly under TEMP.
            string full = Path.GetFullPath(Root);
            string parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
            if (Path.GetDirectoryName(full).Equals(parent, StringComparison.OrdinalIgnoreCase) &&
                Path.GetFileName(full).StartsWith("AntigravityLocalPatchTests-", StringComparison.Ordinal))
                Directory.Delete(full, true);
        }
    }

    internal static class Tests
    {
        private static int failures;
        private static int passed;
        private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
        private static void Throws(Action action)
        {
            bool failed = false;
            try { action(); } catch { failed = true; }
            Check(failed, "Expected the operation to refuse.");
        }
        private static void Run(string name, Action action)
        {
            try { action(); passed++; Console.WriteLine("PASS " + name); }
            catch (Exception e) { failures++; Console.Error.WriteLine("FAIL " + name + ": " + e.Message); }
        }

        private static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--real-file")
            {
                Run("real file COPY: apply, repeat, restore byte-exact", delegate {
                    string inputHash = PatchEngine.FileHash(args[1]);
                    Profile[] approved;
                    using (FileStream f = File.OpenRead(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "profiles.json")))
                        approved = (Profile[])new DataContractJsonSerializer(typeof(Profile[])).ReadObject(f);
                    using (Fixture f = new Fixture(File.ReadAllBytes(args[1]), approved))
                    {
                        Check(f.Engine.Inspect().State == "clean", "Real copy must match an approved original.");
                        f.Engine.Change(false);
                        Check(f.Engine.Inspect().State == "patched", "Approved patched hash must match.");
                        f.Engine.Change(false);
                        f.Engine.Change(true);
                        Check(PatchEngine.FileHash(f.Target) == inputHash, "Restored copy must be byte-exact.");
                    }
                    Check(PatchEngine.FileHash(args[1]) == inputHash, "Input file must remain untouched.");
                });
            }
            else
            {
                Run("status is read-only", delegate { using (Fixture f = new Fixture()) {
                    Check(f.Engine.Inspect().State == "clean", "Clean state.");
                    Check(!Directory.Exists(f.Engine.StateRoot), "Status must not create backup folders.");
                }});
                Run("only eligibility bytes change", delegate { using (Fixture f = new Fixture()) {
                    f.Engine.Change(false); byte[] actual = File.ReadAllBytes(f.Target);
                    Check(actual.Length == f.Original.Length, "Length unchanged.");
                    Check(PatchEngine.Hash(actual) == f.Profile.PatchedHash, "Expected bytes.");
                    Check(Encoding.ASCII.GetString(actual).Contains("https_proxy"), "Proxy variable stays original.");
                    Check(Encoding.ASCII.GetString(actual).Contains("inexigible_tiers"), "Tier suffix is preserved.");
                }});
                Run("repeat apply does not overwrite the backup", delegate { using (Fixture f = new Fixture()) {
                    f.Engine.Change(false); string backup = f.Engine.BackupPath(f.Profile); DateTime written = File.GetLastWriteTimeUtc(backup);
                    f.Engine.Change(false);
                    Check(File.GetLastWriteTimeUtc(backup) == written, "Backup must stay unchanged.");
                    Check(PatchEngine.FileHash(backup) == f.Profile.OriginalHash, "Original backup remains intact.");
                }});
                Run("restore is byte-exact and repeatable", delegate { using (Fixture f = new Fixture()) {
                    f.Engine.Change(false); f.Engine.Change(true); f.Engine.Change(true);
                    Check(PatchEngine.FileHash(f.Target) == f.Profile.OriginalHash, "Original hash restored.");
                }});
                Run("unknown file is never patched", delegate { using (Fixture f = new Fixture()) {
                    File.AppendAllText(f.Target, "foreign change"); string hash = PatchEngine.FileHash(f.Target);
                    Throws(delegate { f.Engine.Change(false); });
                    Check(PatchEngine.FileHash(f.Target) == hash, "Unknown target must stay untouched.");
                    Check(!Directory.Exists(f.Engine.StateRoot), "No backup created for an unknown file.");
                }});
                Run("damaged existing backup stops apply", delegate { using (Fixture f = new Fixture()) {
                    string backup = f.Engine.BackupPath(f.Profile); Directory.CreateDirectory(Path.GetDirectoryName(backup)); File.WriteAllText(backup, "broken");
                    Throws(delegate { f.Engine.Change(false); });
                    Check(PatchEngine.FileHash(f.Target) == f.Profile.OriginalHash, "Original target must stay untouched.");
                }});
                Run("modified patched target is never overwritten by restore", delegate { using (Fixture f = new Fixture()) {
                    f.Engine.Change(false); File.AppendAllText(f.Target, "external edit"); string hash = PatchEngine.FileHash(f.Target);
                    Throws(delegate { f.Engine.Change(true); }); Check(PatchEngine.FileHash(f.Target) == hash, "Preserve external changes.");
                }});
                Run("missing backup stops restore", delegate { using (Fixture f = new Fixture()) {
                    f.Engine.Change(false); File.Delete(f.Engine.BackupPath(f.Profile)); string hash = PatchEngine.FileHash(f.Target);
                    Throws(delegate { f.Engine.Change(true); }); Check(PatchEngine.FileHash(f.Target) == hash, "Patched file stays intact.");
                }});
                Run("damaged backup stops restore", delegate { using (Fixture f = new Fixture()) {
                    f.Engine.Change(false); File.WriteAllText(f.Engine.BackupPath(f.Profile), "broken"); string hash = PatchEngine.FileHash(f.Target);
                    Throws(delegate { f.Engine.Change(true); }); Check(PatchEngine.FileHash(f.Target) == hash, "No damaged bytes written.");
                }});
                Run("locked target stays intact", delegate { using (Fixture f = new Fixture()) {
                    using (FileStream locked = new FileStream(f.Target, FileMode.Open, FileAccess.Read, FileShare.Read))
                        Throws(delegate { f.Engine.Change(false); });
                    Check(PatchEngine.FileHash(f.Target) == f.Profile.OriginalHash, "Locked original preserved.");
                    Check(Directory.GetFiles(f.Root, "*.tmp").Length == 0, "Staging file cleaned up.");
                }});
                Run("replacement count mismatch stops before backup", delegate { using (Fixture f = new Fixture()) {
                    f.Profile.Replacements++; Throws(delegate { f.Engine.Change(false); });
                    Check(PatchEngine.FileHash(f.Target) == f.Profile.OriginalHash, "No rewrite.");
                    Check(!Directory.Exists(f.Engine.StateRoot), "No backup for a rejected transformation.");
                }});
                Run("expected output hash mismatch stops before backup", delegate { using (Fixture f = new Fixture()) {
                    f.Profile.PatchedHash = new string('0', 64); Throws(delegate { f.Engine.Change(false); });
                    Check(PatchEngine.FileHash(f.Target) == f.Profile.OriginalHash, "No rewrite.");
                }});
                Run("updated approved version gets its own backup", delegate { using (Fixture f = new Fixture()) {
                    f.Engine.Change(false); byte[] newer = Encoding.ASCII.GetBytes("MZ next version\0ineligible\0"); byte[] rewritten = (byte[])newer.Clone();
                    int count = PatchEngine.RewriteEligibility(rewritten);
                    Profile next = new Profile { Version = "fixture2", Size = newer.Length, OriginalHash = PatchEngine.Hash(newer), PatchedHash = PatchEngine.Hash(rewritten), Replacements = count };
                    File.WriteAllBytes(f.Target, newer);
                    PatchEngine updated = new PatchEngine(f.Target, f.Engine.StateRoot, new[] { f.Profile, next });
                    updated.Change(false); updated.Change(true);
                    Check(PatchEngine.FileHash(f.Target) == next.OriginalHash, "Restore new version, not old version.");
                    Check(File.Exists(f.Engine.BackupPath(f.Profile)), "Keep the previous version backup.");
                    Check(updated.BackupPath(next) != f.Engine.BackupPath(f.Profile), "Separate backups by original hash.");
                }});
            }
            Console.WriteLine(passed + " passed; " + failures + " failed.");
            return failures == 0 ? 0 : 1;
        }
    }
}
