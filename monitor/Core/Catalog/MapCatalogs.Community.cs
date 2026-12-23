using System.Text.Json;

namespace LobbyWatch;

public sealed partial class MapCatalogs
{
    // Accept a shared personal export or a versioned list. Never deserialize a community
    // document into ReviewedDefinitions or pass its digest pairs to the identity resolver.
    sealed record Claim(
        string Name,
        string Sha256,
        string Classification,
        string Version = "",
        string Source = "",
        string Notes = "",
        string Sha1 = "",
        string Family = "",
        string Publisher = "",
        string? DownloadUrl = null,
        DateTime? LatestCheckedUtc = null,
        string? SeriesId = null,
        string? Edition = null,
        string? Tileset = null,
        DateOnly? ReleasedOn = null
    );

    // A raw public catalog can be subscribed to as a community list. Ignore all
    // series settings and never use them for links, trust or automatic updates.
    sealed record CommunityDocument(
        int SchemaVersion,
        List<Claim> Entries,
        int? Revision = null,
        JsonElement? Series = null
    );

    sealed class CommunityCache
    {
        readonly string file;
        CommunityDocument? document;
        DateTime retry;
        public DateTime CheckedUtc { get; private set; }
        public string Error { get; private set; } = "";
        public CheckSchedule Schedule { get; set; } = CheckSchedule.Community;
        public DateTime? Next => Schedule.Next(CheckedUtc, retry);
        public bool Due => DateTime.UtcNow >= Next;
        public int? Revision => document?.Revision;
        public IReadOnlyList<Claim> Entries => document?.Entries ?? [];
        ILookup<string, Claim>? byHash;

        public IEnumerable<Claim> Matches(string sha256) =>
            (byHash ??= Entries.ToLookup(e => e.Sha256, StringComparer.OrdinalIgnoreCase))[sha256];

        public CommunityCache(string path)
        {
            file = path;
            try
            {
                using var saved = StoredFile.OpenReadIfPresent(path);
                if (saved == null)
                    return;
                if (saved.Length > ReviewedDefinitions.MaxBytes)
                    throw new InvalidDataException();
                var bytes = new byte[saved.Length];
                saved.ReadExactly(bytes);
                document = Parse(bytes);
                var written = File.GetLastWriteTimeUtc(path);
                if (written <= DateTime.UtcNow)
                    CheckedUtc = written;
            }
            catch (Exception e)
                when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                Error = "The cached community list could not be read. Check for updates to retry.";
            }
        }

        static CommunityDocument Parse(byte[] bytes)
        {
            var next = JsonSerializer.Deserialize<CommunityDocument>(bytes, Strict);
            if (
                next is not { SchemaVersion: 1 or 2 or 3, Entries.Count: <= 10000 }
                || next.Revision is <= 0
                || (next.SchemaVersion == 1 ? next.Series != null : next.Series?.ValueKind != JsonValueKind.Array)
            )
                throw new InvalidDataException("Unsupported community catalog format or revision.");
            var keys = new HashSet<(string, string)>();
            foreach (var entry in next.Entries)
            {
                const string invalid = "Invalid or duplicate community catalog entry.";
                if (entry == null || !ValidClaim(entry))
                    throw new InvalidDataException(invalid);
                if (!keys.Add((entry.Sha256.ToLowerInvariant(), entry.Classification)))
                    throw new InvalidDataException(invalid);
            }
            return next;
        }

        static bool ValidClaim(Claim entry)
        {
            static bool Field(string? text, int limit) =>
                text != null && text.Length <= limit && !text.Any(char.IsControl);

            if (!Field(entry.Name, 512) || string.IsNullOrWhiteSpace(entry.Name))
                return false;
            if (!Field(entry.Version, 512) || !Field(entry.Publisher, 128) || !Field(entry.Family, 128))
                return false;
            if (!Field(entry.Source, 2048) || entry.Notes is not { Length: <= 8192 })
                return false;
            if (entry.DownloadUrl != null && !CanOpen(entry.DownloadUrl))
                return false;

            if (
                entry.Classification
                is not ("trusted_release" or "personal_trust" or "known_cheat" or "unofficial_variant")
            )
                return false;
            if (!Digests.IsSha256(entry.Sha256))
                return false;
            return entry.Sha1 == "" || Digests.IsSha1(entry.Sha1);
        }

        public async Task Update(OfficialSources official, string address, CancellationToken token)
        {
            retry = DateTime.UtcNow.AddMinutes(15);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                var bytes = await official.DownloadCatalog(new Uri(address), timeout.Token);
                var next = await Task.Run(() => Parse(bytes), timeout.Token);
                if (
                    Revision is int prior
                    && (
                        next.Revision == null
                        || next.Revision < prior
                        || next.Revision == prior && !next.Entries.SequenceEqual(Entries)
                    )
                )
                    throw new InvalidDataException(
                        "The community revision went backwards or changed without a new number."
                    );
                await StoredFile.ReplaceAsync(file, bytes, timeout.Token);
                document = next;
                byHash = null;
                CheckedUtc = DateTime.UtcNow;
                Error = "";
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                Error = "The request timed out.";
            }
            catch (JsonException)
            {
                Error = "Expected a supported JSON catalog with an entries array.";
            }
            catch (Exception e)
                when (e is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Error = e.Message;
            }
        }
    }
}
