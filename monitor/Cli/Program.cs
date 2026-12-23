using LobbyWatch;

if (args.FirstOrDefault() == "--review-folder")
{
    try
    {
        await ReviewFolderCommand.Run(args);
    }
    catch (Exception e)
    {
        Console.Error.WriteLine(e.Message);
        Environment.ExitCode = 2;
    }
    return;
}

if (args.FirstOrDefault() == "--recover-legion")
{
    try
    {
        Wc3.SimpleApi.BattleTag? player = null;
        int first = 2;
        if (args.Length > 2 && args[2] == "--player")
        {
            if (args.Length < 5 || !Wc3.SimpleApi.BattleTag.TryParse(args[3], out player))
                throw new ArgumentException("Supply the player's full BattleTag.");
            first = 4;
        }
        if (
            args.Length <= first
            || args.Length > first + 64
            || !Path.GetExtension(args[1]).Equals(".json", StringComparison.OrdinalIgnoreCase)
        )
            throw new ArgumentException(
                "Usage: LobbyWatch.Cli --recover-legion MATCH-HISTORY.json [--player TAG] FILE.w3g [up to 64 files]"
            );
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        if (
            string.Equals(
                Path.GetDirectoryName(Path.GetFullPath(args[1])),
                ProfilePaths.State,
                StringComparison.OrdinalIgnoreCase
            )
        )
            ProfilePaths.MigrateIfNeeded();
        var service = new ReplayHistoryService(new MatchHistoryStore(args[1]));
        var preview = await service.PrepareFilesAsync(args.Skip(first), player, stop.Token);
        if (preview.Games > 0)
        {
            if (player != null)
                Console.WriteLine($"Selected player: {player.Display}");
            Console.WriteLine(preview.Disclosure);
            Console.Write("Type SEND to recover Legion stats online or press Enter to cancel. ");
            if (Console.ReadLine() != "SEND")
            {
                Console.WriteLine("Cancelled. Local imports kept.");
                return;
            }
            var result = await service.ConfirmRecoveryAsync(preview, stop.Token);
            Console.WriteLine(result?.Recovery);
            foreach (var p in result?.Problems ?? [])
                Console.Error.WriteLine($"{p.FileName}: {p.Reason}");
            if (result == null || result.Problems.Count != 0)
                Environment.ExitCode = 2;
        }
        else
        {
            Console.WriteLine("No eligible starting stats to recover. Nothing sent.");
            foreach (var p in preview.Problems)
                Console.Error.WriteLine($"{p.FileName}: {p.Reason}");
            if (preview.Problems.Count > 0)
                Environment.ExitCode = 2;
        }
    }
    catch (Exception e)
    {
        Console.Error.WriteLine(e.Message);
        Environment.ExitCode = 2;
    }
    return;
}

if (args.Length == 2 && args[0] == "--check-source")
{
    try
    {
        ProfilePaths.MigrateIfNeeded();
        using var sources = new OfficialSources(ProfilePaths.State);
        await sources.Refresh(true, CancellationToken.None);
        var file = await Fingerprints.Hash(args[1]);
        Console.WriteLine(
            Json.Write(
                new
                {
                    sha256 = file.Sha256,
                    result = sources.Match(Path.GetFileName(args[1]), file.Sha256),
                    checked_utc = sources.Snapshot.CheckedUtc,
                    available_releases = sources.Snapshot.Releases,
                }
            )
        );
    }
    catch (Exception e)
    {
        Console.Error.WriteLine(e.Message);
        Environment.ExitCode = 2;
    }
    return;
}

Console.Error.WriteLine(
    "Usage: LobbyWatch.Cli --review-folder FOLDER [--recursive] [--refresh] or --check-source FILE or --recover-legion MATCH-HISTORY.json [--player TAG] FILE.w3g [FILE.w3g ...]"
);
Environment.ExitCode = 2;
