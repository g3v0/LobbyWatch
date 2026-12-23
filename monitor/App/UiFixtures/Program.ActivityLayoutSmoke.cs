using LobbyWatch;

internal static partial class Program
{
    static void ActivityLayoutSmoke(string destination)
    {
        string output = Path.GetFullPath(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        int checks = 0;
        var frames = new List<object>();
        nint foreground = GetForegroundWindow();
        try
        {
            var settings = new Settings { MapsFolder = @"C:\Fixture\Maps\Download" };
            var tracker = new MapActivityTracker();
            var now = DateTimeOffset.UtcNow;
            MenuActivityView View(MenuPhase phase) =>
                new(
                    new(phase, MapName: "Legion TD", MapFile: "Maps/Download/Legion.w3x"),
                    new(null, null, "fixture", false),
                    true,
                    1,
                    1
                );
            var lobby = tracker.Update(View(MenuPhase.Lobby), settings, now);
            string hash = new('a', 64);
            var map = new MapRow
            {
                Path = settings.MapsFolder + @"\Legion.w3x",
                ActivityKey = lobby.Key,
                Observation = "Held open by Warcraft III",
                Hash = hash,
            };
            var stray = new MapRow
            {
                Path = settings.MapsFolder + @"\Turtle Rock.w3x",
                ActivityKey = lobby.Key,
                Observation = "Held open by Warcraft III",
                Hash = hash,
            };
            var playing = tracker.Update(View(MenuPhase.Playing), settings, now);
            var results = tracker.Update(View(MenuPhase.Results), settings, now);
            var removed = tracker.Update(View(MenuPhase.Browser), settings, now);
            var menus = tracker.Update(View(MenuPhase.Menus), settings, now);
            EvidencePresentation Resolve(MapRow row) =>
                PresentationPolicy.ForLocal(
                    new(hash, MapReputationKind.OfficialRelease, "Official", "fixture", null, null, null, null, []),
                    hash,
                    settings.Presentation
                );
            foreach (
                var (name, activity) in new[]
                {
                    ("removed", removed),
                    ("menus", menus),
                    ("playing", playing),
                    ("finished", results),
                }
            )
            {
                var card = LocalActivityDisplay.Create(
                    activity,
                    [map, stray],
                    settings.MapsFolder,
                    Resolve,
                    settings.Presentation
                );
                using var form = new StatusDisplayForm();
                form.Render(card);
                PreviewHandles(form);
                void Check(bool ok, string reason)
                {
                    if (!ok)
                        throw new Exception(name + ": " + reason);
                    checks++;
                }
                var snapshot = form.DiagnosticSnapshot;
                Check(
                    !form.Visible && !form.ContainsFocus && GetForegroundWindow() == foreground,
                    "hidden preview must not affect foreground"
                );
                Check(
                    !snapshot.Title.Contains("Turtle") && snapshot.Body == card.Body,
                    "rendered state must not show the unrelated open map"
                );
                var verdict = form
                    .Controls.OfType<Panel>()
                    .SelectMany(p => p.Controls.OfType<Label>())
                    .Single(l => l.Text == card.Body);
                var needed = TextRenderer.MeasureText(
                    verdict.Text,
                    verdict.Font,
                    new Size(verdict.Width, 1000),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix
                );
                Check(needed.Height <= verdict.Height, "context verdict must fit at the default size");
                using var picture = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(picture, new Rectangle(Point.Empty, form.Size));
                picture.Save(Path.Combine(Path.GetDirectoryName(output)!, name + "-badge.png"));
                frames.Add(
                    new
                    {
                        name,
                        badge = true,
                        snapshot.Title,
                        snapshot.Body,
                        snapshot.Cue,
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
