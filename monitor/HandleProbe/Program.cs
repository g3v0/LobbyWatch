using System.IO.Pipes;
using System.Text;
using LobbyWatch;

if (args.Length == 2 && args[0] == "--pipe")
{
    using var pipe = new NamedPipeClientStream(".", args[1], PipeDirection.InOut, PipeOptions.Asynchronous);
    await pipe.ConnectAsync(10000);
    using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, true);
    using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
    await writer.WriteLineAsync(Json.Write(new { pid = Environment.ProcessId }));
    while (await ProbeClient.ReadFrame(reader, 65536) is { } line)
    {
        var request = Json.Read<ProbeRequest>(line);
        await writer.WriteLineAsync(Json.Write(HandleSnapshot.Capture(request)));
    }
    return;
}
if (args.Length == 3 && args[0] == "--snapshot" && int.TryParse(args[1], out int pid) && pid > 0)
{
    Console.WriteLine(Json.Write(HandleSnapshot.Capture(new(pid, 0, args[2]))));
    return;
}
Console.Error.WriteLine("LobbyWatch.HandleProbe --snapshot PID MAPS_FOLDER (read-only diagnostic)");
Environment.ExitCode = 2;
