using LobbyWatch;

internal static partial class Program
{
    static void CheckHashWarningLayout(Action<bool, string> assert)
    {
        using var frame = new Form { ClientSize = new Size(630, 280), ShowInTaskbar = false };
        using var card = new CurrentMapCard();
        frame.Controls.Add(card);
        var display = new SelectedLobbyDisplay(
            "Fixture selected lobby",
            CompactMapStatus.SuspiciousCaption,
            "Fixture publisher evidence",
            CompactMapStatus.FakeMapRgb,
            true
        )
        {
            MapName = "Fixture Crossing",
            HostName = "Fixture host",
            SavedAs = "Fixture~1.w3x",
            Activity = "Checks paused",
            Flags = MapFlags.OfficialNameDifferentHash | MapFlags.SameNameDifferentFile,
        };
        frame.Show();
        Application.DoEvents();
        var map = (StatusFact)card.Controls.Find("Map", true).Single();
        var host = (StatusFact)card.Controls.Find("Host", true).Single();
        var verdict = card.Controls.Find("HighlightedLobby", true).Single();
        Rectangle ScreenBounds(Control control) => control.RectangleToScreen(control.ClientRectangle);

        foreach (
            var (width, compact, name) in new[]
            {
                (630, false, display.MapName),
                (390, true, string.Concat(Enumerable.Repeat("Fixture crossing ", 24))),
                (390, true, ""),
            }
        )
        {
            frame.ClientSize = new Size(width, 280);
            card.SetCompact(compact);
            card.Render(display with { MapName = name });
            PreviewHandles(frame);

            var strip = card.Controls.Find("CurrentMapFlags", true).OfType<WardFlags>().Single();
            var pill = strip.Controls.Find("MapFlag0", true).OfType<WardPill>().Single();
            Rectangle mapBounds = ScreenBounds(map),
                hostBounds = ScreenBounds(host),
                pillBounds = ScreenBounds(pill);
            assert(
                pillBounds.Top >= hostBounds.Top
                    && pillBounds.Bottom <= hostBounds.Bottom
                    && pillBounds.Right <= hostBounds.Left
                    && !pillBounds.IntersectsWith(ScreenBounds(verdict))
                    && (
                        name.Length == 0
                        || mapBounds.Right <= pillBounds.Left
                            && pillBounds.Top >= mapBounds.Top
                            && pillBounds.Bottom <= mapBounds.Bottom
                    ),
                "The hash warning is beside the Map fact before Host, separate from the verdict, at width " + width
            );
            assert(
                pill.Visible
                    && pillBounds.Width >= pill.NeededWidth
                    && ScreenBounds(card).Contains(pillBounds)
                    && strip.Shown.Length == 1
                    && pill.Text == MapFlagText.HashFailure
                    && map.AccessibleDescription == name
                    && pill.AccessibilityObject.Name == MapFlagText.HashFailure
                    && pill.AccessibilityObject.Description?.Contains(MapFlagText.OfficialName) == true
                    && ControlHelp.DetailFor(pill) == MapFlagText.OfficialName,
                "The whole warning and its publisher context remain accessible beside the complete map name"
            );
        }

        card.Render(display);
        var painted = new List<float>();
        var previous = WardChip.ObservePaint;
        WardChip.ObservePaint = (flag, font, _, _) =>
        {
            if (flag == MapFlags.OfficialNameDifferentHash)
                painted.Add(font.SizeInPoints);
        };
        try
        {
            using var image = new Bitmap(card.Width, card.Height);
            card.DrawToBitmap(image, new Rectangle(Point.Empty, card.Size));
        }
        finally
        {
            WardChip.ObservePaint = previous;
        }
        assert(
            painted.Count == 1 && painted[0] < AppTheme.ChipFont.SizeInPoints && painted[0] >= 8,
            "The card paints exactly one smaller but readable hash warning"
        );

        foreach (
            var (flags, text) in new[]
            {
                (display.Flags | MapFlags.NotTheAdvertisedFile, "Wrong file in use"),
                (MapFlags.SameNameDifferentFile, MapFlagText.SameName),
            }
        )
        {
            frame.ClientSize = new Size(630, 280);
            card.SetCompact(false);
            card.Render(display with { Flags = flags });
            var strip = card.Controls.Find("CurrentMapFlags", true).OfType<WardFlags>().Single();
            assert(
                strip.Shown.Single().Text == text
                    && (
                        flags.HasFlag(MapFlags.NotTheAdvertisedFile)
                            ? !verdict.Visible && strip.Visible
                            : verdict.Visible && ScreenBounds(strip).Top == ScreenBounds(verdict).Top
                    ),
                "Other primary warnings stay on the verdict line"
            );
        }
    }
}
