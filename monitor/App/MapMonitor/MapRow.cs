using System.Text.Json.Serialization;
using LobbyWatch;

internal enum MapVerificationState
{
    None,
    Queued,
    Checking,
    Paused,
    RetryPending,
    AwaitingObservation,
}

internal sealed record VerifiedMapResult(string Sha256, string Status, string Identity, DateTimeOffset? VerifiedUtc);

internal sealed record MapRecheck(string Reason, bool ForceHash);

// UI-owned state only: no process, filesystem, timer or catalog access. The same
// transitions are exercised by the console regression suite, without a window.
internal sealed class MapRow
{
    public static MapRow? RestoreHistory(string document)
    {
        try
        {
            var row = LobbyWatch.Json.Read<MapRow>(document);
            if (
                string.IsNullOrWhiteSpace(row.Path)
                || row.Path.Length > 32767
                || row.Status == null
                || row.Observation == null
                || row.Identity == null
                || row.Seen == null
                || row.Hash == null
                || (row.Hash.Length != 0 && !Digest(row.Hash))
                || row.VerificationReason == null
                || row.VerificationError == null
                || (row.LastVerified != null && (!Digest(row.LastVerified.Sha256) || row.LastVerified.Status == null))
            )
                return null;
            row.RememberVerifiedResult();
            row.Observation = MapFileObservation.PreviouslyObserved;
            return row;
        }
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidDataException)
        {
            return null;
        }
    }

    public string Path { get; set; } = "";
    public string Observation { get; set; } = MapFileObservation.PreviouslyObserved;
    public string Status { get; set; } = "Verification queued";
    public string Hash { get; set; } = "";
    public string Identity { get; set; } = "";
    public string Seen { get; set; } = "";
    public VerifiedMapResult? LastVerified { get; set; }
    public MapVerificationState VerificationState { get; set; }
    public string VerificationReason { get; set; } = "";
    public string VerificationError { get; set; } = "";
    public bool RequiresFullHash { get; set; }

    [JsonIgnore]
    public EvidencePresentation? Display { get; set; }

    [JsonIgnore]
    public string ActivityKey { get; set; } = "";

    [JsonIgnore]
    public bool LocalDiscovery { get; set; }

    [JsonIgnore]
    public string VerifiedActivityKey { get; set; } = "";

    [JsonIgnore]
    public string BoundSha1 { get; set; } = "";

    [JsonIgnore]
    public string BoundSha256 { get; set; } = "";

    [JsonIgnore]
    public string AdvertisementMismatch { get; set; } = "";

    /// <summary>Identity warnings for this file, worked out with its verdict (MainForm.ResolveDisplay).</summary>
    [JsonIgnore]
    public long VersionCheckEpoch { get; set; }

    [JsonIgnore]
    public long? TitleRevision { get; set; }

    [JsonIgnore]
    public MapFlags Flags { get; set; }
    public string Name => System.IO.Path.GetFileName(Path);

    static bool Digest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    [JsonIgnore]
    public bool VerificationPending => VerificationState != MapVerificationState.None;

    [JsonIgnore]
    public bool HistoricalEvidence => !Digest(Hash) && Digest(LastVerified?.Sha256);

    [JsonIgnore]
    public string DetailsHash
    {
        get
        {
            if (Digest(Hash))
                return Hash;
            return Digest(LastVerified?.Sha256) ? LastVerified!.Sha256 : "";
        }
    }

    public bool VerifiedForActivity(string key) =>
        key.Length > 0 && ActivityKey == key && VerifiedActivityKey == key && Digest(Hash) && !VerificationPending;

    [JsonIgnore]
    public string VerificationReasonText => MapVerificationReason.Describe(VerificationReason);

    [JsonIgnore]
    public string VerificationSummary =>
        VerificationState switch
        {
            MapVerificationState.Paused => "Verification paused — waiting for observation to resume",
            MapVerificationState.Checking => "Verification in progress",
            MapVerificationState.RetryPending => "File unreadable or changing — retry pending",
            MapVerificationState.AwaitingObservation => "Verification deferred until the file is observed again",
            MapVerificationState.Queued => "Verification queued",
            _ => "",
        };

    public void RememberVerifiedResult(DateTimeOffset? verifiedUtc = null)
    {
        if (!Digest(Hash))
            return;
        // Legacy history has no verification time; never invent one on load.
        LastVerified = new(
            Hash,
            Status,
            Identity,
            verifiedUtc ?? (LastVerified?.Sha256 == Hash ? LastVerified.VerifiedUtc : null)
        );
    }

    public void BeginVerification(string reason, bool forceHash = false)
    {
        RememberVerifiedResult();
        Hash = "";
        Display = null;
        VerificationReason = reason;
        VerificationError = "";
        RequiresFullHash |= forceHash;
        VerificationState = MapVerificationState.Queued;
        RefreshPendingStatus();
    }

    public MapRecheck? Observe(string identity, string seen)
    {
        bool replaced = Identity.Length > 0 && Identity != identity;
        // A countdown can pause observation and briefly resume it before loading.
        // That is still the same lobby and file, not a loss of verified evidence.
        bool confirmedCurrent =
            VerifiedForActivity(ActivityKey)
            && Identity.Length > 0
            && Identity == identity
            && !MapFileObservation.HasEnded(Observation);
        bool changedActivity = VerifiedActivityKey.Length > 0 && VerifiedActivityKey != ActivityKey;
        bool resumed = Observation != MapFileObservation.HeldOpen && !confirmedCurrent;
        if (replaced || changedActivity || resumed || !Digest(Hash))
        {
            if (replaced || !VerificationPending)
            {
                string reason;
                if (replaced)
                    reason = MapVerificationReason.FileReplaced;
                else if (changedActivity)
                    reason = MapVerificationReason.MapActivityChanged;
                else
                    reason = resumed ? MapVerificationReason.ObservationResumed : MapVerificationReason.MissingHash;
                BeginVerification(reason, replaced);
            }
            if (VerificationState is MapVerificationState.AwaitingObservation or MapVerificationState.Paused)
            {
                VerificationState = MapVerificationState.Queued;
                RefreshPendingStatus();
            }
            Identity = identity;
            Observation = MapFileObservation.HeldOpen;
            Seen = seen;
            // Repeated observations must not invalidate an in-flight generation.
            return new(VerificationReason, (replaced || resumed) && RequiresFullHash);
        }
        Identity = identity;
        Observation = MapFileObservation.HeldOpen;
        Seen = seen;
        return null;
    }

    public void PauseObservation(string label = MapFileObservation.Paused)
    {
        Observation = label;
        SetVerificationAvailability(false);
    }

    public void LoseObservation(bool complete)
    {
        Observation = complete ? MapFileObservation.NoLongerObserved : MapFileObservation.Uncertain;
        if (complete && VerificationPending)
        {
            VerificationState = MapVerificationState.AwaitingObservation;
            RefreshPendingStatus();
        }
    }

    public void SetVerificationAvailability(bool allowed)
    {
        if (!VerificationPending || VerificationState == MapVerificationState.AwaitingObservation)
            return;
        var previous = VerificationState;
        if (!allowed)
            VerificationState = MapVerificationState.Paused;
        else if (VerificationState == MapVerificationState.Paused)
            VerificationState = MapVerificationState.Queued;
        if (previous != VerificationState)
            RefreshPendingStatus();
    }

    public void EndActivity()
    {
        ActivityKey = "";
        LocalDiscovery = false;
        VerifiedActivityKey = "";
        BoundSha1 = "";
        BoundSha256 = "";
        AdvertisementMismatch = "";
        Display = null;
        LoseObservation(true);
        // Selection ended; Warcraft may still keep background handles open.
        Observation = MapFileObservation.PreviouslyObserved;
    }

    public void StartVerification()
    {
        VerificationState = MapVerificationState.Checking;
        RefreshPendingStatus();
    }

    public void InterruptVerification(bool allowed)
    {
        // Cancelling a background metadata probe must not create pending state
        // for a row whose completed verification was never invalidated.
        if (!VerificationPending && Digest(Hash))
            return;
        if (VerificationState == MapVerificationState.AwaitingObservation)
            return;
        VerificationState = allowed ? MapVerificationState.Queued : MapVerificationState.Paused;
        RefreshPendingStatus();
    }

    public void FailVerification(string error, bool allowed)
    {
        if (VerificationState == MapVerificationState.AwaitingObservation)
            return;
        if (!VerificationPending)
            BeginVerification(MapVerificationReason.VerificationFailed);
        VerificationError = error.Length <= 2048 ? error : error[..2048];
        VerificationState = allowed ? MapVerificationState.RetryPending : MapVerificationState.Paused;
        RefreshPendingStatus();
    }

    public void AcceptVerification(DateTimeOffset verifiedUtc)
    {
        if (!Digest(Hash))
            throw new InvalidOperationException("An accepted result needs a SHA-256.");
        VerificationState = MapVerificationState.None;
        VerificationReason = "";
        VerificationError = "";
        RequiresFullHash = false;
        VerifiedActivityKey = ActivityKey;
        RememberVerifiedResult(verifiedUtc);
    }

    public string DetailsHeader(string? caption = null)
    {
        bool paused = Observation is MapFileObservation.Paused or MapFileObservation.MonitoringPaused;
        bool inactive = MapFileObservation.HasEnded(Observation);
        string label = HistoricalEvidence || paused || inactive ? "Last verified SHA-256" : "SHA-256";
        string digest = DetailsHash.Length == 64 ? DetailsHash : "No verification completed";
        string scope = "";
        if (HistoricalEvidence)
            scope =
                "Source and scan evidence below describe the previously verified bytes. The current file has not been reverified.\r\n";
        else if (paused)
            scope = Digest(Hash)
                ? "This map was verified before observation paused. No new file check is needed just because the game started.\r\n"
                : "No local verification has completed. File checks resume when observation resumes.\r\n";
        else if (inactive)
            scope = "Saved result from a previous observation.\r\n";
        string time = LastVerified?.VerifiedUtc is { } at
            ? $"Last verified: {at.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}\r\n"
            : "";
        return $"{Path}\r\n{Observation}\r\n{caption ?? Status}\r\n{label}: {digest}\r\n{time}{scope}"
            + (VerificationPending ? "Why another file check: " + VerificationReasonText + "\r\n" : "")
            + (VerificationError.Length > 0 ? "Last verification error: " + VerificationError + "\r\n" : "")
            + "\r\n";
    }

    void RefreshPendingStatus()
    {
        if (!VerificationPending)
            return;
        string previous = HistoricalEvidence ? "Previously verified: " + LastVerified!.Status + " · " : "";
        Status = previous + (RequiresFullHash ? "File change reported; " : "") + VerificationSummary;
    }
}
