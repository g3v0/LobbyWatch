using LobbyWatch;

internal static class ScanPresentation
{
    public static (string Summary, WardIcon Icon) Describe(string? verdict) =>
        verdict switch
        {
            ScanVerdict.KnownPackMatch => ("Known cheat pack found", WardIcon.Warning),
            ScanVerdict.CheatLikeCommands => ("Cheat-like commands", WardIcon.Review),
            ScanVerdict.ProbablePackVariant or ScanVerdict.ReviewMarkers => ("Possible cheat pack", WardIcon.Review),
            ScanVerdict.NoKnownSignatureMatch => (ScanVerdict.NoMatchCaption, WardIcon.Search),
            ScanVerdict.SlotDamageModifier => (ScanVerdict.SlotDamageCaption, WardIcon.Review),
            ScanVerdict.PartialNoKnownSignatureMatch => ("Partly scanned", WardIcon.Dash),
            ScanVerdict.ScanError => ("Scan incomplete", WardIcon.Cross),
            null => ("Not scanned", WardIcon.Dash),
            _ => ("Review the saved scan report", WardIcon.Dash),
        };
}
