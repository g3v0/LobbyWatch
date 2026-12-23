using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LobbyWatch;
using Wc3.SimpleApi;

internal static class LocalApiTests
{
    public static async Task Run()
    {
        int checks = 0;
        void Check(bool ok, string detail)
        {
            if (!ok)
                throw new Exception(detail);
            checks++;
            Console.WriteLine("PASS " + detail);
        }
        var folder = Directory.CreateTempSubdirectory("shutdown-fixture-");
        try
        {
            var trace = new ShutdownLog(folder.FullName, true);
            Check((await trace.LastExitAsync()).ExitUtc == null, "an empty profile has no recorded Warcraft exit");
            trace.GamePresence(true);
            using var stalled = new FixtureSocket([([], WebSocketMessageType.Close, true)]) { Stall = true };
            var acknowledged = await LocalApiClient
                .ReceiveAsync(stalled, 1024, _ => throw new Exception(), CancellationToken.None, trace.Socket)
                .WaitAsync(TimeSpan.FromSeconds(3));
            Check(!acknowledged && stalled.CloseAttempts == 1, "stalled close is bounded and falls back to abort");
            trace.OverlaysCleared();
            trace.GamePresence(false);
            await trace.Drained;
            var log = Path.Combine(folder.FullName, "shutdown.log");
            Check(
                File.ReadAllLines(log)
                    .Select(l => l.Split(' ').Last())
                    .SequenceEqual([
                        "Game.Detected",
                        "Socket.CloseReceived",
                        "Socket.CloseTimedOut",
                        "Overlay.TrackingStopped",
                        "Game.ExitObserved",
                    ]),
                "shutdown record contains ordered event labels without message data"
            );
            int rev = trace.ExitRevision;
            trace.Socket(SocketEvent.Aborted);
            var exitSummary = await trace.LastExitAsync();
            Check(
                trace.ExitRevision > rev
                    && exitSummary.CloseResult == ShutdownStep.CloseTimedOut
                    && exitSummary.Timeline.Last().Step == ShutdownStep.Aborted,
                "late cleanup updates the exit without hiding an earlier timeout"
            );
            trace.GamePresence(true);
            rev = trace.ExitRevision;
            trace.Socket(SocketEvent.Connected);
            trace.OverlaysCleared();
            Check(
                trace.ExitRevision == rev && (await trace.LastExitAsync()).ExitUtc == exitSummary.ExitUtc,
                "an active session leaves the last exit intact without refreshing on ordinary overlay changes"
            );
            File.WriteAllText(log, new string('x', 65536));
            trace.Socket(SocketEvent.Connected);
            await trace.Drained;
            Check(
                File.Exists(log + ".previous") && new FileInfo(log).Length < 100,
                "local diagnostics rotate at 64 KiB"
            );
            var exitTime = DateTime.UnixEpoch.AddDays(10);
            string Line(int seconds, string label) => $"{exitTime.AddSeconds(seconds):O} {label}\r\n";
            File.WriteAllText(
                log + ".previous",
                Line(-100, "Game.ExitObserved")
                    + Line(-80, "Game.Detected")
                    + Line(-61, "Socket.Aborted")
                    + Line(-2, "Socket.PeerGoingAway")
                    + Line(-1, "Socket.CloseAcknowledged")
            );
            File.WriteAllText(
                log,
                Line(0, "Game.ExitObserved")
                    + Line(1, "Overlay.TrackingStopped")
                    + Line(2, "Game.Detected")
                    + Line(3, "Socket.Aborted")
            );
            var reopened = new ShutdownLog(folder.FullName, true);
            var report = await reopened.LastExitAsync();
            Check(
                !report.Partial
                    && report.ExitUtc == exitTime
                    && report.CloseResult == ShutdownStep.CloseAcknowledged
                    && report
                        .Timeline.Select(e => e.Step)
                        .SequenceEqual([
                            ShutdownStep.PeerGoingAway,
                            ShutdownStep.CloseAcknowledged,
                            ShutdownStep.ExitObserved,
                            ShutdownStep.TrackingStopped,
                        ]),
                "a restart joins rotated records and stops at the next launch"
            );
            File.WriteAllText(
                log,
                Line(0, "Game.ExitObserved")
                    + Line(11, "Socket.Aborted")
                    + Line(12, "unknown private text")
                    + "bad line"
            );
            report = await reopened.LastExitAsync();
            Check(
                report.Partial && report.Timeline.Count == 3 && report.Timeline.Last().Utc == exitTime,
                "late events, unknown text and damaged lines stay out of the exit timeline"
            );
            File.WriteAllText(log, Line(0, "Game.Detected") + Line(1, "Game.ExitObserved") + Line(2, "Socket.Aborted"));
            report = await reopened.LastExitAsync();
            Check(
                report.CloseResult == ShutdownStep.Aborted && report.Timeline.Count == 2,
                "a previous connection cannot supply a new session's close result"
            );
            File.WriteAllText(
                log,
                Line(-2, "Game.Detected")
                    + string.Concat(Enumerable.Repeat(Line(-1, "Overlay.TrackingStopped"), 80))
                    + Line(0, "Game.ExitObserved")
                    + string.Concat(Enumerable.Repeat(Line(1, "Socket.Aborted"), 80))
            );
            report = await reopened.LastExitAsync();
            Check(
                report.Partial
                    && report.Timeline.Count == 64
                    && report.Timeline.Count(e => e.Step == ShutdownStep.ExitObserved) == 1,
                "a noisy report keeps the exit and caps the displayed and copied timeline"
            );
            File.WriteAllText(log, new string('x', 70000));
            File.WriteAllText(log + ".previous", Line(-1, "Socket.CloseAcknowledged"));
            Check(
                await reopened.LastExitAsync() is { Partial: true, ExitUtc: null },
                "oversized logs are bounded and a socket close alone never establishes a game exit"
            );
        }
        finally
        {
            folder.Delete(true);
        }
        const string session = "1234567890123456789";
        Check(
            SessionTokens.Find(Encoding.UTF8.GetBytes("x?guid=" + session + "\0")).Single() == session,
            "ASCII session prefix discovery"
        );
        Check(
            SessionTokens.Find(Encoding.Unicode.GetBytes("webui-socket/" + session + "\0")).Single() == session,
            "UTF-16 session prefix discovery"
        );
        Check(
            SessionTokens.Find(Encoding.ASCII.GetBytes("?guid=123\0?guid=" + new string('1', 33) + "\0")).Length == 0,
            "short and oversized session tokens rejected"
        );
        Check(
            SessionTokens.Find(Encoding.ASCII.GetBytes("?guid=" + session)).Length == 0,
            "incomplete token at chunk end rejected until overlap"
        );
        byte[] raw = new byte[13];
        raw = raw.Concat(Encoding.UTF8.GetBytes("Maps/Download/Fixture.w3x\0FixtureHost\0\0"))
            .Concat(Enumerable.Range(1, 20).Select(n => (byte)n))
            .ToArray();
        byte[] encoded = Encode(raw);
        var candidate = StatString.Parse(encoded)!;
        Check(candidate.Sha1 == "0102030405060708090a0b0c0d0e0f1011121314", "encoded advertised SHA-1 decoded");
        Check(
            StatString
                .Find(
                    new byte[31]
                        .Concat(encoded)
                        .ToArray()
                )
                .Single()
                .Offset == 31,
            "statstring anchor preserves address offset"
        );
        Check(StatString.Parse(encoded[..^10]) == null, "truncated digest cannot become evidence");
        var now = DateTimeOffset.UtcNow;
        var tracker = new ListingTracker();
        object Game(int id, string host = "FixtureHost", string path = "Maps/Download/Fixture.w3x") =>
            new
            {
                id,
                name = "Fixture lobby",
                mapFile = path,
                mapProperties = new { playerHost = host, mapName = "Fixture map" },
                currentPlayers = 1,
                maxPlayers = 8,
            };
        string Event(string type, object payload) => JsonSerializer.Serialize(new { messageType = type, payload });
        tracker.Apply(Event("GameList", new { games = new[] { Game(1), Game(2, "OtherHost") } }), now);
        var evidence = new[] { new MapEvidence(candidate, now) };
        Check(
            tracker.Associate(evidence, now).Single(x => x.Listing.Id == 1).Status == AssociationStatus.Candidate,
            "path and exact host give experimental candidate"
        );
        Check(
            tracker.Associate(evidence, now).Single(x => x.Listing.Id == 2).Status == AssociationStatus.Missing,
            "same filename with another host cannot inherit hash"
        );
        var conflicting = evidence.Append(new MapEvidence(candidate with { Sha1 = new string('a', 40) }, now));
        Check(
            tracker.Associate(conflicting, now).Single(x => x.Listing.Id == 1)
                is { Status: AssociationStatus.Ambiguous, Sha1: null },
            "conflicting hashes never select a winner"
        );
        Check(
            tracker.Associate(evidence, now.AddSeconds(16)).First().Status == AssociationStatus.Stale,
            "hash evidence expires independently of listing"
        );
        tracker.Apply(Event("GameListUpdate", new { game = new { id = 1, currentPlayers = 4 } }), now.AddSeconds(10));
        Check(
            tracker.Listings.Single(x => x.Id == 1).Players == 4
                && tracker.Listings.Single(x => x.Id == 1).MapFile == candidate.Path,
            "partial player update retains map identity"
        );
        tracker.Apply(Event("GameListRemove", new { game = new { id = 1 } }), now.AddSeconds(11));
        Check(tracker.Listings.All(x => x.Id != 1), "removed listing disappears");
        tracker.Apply(Event("GameList", new { games = new[] { Game(1) } }), now.AddSeconds(12));
        Check(
            tracker.Associate(evidence, now.AddSeconds(13)).Single().Status == AssociationStatus.Stale,
            "reused listing ID rejects evidence from its previous lifetime"
        );
        tracker.Reset();
        Check(tracker.Listings.Count == 0, "disconnect resets listing identities");
        tracker.Apply(Event("GameList", new { games = new[] { Game(1), Game(1) } }), now);
        Check(tracker.Listings.Count == 0, "duplicate IDs invalidate a snapshot");

        string json = "{\"messageType\":\"Fixture\",\"payload\":\"界\"}";
        byte[] data = Encoding.UTF8.GetBytes(json);
        int split = Array.IndexOf(data, (byte)0xe7) + 1;
        using (
            var socket = new FixtureSocket([
                (data[..split], WebSocketMessageType.Text, false),
                (data[split..], WebSocketMessageType.Text, true),
                ([], WebSocketMessageType.Close, true),
            ])
        )
        {
            var messages = new List<SocketMessage>();
            await LocalApiClient.ReceiveAsync(socket, 1024, messages.Add, CancellationToken.None);
            Check(messages.Single().Text == json, "fragmented UTF-8 is decoded after whole-message assembly");
        }
        using (
            var socket = new FixtureSocket([
                (new byte[100], WebSocketMessageType.Text, false),
                (new byte[100], WebSocketMessageType.Text, true),
            ])
        )
        {
            try
            {
                await LocalApiClient.ReceiveAsync(socket, 150, _ => { }, CancellationToken.None);
                throw new Exception("Limit ignored");
            }
            catch (IOException)
            {
                Check(true, "message size bound applies across fragments");
            }
        }
        using (var socket = new FixtureSocket([([255], WebSocketMessageType.Text, true)]))
        {
            try
            {
                await LocalApiClient.ReceiveAsync(socket, 1024, _ => { }, CancellationToken.None);
                throw new Exception("UTF-8 accepted");
            }
            catch (IOException)
            {
                Check(true, "invalid UTF-8 rejected");
            }
        }
        using (var socket = new FixtureSocket([]))
        using (var timeout = new CancellationTokenSource(100))
        {
            try
            {
                await LocalApiClient.ReceiveAsync(socket, 1024, _ => { }, timeout.Token);
                throw new Exception("Cancellation ignored");
            }
            catch (OperationCanceledException)
            {
                Check(true, "idle receive cancels promptly");
            }
        }

        var syntheticGame = new GameProcess(123, 456, "synthetic.exe", NativeBuildProfile.SupportedVersion);
        int endpointQueries = 0,
            profileResolves = 0;
        var terminalStatuses = new List<ConnectionUpdate>();
        using (var cancelTerminal = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
        {
            var terminalReported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var unsupported = new LocalApiClient
            {
                ReconnectDelay = TimeSpan.FromMilliseconds(100),
                ReadOwnedPorts = _ =>
                {
                    endpointQueries++;
                    return [new(IPAddress.Loopback, 12345)];
                },
                SessionSource = _ => new NativeSessionDiscovery(
                    syntheticGame,
                    _ =>
                    {
                        profileResolves++;
                        return new(null, ObservationFailureReason.UnsupportedBuild, "Synthetic unsupported build");
                    },
                    _ => throw new Exception("Unsupported build opened memory"),
                    _ => { }
                ),
            };
            var observation = unsupported.RunAsync(
                syntheticGame,
                update =>
                {
                    terminalStatuses.Add(update);
                    if (update.FailureReason == ObservationFailureReason.UnsupportedBuild)
                        terminalReported.TrySetResult();
                },
                _ => throw new Exception("No message expected"),
                cancelTerminal.Token
            );
            await terminalReported.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await Task.Delay(250);
            Check(
                endpointQueries == 1 && profileResolves == 1,
                "terminal profile failure stops repeated endpoint queries and resolution"
            );
            cancelTerminal.Cancel();
            await observation;
        }
        Check(
            terminalStatuses.Any(s =>
                s.State == LocalApiConnectionState.Unavailable
                && s.FailureReason == ObservationFailureReason.UnsupportedBuild
                && !s.Retryable
            ),
            "unsupported builds expose a structured nonretryable connection reason"
        );
        Check(
            terminalStatuses.Last()
                is {
                    State: LocalApiConnectionState.Stopped,
                    FailureReason: ObservationFailureReason.Cancelled,
                    Retryable: false
                },
            "cancellation ends a terminal wait with an explicit stopped status"
        );

        var temporaryStatuses = new List<ConnectionUpdate>();
        endpointQueries = 0;
        using (var cancelRetry = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
        {
            var denied = new LocalApiClient
            {
                ReadOwnedPorts = _ =>
                {
                    endpointQueries++;
                    throw new System.ComponentModel.Win32Exception(5, "private path must not escape");
                },
                SessionSource = _ => new FixtureSession(),
            };
            await denied.RunAsync(
                syntheticGame,
                update =>
                {
                    temporaryStatuses.Add(update);
                    if (update.FailureReason == ObservationFailureReason.AccessDenied)
                        cancelRetry.Cancel();
                },
                _ => { },
                cancelRetry.Token
            );
        }
        Check(
            endpointQueries == 1
                && temporaryStatuses.Any(s => s.FailureReason == ObservationFailureReason.AccessDenied && s.Retryable)
                && temporaryStatuses.All(s => !s.Detail.Contains("private path")),
            "access denial is retryable and cancellation interrupts the retry delay without leaking error details"
        );

        var waitingStatuses = new List<ConnectionUpdate>();
        using (var stopWaiting = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
        {
            var waiting = new LocalApiClient { ReadOwnedPorts = _ => [], SessionSource = _ => new FixtureSession() };
            await waiting.RunAsync(
                syntheticGame,
                update =>
                {
                    waitingStatuses.Add(update);
                    if (update.State == LocalApiConnectionState.WaitingForListener)
                        stopWaiting.Cancel();
                },
                _ => { },
                stopWaiting.Token
            );
        }
        Check(
            waitingStatuses.First()
                is {
                    State: LocalApiConnectionState.WaitingForListener,
                    FailureReason: ObservationFailureReason.None,
                    Retryable: true
                },
            "waiting for a listener is a distinct state rather than a parsed detail string"
        );

        var changedStatuses = new List<ConnectionUpdate>();
        endpointQueries = 0;
        using (var stopChanged = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
        {
            var changedReported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var changed = new LocalApiClient
            {
                ReconnectDelay = TimeSpan.FromMilliseconds(100),
                SessionSource = _ => new FixtureSession(),
                ReadOwnedPorts = _ =>
                {
                    endpointQueries++;
                    throw new GameProcessChangedException();
                },
            };
            var observation = changed.RunAsync(
                syntheticGame,
                update =>
                {
                    changedStatuses.Add(update);
                    if (update.FailureReason == ObservationFailureReason.ProcessChanged)
                        changedReported.TrySetResult();
                },
                _ => { },
                stopChanged.Token
            );
            await changedReported.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await Task.Delay(250);
            stopChanged.Cancel();
            await observation;
        }
        Check(
            endpointQueries == 1
                && changedStatuses.Any(s => s.FailureReason == ObservationFailureReason.ProcessChanged && !s.Retryable),
            "process replacement has a terminal structured reason and does not repeatedly query the replaced PID"
        );

        using var process = Process.GetCurrentProcess();
        var self = GameProcess.Capture(process.Id, process.StartTime.ToUniversalTime().Ticks, Environment.ProcessPath!);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Check(
            OwnedPorts.Read(self).Contains((IPEndPoint)listener.LocalEndpoint),
            "driver-free TCP table identifies owned loopback fixture"
        );
        using (var connectedClient = new TcpClient())
        {
            await connectedClient.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            using var accepted = await listener.AcceptTcpClientAsync();
            var ports = OwnedPorts.Read(self);
            Check(
                ports.Contains((IPEndPoint)listener.LocalEndpoint)
                    && !ports.Contains((IPEndPoint)connectedClient.Client.LocalEndPoint!),
                "listener query excludes established client endpoints while retaining the server"
            );
        }
        if (Socket.OSSupportsIPv6)
        {
            using var listener6 = new TcpListener(IPAddress.IPv6Loopback, 0);
            listener6.Start();
            Check(
                OwnedPorts.Read(self).Contains((IPEndPoint)listener6.LocalEndpoint),
                "listener query retains owned IPv6 loopback endpoints"
            );
        }
        try
        {
            (self with { StartedTicks = 1 }).Validate();
            throw new Exception("Identity accepted");
        }
        catch (IOException)
        {
            Check(true, "process-start mismatch prevents access");
        }
        // Exercise a real RFC6455 upgrade and fragmented delivery over loopback.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        async Task PeerClose()
        {
            using var tcp = await listener.AcceptTcpClientAsync(deadline.Token);
            var stream = tcp.GetStream();
            using var headers = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
            string? key = null;
            int bytes = 0;
            while (await headers.ReadLineAsync(deadline.Token) is { Length: > 0 } line)
            {
                bytes += line.Length;
                if (bytes > 8192)
                    throw new IOException("Header limit");
                if (line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
                    key = line.Split(':', 2)[1].Trim();
            }
            string accept = Convert.ToBase64String(
                SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"))
            );
            await stream.WriteAsync(
                Encoding.ASCII.GetBytes(
                    "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: "
                        + accept
                        + "\r\n\r\n"
                ),
                deadline.Token
            );
            using var ws = WebSocket.CreateFromStream(stream, true, null, TimeSpan.FromSeconds(30));
            await ws.SendAsync(data.AsMemory(0, split), WebSocketMessageType.Text, false, deadline.Token);
            await ws.SendAsync(data.AsMemory(split), WebSocketMessageType.Text, true, deadline.Token);
            await ws.CloseOutputAsync(WebSocketCloseStatus.EndpointUnavailable, "private reason", deadline.Token);
            var reply = await ws.ReceiveAsync(new ArraySegment<byte>(new byte[64]), deadline.Token);
            Check(
                reply.MessageType == WebSocketMessageType.Close
                    && reply.CloseStatus == WebSocketCloseStatus.EndpointUnavailable
                    && string.IsNullOrEmpty(reply.CloseStatusDescription),
                "peer receives a 1001 close acknowledgement without echoed text"
            );
        }
        var server = PeerClose();
        using (var client = new ClientWebSocket())
        {
            client.Options.Proxy = null;
            await client.ConnectAsync(
                new Uri($"ws://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/fixture"),
                deadline.Token
            );
            var received = new List<SocketMessage>();
            await LocalApiClient.ReceiveAsync(client, 1024, received.Add, deadline.Token);
            Check(received.Single().Text == json, "real loopback WebSocket fragmentation and close handled");
        }
        await server;
        using (var exit = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
        {
            var events = new List<SocketEvent>();
            var departing = new LocalApiClient
            {
                ReconnectDelay = TimeSpan.FromMilliseconds(100),
                SessionSource = _ => new FixtureSession(),
                Diagnostics = item =>
                {
                    events.Add(item);
                    if (item == SocketEvent.ReconnectDeferred)
                        exit.CancelAfter(350);
                },
            };
            await Task.WhenAll(PeerClose(), departing.RunAsync(self, _ => { }, _ => { }, exit.Token));
            Check(
                events.SequenceEqual([
                    SocketEvent.Connected,
                    SocketEvent.PeerGoingAway,
                    SocketEvent.CloseAcknowledged,
                    SocketEvent.ReconnectDeferred,
                ]) && !listener.Pending(),
                "a going-away close leaves the listener alone until the owner cancels"
            );
        }
        using var lifecycleDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        int connects = 0,
            deliveries = 0,
            quietConnections = 0;
        var reconnectServer = Task.Run(async () =>
        {
            try
            {
                for (int i = 0; i < 2; i++)
                {
                    using var tcp = await listener.AcceptTcpClientAsync(lifecycleDeadline.Token);
                    var stream = tcp.GetStream();
                    using var headers = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                    string? key = null;
                    while (await headers.ReadLineAsync(lifecycleDeadline.Token) is { Length: > 0 } line)
                        if (line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
                            key = line.Split(':', 2)[1].Trim();
                    string accept = Convert.ToBase64String(
                        SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"))
                    );
                    await stream.WriteAsync(
                        Encoding.ASCII.GetBytes(
                            "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: "
                                + accept
                                + "\r\n\r\n"
                        ),
                        lifecycleDeadline.Token
                    );
                    using var socket = WebSocket.CreateFromStream(stream, true, null, TimeSpan.FromSeconds(30));
                    // The real menu can be idle on connection. Watch both the initial
                    // connection and the reconnect before sending any fixture message.
                    if (tcp.Client.Poll(TimeSpan.FromMilliseconds(250), SelectMode.SelectRead))
                        throw new IOException("The menu client sent data or closed before the first broadcast");
                    quietConnections++;
                    await socket.SendAsync(data.AsMemory(), WebSocketMessageType.Text, true, lifecycleDeadline.Token);
                    if (i == 0)
                    {
                        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", lifecycleDeadline.Token);
                        var reply = await socket.ReceiveAsync(
                            new ArraySegment<byte>(new byte[32]),
                            lifecycleDeadline.Token
                        );
                        if (reply.CloseStatus != WebSocketCloseStatus.NormalClosure)
                            throw new IOException("Missing close acknowledgement");
                    }
                    else
                        await Task.Delay(Timeout.Infinite, lifecycleDeadline.Token);
                }
            }
            catch (OperationCanceledException) when (lifecycleDeadline.IsCancellationRequested) { }
        });
        var traceEvents = new List<SocketEvent>();
        var connector = new LocalApiClient
        {
            Diagnostics = traceEvents.Add,
            ReconnectDelay = TimeSpan.FromMilliseconds(100),
            SessionSource = _ => new FixtureSession(),
            CanDiscoverSession = () => throw new Exception("Cached reconnect must not ask to read native memory"),
        };
        var lifecycleStatuses = new List<ConnectionUpdate>();
        await connector.RunAsync(
            self,
            s =>
            {
                lifecycleStatuses.Add(s);
                if (s.Connected)
                    connects++;
            },
            m =>
            {
                deliveries++;
                if (deliveries == 2)
                    lifecycleDeadline.Cancel();
            },
            lifecycleDeadline.Token
        );
        await reconnectServer;
        Check(
            traceEvents.SequenceEqual([
                SocketEvent.Connected,
                SocketEvent.CloseReceived,
                SocketEvent.CloseAcknowledged,
                SocketEvent.Connected,
                SocketEvent.Aborted,
            ]),
            "normal close avoids abort and cancellation still stops idle observation"
        );
        Check(
            quietConnections == 2,
            "both cold and replacement connections wait for the server's first broadcast without sending a request"
        );
        Check(
            connects == 2 && deliveries == 2,
            "connection loss reconnects to owned listener and cancellation stops the lifecycle"
        );
        Check(connects == 2, "cached session reconnects do not request a fresh discovery permission");
        Check(
            lifecycleStatuses.Any(s => s.State == LocalApiConnectionState.Connecting)
                && lifecycleStatuses.Count(s => s.State == LocalApiConnectionState.Connected) == 2
                && lifecycleStatuses.Any(s => s.State == LocalApiConnectionState.Disconnected && s.Retryable)
                && lifecycleStatuses.Last()
                    is { State: LocalApiConnectionState.Stopped, FailureReason: ObservationFailureReason.Cancelled },
            "connection lifecycle exposes connecting, connected, disconnected and stopped states"
        );
        await VerifyDiscoveryPolicy(Check);
        Console.WriteLine($"{checks} local API checks passed.");
    }

    static async Task VerifyDiscoveryPolicy(Action<bool, string> check)
    {
        var game = new GameProcess(123, 456, "synthetic.exe", NativeBuildProfile.SupportedVersion);
        var source = new PolicySession();
        var statuses = new List<ConnectionUpdate>();
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
        {
            var client = new LocalApiClient
            {
                ReconnectDelay = TimeSpan.FromMilliseconds(100),
                SessionSource = _ => source,
                ReadOwnedPorts = _ => [new(IPAddress.Loopback, 12345)],
                CanDiscoverSession = () => false,
            };
            await client.RunAsync(
                game,
                status =>
                {
                    statuses.Add(status);
                    if (status.FailureReason == ObservationFailureReason.DiscoveryDeferred)
                        deadline.Cancel();
                },
                _ => { },
                deadline.Token
            );
        }
        check(
            source.Advances == 0 && source.Disposals == 1,
            "denied discovery performs no native attempt and disposes its logical source"
        );
        check(
            statuses.First()
                is {
                    State: LocalApiConnectionState.Unavailable,
                    FailureReason: ObservationFailureReason.DiscoveryDeferred,
                    Retryable: true,
                    DiscoveryAttemptedBytes: 0
                },
            "policy deferral is structured, retryable and reports no native read bytes"
        );
        check(
            statuses.Last().State == LocalApiConnectionState.Stopped,
            "cancellation interrupts a deferred discovery wait"
        );

        source = new PolicySession();
        bool permitted = false;
        int deferrals = 0;
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
        {
            var client = new LocalApiClient
            {
                ReconnectDelay = TimeSpan.FromMilliseconds(100),
                SessionSource = _ => source,
                ReadOwnedPorts = _ => [new(IPAddress.Loopback, 12345)],
                CanDiscoverSession = () => permitted,
            };
            await client.RunAsync(
                game,
                status =>
                {
                    if (status.FailureReason == ObservationFailureReason.DiscoveryDeferred)
                    {
                        deferrals++;
                        permitted = true;
                    }
                    if (status.State == LocalApiConnectionState.Discovering)
                        deadline.Cancel();
                },
                _ => { },
                deadline.Token
            );
        }
        check(
            deferrals == 1 && source.Advances == 1 && source.Disposals == 1,
            "granting permission resumes the existing observation without replacing its source"
        );

        source = new PolicySession();
        permitted = true;
        deferrals = 0;
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
        {
            var client = new LocalApiClient
            {
                ReconnectDelay = TimeSpan.FromMilliseconds(100),
                SessionSource = _ => source,
                ReadOwnedPorts = _ => [new(IPAddress.Loopback, 12345)],
                CanDiscoverSession = () => permitted,
            };
            await client.RunAsync(
                game,
                status =>
                {
                    if (status.State == LocalApiConnectionState.Discovering)
                        permitted = false;
                    if (status.FailureReason == ObservationFailureReason.DiscoveryDeferred)
                    {
                        deferrals++;
                        deadline.Cancel();
                    }
                },
                _ => { },
                deadline.Token
            );
        }
        check(source.Advances == 1 && deferrals == 1, "revoked permission prevents the next fresh discovery attempt");

        source = new PolicySession();
        statuses.Clear();
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
        {
            var client = new LocalApiClient
            {
                SessionSource = _ => source,
                ReadOwnedPorts = _ => [new(IPAddress.Loopback, 12345)],
                CanDiscoverSession = () => throw new InvalidOperationException("Synthetic policy failure"),
            };
            try
            {
                await client.RunAsync(game, statuses.Add, _ => { }, deadline.Token);
                throw new Exception("Policy failure swallowed");
            }
            catch (LocalApiCallbackException)
            {
                check(
                    source.Advances == 0 && source.Disposals == 1,
                    "policy callback failure stops observation and closes the source without native access"
                );
            }
        }
        check(statuses.Count == 0, "failed policy callbacks do not trigger misleading retry or stopped callbacks");
    }

    sealed class PolicySession : ISessionSource
    {
        public int Advances,
            Disposals;
        public long BytesRead => 0;
        public IReadOnlyList<string> Cached => [];

        public string[] Advance(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Advances++;
            return [];
        }

        public void Reject(string value) { }

        public void Dispose() => Disposals++;
    }

    static byte[] Encode(byte[] bytes)
    {
        var result = new List<byte>();
        for (int i = 0; i < bytes.Length; )
        {
            int mask = result.Count;
            result.Add(1);
            for (int bit = 1; bit <= 7 && i < bytes.Length; bit++, i++)
            {
                byte b = bytes[i];
                if ((b & 1) != 0)
                    result[mask] |= (byte)(1 << bit);
                result.Add((byte)((b & 1) != 0 ? b : b + 1));
            }
        }
        result.Add(0);
        return result.ToArray();
    }

    sealed class FixtureSession : ISessionSource
    {
        public long BytesRead => 0;
        public IReadOnlyList<string> Cached => ["1234567890123456789"];

        public string[] Advance(CancellationToken token) => Cached.ToArray();

        public void Reject(string value) { }

        public void Dispose() { }
    }

    sealed class FixtureSocket((byte[] Data, WebSocketMessageType Type, bool End)[] frames) : WebSocket
    {
        readonly Queue<(byte[] Data, WebSocketMessageType Type, bool End)> queue = new(frames);
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => WebSocketState.Open;
        public override string? SubProtocol => null;

        public override void Abort() { }

        public override void Dispose() { }

        public override Task CloseAsync(WebSocketCloseStatus s, string? d, CancellationToken t) => Task.CompletedTask;

        internal bool Stall { get; init; }
        internal int CloseAttempts;

        public override Task CloseOutputAsync(WebSocketCloseStatus s, string? d, CancellationToken t)
        {
            CloseAttempts++;
            return Stall ? Task.Delay(Timeout.Infinite, t) : Task.CompletedTask;
        }

        public override Task SendAsync(ArraySegment<byte> b, WebSocketMessageType t, bool e, CancellationToken c) =>
            throw new NotSupportedException();

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> b, CancellationToken t)
        {
            if (queue.Count == 0)
                await Task.Delay(Timeout.Infinite, t);
            var f = queue.Dequeue();
            f.Data.AsSpan().CopyTo(b.AsSpan());
            return new(f.Data.Length, f.Type, f.End);
        }
    }
}
