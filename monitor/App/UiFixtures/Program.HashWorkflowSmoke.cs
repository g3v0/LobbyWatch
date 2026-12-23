using LobbyWatch;

internal static partial class Program
{
    static void HashWorkflowSmoke(string outputPath)
    {
        string output = Path.GetFullPath(outputPath);
        string scratch = Path.Combine(Path.GetDirectoryName(output)!, "hash-workflow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        string map = Path.Combine(scratch, "fixture.w3x");
        File.WriteAllText(map, "Harmless text fixture; never loaded as a map.");
        using var form = new MainForm(true, Path.Combine(scratch, "state"), false);
        form.Shown += async (_, _) =>
        {
            int checks = 0;
            void Check(bool condition, string message)
            {
                if (!condition)
                    throw new Exception(message);
                checks++;
            }
            async Task Ready()
            {
                for (int i = 0; i < 160; i++)
                {
                    await Task.Delay(50);
                    if (
                        !form.DiagnosticWork.Hashing
                        && form.DiagnosticWork.Pending == 0
                        && form.DiagnosticHash(map)?.Length == 64
                    )
                        return;
                }
                throw new TimeoutException("Hash workflow did not settle");
            }
            try
            {
                // This fixture supplies local file events, not menu messages. Use
                // explicit file-only settings so an unknown live phase cannot
                // accidentally authorize work or stall the synthetic test.
                await form.DiagnosticApplySettings(new Settings { MenuDetectionEnabled = false });
                ((Button)form.Controls.Find("MenuAction.Recent", true).Single()).PerformClick();
                form.DiagnosticShowLocalFiles();
                form.DiagnosticClearRows();
                form.DiagnosticWatchFolder(scratch);
                form.DiagnosticObserveFile(map);
                await Ready();
                string original = form.DiagnosticHash(map)!;
                Check(form.DiagnosticWork.HashStarts == 1, "Initial observation hashes once");
                long binds = form.DiagnosticWork.GridRebinds;
                for (int i = 0; i < 50; i++)
                    form.DiagnosticRefreshRows();
                Check(
                    form.DiagnosticWork.GridRebinds == binds && form.DiagnosticSelectedPath == map,
                    "Unchanged refreshes preserve binding and selection"
                );
                form.DiagnosticObserveFile(map);
                await Ready();
                Check(
                    form.DiagnosticWork.HashStarts == 1
                        && form.DiagnosticWork.HashReuses == 1
                        && form.DiagnosticHash(map) == original,
                    "Stable reselection reuses the verified in-memory fingerprint"
                );
                File.WriteAllText(Path.Combine(scratch, "unrelated.txt"), "Unrelated notification");
                await Task.Delay(1200);
                await Ready();
                Check(
                    form.DiagnosticWork.HashStarts == 1 && form.DiagnosticHash(map) == original,
                    "Unrelated watcher activity does not rehash the map"
                );
                File.WriteAllText(map, "Different harmless fixture bytes.");
                await Task.Delay(1200);
                await Ready();
                Check(
                    form.DiagnosticHash(map) != original && form.DiagnosticWork.HashStarts >= 2,
                    "Direct content change hashes and replaces the digest"
                );
                long settled = form.DiagnosticWork.HashStarts;
                await Task.Delay(1200);
                Check(
                    form.DiagnosticWork.HashStarts == settled && form.DiagnosticWork.Pending == 0,
                    "Watcher burst drains without continuing to hash"
                );
                // History entries are keyed by content hash (so identical files in
                // several folders group together). New bytes are therefore a new
                // entry and the list rebinds; what must hold is that the same file
                // stays selected and the rebinding stops once the change settles.
                Check(form.DiagnosticSelectedPath == map, "A content change keeps the same file selected");
                long afterChange = form.DiagnosticWork.GridRebinds;
                for (int i = 0; i < 50; i++)
                    form.DiagnosticRefreshRows();
                Check(
                    form.DiagnosticWork.GridRebinds == afterChange && form.DiagnosticSelectedPath == map,
                    "A settled change does not keep rebinding the list"
                );
                File.WriteAllText(
                    output,
                    Json.Write(
                        new
                        {
                            passed = true,
                            checks,
                            snapshot = form.DiagnosticSnapshot(),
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
                            snapshot = form.DiagnosticSnapshot(),
                        }
                    )
                );
            }
            finally
            {
                form.Close();
            }
        };
        Application.Run(form);
    }
}
