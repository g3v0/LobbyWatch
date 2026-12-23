using System.ComponentModel;
using System.Net;
using System.Net.WebSockets;
using System.Text;

namespace Wc3.SimpleApi;

public enum SocketEvent
{
    Connected,
    CloseReceived,
    PeerGoingAway,
    CloseAcknowledged,
    CloseTimedOut,
    CloseFailed,
    Aborted,
    ReconnectDeferred,
}

public enum LocalApiConnectionState
{
    WaitingForListener,
    Discovering,
    Connecting,
    Connected,
    Disconnected,
    Unavailable,
    Stopped,
}

public enum ObservationFailureReason
{
    None,
    UnsupportedPlatform,
    UnsupportedBuild,
    BuildMismatch,
    ProcessChanged,
    AccessDenied,
    IoUnavailable,
    ProcessUnavailable,
    NativeStateUnavailable,
    SessionRejected,
    ListenerChanged,
    TransportUnavailable,
    InvalidMessage,
    Cancelled,
    DiscoveryDeferred,
}

public sealed record ConnectionUpdate(
    bool Connected,
    string Detail,
    int? Port = null,
    long DiscoveryBytes = 0,
    long DiscoveryAttemptedBytes = 0
)
{
    public LocalApiConnectionState State { get; init; } =
        Connected ? LocalApiConnectionState.Connected : LocalApiConnectionState.Discovering;
    public ObservationFailureReason FailureReason { get; init; }

    /// <summary>Whether this run may retry the reported failure. False for terminal build/process failures and a stopped run.</summary>
    public bool Retryable { get; init; }
}

public sealed record SocketMessage(DateTimeOffset ReceivedUtc, string Text);

/// <summary>A consumer callback failed. The connection stops rather than retrying user code.</summary>
public sealed class LocalApiCallbackException(string callback, Exception innerException)
    : Exception($"The {callback} callback failed; observation stopped", innerException);

/// <summary>Receives game broadcasts only. Callbacks must return promptly; no application commands are sent.</summary>
public sealed class LocalApiClient
{
    internal Func<GameProcess, ISessionSource> SessionSource { get; init; } = game => new NativeSessionDiscovery(game);
    internal Func<GameProcess, IPEndPoint[]> ReadOwnedPorts { get; init; } = OwnedPorts.Read;
    public Action<SocketEvent>? Diagnostics { get; init; }
    public int MaximumMessageBytes { get; init; } = 2 * 1024 * 1024;
    public TimeSpan ReconnectDelay { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Called before each fresh native session-discovery attempt. Return false to
    /// defer it while still permitting reconnects with a cached session. The
    /// default permits discovery; callers must supply their own activity policy.
    /// This gates native data reads, not process/listener identity queries. A
    /// callback failure stops observation. An already-started discovery attempt
    /// is not interrupted by changing this policy; cancellation remains separate.
    /// </summary>
    public Func<bool> CanDiscoverSession { get; init; } = () => true;

    public async Task RunAsync(
        GameProcess game,
        Action<ConnectionUpdate> status,
        Action<SocketMessage> message,
        CancellationToken token
    )
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(CanDiscoverSession);
        if (MaximumMessageBytes is < 1024 or > 8 * 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(MaximumMessageBytes));
        if (ReconnectDelay < TimeSpan.FromMilliseconds(100) || ReconnectDelay.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(ReconnectDelay));
        using var discovery = SessionSource(game);
        bool callbackFailed = false;
        void Report(ConnectionUpdate update) =>
            InvokeCallback(
                "status",
                status,
                update with
                {
                    DiscoveryBytes = discovery.BytesRead,
                    DiscoveryAttemptedBytes = discovery.AttemptedBytes,
                }
            );
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var ports = ReadOwnedPorts(game);
                    if (ports.Length == 0)
                    {
                        Report(
                            new(false, "Waiting for the game's local listener")
                            {
                                State = LocalApiConnectionState.WaitingForListener,
                                Retryable = true,
                            }
                        );
                        await Task.Delay(ReconnectDelay, token).ConfigureAwait(false);
                        continue;
                    }
                    var cached = discovery.Cached;
                    if (cached.Count == 0 && !DiscoveryPermitted())
                    {
                        Report(
                            new(false, "Native session discovery deferred by the caller's activity policy")
                            {
                                State = LocalApiConnectionState.Unavailable,
                                FailureReason = ObservationFailureReason.DiscoveryDeferred,
                                Retryable = true,
                            }
                        );
                        await Task.Delay(ReconnectDelay, token).ConfigureAwait(false);
                        continue;
                    }
                    var candidates = cached.Count > 0 ? cached.ToArray() : discovery.Advance(token);
                    Report(
                        new(false, discovery.Detail)
                        {
                            State =
                                discovery.FailureReason == ObservationFailureReason.None
                                    ? LocalApiConnectionState.Discovering
                                    : LocalApiConnectionState.Unavailable,
                            FailureReason = discovery.FailureReason,
                            Retryable = !discovery.IsTerminal,
                        }
                    );
                    if (discovery.IsTerminal)
                    {
                        // This pinned observation cannot recover from a build mismatch or
                        // process replacement. Wait for cancellation without more OS queries.
                        await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                        continue;
                    }
                    var connected = await ConnectCandidatesAsync(
                            game,
                            discovery,
                            candidates,
                            ports,
                            Report,
                            message,
                            token
                        )
                        .ConfigureAwait(false);
                    if (connected != End.Unavailable)
                        Report(
                            new(false, "Local connection closed; reconnecting")
                            {
                                State = LocalApiConnectionState.Disconnected,
                                Retryable = true,
                            }
                        );
                    else if (candidates.Length > 0)
                        Report(
                            new(false, "Local session connection unavailable; retrying")
                            {
                                State = LocalApiConnectionState.Unavailable,
                                FailureReason =
                                    discovery.FailureReason == ObservationFailureReason.None
                                        ? ObservationFailureReason.TransportUnavailable
                                        : discovery.FailureReason,
                                Retryable = !discovery.IsTerminal,
                            }
                        );
                    var delay =
                        connected != End.Unavailable || candidates.Length > 0 || discovery.IsExhausted
                            ? ReconnectDelay
                            : TimeSpan.FromMilliseconds(250);
                    // A 1001 close often precedes process exit. Let the owner cancel this generation
                    // before probing again, but allow recovery if only the menu restarted.
                    if (connected == End.GoingAway && delay < TimeSpan.FromSeconds(15))
                    {
                        Diagnostics?.Invoke(SocketEvent.ReconnectDeferred);
                        delay = TimeSpan.FromSeconds(15);
                    }
                    await Task.Delay(delay, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception e)
                    when (e
                            is IOException
                                or Win32Exception
                                or UnauthorizedAccessException
                                or InvalidOperationException
                                or ArgumentException
                                or WebSocketException
                    )
                {
                    var (detail, reason, terminal) = DescribeFailure(e);
                    Report(
                        new(false, detail)
                        {
                            State = LocalApiConnectionState.Unavailable,
                            FailureReason = reason,
                            Retryable = !terminal,
                        }
                    );
                    await Task.Delay(terminal ? Timeout.InfiniteTimeSpan : ReconnectDelay, token).ConfigureAwait(false);
                }
            }
        }
        catch (LocalApiCallbackException)
        {
            callbackFailed = true;
            throw;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (!callbackFailed)
                Report(
                    new(false, "Local connection stopped")
                    {
                        State = LocalApiConnectionState.Stopped,
                        FailureReason = token.IsCancellationRequested
                            ? ObservationFailureReason.Cancelled
                            : ObservationFailureReason.None,
                    }
                );
        }
    }

    enum End
    {
        Unavailable,
        Closed,
        GoingAway,
    }

    async Task<End> ConnectCandidatesAsync(
        GameProcess game,
        ISessionSource discovery,
        string[] candidates,
        IPEndPoint[] ports,
        Action<ConnectionUpdate> report,
        Action<SocketMessage> message,
        CancellationToken token
    )
    {
        foreach (string candidate in candidates)
        {
            foreach (var endpoint in ports)
            {
                token.ThrowIfCancellationRequested();
                if (!ReadOwnedPorts(game).Contains(endpoint))
                    continue;
                var end = await ConnectAndReceiveAsync(game, candidate, endpoint, report, message, token)
                    .ConfigureAwait(false);
                if (end != End.Unavailable)
                    return end;
            }
            discovery.Reject(candidate);
        }
        return End.Unavailable;
    }

    async Task<End> ConnectAndReceiveAsync(
        GameProcess game,
        string candidate,
        IPEndPoint endpoint,
        Action<ConnectionUpdate> report,
        Action<SocketMessage> message,
        CancellationToken token
    )
    {
        using var socket = new ClientWebSocket();
        socket.Options.Proxy = null;
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(20);
        try
        {
            report(
                new(false, "Connecting to the owned local listener", endpoint.Port)
                {
                    State = LocalApiConnectionState.Connecting,
                    Retryable = true,
                }
            );
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            var uri = new UriBuilder(
                "ws",
                endpoint.Address.ToString(),
                endpoint.Port,
                "/webui-socket/" + candidate
            ).Uri;
            await socket.ConnectAsync(uri, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or HttpRequestException)
        {
            token.ThrowIfCancellationRequested();
            return End.Unavailable;
        }
        if (!ReadOwnedPorts(game).Contains(endpoint))
            throw new LocalObservationException(ObservationFailureReason.ListenerChanged);
        report(
            new(true, "Direct socket connected · receiving game broadcasts", endpoint.Port)
            {
                State = LocalApiConnectionState.Connected,
            }
        );
        Diagnostics?.Invoke(SocketEvent.Connected);
        using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
        var identity = WatchIdentity(game, endpoint, socket, session.Token);
        bool acknowledged = false;
        Exception? receiveFailure = null;
        ObservationFailureReason identityFailure;
        try
        {
            acknowledged = await ReceiveAsync(socket, MaximumMessageBytes, message, session.Token, Diagnostics)
                .ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or WebSocketException)
        {
            receiveFailure = error;
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        {
            receiveFailure = error;
        }
        finally
        {
            session.Cancel();
            if (!acknowledged)
                socket.Abort();
            identityFailure = await identity.ConfigureAwait(false);
            if (!acknowledged)
                Diagnostics?.Invoke(SocketEvent.Aborted);
        }
        if (identityFailure != ObservationFailureReason.None)
            throw new LocalObservationException(identityFailure);
        if (receiveFailure is OperationCanceledException)
            throw new LocalObservationException(ObservationFailureReason.TransportUnavailable);
        if (receiveFailure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(receiveFailure).Throw();
        return socket.CloseStatus == WebSocketCloseStatus.EndpointUnavailable ? End.GoingAway : End.Closed;
    }

    static (string Detail, ObservationFailureReason Reason, bool Terminal) DescribeFailure(Exception e)
    {
        // Errors intentionally omit socket URLs/session tokens and raw payloads.
        var failure = NativeProfileResolution.Failure(e);
        ObservationFailureReason reason = e switch
        {
            LocalObservationException observation => observation.Reason,
            WebSocketException => ObservationFailureReason.TransportUnavailable,
            _ => failure.FailureReason,
        };
        bool terminal = failure.IsTerminal || reason == ObservationFailureReason.ProcessChanged;
        string detail;
        if (reason == ObservationFailureReason.ProcessChanged)
            detail = "Warcraft process identity changed; restart observation with the current process";
        else if (e is LocalObservationException or WebSocketException)
            detail = "Local connection unavailable; retrying";
        else
            detail = failure.Detail;
        return (detail, reason, terminal);
    }

    bool DiscoveryPermitted()
    {
        try
        {
            return CanDiscoverSession();
        }
        catch (Exception error)
        {
            throw new LocalApiCallbackException(nameof(CanDiscoverSession), error);
        }
    }

    internal static void InvokeCallback<T>(string name, Action<T> callback, T value)
    {
        try
        {
            callback(value);
        }
        catch (Exception error)
        {
            throw new LocalApiCallbackException(name, error);
        }
    }

    async Task<ObservationFailureReason> WatchIdentity(
        GameProcess game,
        IPEndPoint endpoint,
        ClientWebSocket socket,
        CancellationToken token
    )
    {
        try
        {
            while (true)
            {
                await Task.Delay(2000, token).ConfigureAwait(false);
                if (!ReadOwnedPorts(game).Contains(endpoint))
                {
                    socket.Abort();
                    return ObservationFailureReason.ListenerChanged;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return ObservationFailureReason.None;
        }
        catch (Exception error) when (NativeProfileResolution.IsExpectedFailure(error))
        {
            socket.Abort();
            return NativeProfileResolution.Failure(error).FailureReason;
        }
        catch
        {
            socket.Abort();
            return ObservationFailureReason.TransportUnavailable;
        }
    }

    internal static async Task<bool> ReceiveAsync(
        WebSocket socket,
        int limit,
        Action<SocketMessage> message,
        CancellationToken token,
        Action<SocketEvent>? diagnostics = null
    )
    {
        byte[] buffer = new byte[32768];
        using var body = new MemoryStream();
        var utf8 = new UTF8Encoding(false, true);
        while (!token.IsCancellationRequested)
        {
            var frame = await socket.ReceiveAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            if (frame.MessageType == WebSocketMessageType.Close)
            {
                var away = socket.CloseStatus == WebSocketCloseStatus.EndpointUnavailable;
                diagnostics?.Invoke(away ? SocketEvent.PeerGoingAway : SocketEvent.CloseReceived);
                // Reply with only a protocol control frame. Never echo untrusted close text.
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromMilliseconds(300));
                try
                {
                    await socket
                        .CloseOutputAsync(
                            away ? WebSocketCloseStatus.EndpointUnavailable : WebSocketCloseStatus.NormalClosure,
                            "",
                            deadline.Token
                        )
                        .WaitAsync(deadline.Token)
                        .ConfigureAwait(false);
                    diagnostics?.Invoke(SocketEvent.CloseAcknowledged);
                    return true;
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    diagnostics?.Invoke(SocketEvent.CloseTimedOut);
                }
                catch (Exception e) when (e is WebSocketException or IOException or InvalidOperationException)
                {
                    diagnostics?.Invoke(SocketEvent.CloseFailed);
                }
                return false; // The session owner aborts a failed or interrupted close.
            }
            if (frame.MessageType != WebSocketMessageType.Text)
                throw new LocalObservationException(ObservationFailureReason.InvalidMessage);
            if (body.Length + frame.Count > limit)
                throw new LocalObservationException(ObservationFailureReason.InvalidMessage);
            body.Write(buffer, 0, frame.Count);
            if (!frame.EndOfMessage)
                continue;
            string text;
            try
            {
                text = utf8.GetString(body.GetBuffer(), 0, (int)body.Length);
            }
            catch (DecoderFallbackException)
            {
                throw new LocalObservationException(ObservationFailureReason.InvalidMessage);
            }
            body.SetLength(0);
            InvokeCallback("message", message, new SocketMessage(DateTimeOffset.UtcNow, text));
        }
        return false;
    }

    sealed class LocalObservationException(ObservationFailureReason reason)
        : IOException("Local observation unavailable")
    {
        public ObservationFailureReason Reason { get; } = reason;
    }
}
