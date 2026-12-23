using System.Text.Json;
using System.Text.Json.Serialization;

namespace LobbyWatch;

public sealed record CatalogSource(
    string Id,
    string Name,
    string Type,
    bool Enabled,
    int Count,
    string Address = "",
    DateTime CheckedUtc = default,
    long? Revision = null,
    string Error = ""
)
{
    public bool Community => Id.StartsWith("link-", StringComparison.Ordinal);
    public CatalogSeries? Metadata { get; init; }
    public bool GitHub => Type == "GitHub";
    public bool Subscription => Community || Id is MapCatalogs.Signed or MapCatalogs.Personal;
    public bool PublisherFileList => GitHub || Id is MapCatalogs.Signed or MapCatalogs.BuiltIn;
    public bool CanCheck => Enabled && Address.Length > 0;
    public CheckSchedule Schedule { get; init; }
    public DateTime? NextCheck { get; init; }
    public bool ScheduledPatchChecks => Id == MapCatalogs.DirectStrike && !Schedule.Manual;

    public override string ToString() => Name + (Enabled ? "" : " (off)");
}

/// <summary>Per-profile subscriptions. Settings, cached community lists and personal decisions
/// have separate lifetimes. No remote document can register a feed or select its authority.</summary>
public sealed partial class MapCatalogs
{
    public const string Personal = "personal",
        Signed = "signed",
        Legion = "legion",
        BuiltIn = "built-in",
        DirectStrike = "direct-strike";
    public const string Tower = "tower-survivors";
    public const string PublisherLists = "publisher-lists";
    public const string Reforged = "dbz-tribute-reforged";

    sealed record Link(string Id, string Name, string Address, bool Enabled);

    sealed record Preferences(
        bool PersonalEnabled,
        bool SignedEnabled,
        bool LegionEnabled,
        string SignedUrl,
        List<Link> Links,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DirectStrikeDisabled = false
    );

    static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };
    readonly string folder,
        path;
    readonly HashSet<string> paused = [];

    string PausePath(string id) => Path.Combine(folder, id + ".paused");

    readonly OfficialSources official;
    readonly Catalog catalog;
    readonly bool independentWarnings;
    readonly Dictionary<string, CommunityCache> caches = [];
    Preferences preferences = new(true, true, true, "", []);
    public string SettingsError { get; } = "";
    public string SignedOverride => preferences.SignedUrl;
    public bool NeedsRefresh =>
        SettingsError.Length == 0
        && (
            official.NeedsRefresh || StrikeDue || TowerDue || preferences.Links.Any(l => l.Enabled && caches[l.Id].Due)
        );
    public bool Refreshing { get; private set; }

    public MapCatalogs(string state, Catalog catalog, OfficialSources official, CatalogDocument? warnings = null)
    {
        this.official = official;
        this.catalog = catalog;
        // Recognize the five legacy seed rows for personal export and provide
        // their offline fallback only when signed matching is disabled.
        independentWarnings = warnings != null;
        catalog.LoadWarnings(
            warnings
                ?? new CatalogDocument(
                    1,
                    ReviewedDefinitions
                        .Bundled.Value.Entries.Where(e =>
                            e
                                is {
                                    SeriesId: "legion-td",
                                    Classification: "known_cheat",
                                    Version: "11.4c-hf9" or "11.4c-hf10" or "11.5-beta2"
                                }
                        )
                        .Select(e => new CatalogEntry(
                            e.Sha256,
                            "Legion TD " + e.Version.Replace('-', ' '),
                            e.Version,
                            "LobbyWatch",
                            e.Classification,
                            Family: e.Family
                        ))
                        .ToList()
                )
        );
        folder = Path.Combine(state, "catalogs");
        path = Path.Combine(folder, "subscriptions.json");
        // Keep new repository switches outside the strict settings shared with earlier versions.
        foreach (var publisher in official.Publishers)
            if (publisher.Repo.Id != Legion && File.Exists(PausePath(publisher.Repo.Id)))
                paused.Add(publisher.Repo.Id);
        try
        {
            using var file = StoredFile.OpenReadIfPresent(path);
            if (file != null)
            {
                if (file.Length > 256_000)
                    throw new InvalidDataException();
                var saved = JsonSerializer.Deserialize<Preferences>(file, Strict);
                Validate(saved);
                preferences = saved!;
            }
        }
        catch (Exception e)
            when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            SettingsError =
                "Catalog settings could not be read. Online checks and personal trust are paused. Restore subscriptions.json from a known good backup and restart.";
            preferences = new(false, false, false, "", [], DirectStrikeDisabled: true);
            paused.UnionWith(official.Publishers.Select(f => f.Repo.Id));
        }
        Apply(preferences);
        foreach (var link in preferences.Links)
            caches.Add(link.Id, new(CachePath(link.Id)));
        LoadStrikePatch();
        official.SignedSchedule = LoadSchedule(Signed, CheckSchedule.Signed);
        foreach (var feed in official.Publishers)
            feed.Schedule = LoadSchedule(feed.Repo.Id, CheckSchedule.GitHub);
        foreach (var (id, cache) in caches)
            cache.Schedule = LoadSchedule(id, CheckSchedule.Community);
        patchSchedule = LoadSchedule(DirectStrike, CheckSchedule.Patch);
        towerSchedule = LoadSchedule(Tower, CheckSchedule.Hive);
    }

    // The shared subscriptions document rejects unknown fields in older clients.
    // Only locally registered IDs can select a file or enable a network check.
    string SchedulePath(string id) => Path.Combine(folder, id + ".minutes");

    public string ScheduleError { get; private set; } = "";

    CheckSchedule LoadSchedule(string id, CheckSchedule policy)
    {
        try
        {
            using var stream = StoredFile.OpenReadIfPresent(SchedulePath(id));
            if (stream == null)
                return id == DirectStrike && File.Exists(Path.Combine(folder, "direct-strike-every-6h.enabled"))
                    ? policy.Select(360)
                    : policy;
            if (stream.Length > 16)
                throw new InvalidDataException();
            return policy.Select(JsonSerializer.Deserialize<int>(stream));
        }
        catch (Exception e)
            when (e
                    is IOException
                        or InvalidDataException
                        or UnauthorizedAccessException
                        or JsonException
                        or ArgumentOutOfRangeException
            )
        {
            ScheduleError = "A saved schedule could not be read. Affected sources will wait for a manual check.";
            return policy.Select(0);
        }
    }

    public void SetSchedule(string id, int minutes)
    {
        if (SettingsError.Length != 0)
            throw new InvalidDataException(SettingsError);
        if (Refreshing)
            throw new InvalidOperationException("Wait for the current catalog check to finish.");
        var feed = official.Publishers.FirstOrDefault(f => f.Repo.Id == id);
        var cache = caches.GetValueOrDefault(id);
        var policy = id switch
        {
            Signed => CheckSchedule.Signed,
            DirectStrike => CheckSchedule.Patch,
            Tower => CheckSchedule.Hive,
            _ when feed != null => CheckSchedule.GitHub,
            _ when cache != null => CheckSchedule.Community,
            _ => throw new ArgumentException("Select a catalog or publisher with online checks.", nameof(id)),
        };
        var next = policy.Select(minutes);
        Directory.CreateDirectory(folder);
        StoredFile.WriteWithBackup(SchedulePath(id), JsonSerializer.SerializeToUtf8Bytes(minutes));
        if (feed != null)
            feed.Schedule = next;
        else if (cache != null)
            cache.Schedule = next;
        else if (id == Signed)
            official.SignedSchedule = next;
        else if (id == DirectStrike)
            patchSchedule = next;
        else
            towerSchedule = next;
    }

    CheckSchedule towerSchedule;
    DateTime towerRetry;
    string towerError = "";
    DateTime? NextTower => SettingsError.Length != 0 ? null : towerSchedule.Next(official.TowerLastSuccess, towerRetry);
    bool TowerDue => DateTime.UtcNow >= NextTower;
    public CatalogSource TowerSource =>
        new(
            Tower,
            "Tower Survivors",
            "Hive",
            SettingsError.Length == 0,
            0,
            OfficialSources.TowerPage,
            official.TowerLastSuccess,
            Error: towerError
        )
        {
            Schedule = towerSchedule,
            NextCheck = NextTower,
        };

    async Task CheckHive(CancellationToken token)
    {
        towerRetry = DateTime.UtcNow.AddMinutes(towerSchedule.Minutes);
        var last = official.TowerLastSuccess;
        try
        {
            var result = await official.CheckTower(token);
            if (last == official.TowerLastSuccess)
                towerError = result;
            else
            {
                towerError = "";
                towerRetry = default;
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            towerError = "Hive request timed out.";
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            towerError = "Could not read or save the Hive version.";
        }
    }

    static void Validate(Preferences? settings)
    {
        if (
            settings is not { Links.Count: <= 16, SignedUrl: not null }
            || settings.SignedUrl != "" && !FeedAddress(settings.SignedUrl)
        )
            throw new InvalidDataException("Use a direct HTTPS catalog address. Up to 16 subscriptions are supported.");
        HashSet<string> ids = [],
            addresses = new(StringComparer.Ordinal);
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase)
        {
            "My catalog",
            "LobbyWatch",
            "Team OZE",
            "Built-in",
            "All enabled",
        };
        foreach (var link in settings.Links)
        {
            if (
                link is not { Id.Length: 37, Name.Length: > 0 and <= 48 }
                || !link.Id.StartsWith("link-", StringComparison.Ordinal)
                || !Guid.TryParseExact(link.Id[5..], "N", out _)
                || !ids.Add(link.Id)
                || string.IsNullOrWhiteSpace(link.Name)
                || link.Name.Any(char.IsControl)
                || !names.Add(link.Name)
                || !FeedAddress(link.Address)
                || !addresses.Add(new Uri(link.Address).AbsoluteUri)
            )
                throw new InvalidDataException(
                    "Choose a unique label and a direct HTTPS catalog address without credentials or a fragment."
                );
        }
    }

    static bool FeedAddress(string? url) => ReviewedDefinitions.Https(url) && new Uri(url!).Fragment == "";

    public static bool CanOpen(string? url) => ReviewedDefinitions.Https(url);

    string CachePath(string id) => Path.Combine(folder, id + ".json");

    void Apply(Preferences next)
    {
        catalog.UsePersonal(next.PersonalEnabled);
        catalog.UseBundledWarnings(independentWarnings || !next.SignedEnabled);
        official.Configure(next.LegionEnabled, next.SignedEnabled, next.SignedUrl, paused);
        preferences = next;
    }

    void Save(Preferences next)
    {
        if (Refreshing)
            throw new InvalidOperationException("Wait for the current catalog check to finish.");
        if (SettingsError.Length != 0)
            throw new InvalidDataException(SettingsError);
        Validate(next);
        Directory.CreateDirectory(folder);
        StoredFile.WriteWithBackup(path, JsonSerializer.SerializeToUtf8Bytes(next, Strict));
        Apply(next);
    }

    public void SetSignedUrl(string url) => Save(preferences with { SignedUrl = url.Trim() });

    public string Subscribe(string name, string address)
    {
        var link = new Link("link-" + Guid.NewGuid().ToString("N"), name.Trim(), address.Trim(), true);
        Save(preferences with { Links = [.. preferences.Links, link] });
        caches.Add(link.Id, new(CachePath(link.Id)));
        return link.Id;
    }

    public void Unsubscribe(string id)
    {
        if (!caches.ContainsKey(id))
            throw new InvalidOperationException("Select a community subscription.");
        Save(preferences with { Links = preferences.Links.Where(l => l.Id != id).ToList() });
        caches.Remove(id);
        File.Delete(CachePath(id));
        File.Delete(SchedulePath(id));
    }

    public void Enable(string id, bool enabled)
    {
        if (SettingsError.Length != 0)
            throw new InvalidDataException(SettingsError);
        if (id != Legion && official.Publishers.Any(f => f.Repo.Id == id))
        {
            if (Refreshing)
                throw new InvalidOperationException("Wait for the current catalog check to finish.");
            if (enabled)
            {
                File.Delete(PausePath(id));
                paused.Remove(id);
            }
            else
            {
                Directory.CreateDirectory(folder);
                using var marker = new FileStream(
                    PausePath(id),
                    FileMode.OpenOrCreate,
                    FileAccess.Write,
                    FileShare.None
                );
                paused.Add(id);
            }
            Apply(preferences);
            return;
        }
        Save(Subscription(id, enabled));
    }

    Preferences Subscription(string id, bool enabled) =>
        id switch
        {
            Personal => preferences with { PersonalEnabled = enabled },
            Legion => preferences with { LegionEnabled = enabled },
            DirectStrike => preferences with { DirectStrikeDisabled = !enabled },
            Signed => preferences with { SignedEnabled = enabled },
            _ when caches.ContainsKey(id) => preferences with
            {
                Links = preferences.Links.Select(l => l.Id == id ? l with { Enabled = enabled } : l).ToList(),
            },
            _ => throw new InvalidOperationException("Built-in reference hashes are always available."),
        };

    public IReadOnlyList<CatalogSource> Sources()
    {
        var available = official.Available;
        var patch = available.Definitions?.ClientSeries("patch");
        List<CatalogSource> result =
        [
            new(Personal, "My catalog", "Personal", preferences.PersonalEnabled, catalog.Entries().Count),
            new(
                Signed,
                "LobbyWatch",
                "Signed",
                preferences.SignedEnabled,
                available.Definitions!.Entries.Count(),
                official.DefinitionsUrl,
                official.DefinitionsCheckedUtc,
                official.DefinitionsRevision,
                official.DefinitionsError
            )
            {
                Schedule = official.SignedSchedule,
                NextCheck = official.NextDefinitionsCheck,
            },
            new(
                BuiltIn,
                "Built-in",
                "Reference",
                true,
                catalog.Bundled.Count() + OfficialSources.RecordedLegion.Length
            ),
            new(
                DirectStrike,
                patch?.Family ?? "Direct Strike",
                "Patch notes",
                !preferences.DirectStrikeDisabled,
                1,
                StrikeEndpoint,
                strikeChecked,
                Error: strikeError
            )
            {
                Metadata = patch,
                Schedule = patchSchedule,
                NextCheck = NextPatch,
            },
        ];
        foreach (var feed in official.Publishers)
            result.Add(
                new(
                    feed.Repo.Id,
                    feed.Repo.Publisher,
                    "GitHub",
                    feed.Enabled,
                    feed.List.Releases.Count,
                    feed.Repo.Page,
                    feed.List.CheckedUtc,
                    Error: feed.Error
                )
                {
                    Metadata = available.Definitions?.SeriesFor(feed.Repo.Family),
                    Schedule = feed.Schedule,
                    NextCheck = feed.Next,
                }
            );
        foreach (var link in preferences.Links)
        {
            var cache = caches[link.Id];
            result.Add(
                new(
                    link.Id,
                    link.Name,
                    "Community",
                    link.Enabled,
                    cache.Entries.Count,
                    link.Address,
                    cache.CheckedUtc,
                    cache.Revision,
                    cache.Error
                )
                {
                    Schedule = cache.Schedule,
                    NextCheck = link.Enabled ? cache.Next : null,
                }
            );
        }
        return result;
    }

    // Called by one UI owner. A failed publisher request cannot starve the other subscriptions.
    public async Task Refresh(bool force, CancellationToken token, string? id = null)
    {
        if (Refreshing || SettingsError.Length != 0)
            return;
        token.ThrowIfCancellationRequested();
        Refreshing = true;
        try
        {
            if (id is null or Signed or PublisherLists || official.Publishers.Any(f => f.Repo.Id == id))
            {
                try
                {
                    await official.RefreshSelected(force, token, id);
                }
                catch (Exception) when (!token.IsCancellationRequested && official.LastError.Length != 0)
                { /* Per-source errors are retained alongside the previous list. */
                }
            }
            if ((force || StrikeDue) && !preferences.DirectStrikeDisabled && id is (null or DirectStrike))
                await CheckStrikePatch(token);
            // A bulk refresh must not start contacting Hive on manual-only profiles.
            if (id is (null or Tower) && (TowerDue || force && (id == Tower || !towerSchedule.Manual)))
                await CheckHive(token);
            foreach (var link in preferences.Links)
            {
                token.ThrowIfCancellationRequested();
                var cache = caches[link.Id];
                if (link.Enabled && (id == null || link.Id == id) && (force || cache.Due))
                    await cache.Update(official, link.Address, token);
            }
        }
        finally
        {
            Refreshing = false;
        }
    }
}
