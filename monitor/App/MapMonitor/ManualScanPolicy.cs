internal static class ManualScanPolicy
{
    public static bool CanPresent(MapRow row, string scannedSha256) =>
        row.ActivityKey.Length == 0
        || (
            !row.VerificationPending
            && row.Hash == scannedSha256
            && (!row.LocalDiscovery || row.VerifiedActivityKey == row.ActivityKey)
        );
}
