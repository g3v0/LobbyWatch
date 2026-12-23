using System.Drawing;

namespace Wc3.SimpleApi;

internal sealed partial class CefLobbyViewport
{
    // The options pane scrolls independently of the list. Its first setting can
    // still show the old host during a selection change. Bind the displayed
    // value as well as the selection, without depending on a translated label.
    LobbyHostField? SelectedHost(CefSelectionLayout.Owner owner, int selected, DateTimeOffset now, SizeF view)
    {
        try
        {
            if (CefV8.Smi(CefV8.Required(owner.Values, "selectedGameId")) != selected)
                return null;
            var first = MeasureHost(owner.Component);
            if (first.Surface.View != view || !first.Surface.Bounds.Contains(first.Value))
                return null;
            var selection = CefSelectionLayout.ReadListing(v, owner, now)?.Observation;
            if (
                selection == null
                || selection.ListingId != selected
                || selection.Host != first.Host
                || MeasureHost(owner.Component) != first
                || Property(owner.Component, "state") != owner.ValuesPointer
                || CefV8.Smi(Property(owner.ValuesPointer, "selectedGameId")) != selected
            )
                return null;
            return new(selection, first.Value, first.Surface.Bounds);
        }
        catch (Exception error) when (error is CefReadRejected or System.Text.DecoderFallbackException)
        {
            // A missing, changing or unsupported panel cannot retire stable list rows.
            R.Check();
            return null;
        }
    }

    (ulong Options, ulong Setting, ulong Field, Surface Surface, RectangleF Value, string Host) MeasureHost(
        uint component
    )
    {
        string? Class(ulong node)
        {
            var attrs = CefV8.Required(v.Properties(Wrapper(node), preactAttributes: true), "@preactattr");
            return v.String(Property(attrs, "className"))?.Trim();
        }
        ulong options = Node(Property(component, "base"));
        foreach (int index in menu.LobbyOptions)
            options = Child(options, index);
        Require(Class(options) == "ImgDetails-Options");
        var surface = ReadSurface(options, allowUnscrollable: true);
        ulong section = Child(options, 0);
        if (Class(section) == "ImgDetails-DetailsFrame-BottomFade")
            section = Child(options, 1);
        Require(Class(section) == "ImgDetails-OptionsSection");
        ulong setting = Child(section, 0),
            field = Child(setting, 1);
        Require(Class(setting) == "ImgDetails-GameSettings" && Class(field) == "ImgDetails-GameSettingsValue");
        uint props = Property(Property(Wrapper(setting), "_component"), "props");
        string host = v.String(Property(props, "value")) ?? "";
        var row = Box(section).Frame;
        var pair = Box(setting).Frame;
        var value = Box(field).Frame;
        Require(
            new RectangleF(PointF.Empty, row.Size).Contains(pair)
                && new RectangleF(PointF.Empty, pair.Size).Contains(value)
        );
        value.Offset(
            surface.Bounds.Left + row.Left + pair.Left,
            surface.Bounds.Top + row.Top + pair.Top - surface.Scroll
        );
        return (options, setting, field, surface, value, host);
    }
}
