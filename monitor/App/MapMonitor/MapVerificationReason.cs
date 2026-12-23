// Codes written to map-file history. Older or unfamiliar codes use the
// generic explanation and stay out of routine history grouping.
internal static class MapVerificationReason
{
    public const string FileReplaced = "file_replaced";
    public const string WatcherMapChange = "watcher_map_change";
    public const string WatcherOverflow = "watcher_overflow";
    public const string WatcherAliasOrMetadataChange = "watcher_alias_or_metadata_change";
    public const string DownloadChanged = "download_changed";
    public const string FileMetadataChanged = "file_metadata_changed";
    public const string ObservationResumed = "observation_resumed";
    public const string MapActivityChanged = "map_activity_changed";
    public const string LocalMapDiscovered = "local_map_discovered";
    public const string VerificationFailed = "verification_failed";
    public const string MissingHash = "missing_hash";

    public static bool IsRoutineRecheck(string reason) =>
        reason is LocalMapDiscovered or MapActivityChanged or ObservationResumed;

    public static string Describe(string reason) =>
        reason switch
        {
            FileReplaced => "The file at this path was replaced.",
            WatcherMapChange or DownloadChanged => "A change was reported for this map file.",
            WatcherOverflow => "Folder notifications were missed, so the file needs checking again.",
            FileMetadataChanged or WatcherAliasOrMetadataChange =>
                "The file identity, size or timestamps need checking again.",
            ObservationResumed => "The file was observed again after a gap.",
            MapActivityChanged or LocalMapDiscovered => "The map needs verification for this lobby.",
            VerificationFailed => "The previous file check could not finish.",
            _ => "The current map file has not been verified.",
        };
}
