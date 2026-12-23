namespace LobbyWatch;

/// <summary>Verdict codes retained for compatibility with saved reports.</summary>
public static class ScanVerdict
{
    public const string KnownPackMatch = "known_pack_match";
    public const string NoMatchCaption = "No signature match";
    public const string SlotDamageModifier = "slot_damage_modifier";
    public const string SlotDamageCaption = "Slot damage modifier";
    public const string CheatLikeCommands = "cheat_like_commands";
    public const string ProbablePackVariant = "probable_pack_variant";
    public const string ReviewMarkers = "review_markers";
    public const string NoKnownSignatureMatch = "no_known_signature_match";
    public const string PartialNoKnownSignatureMatch = "partial_no_known_signature_match";
    public const string ScanError = "scan_error";
}
