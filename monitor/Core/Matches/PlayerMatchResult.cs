namespace LobbyWatch;

/// <summary>Personal result labels used by scoreboards, match reviews and local rating history.</summary>
public static class PlayerMatchResult
{
    public const string Win = "Win";
    public const string Loss = "Loss";
    public const string Draw = "Draw";
    public const string Ignored = "Ignored";
    public const string Unresolved = "Unresolved";

    public static bool IsWinOrLoss(string? result) => result is Win or Loss;

    public static bool IsKnown(string? result) => result is Win or Loss or Draw;
}
