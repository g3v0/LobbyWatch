using System.Text.Json.Serialization;
using Wc3.SimpleApi;

namespace LobbyWatch;

[JsonConverter(typeof(JsonStringEnumConverter<MenuTransportKind>))]
public enum MenuTransportKind
{
    DirectSocket = 0,
    Disabled = 2,
}

/// <summary>Serial callback source only. MenuObserver owns state, listing lifetimes and read scheduling.</summary>
public interface IMenuTransport
{
    MenuTransportKind Kind { get; }
    string Label { get; }
    Task RunAsync(
        GameProcess game,
        Action<ConnectionUpdate> status,
        Action<SocketMessage> message,
        CancellationToken token
    );
    Task RunAsync(
        GameProcess game,
        Action<ConnectionUpdate> status,
        Action<SocketMessage> message,
        Func<bool> canDiscoverSession,
        CancellationToken token
    ) => RunAsync(game, status, message, token);
}

public static class MenuTransports
{
    public static IMenuTransport Create(MenuTransportKind kind, Action<SocketEvent>? diagnostics = null) =>
        kind switch
        {
            MenuTransportKind.DirectSocket => new DirectSocketMenuTransport(diagnostics),
            MenuTransportKind.Disabled => new DisabledMenuTransport(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
}

public sealed class DirectSocketMenuTransport(Action<SocketEvent>? diagnostics = null) : IMenuTransport
{
    public MenuTransportKind Kind => MenuTransportKind.DirectSocket;
    public string Label => "Direct socket";

    public Task RunAsync(
        GameProcess game,
        Action<ConnectionUpdate> status,
        Action<SocketMessage> message,
        CancellationToken token
    ) => new LocalApiClient { Diagnostics = diagnostics }.RunAsync(game, status, message, token);

    public Task RunAsync(
        GameProcess game,
        Action<ConnectionUpdate> status,
        Action<SocketMessage> message,
        Func<bool> canDiscoverSession,
        CancellationToken token
    ) =>
        new LocalApiClient { Diagnostics = diagnostics, CanDiscoverSession = canDiscoverSession }.RunAsync(
            game,
            status,
            message,
            token
        );
}

public sealed class DisabledMenuTransport : IMenuTransport
{
    public MenuTransportKind Kind => MenuTransportKind.Disabled;
    public string Label => "Disabled";

    public Task RunAsync(
        GameProcess game,
        Action<ConnectionUpdate> status,
        Action<SocketMessage> message,
        CancellationToken token
    )
    {
        token.ThrowIfCancellationRequested();
        status(new(false, "Menu observation disabled") { State = LocalApiConnectionState.Stopped });
        return Task.CompletedTask;
    }
}
