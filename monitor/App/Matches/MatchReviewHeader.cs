using LobbyWatch;

internal sealed class MatchReviewHeader : Panel
{
    readonly Label title = AppTheme.Label("", AppTheme.Brand);
    readonly WardPill outcome = new() { Symbol = WardIcon.Matches };
    readonly WardPill standing = new() { Symbol = WardIcon.Matches };
    readonly WardPill review = new() { Symbol = WardIcon.Warning, ForeColor = AppTheme.Warning };
    readonly WardPill source = new() { Symbol = WardIcon.Source };
    readonly StatusFacts facts = new(
        ("Map", WardIcon.Map),
        ("Host", WardIcon.Players),
        ("Date", WardIcon.Clock),
        ("Duration", WardIcon.Clock)
    )
    {
        HostIndex = 1,
    };

    sealed record Header(
        string Title,
        string Outcome,
        string Map,
        string Host,
        DateTimeOffset? Date,
        string Source,
        string CountStatus,
        bool Held,
        bool DiscardedMap,
        string? MapMismatch,
        string Duration
    );

    Header? last;

    internal MatchReviewHeader()
    {
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        Controls.AddRange([title, outcome, standing, review, source, facts]);
        foreach (Control child in Controls)
            child.Dock = DockStyle.None;
    }

    internal void Render(MatchReviewView? view, string duration = "")
    {
        string countStatus = view switch
        {
            null => "",
            { DiscardedMap: true } => "",
            { Counted: false, MapMismatch: not null } => "Not counted",
            { Counted: false, NeedsMapReview: true } => "",
            { Counted: false } => "Not counted",
            { Draw: true } => "Personal results counted",
            _ => "Counted",
        };
        var next = new Header(
            view?.Map ?? "Select a match",
            view is { ShortRecording: true } or { MapMismatch: not null, Result: "Ignored" } ? "" : view?.Result ?? "",
            view?.MapName ?? "",
            view?.HostName ?? "",
            view?.Date,
            view is { ShortRecording: true } ? "Under 2 min" : view?.Source ?? "",
            countStatus,
            view?.NeedsMapReview ?? false,
            view?.DiscardedMap ?? false,
            view?.MapMismatch,
            duration
        );
        if (last == next)
            return;
        last = next;
        title.Text = CompactMapStatus.SafeText(next.Title, int.MaxValue);
        outcome.Text = next.Outcome;
        outcome.ForeColor = next.DiscardedMap ? AppTheme.Danger : MatchOverview.OutcomeColor(next.Outcome);
        standing.Text = next.CountStatus;
        review.Text =
            next.MapMismatch != null ? MapFlagText.Fraudulent
            : next.Held ? (next.CountStatus.Length == 0 ? "Held for map review" : "Map needs review")
            : "";
        review.ForeColor = next.MapMismatch != null ? AppTheme.FakeMap : AppTheme.Warning;
        source.Text = next.Source;
        source.ForeColor = next.DiscardedMap ? AppTheme.Danger : AppTheme.Muted;
        foreach (var line in new Label[] { title, outcome, standing, review, source })
        {
            line.SetVisible(line.Text.Length > 0);
            ControlHelp.SetDetail(line, line == review ? next.MapMismatch ?? line.Text : line.Text);
        }
        facts.ShowFacts(next.Map, next.Host, view?.Date?.ToLocalTime().ToString("g") ?? "", duration);
        PerformLayout();
    }

    int needed;

    public override Size GetPreferredSize(Size proposedSize) =>
        new(
            1,
            needed > 0
                ? needed
                : WardText.LineHeight(AppTheme.Brand)
                    + WardText.LineHeight(AppTheme.Strong)
                    + WardText.LineHeight(AppTheme.Small)
                    + LogicalToDeviceUnits(30)
        );

    // Nothing here is cut short to fit: a chip that does not fit beside the result
    // goes to the next line, and the facts take as many lines as they need. The
    // Matches page shows this header in a panel a third the width of the review window.
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (facts == null)
            return;
        int width = ClientSize.Width,
            gap = LogicalToDeviceUnits(6);
        if (width <= 0)
            return;
        title.SetBounds(0, 0, width, WardText.LineHeight(title.Font) + gap);
        int y = title.Bottom,
            h = WardChip.Height(DeviceDpi);
        int resultWidth = outcome.Text.Length == 0 ? 0 : Math.Min(outcome.NeededWidth, width);
        outcome.SetBounds(0, y, resultWidth, h);
        int left = resultWidth == 0 ? 0 : resultWidth + gap;
        foreach (var chip in new[] { standing, review, source }.Where(p => p.Text.Length > 0))
        {
            int w = Math.Min(chip.NeededWidth, width);
            if (left > 0 && left + w > width)
            {
                left = 0;
                y += h + gap;
            }
            chip.SetBounds(left, y, w, h);
            left += w + gap;
        }
        facts.Fit(width);
        facts.SetBounds(0, y + h + gap, width, facts.LineHeight * facts.Lines);
        int total = facts.Bottom + gap;
        if (needed != total)
        {
            needed = total;
            if (Dock == DockStyle.Top && Height != total)
                Height = total;
        }
    }
}
