using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using LobbyWatch;

internal static class CoreIntegrationTests
{
    public static async Task Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "LobbyWatchTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        int assertions = 0;
        void Check(bool condition, string description)
        {
            if (!condition)
                throw new Exception(description);
            assertions++;
            Console.WriteLine("PASS " + description);
        }
        Process? child = null;
        try
        {
            Check(
                !PathPolicy.IsWithin(@"C:\maps-other\test.w3x", @"C:\maps"),
                "folder boundary prevents prefix collision"
            );
            Check(PathPolicy.IsWithin(@"C:\maps\test.w3x", @"C:\"), "drive root boundary");
            string map = Path.Combine(root, "harmless fixture.w3x");
            await File.WriteAllTextAsync(map, "Harmless handle test. Not an MPQ.");
            var info = new ProcessStartInfo(Environment.ProcessPath!)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            if (
                string.Equals(
                    Path.GetFileNameWithoutExtension(Environment.ProcessPath),
                    "dotnet",
                    StringComparison.OrdinalIgnoreCase
                )
            )
                info.ArgumentList.Add(System.Reflection.Assembly.GetExecutingAssembly().Location);
            info.ArgumentList.Add("--hold");
            info.ArgumentList.Add(map);
            child = Process.Start(info)!;
            Check(await child.StandardOutput.ReadLineAsync() == "ready", "child opened test map");
            var snapshot = HandleSnapshot.Capture(new(child.Id, child.StartTime.ToUniversalTime().Ticks, root));
            Check(snapshot.Complete, "normal-user snapshot completes: " + snapshot.Error);
            Check(snapshot.Maps.Count == 1 && snapshot.Maps[0].HandleCount == 2, "two handles collapse to one map");
            Check(
                !HandleSnapshot.Capture(new(child.Id, 0, root, @"C:\not-the-configured-game.exe")).Complete,
                "configured executable mismatch rejected"
            );
            Check(
                !HandleSnapshot.Capture(new(child.Id, 0, root, ProcessName: "not-the-configured-game")).Complete,
                "process name mismatch rejected without start-time access"
            );
            var fingerprint = await Fingerprints.Hash(map);
            Check(
                fingerprint.Sha256.Length == 64 && fingerprint.Length == new FileInfo(map).Length,
                "hash while another process holds map"
            );
            Check(
                fingerprint.Sha1 == Convert.ToHexStringLower(SHA1.HashData(File.ReadAllBytes(map))),
                "same file pass records matching whole-file SHA-1"
            );
            Check(
                snapshot.Maps[0].Identity == fingerprint.Identity,
                "observed handle and hashed path have the same file identity"
            );
            Check(
                (await Fingerprints.Snapshot(map, Path.Combine(root, "copy.w3x"))).Sha256 == fingerprint.Sha256,
                "snapshot matches source bytes"
            );
            await child.StandardInput.WriteLineAsync("close one");
            await child.StandardInput.FlushAsync();
            await child.StandardOutput.ReadLineAsync();
            Check(
                HandleSnapshot.Capture(new(child.Id, 0, root)).Maps.Single().HandleCount == 1,
                "one remaining handle keeps map held"
            );
            await child.StandardInput.WriteLineAsync("close all");
            await child.StandardInput.FlushAsync();
            await child.StandardOutput.ReadLineAsync();
            Check(
                HandleSnapshot.Capture(new(child.Id, 0, root)).Maps.Count == 0,
                "release observed after last handle closes"
            );
            Check(!HandleSnapshot.Capture(new(child.Id, 1, root)).Complete, "PID reuse/start-time mismatch rejected");
            await child.StandardInput.WriteLineAsync("exit");
            await child.StandardInput.FlushAsync();
            await child.WaitForExitAsync();
            Check(
                !HandleSnapshot.Capture(new(child.Id, 0, root)).Complete,
                "exited process never reported as an empty successful snapshot"
            );
            using var catalog = new Catalog(Path.Combine(root, "catalog.sqlite"));
            catalog.RecordFingerprint(fingerprint);
            Check(
                catalog.LookupSha1(fingerprint.Sha1).Single() == fingerprint.Sha256,
                "catalog SHA-1 lookup retains verified local SHA-256 identity"
            );
            string hash = new('a', 64);
            catalog.Import(
                new(
                    1,
                    [
                        new(hash, "release", "1", "https://example.test/releases/1", "trusted_release"),
                        new(hash, "cheat", "1", "local-evidence:test", "known_cheat"),
                    ]
                )
            );
            Check(
                Catalog.MatchLabel(catalog.Lookup(hash)) == "Known cheat",
                "known cheat wins over trusted catalog entry"
            );
            catalog.Decide(hash, "dismissed");
            Check(catalog.WasPrompted(hash), "prompt decision persists by hash");
            Check(!catalog.WasPrompted(new('b', 64)), "changed contents receive new decision");
            var scan = new ScanRecord(
                hash,
                "1",
                "rules1",
                "review_markers",
                "complete",
                "{}",
                "report",
                DateTime.UtcNow
            );
            catalog.SaveScan(scan);
            Check(catalog.FindScan(hash, "1", "rules1") != null, "matching rules reuse scan");
            catalog.SaveScan(scan with { Sha1 = new string('b', 40) });
            Check(
                catalog.LookupSha1(new string('b', 40)).Single() == hash,
                "manual scan records a local hash alias without another file read"
            );
            Check(catalog.FindScan(hash, "1", "rules2") == null, "changed rules invalidate scan");
            try
            {
                catalog.Import(new(1, [new(hash, "bad", "1", "", "trusted_release")]));
                throw new Exception("invalid catalog accepted");
            }
            catch (InvalidDataException)
            {
                assertions++;
            }
            bool admin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
            Console.WriteLine($"{assertions} checks passed. Administrator={admin}");
        }
        finally
        {
            if (child is { HasExited: false })
                child.Kill();
            child?.Dispose();
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException) { }
        }
    }
}
