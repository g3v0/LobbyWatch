using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using LobbyWatch;

internal static class AppUpdateTests
{
    sealed class Transport(byte[] body) : HttpMessageHandler
    {
        internal int Calls => Starts.Count;
        internal readonly List<long> Starts = [];
        internal readonly Queue<HttpResponseMessage> Responses = new();
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Redirect;
        internal byte[] Bytes = body;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Starts.Add(Stopwatch.GetTimestamp());
            Started.TrySetResult();
            if (Responses.TryDequeue(out var response))
                return Task.FromResult(response);
            if (Redirect)
                return Task.FromResult(
                    new HttpResponseMessage(HttpStatusCode.Redirect)
                    {
                        Headers = { Location = new Uri("https://example.invalid/another.zip") },
                    }
                );
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Bytes) }
            );
        }
    }

    static async Task CheckDelivery(AppReleases feed, byte[] pin, Action<bool, string> check)
    {
        var server = new Transport(feed.Signed);
        using var client = new HttpClient(server);
        Task<AppReleases> Read() => AppReleases.CheckAsync(default, client, bytes => AppReleases.Verify(bytes, pin));
        server.Responses.Enqueue(new(HttpStatusCode.ServiceUnavailable));
        var recovered = await Read();
        check(
            recovered.Signed.SequenceEqual(feed.Signed)
                && server.Calls == 2
                && Stopwatch.GetElapsedTime(server.Starts[0], server.Starts[1]) >= TimeSpan.FromMilliseconds(1400),
            "A 503 waits before one retry and verifies the signed app feed"
        );

        async Task Reject(HttpResponseMessage error)
        {
            int before = server.Calls;
            server.Responses.Enqueue(error);
            try
            {
                await Read();
                throw new Exception("Unexpected retry after " + error.StatusCode);
            }
            catch (HttpRequestException)
            {
                check(server.Calls == before + 1, "No early retry after " + error.StatusCode);
            }
        }
        await Reject(new(HttpStatusCode.TooManyRequests));
        var deferred = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        deferred.Headers.RetryAfter = new(TimeSpan.FromMinutes(1));
        await Reject(deferred);

        var other = new Transport([]);
        using var publisher = new HttpClient(other);
        using var cancel = new CancellationTokenSource();
        other.Responses.Enqueue(new(HttpStatusCode.ServiceUnavailable));
        var pending = UpdateRequests.GetAsync(publisher, new Uri(GitHubPublisher.Legion.Api(1)), cancel.Token);
        await other.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancel.Cancel();
        try
        {
            using var unexpected = await pending;
            throw new Exception("Cancelled publisher check returned a response");
        }
        catch (OperationCanceledException)
        {
            check(other.Calls == 1, "Cancellation stops a delayed publisher retry");
        }
        await Read();
        check(
            Stopwatch.GetElapsedTime(other.Starts[0], server.Starts[^1]) >= TimeSpan.FromMilliseconds(90),
            "Publisher and app feed requests share start spacing across HTTP clients"
        );
    }

    static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    // Text fixtures only. No executable is launched.
    static (AppRelease, byte[]) Package(string version, string? extra = null, bool wrongDigest = false)
    {
        var files = new Dictionary<string, byte[]>
        {
            ["LobbyWatch.exe"] = "fixture"u8.ToArray(),
            ["runtime/LobbyWatch.dll"] = "app"u8.ToArray(),
            ["runtime/Core.dll"] = "core"u8.ToArray(),
            ["docs/README.md"] = "hello"u8.ToArray(),
        };
        byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(files.ToDictionary(x => x.Key, x => Hash(x.Value)));
        files.Add("package-manifest.json", manifest);
        if (wrongDigest)
            files["runtime/Core.dll"] = [9];
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            foreach (var (name, data) in files)
            {
                using var output = archive.CreateEntry($"LobbyWatch-v{version}/{name}").Open();
                output.Write(data);
            }
            if (extra != null)
                archive.CreateEntry($"LobbyWatch-v{version}/{extra}");
        }
        var bytes = stream.ToArray();
        return (new(version, bytes.Length, Hash(bytes), Hash(manifest), "New in this version"), bytes);
    }

    public static async Task Run()
    {
        int count = 0;
        void Check(bool ok, string label)
        {
            if (!ok)
                throw new Exception(label);
            Console.WriteLine("PASS " + label);
            count++;
        }
        void Reject(Action action, string label)
        {
            try
            {
                action();
            }
            catch (InvalidDataException)
            {
                Check(true, label);
                return;
            }
            throw new Exception(label);
        }

        var root = Directory.CreateTempSubdirectory("LobbyWatch-updates-");
        try
        {
            string folder = root.FullName;
            File.WriteAllText(Path.Combine(folder, "LobbyWatch.exe"), "original");
            File.WriteAllText(Path.Combine(folder, "package-manifest.json"), "{}");
            var prefs = new Settings();
            var store = new SettingsStore(Path.Combine(folder, "settings.json"));
            File.WriteAllText(Path.Combine(folder, "settings.json"), "{}");
            Check(
                store.Load().Value
                    is { CheckAppUpdates: true, IncludeReleaseCandidates: false, RestartAfterUpdate: true },
                "Older profiles check stable releases by default"
            );
            store.Save(
                new()
                {
                    CheckAppUpdates = false,
                    IncludeReleaseCandidates = true,
                    RestartAfterUpdate = false,
                }
            );
            Check(
                store.Load().Value
                    is { CheckAppUpdates: false, IncludeReleaseCandidates: true, RestartAfterUpdate: false },
                "Update settings survive a save and clone"
            );
            Check(
                AppVersion.Parse("1.2.0-rc.10").CompareTo(AppVersion.Parse("1.2.0-rc.9")) > 0
                    && AppVersion.Parse("1.2.0").CompareTo(AppVersion.Parse("1.2.0-rc.99")) > 0,
                "Numeric RC and stable ordering"
            );
            Reject(() => AppVersion.Parse("1.2.0/../bad"), "Reject invalid release tags");
            var now = DateTime.UtcNow;
            Check(
                !new UpdateNotice("1.0.1").Show("1.0.1", now)
                    && new UpdateNotice("1.0.1").Show("1.0.2", now)
                    && !new UpdateNotice("1.0.1", now.AddHours(24)).Show("1.0.1", now)
                    && new UpdateNotice("1.0.1", now).Show("1.0.1", now),
                "Skip and reminder affect only the selected version"
            );

            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            byte[] pin = key.ExportSubjectPublicKeyInfo();
            byte[] Envelope(long revision, AppRelease[] releases, bool domain = true)
            {
                byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new { revision, releases }, AppReleases.Strict);
                byte[] message = domain ? [.. "LobbyWatch.Windows.x64.v1\n"u8, .. payload] : payload;
                byte[] signature = key.SignData(message, HashAlgorithmName.SHA256);
                return JsonSerializer.SerializeToUtf8Bytes(new { payload, signature });
            }
            AppReleases Feed(long rev, params AppRelease[] releases) =>
                AppReleases.Verify(Envelope(rev, releases), pin);
            var (stable, bytes) = Package("1.1.0");
            var (rc, candidateBytes) = Package("1.2.0-rc.10");
            var feed = Feed(2, stable, rc);
            await CheckDelivery(feed, pin, Check);
            Check(
                feed.Latest(false) == stable && feed.Latest(true) == rc && Feed(1, rc).Latest(false) == null,
                "Release channel selects the latest eligible version"
            );
            Check(
                Feed(3, stable, rc with { Version = "1.1.0-rc.1" }).Latest(true) == stable,
                "Candidate channel follows a newer stable release"
            );
            Reject(
                () => AppReleases.Verify(Envelope(1, [stable], false), pin),
                "Reject signatures for a different purpose"
            );
            Reject(() => AppReleases.Verify(Envelope(1, [stable])), "Production key rejects an unrelated signer");
            Reject(() => Feed(3, stable, stable), "Reject duplicate channels");
            Reject(() => Feed(3, stable with { Size = AppReleases.MaxZip + 1 }), "Enforce signed size limit");
            Reject(() => feed.Accept(Feed(1, stable)), "Reject feed rollback");
            Reject(() => feed.Accept(Feed(2, rc)), "Reject changed contents under the same revision");
            feed.Accept(Feed(2, stable, rc));

            var original = new PortableUpdates(Path.Combine(folder, "runtime"), pin);
            Check(
                original.IsLauncher && original.Packaged && original.Launcher == Path.Combine(folder, "LobbyWatch.exe"),
                "The managed runtime folder resolves to the top-level launcher"
            );
            void Install(AppReleases releases, byte[] zip, Func<bool> safe) =>
                original.Install(releases, stable.Version, "1.0.0", new MemoryStream(zip), safe);
            Reject(() => Install(feed, [.. bytes, 0], () => true), "Reject changed download on exit");
            Reject(
                () => original.Install(feed, stable.Version, "1.1.0", new MemoryStream(bytes), () => true),
                "Reject reinstall"
            );
            foreach (string extra in new[] { "../escape", "runtime/Core.dll", "Core.dll", "nested/more.exe" })
            {
                var (bad, zip) = Package(stable.Version, extra);
                Reject(() => Install(Feed(3, bad), zip, () => true), "Reject unexpected ZIP entry " + extra);
            }
            var (corrupt, damaged) = Package(stable.Version, wrongDigest: true);
            Reject(() => Install(Feed(3, corrupt), damaged, () => true), "Reject per-file digest mismatch");
            Check(original.Forward() == null, "No change of launcher on verification failure");

            var network = new Transport(bytes);
            using var client = new HttpClient(network);
            int checks = 0;
            bool closed = true;
            using var session = new AppUpdateSession(
                folder,
                original,
                "1.0.0",
                () => prefs,
                _ =>
                {
                    checks++;
                    return Task.FromResult(feed);
                },
                () => closed,
                client
            );
            prefs.CheckAppUpdates = false;
            session.Tick();
            Check(checks == 0, "Opt-out suppresses startup checks");
            await session.Check();
            prefs.CheckAppUpdates = true;
            session.Tick();
            Check(
                checks == 1 && session.Offer == stable && network.Calls == 0 && session.Pending == null,
                "Manual check refreshes without downloading and ordinary ticks respect the interval"
            );
            prefs.AppCheckMinutes = 360;
            Check(
                session.NextCheck == session.LastCheck.AddHours(6),
                "app interval recalculates from the last successful check"
            );
            using (
                var reopened = new AppUpdateSession(
                    folder,
                    original,
                    "1.0.0",
                    () => prefs,
                    _ =>
                    {
                        checks++;
                        return Task.FromResult(feed);
                    },
                    () => closed,
                    client
                )
            )
            {
                reopened.Tick();
                Check(
                    checks == 1 && reopened.NextCheck > DateTime.UtcNow,
                    "restarting respects a recent signed app check"
                );
            }
            prefs.CheckAppUpdates = false;
            Check(session.NextCheck == null, "manual app checks have no automatic deadline");
            prefs.CheckAppUpdates = true;
            session.Dismiss(true);
            Check(!session.Notify, "Snooze hides passive notice");
            session.Dismiss(false);
            Check(!session.Notify && File.Exists(Path.Combine(folder, "app-reminder.json")), "Skip saved to profile");
            prefs.IncludeReleaseCandidates = true;
            Check(session.Notify && session.Offer == rc, "Skipping stable does not mute the candidate");
            prefs.IncludeReleaseCandidates = false;
            network.Redirect = true;
            await session.Queue(stable);
            Check(
                session.Pending == null && session.Error.Length > 0 && network.Calls == 1,
                "Reject off-host redirect"
            );
            network.Redirect = false;
            network.Bytes = [.. bytes[..^1], (byte)(bytes[^1] ^ 1)];
            await session.Queue(stable);
            Check(session.Pending == null && session.Error.Length > 0, "Reject same-size ZIP with wrong digest");
            network.Bytes = bytes;
            await session.Queue(stable);
            Check(session.Pending != null && original.Forward() == null, "Approved download only stages until Exit");
            session.Cancel();
            Check(
                session.Finish(updateNow: true) == null && original.Forward() == null,
                "Cancelling a staged installation keeps original"
            );
            await session.Queue(stable);
            closed = false;
            Check(
                session.Finish(updateNow: true) == null && original.Forward() == null,
                "Game opened before exit prevents installation and restart"
            );
            closed = true;
            int gates = 0;
            try
            {
                Install(feed, bytes, () => ++gates == 1);
                throw new Exception("Game gate missed");
            }
            catch (InvalidOperationException)
            {
                Check(gates == 2 && original.Forward() == null, "Recheck gameplay before activation");
            }
            await session.Queue(stable);
            Check(
                session.Finish(updateNow: true) is { } target && target != original.Launcher && File.Exists(target),
                "Update and restart requests a verified launch"
            );
            Check(original.Forward() == null, "Failed first start restores original");
            string unused = Directory.GetDirectories(Path.Combine(folder, "LobbyWatch.updates")).Single();
            await session.Queue(stable);
            Check(session.Finish() == null, "An ordinary exit stays closed even with restart enabled");
            string first = original.Forward()!;
            Check(File.Exists(first), "The next manual launch uses the installed update");
            var updated = new PortableUpdates(Path.Combine(Path.GetDirectoryName(first)!, "runtime"), pin);
            updated.Acknowledge();
            Check(
                original.Forward() == first && updated.Forward() == null,
                "Confirmed start persists without a forwarding loop"
            );
            updated.Install(feed, rc.Version, stable.Version, new MemoryStream(candidateBytes), () => true);
            string second = original.Forward()!;
            var newest = new PortableUpdates(Path.Combine(Path.GetDirectoryName(second)!, "runtime"), pin);
            newest.Acknowledge();
            Check(
                newest.PreviousVersion == stable.Version,
                "Second installation remembers the previous verified version"
            );
            string extraFile = Path.Combine(unused, "personal.txt");
            File.WriteAllText(extraFile, "fixture");
            Check(
                newest.CleanUnused(() => true, default) == 0 && File.Exists(extraFile),
                "cleanup leaves a deployment with unrecognized content intact"
            );
            File.Delete(extraFile);
            Check(
                newest.CleanUnused(() => true, default) == 1
                    && !Directory.Exists(unused)
                    && File.Exists(first)
                    && File.Exists(second),
                "cleanup removes only the verified unused deployment, keeping active and rollback files"
            );
            prefs.RestartAfterUpdate = false;
            using var rollback = new AppUpdateSession(
                folder,
                newest,
                rc.Version,
                () => prefs,
                _ => Task.FromResult(feed),
                () => true,
                client
            );
            await rollback.Queue(null);
            Check(rollback.RollbackPending, "A queued rollback is distinct from a downloaded update");
            Check(rollback.Finish(updateNow: true) == null, "Roll back and exit respects the restart preference");
            Check(original.Forward() == first, "Explicit rollback uses the previous package");
            File.WriteAllText(first, "modified");
            Check(
                original.Forward() == null && File.ReadAllText(original.Launcher) == "original",
                "Changed installed executable is never forwarded"
            );
            Check(File.Exists(Path.Combine(folder, "settings.json")), "Profile survives update, failure and rollback");
        }
        finally
        {
            root.Delete(true);
        }
        Console.WriteLine($"{count} updater checks passed");
    }
}
