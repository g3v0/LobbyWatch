using System.Text.Json;
using System.Text.RegularExpressions;

namespace LobbyWatch;

public sealed partial class MapCatalogs
{
    // This metadata never enters OfficialSources, the hash index or the freshness checks.
    const string StrikeEndpoint = "https://www.ds-report.com/api/patch-notes?page=0";
    internal const string StrikePage = "https://www.hiveworkshop.com/threads/direct-strike.328159/";

    sealed record Patch(string PatchVersion, DateTime Date);

    sealed record PatchPage(Patch[] Patches);

    Patch strike = new("6.5.13f", new(2026, 10, 20, 0, 0, 0, DateTimeKind.Utc));
    string strikeError = "";
    DateTime strikeChecked;
    DateTime nextPatchAttempt;
    CheckSchedule patchSchedule = CheckSchedule.Patch;
    DateTime? NextPatch =>
        preferences.DirectStrikeDisabled ? null : patchSchedule.Next(strikeChecked, nextPatchAttempt);
    bool StrikeDue => DateTime.UtcNow >= NextPatch;

    public void SchedulePatchChecks(bool enabled) => SetSchedule(DirectStrike, enabled ? 360 : 0);

    CatalogMap StrikeListing()
    {
        var info = official.Available.Definitions?.ClientSeries("patch");
        string family = info?.Family ?? "Direct Strike";
        return new CatalogMap(
            DirectStrike,
            family,
            strike.PatchVersion,
            "Version only",
            "",
            Source: info?.Homepage ?? StrikePage,
            Download: info?.ReleasePage ?? StrikePage,
            Notes: info?.ClientNote ?? "A patch announcement cannot verify a file.",
            Family: family,
            Publisher: info?.Publisher ?? "",
            PublishedUtc: strike.Date
        )
        {
            Metadata = info,
        };
    }

    Patch ValidatePatch(Patch? patch)
    {
        // An unzoned patch timestamp is the publisher's calendar date, never PC local time.
        if (patch != null)
            patch = patch with
            {
                Date =
                    patch.Date.Kind == DateTimeKind.Local
                        ? patch.Date.ToUniversalTime()
                        : DateTime.SpecifyKind(patch.Date, DateTimeKind.Utc),
            };
        if (
            patch?.PatchVersion is not { Length: > 0 and <= 48 } version
            || !Regex.IsMatch(version, @"\A[0-9]+(?:\.[0-9]+)+[a-zA-Z]*\z")
            || patch.Date > DateTime.UtcNow.AddDays(1)
            || patch.Date < strike.Date
            || Natural.Compare(VersionKey(version), VersionKey(strike.PatchVersion)) < 0
        )
            throw new InvalidDataException(
                "The Direct Strike patch is missing, invalid or older than the saved version."
            );
        return patch;
    }

    void LoadStrikePatch()
    {
        string file = CachePath(DirectStrike);
        try
        {
            using var stream = StoredFile.OpenReadIfPresent(file);
            if (stream == null)
                return;
            if (stream.Length > 2048)
                throw new InvalidDataException();
            strike = ValidatePatch(JsonSerializer.Deserialize<Patch>(stream));
            strikeChecked = File.GetLastWriteTimeUtc(file);
        }
        catch (Exception e)
            when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            strikeError = "Saved patch information was unavailable. Check Direct Strike again.";
        }
    }

    async Task CheckStrikePatch(CancellationToken token)
    {
        // Throttle failed attempts as well as successful checks. Manual checks bypass this.
        nextPatchAttempt = DateTime.UtcNow.AddMinutes(patchSchedule.Minutes);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var bytes = await official.DownloadCatalog(new Uri(StrikeEndpoint), timeout.Token);
            // The endpoint sometimes wraps its entire response in a JSON string.
            using var doc = JsonDocument.Parse(bytes);
            var page =
                doc.RootElement.ValueKind == JsonValueKind.String
                    ? JsonSerializer.Deserialize<PatchPage>(doc.RootElement.GetString()!)
                    : doc.RootElement.Deserialize<PatchPage>();
            var next = ValidatePatch(page?.Patches?.FirstOrDefault());
            await StoredFile.ReplaceAsync(
                CachePath(DirectStrike),
                JsonSerializer.SerializeToUtf8Bytes(next),
                timeout.Token
            );
            strike = next;
            strikeChecked = DateTime.UtcNow;
            nextPatchAttempt = default;
            strikeError = "";
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            strikeError = "The request timed out.";
        }
        catch (JsonException)
        {
            strikeError = "The publisher returned unreadable patch information.";
        }
        catch (Exception e)
            when (e is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            strikeError = e.Message;
        }
    }
}
