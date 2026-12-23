namespace LobbyWatch;

/// <summary>Shared hexadecimal digest validation for SHA-1 (40) and SHA-256 (64) strings.</summary>
public static class Digests
{
    public const int Sha1Length = 40;
    public const int Sha256Length = 64;

    public static bool IsHex(string? value, int length) => value?.Length == length && value.All(char.IsAsciiHexDigit);

    public static bool IsLowerHex(string? value, int length) =>
        value?.Length == length && value.All(char.IsAsciiHexDigitLower);

    public static bool IsSha1(string? value) => IsHex(value, Sha1Length);

    public static bool IsSha256(string? value) => IsHex(value, Sha256Length);

    public static bool IsLowerSha1(string? value) => IsLowerHex(value, Sha1Length);

    public static bool IsLowerSha256(string? value) => IsLowerHex(value, Sha256Length);
}
