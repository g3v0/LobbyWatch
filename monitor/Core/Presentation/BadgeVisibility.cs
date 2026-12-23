using System.Text.Json.Serialization;

namespace LobbyWatch;

[JsonConverter(typeof(JsonStringEnumConverter<BadgeMode>))]
public enum BadgeMode
{
    Brief,
    WhileBrowsing,
    Never,
}

public enum BadgeTarget
{
    Hidden,
    Shown,
    FadeOut,
}

public sealed class BadgeVisibility
{
    (long Stay, string? Highlight, MapDisplayCategory Category, string Verdict, MapFlags Flags, bool Pending)? previous;
    DateTimeOffset lastChange;

    public BadgeTarget Update(
        MenuSnapshot menu,
        string? highlight,
        MapDisplayCategory category,
        string verdict,
        MapFlags flags,
        BadgeMode mode,
        bool foreground,
        bool hudOpen,
        int durationSeconds,
        DateTimeOffset now,
        bool hudShowsCard = false
    )
    {
        bool lobby = menu.Phase == MenuPhase.Lobby && menu.LobbyStay != 0;
        bool active = lobby || menu.Phase == MenuPhase.Browser && highlight != null;
        if (active)
        {
            var next = (
                lobby ? menu.LobbyStay : 0,
                lobby ? null : highlight,
                category,
                verdict,
                flags,
                lobby && menu.LobbyPending
            );
            if (previous != next)
            {
                previous = next;
                lastChange = now;
            }
        }
        else
            previous = null;
        if (hudOpen)
            return hudShowsCard ? BadgeTarget.Hidden : BadgeTarget.Shown;
        if (!active || !foreground || mode == BadgeMode.Never)
            return BadgeTarget.Hidden;
        return mode == BadgeMode.WhileBrowsing || now - lastChange < TimeSpan.FromSeconds(durationSeconds)
            ? BadgeTarget.Shown
            : BadgeTarget.FadeOut;
    }
}
