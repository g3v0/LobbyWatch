using LobbyWatch;

internal static partial class Program
{
    static void PreviewHandles(Control control)
    {
        _ = control.Handle;
        foreach (Control child in control.Controls)
            PreviewHandles(child);
        control.PerformLayout();
    }

    static IReadOnlyDictionary<string, SelectedLobbyDisplay> BadgeScenes()
    {
        var unknown = new SelectedLobbyDisplay("Sample Lobby", "Unknown map", "", "#697C95", true)
        {
            MapName = "Sample Crossing",
            HostName = "SampleBirch#3100",
            Browsing = true,
            Unclassified = true,
        };
        var verified = unknown with
        {
            Body = "Official release (Verified)",
            Color = CategoryPresentationSettings.Default(MapDisplayCategory.Trusted).ColorRgb,
            Category = MapDisplayCategory.Trusted,
            Unclassified = false,
            Strong = true,
        };
        return new Dictionary<string, SelectedLobbyDisplay>
        {
            ["official-verified"] = verified,
            ["official-advertised"] = verified with
            {
                Body = "Official release (Advertised)",
                Activity = "Not on this PC yet",
                Color = CompactMapStatus.Faded(verified.Color),
                Strong = false,
            },
            ["known-cheat"] = unknown with
            {
                Body = "Known cheat (Advertised)",
                Color = "#C62828",
                Category = MapDisplayCategory.KnownCheat,
                Activity = "Not on this PC yet",
                Unclassified = false,
            },
            ["unknown"] = unknown,
            ["unknown-suspicious"] = unknown with
            {
                Body = CompactMapStatus.SuspiciousCaption,
                Color = CompactMapStatus.FakeMapRgb,
                Flags = MapFlags.OfficialNameDifferentHash | MapFlags.SameNameDifferentFile,
                Activity = "Not on this PC yet",
            },
            ["wrong-file-in-use"] = verified with { Flags = MapFlags.NotTheAdvertisedFile },
            ["waiting-for-hash"] = unknown with { Activity = "Waiting for hash" },
        };
    }

    static void CheckChipPaint(Control surface, MapFlags expected = MapFlags.None, bool compact = false)
    {
        var warnings = new List<MapFlags>();
        int chips = 0;
        WardChip.ObservePaint = (flag, font, box, dpi) =>
        {
            if (!font.Equals(WardChip.FontFor(flag)) || box.Height + 1 != WardChip.Height(dpi, compact))
                throw new InvalidOperationException("Chip geometry on " + surface.Name);
            if (flag != MapFlags.None)
                warnings.Add(flag);
            chips++;
        };
        try
        {
            using var bitmap = new Bitmap(surface.Width, surface.Height);
            surface.DrawToBitmap(bitmap, new(Point.Empty, surface.Size));
        }
        finally
        {
            WardChip.ObservePaint = null;
        }
        var expectedWarnings = MapFlagText.Each(MapFlagText.Primary(expected));
        if (chips == 0 || !warnings.SequenceEqual(expectedWarnings))
            throw new InvalidOperationException(
                $"Unexpected chip paints on {surface.Name}: {chips} chips, warnings [{string.Join(", ", warnings)}], expected [{string.Join(", ", expectedWarnings)}]"
            );
    }

    static void BadgeLayoutSmoke(string destination)
    {
        string output = Path.GetFullPath(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        int checks = 0;
        var frames = new List<object>();
        nint foreground = GetForegroundWindow();
        try
        {
            foreach (var (name, display) in BadgeScenes())
            {
                using var form = new StatusDisplayForm();
                form.Render(display);
                PreviewHandles(form);
                void Check(bool ok, string detail)
                {
                    if (!ok)
                        throw new Exception(name + ": " + detail);
                    checks++;
                }
                if (name == "official-verified")
                {
                    var panel = form.Controls.Find("DisplayResultIcon", true).Single().Parent!;
                    int height = panel.Height;
                    bool redrawn = false;
                    panel.Invalidated += (_, e) => redrawn |= e.InvalidRect.Contains(panel.ClientRectangle);
                    form.Render(BadgeScenes()["unknown-suspicious"]);
                    Check(panel.Height > height && redrawn, "A new warning clears the previous desktop badge border");
                    form.Render(display);
                }
                var labels = form.Controls.OfType<Panel>().SelectMany(p => p.Controls.OfType<Label>()).ToArray();
                var mismatch = name == "wrong-file-in-use";
                if (mismatch)
                    Check(
                        labels.OfType<WardPill>().All(l => l.Text != display.Body),
                        "No competing verified pill during a file mismatch"
                    );
                var verdict = labels
                    .OfType<WardPill>()
                    .Single(l => mismatch ? l.Flag == MapFlags.NotTheAdvertisedFile : l.Text == display.Body);
                var active = labels.Where(l => l.Text.Length > 0).ToArray();
                Check(
                    !form.Visible && !form.ContainsFocus && GetForegroundWindow() == foreground,
                    "hidden fixture kept focus"
                );
                Check(active.All(l => !l.Text.Contains(" · ") && !l.Text.Contains('\n')), "one fact per drawn label");
                var expected = name switch
                {
                    "known-cheat" => AppTheme.Danger,
                    "official-verified" => AppTheme.Good,
                    "wrong-file-in-use" => AppTheme.Danger,
                    "official-advertised" => Color.FromArgb(135, 186, 158),
                    _ => StatusDisplayForm.ParseColor(display.Color),
                };
                if (display.Suspicious)
                    Check(verdict.Symbol == WardIcon.Warning, "a fake map uses the alert icon");
                Check(
                    verdict.ForeColor == expected && WardChip.Ink(verdict.ForeColor) != AppTheme.Inset,
                    "verdict outline and visible lettering"
                );
                Check(
                    labels.Single(l => l.Text == display.Title).ForeColor == AppTheme.Ink
                        && labels.OfType<WardText>().Single(l => l.Name == "DisplayMapName").Runs
                            is [{ Role: TextRole.Label }, { Role: TextRole.Value }]
                        && labels.OfType<WardText>().Single(l => l.Name == "DisplayHost").Runs
                            is [
                                { Text: "Host:", Role: TextRole.Label },
                                { Text: "SampleBirch", Role: TextRole.Name },
                                { Text: "#3100", Role: TextRole.Tag },
                            ],
                    "the label, name and discriminator have distinct roles"
                );
                var labelStyle = AppTheme.RunStyle(TextRole.Label);
                Check(
                    labelStyle.Font.Bold
                        && labelStyle.Color == Color.FromArgb(151, 197, 233)
                        && labelStyle.Color != AppTheme.RunStyle(TextRole.Value).Color
                        && WardText.Measure([new("Map:", TextRole.Label)])
                            >= TextRenderer
                                .MeasureText(
                                    "Map:",
                                    labelStyle.Font,
                                    Size.Empty,
                                    TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding
                                )
                                .Width
                                + AppTheme.Body.Height / 2
                        && labels.OfType<WardText>().Single(l => l.Name == "DisplayMapName").Runs[0].Text == "Map:",
                    "fact labels are bold blue with a colon before the value"
                );
                Check(
                    active
                        .OfType<WardPill>()
                        .All(p => p.Font.Equals(WardChip.FontFor(p.Flag)) && p.Height == WardChip.Height(p.DeviceDpi)),
                    "all visible chips use their badge font and the shared height"
                );
                var primary = MapFlagText.Primary(display.Flags);
                if (name == "wrong-file-in-use")
                {
                    Control icon = form.Controls.Find("DisplayResultIcon", true).Single();
                    Check(
                        icon.ForeColor == AppTheme.Danger && icon is WardSymbol { Symbol: WardIcon.Warning },
                        "A different file in use takes priority on the large badge icon"
                    );
                    using var card = new CurrentMapCard();
                    card.Render(display);
                    var emblem = Descendants(card).OfType<WardSymbol>().Single();
                    Check(
                        emblem.Symbol == WardIcon.Warning
                            && emblem.ForeColor == AppTheme.Danger
                            && card.Controls.Find("HighlightedLobby", true).Single().Text.Length == 0,
                        "The current map has only the active mismatch headline"
                    );
                    card.Render(BadgeScenes()["official-verified"]);
                    Check(
                        emblem.Symbol != WardIcon.Warning && emblem.ForeColor != AppTheme.Danger,
                        "The mismatch warning clears when the file in use changes"
                    );
                }
                Check(
                    active.OfType<WardPill>().Count(p => p.Flag != MapFlags.None) == (primary == MapFlags.None ? 0 : 1),
                    "at most one warning"
                );
                if (primary != MapFlags.None)
                {
                    var flag = primary;
                    var warning = active.OfType<WardPill>().Single(p => p.Flag == flag);
                    var ink = flag == MapFlags.SameNameDifferentFile ? AppTheme.Info : AppTheme.Danger;
                    Check(
                        warning.Text == MapFlagText.Headline(flag) && warning.ForeColor == ink,
                        "separate warning control and headline ink for " + flag
                    );
                }
                Check(
                    active.All(l => l.Parent!.ClientRectangle.Contains(l.Bounds))
                        && active.All(l => active.All(other => other == l || !other.Bounds.IntersectsWith(l.Bounds))),
                    "lines fit without overlap"
                );
                CheckChipPaint(form, display.Flags);
                string file = "badge-" + name;
                using var picture = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(picture, new Rectangle(Point.Empty, form.Size));
                picture.Save(Path.Combine(Path.GetDirectoryName(output)!, file + ".png"));
                frames.Add(
                    new
                    {
                        name = file,
                        display.Title,
                        display.Body,
                        display.Activity,
                    }
                );
            }
            File.WriteAllText(
                output,
                Json.Write(
                    new
                    {
                        passed = true,
                        checks,
                        game_access = false,
                        window_shown = false,
                        frames,
                    }
                )
            );
        }
        catch (Exception error)
        {
            Environment.ExitCode = 1;
            File.WriteAllText(
                output,
                Json.Write(
                    new
                    {
                        passed = false,
                        checks,
                        error = error.ToString(),
                    }
                )
            );
        }
    }
}
