using System.Text.Json;
using LobbyWatch;
using Wc3.SimpleApi;

internal static class MenuTransportTests
{
    static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    static GameProcess Capture(int pid, long started, string executable, string name) =>
        new(pid, started, executable, "synthetic");

    static string Server(string type, object payload) => JsonSerializer.Serialize(new { messageType = type, payload });

    public static async Task<int> Run()
    {
        int checks = 0;
        void Check(bool condition, string detail)
        {
            if (!condition)
                throw new Exception(detail);
            checks++;
            Console.WriteLine("PASS " + detail);
        }
        Check(
            MenuTransports.Create(MenuTransportKind.DirectSocket) is DirectSocketMenuTransport
                && MenuTransports.Create(MenuTransportKind.Disabled) is DisabledMenuTransport,
            "provider factory selects the requested transport without starting it"
        );
        using (var defaults = new MenuObserver())
            Check(defaults.TransportKind == MenuTransportKind.DirectSocket, "default observer remains direct socket");
        try
        {
            MenuTransports.Create((MenuTransportKind)999);
            throw new Exception("Unknown provider accepted");
        }
        catch (ArgumentOutOfRangeException)
        {
            Check(true, "unknown transport cannot silently select another provider");
        }
        using (
            var disabled = new MenuObserver(MenuTransports.Create(MenuTransportKind.Disabled), _ =>
                throw new Exception("Disabled observation opened identity reader")
            )
        )
        {
            disabled.Observe(int.MaxValue, 1, "does-not-exist.exe", "fixture");
            Check(
                !disabled.Connected
                    && disabled.GameVersion == ""
                    && disabled.Snapshot.Detail.Contains("disabled")
                    && disabled.DiscoveryAttemptedBytes == 0
                    && disabled.IdentityAttemptedBytes == 0,
                "disabled provider performs no process capture or native reader setup through the public plugin constructor"
            );
        }

        await Switching(Check);
        return checks;
    }

    static async Task Switching(Action<bool, string> check)
    {
        var direct = new FixtureTransport();
        int captures = 0;
        await using var observer = new MenuObserver(
            (pid, start, path, name) =>
            {
                captures++;
                return Capture(pid, start, path, name);
            },
            direct,
            _ => throw new Exception("Identity feature was not enabled"),
            TimeSpan.FromMilliseconds(10)
        );
        observer.Observe(1, 1, "fixture.exe", "fixture");
        await direct.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        direct.Emit(
            Server(
                "GameList",
                new
                {
                    games = new[]
                    {
                        new
                        {
                            id = 1,
                            mapFile = "Maps/Fixture.w3x",
                            mapProperties = new { playerHost = "Host" },
                        },
                    },
                }
            )
        );
        check(observer.Listings is [{ Listing.Id: 1 }], "direct socket broadcasts populate the listing tracker");
        direct.Emit(Server("SetGlueScreen", new { screen = "LOADING_SCREEN" }));
        direct.Emit(Server("SetGlueScreen", new { screen = "DISABLED_SCREEN" }));
        var switching = observer.SetTransportAsync(MenuTransports.Create(MenuTransportKind.Disabled));
        await direct.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        observer.Observe(1, 1, "fixture.exe", "fixture");
        direct.Emit(Server("ExitedGame", new { }));
        check(
            !switching.IsCompleted && observer.Snapshot.Phase == MenuPhase.Playing,
            "provider switch waits for old cleanup and ignores late callbacks while retaining confirmed gameplay"
        );
        direct.ReleaseCleanup.TrySetResult();
        await switching;
        int priorCaptures = captures;
        observer.Observe(1, 1, "fixture.exe", "fixture");
        check(
            captures == priorCaptures
                && observer.Listings.Length == 0
                && !observer.Connected
                && observer.Snapshot.SuspendAutomatic
                && observer.Snapshot.Detail.Contains("disabled"),
            "disabling drains observation, clears listing lifetimes and preserves the same game's confirmed pause without recapturing it"
        );
        observer.Observe(2, 2, "other.exe", "fixture");
        check(
            captures == priorCaptures && observer.Snapshot.Phase == MenuPhase.Unknown,
            "disabled observation clears the old game's phase on process replacement without process access"
        );
    }

    sealed class FixtureTransport : IMenuTransport
    {
        public MenuTransportKind Kind => MenuTransportKind.DirectSocket;
        public string Label => "Fixture direct socket";
        public readonly TaskCompletionSource Started = Signal(),
            Cancelled = Signal(),
            ReleaseCleanup = Signal();
        Action<SocketMessage>? message;

        public async Task RunAsync(
            GameProcess game,
            Action<ConnectionUpdate> status,
            Action<SocketMessage> message,
            CancellationToken token
        )
        {
            this.message = message;
            status(new(true, "Fixture connected"));
            Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                Cancelled.TrySetResult();
                await ReleaseCleanup.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }

        public void Emit(string json) => message!(new(DateTimeOffset.UtcNow, json));
    }
}
