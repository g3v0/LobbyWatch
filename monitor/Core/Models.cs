using System.Text.Json;

namespace LobbyWatch;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
    };

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Read<T>(string value) =>
        JsonSerializer.Deserialize<T>(value, Options) ?? throw new InvalidDataException("Empty JSON document");
}

public record ProbeRequest(int Pid, long StartedTicks, string Root, string Executable = "", string ProcessName = "");

public record OpenMap(string Path, int HandleCount, string Identity = "");

public record ProbeResult(int Pid, long StartedTicks, bool Complete, string? Error, int ErrorCode, List<OpenMap> Maps);

public record CatalogEntry(
    string Sha256,
    string Name,
    string Version,
    string Source,
    string Classification,
    string Notes = "",
    string Family = ""
)
{
    // Only a local browser receipt can set this flag. Imported decisions are always ordinary decisions.
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault
    )]
    public bool FromHive { get; internal init; }
}

public record CatalogDocument(int SchemaVersion, List<CatalogEntry> Entries);

public record ScanSummary(
    string Sha256,
    string EngineVersion,
    string RulesVersion,
    string Verdict,
    string Coverage,
    DateTime UpdatedUtc
);

public record ScanRecord(
    string Sha256,
    string EngineVersion,
    string RulesVersion,
    string Verdict,
    string Coverage,
    string ReportJson,
    string ReportText,
    DateTime UpdatedUtc,
    string Sha1 = ""
) : ScanSummary(Sha256, EngineVersion, RulesVersion, Verdict, Coverage, UpdatedUtc);

// Windows FILETIME ticks; ChangeTicks=0 means unavailable, never a reusable cache stamp.
public sealed record FileStamp(string Identity, long Length, long LastWriteTicks, long ChangeTicks = 0);

public record FileFingerprint(
    string Path,
    string Sha256,
    long Length,
    long LastWriteTicks,
    string Identity,
    string Sha1 = "",
    long ChangeTicks = 0
);

public record ScanRequest(string Input, string Output, string Tool, string? Baseline = null);

public sealed record MapFolderScope(string Root, bool IncludeSubfolders);

public sealed class Settings
{
    public string MapsFolder { get; set; } =
        System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "Warcraft III",
            "Maps",
            "Download"
        );
    public string GameExecutable { get; set; } = "";
    public List<MapFolderScope> ConfirmedLargeMapFolders { get; set; } = [];
    public bool MonitoringEnabled { get; set; } = true;
    public bool CheckAppUpdates { get; set; } = true;
    public int AppCheckMinutes { get; set; } = CheckSchedule.Application.Minutes;

    [System.Text.Json.Serialization.JsonIgnore]
    public CheckSchedule AppSchedule => CheckSchedule.Application.Select(CheckAppUpdates ? AppCheckMinutes : 0);
    public bool IncludeReleaseCandidates { get; set; }
    public bool RestartAfterUpdate { get; set; } = true;
    public bool MenuDetectionEnabled { get; set; } = true;
    public ObservationSettings Observation { get; set; } = new();
    public PresentationSettings Presentation { get; set; } = new();

    /// <summary>Call after loading settings and before applying edited settings.</summary>
    public Settings Normalize()
    {
        if (string.IsNullOrWhiteSpace(MapsFolder))
            MapsFolder = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "Warcraft III",
                "Maps",
                "Download"
            );
        if (!CheckSchedule.Application.Choices().Any(s => !s.Manual && s.Minutes == AppCheckMinutes))
            AppCheckMinutes = CheckSchedule.Application.Minutes;
        GameExecutable ??= "";
        ConfirmedLargeMapFolders ??= [];
        Observation = (Observation ?? new()).Normalize();
        Presentation = (Presentation ?? new()).Normalize();
        return this;
    }

    public Settings DeepClone() =>
        new Settings
        {
            MapsFolder = MapsFolder,
            GameExecutable = GameExecutable,
            ConfirmedLargeMapFolders = [.. ConfirmedLargeMapFolders ?? []],
            MonitoringEnabled = MonitoringEnabled,
            CheckAppUpdates = CheckAppUpdates,
            AppCheckMinutes = AppCheckMinutes,
            IncludeReleaseCandidates = IncludeReleaseCandidates,
            RestartAfterUpdate = RestartAfterUpdate,
            MenuDetectionEnabled = MenuDetectionEnabled,
            Observation = Observation?.DeepClone() ?? new(),
            Presentation = Presentation?.DeepClone() ?? new(),
        }.Normalize();
}

public static class PathPolicy
{
    public static bool IsMap(string path)
    {
        string extension = Path.GetExtension(path);
        return extension.Equals(".w3x", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".w3m", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsWithin(string path, string root)
    {
        string boundary = Path.GetFullPath(root);
        if (!Path.EndsInDirectorySeparator(boundary))
            boundary += Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(boundary, StringComparison.OrdinalIgnoreCase);
    }
}
