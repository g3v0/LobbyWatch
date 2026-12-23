using LobbyWatch;

internal static class ReviewFolderCommand
{
    internal static async Task Run(string[] args)
    {
        if (
            args.Length < 2
            || !Directory.Exists(args[1])
            || args.Skip(2).Any(a => a is not ("--recursive" or "--refresh"))
        )
            throw new ArgumentException("Usage: LobbyWatch.Cli --review-folder FOLDER [--recursive] [--refresh]");
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        var scratch = Directory.CreateTempSubdirectory("LobbyWatch-review-");
        try
        {
            using var catalog = new Catalog(Path.Combine(scratch.FullName, "review.sqlite"));
            using var sources = new OfficialSources(scratch.FullName);
            if (args.Contains("--refresh"))
                await sources.Refresh(true, stop.Token);
            var service = new MapFolderReview(catalog, sources, ScanService.DefinitionsOnly);
            var result = await service.ScanAsync(args[1], args.Contains("--recursive"), stop.Token);
            Console.WriteLine(
                Json.Write(
                    new
                    {
                        result.Root,
                        Files = result.Files.Select(f => new
                        {
                            f.Map.Path,
                            f.Map.Title,
                            f.Map.File?.Sha1,
                            f.Map.File?.Sha256,
                            f.Map.Error,
                            Finding = f.Finding.ToString(),
                            Evidence = f.Reputation?.Detail,
                            PublisherMismatch = f.Mismatch?.Conclusion,
                            Keep = f.Keep?.Path,
                            f.Destination,
                        }),
                        result.Offers,
                    }
                )
            );
            if (result.Files.Any(f => f.Finding == MapReviewFinding.Unreadable))
                Environment.ExitCode = 1;
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }
}
