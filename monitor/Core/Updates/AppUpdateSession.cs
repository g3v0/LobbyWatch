using System.Diagnostics;
using System.Text.Json;

namespace LobbyWatch;

// One session owns the request and the temporary ZIP. Settings can be closed
// during a download. Only an approved, completed action survives until Exit.
public sealed class AppUpdateSession : IDisposable
{
    readonly string cache,
        noticePath,
        resultPath;
    readonly Func<Settings> settings;
    readonly PortableUpdates installation;
    readonly AppVersion installed;
    readonly string version;
    readonly Func<CancellationToken, Task<AppReleases>> check;
    readonly Func<bool>? gameClosed;
    readonly HttpClient? client;
    AppReleases? releases;
    UpdateNotice notice = new();
    CancellationTokenSource? request;
    FileStream? staged;
    AppRelease? queued;
    DateTime retry;
    public DateTime? NextCheck => settings().AppSchedule.Next(LastCheck, retry);
    bool disposed;
    public event Action? Changed;
    public DateTime LastCheck { get; private set; }
    public string Error { get; private set; } = "";
    public string Outcome { get; private set; } = "";
    public string Activity { get; private set; } = "";
    public string? Pending { get; private set; }
    public bool RollbackPending => Pending != null && staged == null;
    public bool Busy => request != null;
    public bool CanCancel => Pending != null || downloading;
    bool downloading;
    public string? Previous => installation.PreviousVersion;
    public bool Packaged => installation.Packaged;
    public AppRelease? Latest => releases?.Latest(settings().IncludeReleaseCandidates);
    public AppRelease? Offer => Latest is { } release && release.Number.CompareTo(installed) > 0 ? release : null;
    public bool Notify => Pending == null && Offer is { } release && notice.Show(release.Version, DateTime.UtcNow);
    public string Muted =>
        Offer == null || Notify || Pending != null ? ""
        : notice.RemindUtc is { } until ? $"Reminder set for {until.ToLocalTime():g}."
        : "You skipped this version.";

    public AppUpdateSession(string state, PortableUpdates installation, string version, Func<Settings> settings)
        : this(state, installation, version, settings, token => AppReleases.CheckAsync(token), null, null) { }

    internal AppUpdateSession(
        string state,
        PortableUpdates installation,
        string version,
        Func<Settings> settings,
        Func<CancellationToken, Task<AppReleases>> check,
        Func<bool>? gameClosed,
        HttpClient? client
    )
    {
        this.check = check;
        this.gameClosed = gameClosed;
        this.client = client;
        this.installation = installation;
        this.settings = settings;
        this.version = version;
        installed = AppVersion.Parse(version);
        cache = Path.Combine(state, "app-releases.json");
        noticePath = Path.Combine(state, "app-reminder.json");
        resultPath = Path.Combine(state, "app-update-result.json");
        try
        {
            if (File.Exists(cache))
            {
                releases = installation.VerifyFeed(AppReleases.ReadFile(cache, AppReleases.Limit));
                LastCheck = File.GetLastWriteTimeUtc(cache);
            }
            if (File.Exists(noticePath))
                notice = JsonSerializer.Deserialize<UpdateNotice>(AppReleases.ReadFile(noticePath, 4096)) ?? new();
            if (File.Exists(resultPath))
                Outcome = JsonSerializer.Deserialize<string>(AppReleases.ReadFile(resultPath, 16384)) ?? "";
        }
        catch (Exception e)
        {
            Error = "Could not read saved app update information. " + e.Message;
        }
        if (installation.Warning != null)
            Outcome = installation.Warning;
    }

    public void Tick()
    {
        if (disposed || Busy || Pending != null)
            return;
        if (DateTime.UtcNow >= NextCheck)
            _ = Check();
    }

    public async Task Check()
    {
        if (disposed || Busy || Pending != null)
            return;
        using var cancel = request = new();
        Activity = "Checking for app updates…";
        Changed?.Invoke();
        try
        {
            var next = await check(cancel.Token);
            releases?.Accept(next);
            await StoredFile.ReplaceAsync(cache, next.Signed, cancel.Token);
            releases = next;
            LastCheck = DateTime.UtcNow;
            retry = default;
            Error = "";
        }
        catch (Exception e)
        {
            retry = DateTime.UtcNow.AddHours(1);
            Error = "App check failed. " + (e is OperationCanceledException ? "Request timed out." : e.Message);
        }
        finally
        {
            EndRequest();
        }
    }

    void EndRequest()
    {
        request = null;
        Activity = "";
        if (!disposed)
            Changed?.Invoke();
    }

    public void Dismiss(bool later)
    {
        if (Offer is not { } offer || Busy || Pending != null)
            return;
        var choice = new UpdateNotice(offer.Version, later ? DateTime.UtcNow.AddDays(1) : null);
        StoredFile.WriteWithBackup(noticePath, JsonSerializer.SerializeToUtf8Bytes(choice));
        notice = choice;
        Changed?.Invoke();
    }

    // This check must work with monitoring paused, without a game handle or
    // memory access. An unavailable process list never grants permission.
    public bool GameClosed()
    {
        if (gameClosed != null)
            return gameClosed();
        try
        {
            string custom = Path.GetFileNameWithoutExtension(settings().GameExecutable);
            foreach (string name in new[] { "Warcraft III", "war3", custom }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(name))
                    continue;
                var matches = Process.GetProcessesByName(name);
                foreach (var process in matches)
                    process.Dispose();
                if (matches.Length > 0)
                    return false;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task CleanUnused()
    {
        if (disposed || Busy || Pending != null || !Packaged)
            return;
        using var cancel = request = new();
        Activity = "Verifying unused app versions…";
        Error = "";
        Changed?.Invoke();
        try
        {
            int removed = await Task.Run(() => installation.CleanUnused(GameClosed, cancel.Token), cancel.Token);
            Report($"Removed {removed} unused app versions. Unverified folders were left alone.");
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Error = "Cleanup stopped. " + e.Message;
        }
        finally
        {
            Activity = "";
            request = null;
            if (!disposed)
                Changed?.Invoke();
        }
    }

    public async Task Queue(AppRelease? release)
    {
        if (disposed || Busy || Pending != null || !Packaged)
            return;
        if (!GameClosed())
            throw new InvalidOperationException("Close Warcraft III before preparing an app change.");
        if (release == null)
        {
            if (Previous != null)
                Pending = "Roll back to " + Previous;
            Changed?.Invoke();
            return;
        }
        if (release != Offer)
            throw new InvalidOperationException("The available release changed. Review it again.");
        using var cancel = request = new();
        downloading = true;
        Activity = "Downloading 0%";
        Error = "";
        Changed?.Invoke();
        FileStream? file = null;
        try
        {
            file = new FileStream(
                Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None,
                81920,
                FileOptions.Asynchronous | FileOptions.DeleteOnClose
            );
            var progress = new Progress<int>(value =>
            {
                if (disposed || request != cancel)
                    return;
                Activity = $"Downloading {value}%";
                Changed?.Invoke();
            });
            await AppReleases.Download(release, file, progress, cancel.Token, client);
            cancel.Token.ThrowIfCancellationRequested();
            if (release != Offer)
                throw new InvalidOperationException("The release channel changed.");
            staged = file;
            queued = release;
            file = null;
            Pending = "Install " + release.Version;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception e)
        {
            Error = "Download failed. " + e.Message;
        }
        finally
        {
            file?.Dispose();
            downloading = false;
            EndRequest();
        }
    }

    public void Cancel()
    {
        request?.Cancel();
        staged?.Dispose();
        staged = null;
        queued = null;
        Pending = null;
        if (!disposed)
            Changed?.Invoke();
    }

    public void Report(string message)
    {
        Outcome = message;
        try
        {
            StoredFile.WriteWithBackup(resultPath, JsonSerializer.SerializeToUtf8Bytes(message));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // Both paths install after a clean exit. Only the explicit action in Settings can reopen the app.
    public string? Finish(bool updateNow = false)
    {
        if (Pending == null)
            return null;
        try
        {
            if (staged != null)
            {
                var offer = Offer ?? throw new InvalidOperationException("The release channel changed.");
                if (queued != offer)
                    throw new InvalidOperationException("The release channel changed.");
                installation.Install(releases!, offer.Version, version, staged, GameClosed);
            }
            else
                installation.RollBack(GameClosed);
            Report(staged == null ? "Rolled back to " + Previous + "." : $"Installed {queued!.Version}.");
            try
            {
                return updateNow && settings().RestartAfterUpdate ? installation.RestartTarget(GameClosed) : null;
            }
            catch (Exception error)
            {
                Report(
                    "App activation changed, but restart failed. Reopen from the original shortcut. " + error.Message
                );
                return null;
            }
        }
        catch (Exception e)
        {
            Report(Pending + " cancelled. " + e.Message);
            return null;
        }
        finally
        {
            staged?.Dispose();
            staged = null;
            Pending = null;
        }
    }

    public void Dispose()
    {
        disposed = true;
        Changed = null;
        Cancel();
    }
}
