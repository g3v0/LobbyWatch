using System.Runtime.InteropServices;
using LobbyWatch;
using Microsoft.Win32.SafeHandles;
using Wc3.Mpq;

internal static class Program
{
    [DllImport("advapi32.dll")]
    static extern bool GetTokenInformation(nint token, int kind, out uint value, uint size, out uint length);

    [DllImport("kernel32.dll")]
    static extern bool IsProcessInJob(nint process, nint job, out bool inJob);

    [DllImport("kernel32.dll")]
    static extern uint SetErrorMode(uint mode);

    static int Main()
    {
        SetErrorMode(0x8003); // No critical-error, crash or missing-file dialogs.
        // No path or standalone mode. Check the token and job before accepting data.
        if (
            !GetTokenInformation(-4, 29, out uint contained, sizeof(uint), out _)
            || contained != 1
            || !IsProcessInJob(-1, 0, out bool inJob)
            || !inJob
        )
            return 2;
        try
        {
            using var input = new BinaryReader(Console.OpenStandardInput());
            using var output = new BinaryWriter(new BufferedStream(Console.OpenStandardOutput(), 65536));
            for (int request = 1; request <= MapReaderProtocol.BatchSize; request++)
            {
                if (input.ReadInt32() != MapReaderProtocol.Version || input.ReadInt32() != request)
                    return 3;
                MapRead kind = (MapRead)input.ReadByte();
                ushort locale = input.ReadUInt16();
                if (request != 1 && kind != MapRead.Title)
                    return 3;
                using var handle = new SafeFileHandle((nint)input.ReadInt64(), ownsHandle: true);
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                Action reply;
                using (var file = new FileStream(handle, FileAccess.Read, 1))
                    reply = Read(file, locale, kind, output);
                long ticks = System.Diagnostics.Stopwatch.GetElapsedTime(start).Ticks;
                // Release the duplicated map handle before acknowledging this request.
                output.Write(MapReaderProtocol.Version);
                output.Write(request);
                output.Write(ticks);
                reply();
                output.Flush();
                if (kind != MapRead.Title)
                    break;
            }
            return 0;
        }
        catch (EndOfStreamException)
        {
            return 0;
        }
        catch (Exception)
        {
            return 4;
        } // Closing the pipe rejects the entire result.
    }

    static Action Read(FileStream file, ushort locale, MapRead kind, BinaryWriter output)
    {
        if (kind is MapRead.Title or MapRead.Download)
        {
            if (kind == MapRead.Download)
            {
                Span<byte> signature = stackalloc byte[4];
                file.ReadExactly(signature);
                if (file.Length < 512 || !(signature.SequenceEqual("MPQ\x1a"u8) || signature.SequenceEqual("HM3W"u8)))
                    throw new InvalidDataException();
            }
            var titles = MpqArchive.ReadMapTitles(file, locale);
            return () => MapReaderProtocol.WriteTitle(output, titles);
        }
        if (kind == MapRead.Preview)
        {
            var image = MpqArchive.ReadMapPreview(file, locale, default, BlpJpeg.Decode);
            return () => MapReaderProtocol.WriteDetails(output, null, image);
        }
        if (kind is not (MapRead.About or MapRead.Details or MapRead.Loading))
            throw new InvalidDataException();
        var details = MpqArchive.ReadMapDetails(
            file,
            locale,
            kind == MapRead.Loading,
            decodeJpeg: BlpJpeg.Decode,
            includeImage: kind != MapRead.About
        );
        return () => MapReaderProtocol.WriteDetails(output, details.Info, details.Image);
    }
}
