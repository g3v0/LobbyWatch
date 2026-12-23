using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Wc3.Mpq;

internal static class MpqCompare
{
    // Use identical candidate member names for both readers.
    private static readonly string[] Names =
    [
        "war3map.lua",
        "war3map.j",
        @"scripts\war3map.lua",
        @"scripts\war3map.j",
        "blizzard.j",
        "common.j",
        "common.ai",
        @"scripts\blizzard.j",
        @"scripts\common.j",
        @"scripts\common.ai",
        "(listfile)",
        "(attributes)",
        "(signature)",
    ];

    private sealed record Row(
        uint Index,
        long Offset,
        uint Packed,
        uint Size,
        uint HashA,
        uint HashB,
        string Locale,
        string Name
    );

    private sealed record Digest(long Size, string Sha256);

    internal static async Task<int> Run(string path, string executable)
    {
        try
        {
            path = Path.GetFullPath(path);
            executable = Path.GetFullPath(executable);
            var limits = new MpqLimits();
            using var archive = MpqArchive.Open(path, limits, Names);
            Console.WriteLine(archive.Header);
            foreach (MpqNote note in archive.Notes)
                Console.WriteLine(note);

            var rows = await ReadListing(executable, path);
            var reference = rows.ToLookup(r => r.Index);
            var local = archive.Members.ToDictionary(m => m.BlockIndex);
            Console.WriteLine($"Members: Wc3.Mpq {local.Count}, mpqcli {reference.Count} ({rows.Count} listing rows).");
            bool agrees = true;
            var recovered = new HashSet<uint>();
            var unsupportedLzma = new HashSet<uint>();
            Digest? ReadLocal(MpqMember member, string label)
            {
                try
                {
                    byte[] data = archive.Read(member);
                    if (member.KeyRecovered)
                        recovered.Add(member.BlockIndex);
                    return new Digest(data.Length, Convert.ToHexString(SHA256.HashData(data)));
                }
                catch (MpqUnsupportedException ex) when (ex.Codec == "LZMA")
                {
                    unsupportedLzma.Add(member.BlockIndex);
                    Console.WriteLine($"{label} SHA-256 unavailable: {ex.Message}");
                }
                catch (MpqException ex)
                {
                    agrees = false;
                    Console.WriteLine($"{label} Wc3.Mpq read failed: {ex.Message}");
                }
                return null;
            }

            foreach (var member in archive.Members.Where(m => !reference.Contains(m.BlockIndex)))
            {
                // Expected: we list every block, mpqcli only the one a name reaches
                // (a second block under the same name, or one no hash entry points at).
                // It only has to be readable here.
                Console.WriteLine($"Wc3.Mpq only: #{member.BlockIndex} {member.Name ?? "(unnamed)"}");
                if (member.IsReadable)
                    ReadLocal(member, $"#{member.BlockIndex}");
            }
            foreach (Row row in rows)
            {
                if (!local.TryGetValue(row.Index, out var member))
                {
                    Console.WriteLine($"mpqcli only: #{row.Index} {row.Name} [{row.Locale}]");
                    agrees = false;
                    continue;
                }

                string label = $"#{row.Index} {row.Name} [{row.Locale}]";
                bool sizes = row.Packed == member.PackedSize && row.Size == member.Size;
                bool offset = row.Offset == unchecked((uint)(member.Offset - archive.Header.ArchiveOffset));
                Console.WriteLine(
                    $"{label} sizes {(sizes ? "agree" : "differ")} "
                        + $"(packed {member.PackedSize}/{row.Packed}, unpacked {member.Size}/{row.Size}), "
                        + $"offset {(offset ? "agrees" : "differs")}, reference hashes {row.HashA:X8}/{row.HashB:X8}."
                );
                bool knownHash = member.Hashes.Any(h => h.HashA == row.HashA && h.HashB == row.HashB);
                if (!knownHash && member.Hashes.Count != 0)
                {
                    Console.WriteLine($"{label} reference name hashes differ from the block's hash entries.");
                    agrees = false;
                }
                agrees &= sizes && offset;

                // Try the listing name if only StormLib resolved it. A synthetic
                // File######## name cannot supply a key unless its actual hashes match.
                if (member.Name is null && !member.KeyRecovered)
                    archive.AddNames([row.Name]);
                Digest? ours = ReadLocal(member, label);

                try
                {
                    var theirs = await RunTool(
                        executable,
                        ["read", path, row.Name, "-e", row.Locale],
                        (stream, token) => HashOutput(stream, limits.MemberBytes, token)
                    );
                    agrees &= theirs.Size == row.Size;
                    if (ours is not null)
                    {
                        bool equal = ours == theirs;
                        agrees &= equal;
                        Console.WriteLine(
                            $"{label} SHA-256 {(equal ? "agrees" : "differs")}: {ours.Sha256} / {theirs.Sha256}"
                        );
                    }
                    if (theirs.Size != row.Size)
                        Console.WriteLine($"{label} mpqcli read {theirs.Size} bytes, listed {row.Size}.");
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException)
                {
                    agrees = false;
                    Console.WriteLine($"{label} mpqcli read failed: {ex.Message}");
                }
            }
            Console.WriteLine($"Members read with a recovered key: {recovered.Count}.");
            Console.WriteLine($"Unsupported LZMA: {unsupportedLzma.Count} members.");
            if (!agrees)
                return 1;
            return unsupportedLzma.Count == 0 ? 0 : 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"MPQ comparison failed: {ex.Message}");
            return 1;
        }
    }

    private static async Task<List<Row>> ReadListing(string executable, string path)
    {
        string names = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(names, string.Join('\n', Names) + "\n", new UTF8Encoding(false));
            List<string> args = ["list", path, "-a", "-l", names];
            string[] properties =
            [
                "file-index",
                "byte-offset",
                "compressed-size",
                "file-size",
                "name-hash1",
                "name-hash2",
                "locale",
            ];
            foreach (string property in properties)
            {
                args.Add("-q");
                args.Add(property);
            }
            string text = await RunTool(executable, args, async (stream, token) =>
            {
                using var buffer = new MemoryStream();
                await Consume(stream, 8 * 1024 * 1024, buffer.Write, token);
                return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
            });
            var rows = new List<Row>();
            using var reader = new StringReader(text);
            while (reader.ReadLine() is string line)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                string[] fields = line.Split((char[]?)null, 8, StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length != 8)
                    throw new InvalidDataException($"Invalid mpqcli listing row: {line}");
                rows.Add(
                    new Row(
                        uint.Parse(fields[0], CultureInfo.InvariantCulture),
                        Convert.ToInt64(fields[1], 16),
                        uint.Parse(fields[2], CultureInfo.InvariantCulture),
                        uint.Parse(fields[3], CultureInfo.InvariantCulture),
                        Convert.ToUInt32(fields[4], 16),
                        Convert.ToUInt32(fields[5], 16),
                        fields[6],
                        fields[7]
                    )
                );
            }
            return rows;
        }
        finally
        {
            File.Delete(names);
        }
    }

    private static async Task<Digest> HashOutput(Stream stream, long limit, CancellationToken token)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long size = await Consume(stream, limit, sha.AppendData, token);
        return new Digest(size, Convert.ToHexString(sha.GetHashAndReset()));
    }

    private static async Task<long> Consume(
        Stream stream,
        long limit,
        Action<byte[], int, int> accept,
        CancellationToken token
    )
    {
        byte[] buffer = new byte[8192];
        long total = 0;
        int count;
        while ((count = await stream.ReadAsync(buffer, token)) > 0)
        {
            total += count;
            if (total > limit)
                throw new InvalidDataException("mpqcli output exceeds its limit.");
            accept(buffer, 0, count);
        }
        return total;
    }

    private static async Task<T> RunTool<T>(
        string executable,
        IEnumerable<string> args,
        Func<Stream, CancellationToken, Task<T>> read
    )
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in args)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("mpqcli could not start.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var errors = ReadErrors(process.StandardError, timeout.Token);
        try
        {
            T result = await read(process.StandardOutput.BaseStream, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            string detail = await errors;
            if (process.ExitCode != 0)
                throw new IOException($"mpqcli exited with {process.ExitCode}: {detail}");
            return result;
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            // Always observe the pending read, including after an output-limit failure.
            try
            {
                await errors;
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        }
    }

    private static async Task<string> ReadErrors(StreamReader reader, CancellationToken token)
    {
        var text = new StringBuilder();
        char[] buffer = new char[1024];
        int count;
        while ((count = await reader.ReadAsync(buffer, token)) > 0)
            text.Append(buffer, 0, Math.Min(count, 4096 - text.Length));
        return text.ToString();
    }
}
