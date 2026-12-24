using System.Drawing.Drawing2D;
using System.Text;
using LobbyWatch;

/// <summary>One piece of a formatted evidence view. Records, so two documents compare by content.</summary>
internal abstract record EvidenceBlock;

/// <summary>The subject: a lobby or file name, with a quieter line under it.</summary>
internal sealed record EvidenceTitle(string Text, string Detail = "", string Scope = "", string? MapMarkup = null)
    : EvidenceBlock;

/// <summary>A section caption. A namesake section can be collapsed until the next top-level heading.</summary>
internal sealed record EvidenceHeading(
    string Text,
    bool NamesakeSection = false,
    bool PublisherSection = false,
    bool FileSection = false
) : EvidenceBlock;

/// <summary>A verdict or warning and a short explanation.</summary>
internal sealed record EvidenceBadge(
    string Text,
    int Argb,
    WardIcon Icon,
    string Note = "",
    MapFlags Flag = MapFlags.None,
    MapFlags Reason = MapFlags.None
) : EvidenceBlock;

internal sealed record EvidenceCheck(string Label, string Value, WardIcon State) : EvidenceBlock;

internal sealed record CatalogTarget(FileFingerprint File, bool SelectRelease);

/// <summary>A labelled value. Hashes and paths are drawn in the fixed-width font and wrapped anywhere.</summary>
/// <param name="Tone">When not 0: the colour of the value (a result that is good, suspicious or wrong).</param>
/// <param name="Note">A quieter line under the value: where the value comes from, or what to do about it.</param>
internal sealed record EvidenceField(
    string Label,
    string Value,
    bool Mono = false,
    int Tone = 0,
    string Note = "",
    TextRole Role = TextRole.Value,
    Color? ValueInk = null,
    Color? NoteInk = null,
    bool FilePath = false,
    CatalogTarget? Catalog = null,
    string ReferencePath = "",
    TextRun[]? Runs = null,
    string? MapMarkup = null
) : EvidenceBlock;

internal sealed record EvidenceFileFinding(string Text, int Argb, string Detail = "");

/// <summary>
/// A file on this computer, drawn as a card: its name, how it relates to the map in question
/// and its own verdict as coloured chips, where it is, and both of its hashes.
/// </summary>
/// <param name="Relation">What the file is to the map in question ("Has the advertised hash"); empty for none.</param>
/// <param name="RelationArgb">Only for a relation that is itself a warning (in use but not the lobby's map). 0 otherwise: the card then takes the colour of the file's verdict.</param>
/// <param name="Note">A line of plain text in place of hashes (a location's last observation).</param>
internal sealed record EvidenceFile(
    string Path,
    string Sha1,
    string Sha256,
    string Standing,
    int StandingArgb = 0,
    string Relation = "",
    int RelationArgb = 0,
    string Caption = "",
    string Note = "",
    WardIcon StandingIcon = WardIcon.Guard,
    string RelationNote = "",
    EvidenceFileFinding? Finding = null,
    string WhyListed = "",
    string MapTitle = "",
    string FolderHint = ""
) : EvidenceBlock;

/// <summary>A sentence or a block of report text.</summary>
internal sealed record EvidenceText(string Text, bool Muted = true, bool Mono = false, string? MapMarkup = null)
    : EvidenceBlock;

/// <summary>
/// Evidence drawn as a page rather than as a wall of text: a title, badges with
/// their meaning, captioned sections, labelled values. It sizes its own height
/// to its content, so it sits in a scrolling panel docked to the top.
/// <para>
/// Setting the same document again does nothing: the window offers it on every
/// one-second refresh.
/// </para>
/// </summary>
internal sealed partial class WardEvidence : Control
{
    const int Pad = 4,
        LabelWidth = 92;

    [System.ComponentModel.DefaultValue(false)]
    internal bool AlignFieldLabels { get; init; }

    [System.ComponentModel.DefaultValue(false)]
    internal bool FileDetailsBesideSummary { get; init; }

    [System.ComponentModel.DefaultValue(false)]
    internal bool Compact { get; init; }
    static readonly Font SectionFont = new("Segoe UI Semibold", 12);
    EvidenceBlock[] document = [];
    readonly List<(Rectangle Bounds, Action<Graphics> Draw)> items = [];
    readonly List<WardButton> pathButtons = [];
    readonly List<WardButton> copyButtons = [];
    readonly List<WardButton> catalogButtons = [];
    internal event Action<CatalogTarget>? NavigateCatalog;
    readonly Func<string, bool> selectFile;
    readonly Action<string> copyValue;
    readonly Dictionary<bool, WardButton> sectionButtons = [];
    int laidOutWidth = -1;

    public WardEvidence()
        : this(ExplorerSelection.TrySelect) { }

    internal WardEvidence(Func<string, bool> selectFile, Action<string>? copyValue = null)
    {
        this.selectFile = selectFile;
        this.copyValue = copyValue
            ?? (
                value =>
                {
                    try
                    {
                        Clipboard.SetText(value);
                    }
                    catch (System.Runtime.InteropServices.ExternalException)
                    {
                        MessageBox.Show(
                            this,
                            "The clipboard is busy. Try copying again.",
                            "Copy value",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information
                        );
                    }
                }
            );
        SetStyle(
            ControlStyles.UserPaint
                | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw,
            true
        );
        BackColor = AppTheme.Surface;
        TabStop = false;
        Height = 40;
    }

    WardButton ValueButton(string name, WardIcon symbol)
    {
        var button = new WardButton { Name = name, Symbol = symbol };
        AppTheme.Button(button);
        button.MinimumSize = Size.Empty;
        button.Padding = Padding.Empty;
        button.BackColor = AppTheme.Inset;
        Controls.Add(button);
        return button;
    }

    void PlaceCopyButton(int index, int tabIndex, string label, string value, Rectangle bounds)
    {
        if (index == copyButtons.Count)
        {
            var button = ValueButton("CopyEvidenceValue", WardIcon.Copy);
            button.Click += (_, _) =>
            {
                if (button.Tag is string text)
                    copyValue(text);
            };
            ControlHelp.Set(button, "Copy value", "Copies the complete value to the clipboard.");
            copyButtons.Add(button);
        }
        var action = copyButtons[index];
        action.Tag = value;
        action.AccessibleName = $"Copy {label}";
        ControlHelp.SetDetail(action, value);
        action.TabIndex = tabIndex;
        action.Bounds = bounds;
    }

    void PlaceCatalogButton(int index, int tabIndex, CatalogTarget target, Rectangle bounds)
    {
        if (index == catalogButtons.Count)
        {
            var button = ValueButton("", WardIcon.Arrow);
            button.Click += (_, _) =>
            {
                if (button.Tag is CatalogTarget link)
                    NavigateCatalog?.Invoke(link);
            };
            catalogButtons.Add(button);
        }
        var action = catalogButtons[index];
        if (!Equals(action.Tag, target))
        {
            action.Tag = target;
            action.Name = target.SelectRelease ? "OpenCatalogRelease" : "OpenPublisherCatalog";
            action.AccessibleName = target.SelectRelease
                ? "Show this release in Map catalogs"
                : "Show the publisher’s catalog";
            ControlHelp.Set(
                action,
                action.AccessibleName,
                target.SelectRelease
                    ? "Select the exact SHA-256 in Map catalogs."
                    : "Browse this publisher’s releases for the map series."
            );
        }
        action.TabIndex = tabIndex;
        action.Bounds = bounds;
    }

    internal void RevealFile(string file)
    {
        if (!selectFile(file))
            MessageBox.Show(
                this,
                $"File Explorer could not select this file. It may have moved or been deleted.\n\n{file}",
                "Show in File Explorer",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information
            );
    }

    void PlacePathButton(int index, int tabIndex, string path, Rectangle bounds, string name = "RevealEvidenceFile")
    {
        if (index == pathButtons.Count)
        {
            var button = ValueButton("RevealEvidenceFile", WardIcon.Folder);
            button.Click += (_, _) =>
            {
                if (button.Tag is string file)
                    RevealFile(file);
            };
            pathButtons.Add(button);
            ControlHelp.Set(button, "Show in File Explorer", "Selects the exact file in its folder.");
        }
        var action = pathButtons[index];
        action.Name = name;
        if (!Equals(action.Tag, path))
        {
            action.Tag = action.AccessibleDescription = path;
            action.AccessibleName = $"Show {MapFileNames.Leaf(path)} in File Explorer";
            ControlHelp.SetDetail(action, path);
        }
        action.TabIndex = tabIndex;
        action.Bounds = bounds;
    }

    bool PlaceSectionToggle(EvidenceHeading section, Rectangle bounds, int tabIndex)
    {
        bool publisher = section.PublisherSection;
        if (!sectionButtons.TryGetValue(publisher, out var button))
        {
            button = new WardButton { Name = publisher ? "TogglePublisher" : "ToggleSameNameFiles" };
            sectionButtons.Add(publisher, button);
            AppTheme.Button(button);
            button.Font = Compact ? AppTheme.Strong : SectionFont;
            button.BackColor = AppTheme.Inset;
            button.Symbol = Compact ? WardIcon.ChevronRight : WardIcon.ChevronDown;
            button.Click += (_, _) =>
            {
                button.Symbol = button.Symbol == WardIcon.ChevronRight ? WardIcon.ChevronDown : WardIcon.ChevronRight;
                Arrange();
                Invalidate();
            };
            ControlHelp.Set(
                button,
                section.Text,
                publisher
                    ? "Show the release hashes and their source."
                    : "Show the local files that share this map's name."
            );
            Controls.Add(button);
        }
        bool expanded = button.Symbol == WardIcon.ChevronDown;
        string caption =
            publisher ? "Official release details"
            : Compact ? "Same-name files"
            : section.Text;
        button.TabIndex = tabIndex;
        button.Bounds = bounds;
        string shortCaption = publisher ? "Official release" : "Files with the same name";
        button.Text =
            button.CanShowText(caption, bounds.Width) ? caption
            : button.CanShowText(shortCaption, bounds.Width) ? shortCaption
            : publisher ? "Release"
            : "Files";
        button.AccessibleName = $"{(expanded ? "Collapse" : "Expand")} {caption.ToLowerInvariant()}";
        button.SetVisible(true);
        button.Invalidate();
        return expanded;
    }

    /// <summary>The document on show (for checks, and for copying as text).</summary>
    internal IReadOnlyList<EvidenceBlock> Document => document;

    public void SetDocument(IEnumerable<EvidenceBlock> blocks)
    {
        var next = blocks.ToArray();
        if (document.SequenceEqual(next))
            return;
        document = next;
        AccessibleDescription = PlainText();
        if (expandedPaths.Count > 0)
            expandedPaths.IntersectWith(next.OfType<EvidenceFile>().Select(f => f.Path));
        Arrange();
        Invalidate();
    }

    /// <summary>The same content as plain text, for the clipboard and for accessibility.</summary>
    public string PlainText() => PlainText(document);

    internal static string PlainText(IEnumerable<EvidenceBlock> blocks) =>
        string.Join(
            "\r\n",
            blocks.Select(block =>
                block switch
                {
                    EvidenceTitle t => (t.Scope.Length > 0 ? t.Scope + "\r\n" : "")
                        + t.Text
                        + (t.Detail.Length > 0 ? "\r\n" + t.Detail : "")
                        + "\r\n",
                    EvidenceHeading h => "\r\n" + h.Text,
                    EvidenceBadge b => (b.Flag == MapFlags.None ? b.Text : MapFlagText.Label(b.Flag))
                        + (b.Note.Length > 0 ? "\r\n  " + b.Note : "")
                        + (b.Reason == MapFlags.None ? "" : "\r\n  " + MapFlagText.Label(b.Reason)),
                    EvidenceCheck c => "  " + c.Label + " " + c.Value,
                    EvidenceField f => "  "
                        + f.Label
                        + ": "
                        + f.Value.Replace("\n", "\r\n    ")
                        + (f.Note.Length > 0 ? "\r\n    (" + f.Note + ")" : "")
                        + (f.ReferencePath.Length == 0 ? "" : "\r\n    " + f.ReferencePath),
                    EvidenceFile f => FilePlainText(f),
                    EvidenceText t => "  " + t.Text.Replace("\n", "\r\n  "),
                    _ => "",
                }
            )
        );

    static string FilePlainText(EvidenceFile file)
    {
        var text = new StringBuilder();
        if (file.Caption.Length > 0)
            text.Append("  ").Append(file.Caption).Append("\r\n");
        text.Append("  ").Append(file.Path);
        if (file.Relation.Length > 0)
            text.Append("\r\n    ").Append(file.Relation);
        if (file.RelationNote.Length > 0)
            text.Append("\r\n    ").Append(file.RelationNote);
        if (file.WhyListed.Length > 0)
            text.Append("\r\n    Why listed: ").Append(file.WhyListed);
        if (file.MapTitle.Length > 0)
            text.Append("\r\n    Map title: ").Append(file.MapTitle);
        if (file.Standing.Length > 0)
            text.Append("\r\n    Verdict: ").Append(file.Standing);
        if (file.Finding is { } finding)
        {
            text.Append("\r\n    ").Append(finding.Text);
            if (finding.Detail.Length > 0)
                text.Append("\r\n    ").Append(finding.Detail);
        }
        if (file.Sha1.Length > 0)
            text.Append("\r\n    SHA-1 ").Append(file.Sha1);
        if (file.Sha256.Length > 0)
            text.Append("\r\n    SHA-256 ").Append(file.Sha256);
        if (file.Note.Length > 0)
            text.Append("\r\n    ").Append(file.Note);
        return text.ToString();
    }

    static TextRole FieldRole(EvidenceField field)
    {
        if (field.Mono)
            return TextRole.Mono;
        if (field.Role == TextRole.Name)
            return TextRole.Name;
        if (field.Tone == AppTheme.Danger.ToArgb())
            return TextRole.Alarm;
        if (field.Tone == AppTheme.Suspicious.ToArgb())
            return TextRole.Caution;
        if (field.Tone == AppTheme.Good.ToArgb())
            return TextRole.Good;
        return TextRole.Value;
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (Width != laidOutWidth)
            Arrange();
    }

    static readonly char[] Breaks = ['\\', '/', ' ', '-', '_', '·'];

    /// <summary>Wraps text that has no spaces to break at (paths, hashes): after a separator where one fits, anywhere otherwise.</summary>
    static List<string> Wrap(string text, Font font, int width) => WrapPlain(GameText.Plain(text), font, width);

    internal static List<string> WrapPlain(string text, Font font, int width)
    {
        var lines = new List<string>();
        foreach (string paragraph in text.Replace("\r\n", "\n").Split('\n'))
        {
            string rest = paragraph;
            while (rest.Length > 0)
            {
                if (Measure(rest, font) <= width)
                {
                    lines.Add(rest);
                    break;
                }
                // Longest prefix that fits, by bisection.
                int low = 1,
                    high = rest.Length;
                while (low < high)
                {
                    int middle = (low + high + 1) / 2;
                    if (Measure(rest[..middle], font) <= width)
                        low = middle;
                    else
                        high = middle - 1;
                }
                int cut = rest.LastIndexOfAny(Breaks, low - 1) + 1;
                if (cut < low / 2 || cut <= 0)
                    cut = low;
                lines.Add(rest[..cut].TrimEnd());
                rest = rest[cut..].TrimStart(' ');
            }
            if (paragraph.Length == 0)
                lines.Add("");
        }
        return lines;
    }

    static int Measure(string text, Font font) => WardText.LineWidth(text, font);

    internal void Arrange()
    {
        laidOutWidth = Width;
        items.Clear();
        new DocumentLayout(this).Arrange();
    }

    // A fresh cursor for each layout pass. Drawing callbacks must capture the
    // measured rectangle, never a cursor position that changes on the next row.
    sealed class DocumentLayout
    {
        readonly WardEvidence view;
        readonly int inset;
        readonly int fullWidth;
        readonly int fileStart;
        readonly int introColumn;
        readonly EvidenceBadge? headline;

        readonly int labelHeight = WardText.LineHeight(AppTheme.Strong) + 2;
        readonly int valueHeight = Math.Max(WardText.LineHeight(AppTheme.Body), WardText.LineHeight(AppTheme.Mono)) + 2;
        int pathIndex,
            copyIndex,
            catalogIndex,
            fileIndex,
            tabIndex;

        int columnLeft = Pad;
        int leftEdge = Pad;
        int y = Pad;
        int width,
            outerWidth,
            summaryHeight;
        int fieldColumn;
        int? checkColumn;
        int sectionStart = -1;
        int sectionTop;
        bool intro,
            hideSection,
            namesakes,
            needsNamesakeHeader;

        public DocumentLayout(WardEvidence view)
        {
            this.view = view;
            inset = Px(view.Compact ? 8 : 12);
            fullWidth = Math.Max(80, view.Width - Pad * 2);
            fileStart =
                view.FileDetailsBesideSummary && fullWidth >= Px(590)
                    ? Array.FindIndex(view.document, b => b is EvidenceHeading { FileSection: true })
                    : -1;
            width = outerWidth = fileStart > 0 ? fullWidth * 45 / 100 : fullWidth;
            fieldColumn = Column(view.document);
            intro = view.document.FirstOrDefault() is EvidenceTitle;
            introColumn = intro
                ? LabelColumn(view.document.Skip(1).TakeWhile(b => b is EvidenceField), fieldColumn)
                : fieldColumn;
            // Put the verdict beside its subject even if host notes and history take a page.
            // Keep the evidence document unchanged for the full dialog and copied report.
            headline =
                view.Compact && intro
                    ? view.document.TakeWhile(b => b is not EvidenceHeading).OfType<EvidenceBadge>().FirstOrDefault()
                    : null;
        }

        int Px(int logical) => view.LogicalToDeviceUnits(logical);

        int Column(IEnumerable<EvidenceBlock> rows) =>
            view.AlignFieldLabels ? LabelColumn(rows.TakeWhile(b => b is not EvidenceHeading), LabelWidth) : LabelWidth;

        static int LabelColumn(IEnumerable<EvidenceBlock> rows, int minimum) =>
            rows.OfType<EvidenceField>()
                .Select(f => WardText.Measure([new TextRun(f.Label, TextRole.Label)]) + 8)
                .Prepend(minimum)
                .Max();

        public void Arrange()
        {
            // Walking the document in order keeps keyboard and copy order
            // consistent when file details move to a second column.
            for (int index = 0; index < view.document.Length; index++)
            {
                var block = view.document[index];
                if (index == fileStart && fileStart > 0)
                    StartFileColumn();
                if (ReferenceEquals(block, headline))
                    continue;
                if (block is not (EvidenceTitle or EvidenceField))
                    FinishIntro();
                if (block is EvidenceHeading heading)
                    StartSection(heading, index);
                else if (!hideSection)
                    AddBlock(block);
            }
            FinishIntro();
            FinishSection();
            TrimUnusedButtons();
            int height = Math.Max(40, Math.Max(summaryHeight, y) + Pad);
            if (view.Height != height)
                view.Height = height;
        }

        void AddBlock(EvidenceBlock block)
        {
            switch (block)
            {
                case EvidenceTitle title:
                    AddTitle(title);
                    break;
                case EvidenceBadge badge:
                    Badge(badge, leftEdge, width);
                    break;
                case EvidenceCheck check:
                    AddCheck(check);
                    break;
                case EvidenceField field:
                    AddField(field);
                    break;
                case EvidenceFile file when namesakes:
                    AddNamesake(file);
                    break;
                case EvidenceFile file:
                    AddFileCard(file);
                    break;
                case EvidenceText text:
                    AddText(text);
                    break;
            }
        }

        void StartFileColumn()
        {
            FinishIntro();
            FinishSection();
            summaryHeight = y;
            columnLeft = leftEdge = Pad + width + Px(8);
            outerWidth = width = fullWidth - columnLeft + Pad;
            y = Pad;
        }

        void StartSection(EvidenceHeading heading, int index)
        {
            FinishSection();
            fieldColumn = Column(view.document.Skip(index + 1));
            hideSection = false;
            namesakes = heading.NamesakeSection;
            needsNamesakeHeader = namesakes;

            if (heading.NamesakeSection || view.Compact && heading.PublisherSection)
            {
                int buttonHeight = Math.Max(
                    WardChip.Px(34, view.DeviceDpi),
                    WardText.LineHeight(SectionFont) + WardChip.Px(12, view.DeviceDpi)
                );
                y += view.Compact ? 4 : 12;
                hideSection = !view.PlaceSectionToggle(heading, new(Pad, y, width, buttonHeight), tabIndex++);
                y += buttonHeight + 4;

                return;
            }
            if (index != fileStart)
                y += Px(8);
            sectionStart = view.items.Count;
            sectionTop = y;
            y += inset;
            Lines(
                heading.Text,
                view.Compact ? AppTheme.Strong : SectionFont,
                AppTheme.Info,
                columnLeft + inset,
                width - 2 * inset,
                lineGap: 1
            );
            y += Px(7);
            leftEdge = columnLeft + inset + Px(6);
            width = Math.Max(1, outerWidth - (leftEdge - columnLeft) - inset);
        }

        void FinishIntro()
        {
            if (!intro)
                return;
            intro = false;
            var box = new Rectangle(Pad, Pad, width, y - Pad + Px(3));
            Frame(0, box);
            y = box.Bottom + Px(2);
        }

        void FinishSection()
        {
            if (sectionStart < 0)
                return;
            y += Px(5);
            Frame(sectionStart, new(columnLeft, sectionTop, outerWidth, y - sectionTop));
            sectionStart = -1;
            leftEdge = columnLeft;
            width = outerWidth;
        }

        void Frame(int at, Rectangle box)
        {
            view.items.Insert(at, (box, g =>
                {
                    // A partial paint can skip this card entirely. Later headings
                    // must draw the same way with or without it.
                    var smoothing = g.SmoothingMode;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    // Keep the stroke inside the bounds used to skip clipped items.
                    using var shape = WardPaint.Round(
                        new Rectangle(box.X, box.Y, box.Width - 1, box.Height - 1),
                        Px(8)
                    );
                    using var fill = new SolidBrush(AppTheme.Rail);
                    using var edge = new Pen(AppTheme.Border);
                    g.FillPath(fill, shape);
                    g.DrawPath(edge, shape);
                    g.SmoothingMode = smoothing;
                }));
        }

        void TrimUnusedButtons()
        {
            TrimButtons(view.pathButtons, pathIndex);
            TrimButtons(view.copyButtons, copyIndex);
            TrimButtons(view.catalogButtons, catalogIndex);
            TrimButtons(view.fileToggles, fileIndex);
            foreach (var (publisher, button) in view.sectionButtons)
                if (
                    !view
                        .document.OfType<EvidenceHeading>()
                        .Any(h => publisher ? h.PublisherSection : h.NamesakeSection)
                )
                    button.SetVisible(false);
        }

        static void TrimButtons(List<WardButton> buttons, int used)
        {
            while (buttons.Count > used)
            {
                var obsolete = buttons[^1];
                buttons.RemoveAt(buttons.Count - 1);
                obsolete.Dispose();
            }
        }

        void AddTitle(EvidenceTitle title)
        {
            int iconSize = Px(view.Compact ? 17 : 20);
            var titleFont = view.Compact ? SectionFont : AppTheme.Brand;
            y += inset;
            if (title.Scope.Length > 0)
            {
                Lines(title.Scope, AppTheme.ChipFont, AppTheme.Info, Pad + inset, width - 2 * inset);
                y += Px(4);
            }
            var titleIcon = new Rectangle(
                Pad + inset,
                y + (WardText.LineHeight(titleFont) - iconSize) / 2,
                iconSize,
                iconSize
            );
            view.items.Add((titleIcon, g => WardPaint.Icon(g, WardIcon.Map, titleIcon, AppTheme.Info)));
            int titleInset = inset + iconSize + Px(8);
            Lines(
                title.Text,
                titleFont,
                AppTheme.Ink,
                Pad + titleInset,
                width - titleInset - inset,
                mapMarkup: title.MapMarkup
            );
            if (title.Detail.Length > 0)
                Lines(title.Detail, AppTheme.Small, AppTheme.Muted, Pad + inset, width - 2 * inset);
            y += 8;
            if (headline != null)
                Badge(headline, Pad + inset, width - 2 * inset);
        }

        void AddText(EvidenceText text)
        {
            Lines(
                text.Text,
                text.Mono ? AppTheme.Mono
                    : view.FileDetailsBesideSummary && !text.Muted ? AppTheme.Body
                    : AppTheme.Small,
                text.Muted ? AppTheme.Muted : AppTheme.Ink,
                leftEdge,
                width,
                mapMarkup: text.MapMarkup
            );
            y += 6;
        }

        void Badge(EvidenceBadge badge, int x, int available)
        {
            int h = WardChip.Height(view.DeviceDpi);
            int chip = Math.Min(available, WardChip.Width(badge.Text, badge.Icon, view.DeviceDpi, badge.Flag));
            var box = new Rectangle(x, y, chip, h);
            view.items.Add(
                (box, g =>
                    WardChip.Draw(
                        g,
                        box,
                        badge.Text,
                        badge.Icon,
                        Color.FromArgb(badge.Argb),
                        view.DeviceDpi,
                        badge.Flag
                    )
                )
            );
            if (badge.Note.Length > 0)
            {
                int gap = Px(10),
                    room = available - chip - gap;
                if (room >= Px(160) && Measure(badge.Note, AppTheme.Small) <= room)
                {
                    y += Math.Max(0, (h - WardText.LineHeight(AppTheme.Small)) / 2);
                    Lines(badge.Note, AppTheme.Small, AppTheme.Muted, box.Right + gap, room);
                }
                else
                {
                    y = box.Bottom + 4;
                    Lines(badge.Note, AppTheme.Small, AppTheme.Muted, x, available);
                }
            }
            y = Math.Max(y, box.Bottom) + 6;
        }

        void AddCheck(EvidenceCheck check)
        {
            int edge = Px(16);
            var icon = new Rectangle(leftEdge, y + 2, edge, edge);
            Color ink = check.State switch
            {
                WardIcon.Check => AppTheme.Good,
                WardIcon.Cross => AppTheme.Danger,
                _ => AppTheme.Muted,
            };
            view.items.Add((icon, g => WardPaint.Icon(g, check.State, icon, ink)));
            // One column for every check's value, as wide as the longest label.
            checkColumn ??=
                view.document.OfType<EvidenceCheck>().Max(c => WardText.Measure([new TextRun(c.Label, TextRole.Label)]))
                + 10;
            int left = edge + Px(6);
            Field(check.Label, check.Value, TextRole.Value, leftEdge + left, width - left, column: checkColumn.Value);
        }

        void AddField(EvidenceField field)
        {
            int padding = intro ? inset : 0;
            int x = leftEdge + padding;
            int room = width - 2 * padding;
            if (field.ReferencePath.Length > 0)
            {
                int edge = Px(26);
                var button = new Rectangle(x + room - edge, y, edge, edge);
                view.PlacePathButton(pathIndex++, tabIndex++, field.ReferencePath, button, "RevealOfficialCopy");
                Field(field.Label, field.Value, FieldRole(field), x, room - edge - 6, column: fieldColumn);
                y = Math.Max(y, button.Bottom + 4);
                return;
            }
            if (field.FilePath)
            {
                PathField(field.Value, x, room, field.Label, field.Note);
                return;
            }
            Field(
                field.Label,
                field.Value,
                FieldRole(field),
                x,
                room,
                field.Note,
                intro ? introColumn : fieldColumn,
                field
            );
        }

        void PathField(string path, int x, int room, string label = "Path", string note = "")
        {
            int edge = WardChip.Px(26, view.DeviceDpi);
            if (!Path.IsPathFullyQualified(path))
            {
                Field(label, path, TextRole.Mono, x, room, note, column: fieldColumn);
                return;
            }
            var button = new Rectangle(x + room - edge, y, edge, edge);
            view.PlacePathButton(pathIndex++, tabIndex++, path, button);
            Field(
                label,
                path,
                TextRole.Mono,
                x,
                Math.Max(1, room - edge - WardChip.Px(6, view.DeviceDpi)),
                note,
                column: fieldColumn
            );
            y = Math.Max(y, button.Bottom + 4);
        }

        void Field(
            string label,
            string value,
            TextRole role,
            int x,
            int room,
            string note = "",
            int column = LabelWidth,
            EvidenceField? source = null
        )
        {
            var styled = source?.Runs;
            var catalog = source?.Catalog;
            var caption = new TextRun(label, TextRole.Label);
            int labelWidth = Math.Max(column, WardText.Measure([caption]) + 8);
            int valueWidth = Math.Max(1, room - labelWidth);
            var runs = styled ?? (role == TextRole.Name ? WardText.Player(value) : [new TextRun(value, role)]);

            bool stacked = ShouldStack(role, value, runs, room, labelWidth, valueWidth);
            if (stacked)
            {
                Lines(label, AppTheme.Strong, AppTheme.Info, x, room);
                valueWidth = room;
            }
            else
            {
                var labelBox = new Rectangle(x, y, labelWidth, labelHeight);
                view.items.Add((labelBox, g => WardText.Draw(g, labelBox, [caption])));
            }
            int valueX = stacked ? x : x + labelWidth;
            int copyBottom = y;
            if (
                (role == TextRole.Mono || catalog != null)
                && value.Length > 0
                && valueWidth >= WardChip.Px(52, view.DeviceDpi)
            )
            {
                int edge = WardChip.Px(22, view.DeviceDpi),
                    gap = WardChip.Px(6, view.DeviceDpi);
                valueWidth -= edge + gap;
                var button = new Rectangle(
                    valueX + Math.Min(valueWidth, Measure(value, AppTheme.RunStyle(role).Font)) + gap,
                    y,
                    edge,
                    edge
                );
                if (catalog != null)
                    view.PlaceCatalogButton(catalogIndex++, tabIndex++, catalog, button);
                else
                    view.PlaceCopyButton(copyIndex++, tabIndex++, label, value, button);
                copyBottom = button.Bottom;
            }

            if (source?.MapMarkup is { } markup)
                Lines(
                    value,
                    AppTheme.RunStyle(role).Font,
                    source.ValueInk ?? AppTheme.Ink,
                    valueX,
                    valueWidth,
                    0,
                    markup
                );
            else
                AddValue(value, role, runs, valueX, valueWidth, source);
            y = Math.Max(y, copyBottom);
            if (note.Length > 0)
                Lines(note, AppTheme.Small, source?.NoteInk ?? AppTheme.Muted, valueX, valueWidth);
            y += 4;
        }

        bool ShouldStack(TextRole role, string value, TextRun[] runs, int room, int labelWidth, int valueWidth)
        {
            if (valueWidth < Px(128) || labelWidth * 2 > room)
                return true;
            return role switch
            {
                TextRole.Name => WardText.Measure(runs) > valueWidth,
                TextRole.Mono when summaryHeight == 0 => Measure(value, AppTheme.Mono) + Px(28) > valueWidth,
                _ => false,
            };
        }

        void AddValue(string value, TextRole role, TextRun[] runs, int x, int available, EvidenceField? source)
        {
            if (runs.Length != 1 && WardText.Measure(runs) <= available)
            {
                AddValueLine(runs, x, available, source);
                return;
            }

            foreach (string line in Wrap(value, AppTheme.RunStyle(role).Font, available))
                AddValueLine([new TextRun(line, role)], x, available, source);
        }

        void AddValueLine(TextRun[] run, int valueX, int valueWidth, EvidenceField? source)
        {
            var bounds = new Rectangle(valueX, y, valueWidth, valueHeight);
            // A single period or underscore is hard to pick out by hue alone.
            if (run == source?.Runs && run is [var prefix, { Text.Length: > 0 } change, _])
            {
                var mark = new Rectangle(
                    valueX + WardText.Measure([prefix]),
                    y,
                    WardText.Measure([change]),
                    bounds.Height
                );
                view.items.Add((mark, g =>
                    {
                        var ink = AppTheme.RunStyle(change.Role).Color;
                        using var fill = new SolidBrush(Color.FromArgb(65, ink));
                        g.FillRectangle(fill, mark);
                        using var pen = new Pen(ink, Px(2));
                        g.DrawLine(pen, mark.Left, mark.Bottom, mark.Right, mark.Bottom);
                    }));
            }
            view.items.Add((bounds, g => WardText.Draw(g, bounds, run, source?.ValueInk)));
            y += bounds.Height;
        }

        void Lines(string text, Font font, Color color, int x, int available, int lineGap = 2, string? mapMarkup = null)
        {
            var colors = Wc3.SimpleApi.WarcraftText.Colors(mapMarkup, text);
            int offset = 0;
            foreach (string line in Wrap(text, font, available))
            {
                var bounds = new Rectangle(x, y, available, WardText.LineHeight(font));
                int start = colors.Length == 0 ? -1 : text.IndexOf(line, offset, StringComparison.Ordinal);
                var styled = start < 0 ? [] : WardText.Slice(colors, start, line.Length);
                if (start >= 0)
                    offset = start + line.Length;
                if (WardText.Fits(styled, font, available))
                    view.items.Add((bounds, g => WardText.DrawColors(g, bounds, styled, font, color, view.BackColor)));
                else
                    view.items.Add(
                        (bounds, g =>
                            TextRenderer.DrawText(
                                g,
                                line,
                                font,
                                bounds,
                                color,
                                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine
                            )
                        )
                    );
                y += bounds.Height + lineGap;
            }
        }

        void AddNamesake(EvidenceFile file)
        {
            if (needsNamesakeHeader)
            {
                y = view.NamesakeHeader(width, y);
                needsNamesakeHeader = false;
            }
            y = view.NamesakeRow(file, width, y, fileIndex++, ref pathIndex, ref tabIndex);
            if (!view.expandedPaths.Contains(file.Path))
                return;
            int x = leftEdge + inset,
                room = width - 2 * inset;
            y += inset;
            if (file.RelationNote.Length > 0)
                Lines(file.RelationNote, AppTheme.Small, AppTheme.Muted, x, room);

            AddFileDetails(file, x, room, showPath: true, revealPath: false);
            y += inset;
        }

        void AddFileCard(EvidenceFile file)
        {
            if (file.Caption.Length > 0)
            {
                Lines(file.Caption, AppTheme.Small, AppTheme.Muted, leftEdge, width);
                y += 2;
            }

            // A warning overrides the file's own verdict colour. Merely
            // matching the lobby's map says nothing about its safety.
            int first = view.items.Count,
                top = y,
                inner = leftEdge + inset,
                room = Math.Max(1, width - 2 * inset);
            int argb = file.RelationArgb != 0 ? file.RelationArgb : file.StandingArgb;
            Color tone = argb != 0 ? Color.FromArgb(argb) : AppTheme.Border;
            y += 9;

            AddFileName(file, inner, room, tone);
            AddFileVerdict(file, inner, room);
            AddFileDetails(
                file,
                inner,
                room,
                showPath: !view.Compact || view.expandedPaths.Contains(file.Path),
                revealPath: !view.Compact
            );
            y += 6;
            var card = new Rectangle(leftEdge, top, width, y - top);
            view.items.Insert(first, (card, g =>
                {
                    var smoothing = g.SmoothingMode;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using var path = WardPaint.Round(new Rectangle(card.X, card.Y, card.Width - 1, card.Height - 1), 6);
                    using var fill = new SolidBrush(AppTheme.Inset);
                    g.FillPath(fill, path);
                    g.SmoothingMode = smoothing;
                    using var bar = new SolidBrush(tone);
                    g.FillRectangle(bar, card.X, card.Y + 6, 3, card.Height - 12);
                }));
            y += 8;
        }

        void AddFileName(EvidenceFile file, int inner, int room, Color tone)
        {
            string leaf = MapFileNames.Leaf(file.Path);
            if (view.Compact)
            {
                int side = Px(32),
                    rowTop = y;
                view.FileActions(
                    file,
                    fileIndex++,
                    "ToggleFileEvidence",
                    inner,
                    rowTop,
                    room,
                    ref pathIndex,
                    ref tabIndex
                );
                y += Px(3);
                Lines(leaf, AppTheme.Strong, AppTheme.Ink, inner + side, room - 2 * side);
                y = Math.Max(y, rowTop + Px(26));
            }
            else
            {
                int size = Px(16),
                    offset = Px(24);
                var icon = new Rectangle(inner, y + 1, size, size);
                view.items.Add(
                    (icon, g => WardPaint.Icon(g, WardIcon.File, icon, tone == AppTheme.Border ? AppTheme.Muted : tone))
                );
                Lines(leaf, AppTheme.Strong, AppTheme.Ink, inner + offset, room - offset);
            }
            y += 3;
        }

        void AddFileVerdict(EvidenceFile file, int inner, int room)
        {
            // The file has its own verdict. Its relationship to the lobby is a labelled fact.
            if (file.Standing.Length > 0)
            {
                var box = new Rectangle(inner, y, room, WardChip.Height(view.DeviceDpi));
                view.items.Add(
                    (box, g =>
                        WardChip.Draw(
                            g,
                            box,
                            file.Standing,
                            file.StandingIcon,
                            file.StandingArgb == 0 ? AppTheme.Muted : Color.FromArgb(file.StandingArgb),
                            view.DeviceDpi
                        )
                    )
                );
                y += box.Height + WardChip.Px(WardChip.Gap, view.DeviceDpi);
            }
            if (file.Finding is { } finding)
            {
                Lines(
                    finding.Text,
                    AppTheme.Strong,
                    finding.Argb == 0 ? AppTheme.Ink : Color.FromArgb(finding.Argb),
                    inner,
                    room
                );
                if (finding.Detail.Length > 0)
                    Lines(finding.Detail, AppTheme.Small, AppTheme.Muted, inner, room);
                y += 4;
            }
            if (file.Relation.Length > 0)
                Field(
                    "Comparison",
                    file.Relation,
                    file.RelationArgb == AppTheme.Danger.ToArgb() ? TextRole.Alarm : TextRole.Value,
                    inner,
                    room,
                    file.RelationNote
                );
            if (file.WhyListed.Length > 0)
                Field("Why listed", file.WhyListed, TextRole.Value, inner, room);
        }

        void AddFileDetails(EvidenceFile file, int x, int room, bool showPath, bool revealPath)
        {
            if (file.MapTitle.Length > 0)
                Field("Map title", file.MapTitle, TextRole.Value, x, room);
            if (showPath)
            {
                if (!revealPath)
                    Field("Path", file.Path, TextRole.Mono, x, room);
                else
                    PathField(file.Path, x, room);
                if (file.Sha1.Length > 0)
                    Field("SHA-1", file.Sha1, TextRole.Mono, x, room);
                if (file.Sha256.Length > 0)
                    Field("SHA-256", file.Sha256, TextRole.Mono, x, room);
            }
            if (file.Note.Length > 0)
                Lines(file.Note, AppTheme.Small, AppTheme.Muted, x, room);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var visible = e.ClipRectangle;
        if (Parent is WardScrollPanel viewport)
            visible.Intersect(new Rectangle(-Left, -Top, viewport.ClientSize.Width, viewport.ClientSize.Height));
        using var fill = new SolidBrush(BackColor);
        e.Graphics.FillRectangle(fill, visible);
        foreach (var (bounds, draw) in items)
            if (bounds.IntersectsWith(visible))
                draw(e.Graphics);
        if (Parent is WardScrollPanel scroll)
        {
            var area = new Rectangle(-Left, -Top, scroll.ClientSize.Width, scroll.ClientSize.Height);
            WardScrollTrack.Shade(e.Graphics, area, area.Top > 0, area.Bottom < Height);
        }
    }
}
