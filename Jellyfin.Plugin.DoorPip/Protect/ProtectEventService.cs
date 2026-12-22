using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.DoorPip.Alerts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DoorPip.Protect;

/// <summary>What the settings page shows about the event connection and each camera's latest event.</summary>
public sealed class ProtectEventStatus
{
    private const int MaxCameras = 30;
    private readonly Dictionary<string, (DateTimeOffset At, string Text)> _latest = new(StringComparer.Ordinal);
    private readonly object _lock = new();

    public volatile string State = "Not configured";

    /// <summary>Gets the newest event from any camera.</summary>
    public string LastEvent => RecentEvents.FirstOrDefault() ?? "None yet";

    /// <summary>Gets the latest event from each camera, newest first.</summary>
    public IReadOnlyList<string> RecentEvents
    {
        get
        {
            lock (_lock)
            {
                return _latest.Values.OrderByDescending(e => e.At).Select(e => e.Text).ToArray();
            }
        }
    }

    public void Record(string cameraId, string text)
    {
        lock (_lock)
        {
            _latest[cameraId] = (DateTimeOffset.UtcNow, text);
            if (_latest.Count > MaxCameras)
            {
                _latest.Remove(_latest.MinBy(e => e.Value.At).Key);
            }
        }
    }
}

/// <summary>Keeps one WebSocket open to Protect and raises alerts from it.</summary>
public sealed class ProtectEventService : BackgroundService
{
    private readonly AlertService _alerts;
    private readonly ProtectEventStatus _status;
    private readonly ILogger<ProtectEventService> _logger;

    public ProtectEventService(AlertService alerts, ProtectEventStatus status, ILogger<ProtectEventService> logger)
    {
        _alerts = alerts;
        _status = status;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        EnsureWebhookSecret();
        var delay = 2;
        while (!stoppingToken.IsCancellationRequested)
        {
            var signature = Signature();
            try
            {
                if (signature is null)
                {
                    _status.State = "Not configured";
                    await ConfigWait.UnlessChangedAsync(Timeout.InfiniteTimeSpan, null, Signature, stoppingToken)
                        .ConfigureAwait(false);
                    continue;
                }

                using var session = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                var watcher = CancelWhenConfigChangesAsync(signature, session);
                try
                {
                    await ListenAsync(() => delay = 2, session.Token).ConfigureAwait(false);
                }
                finally
                {
                    await session.CancelAsync().ConfigureAwait(false);
                    await watcher.ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException) when (signature != Signature())
            {
                _logger.LogInformation("[DoorPip] Protect settings changed, reconnecting");
                delay = 2;
                continue;
            }
            catch (Exception ex)
            {
                _status.State = "Disconnected: " + ex.Message;
                _logger.LogWarning("[DoorPip] Protect connection lost ({Reason}); retrying in {Delay}s", ex.Message, delay);
            }

            try
            {
                // Fixing the settings ends the wait, so a corrected address is tried straight away.
                var changed = await ConfigWait.UnlessChangedAsync(TimeSpan.FromSeconds(delay), signature, Signature, stoppingToken)
                    .ConfigureAwait(false);
                delay = changed ? 2 : Math.Min(delay * 2, 60);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private static string? Signature()
    {
        var config = Plugin.Config;
        return string.IsNullOrWhiteSpace(config.ProtectHost) || string.IsNullOrWhiteSpace(config.ProtectApiKey)
            ? null
            : config.ProtectHost + "\n" + config.ProtectApiKey + "\n" + config.AllowSelfSigned;
    }

    private static async Task CancelWhenConfigChangesAsync(string signature, CancellationTokenSource session)
    {
        try
        {
            if (await ConfigWait.UnlessChangedAsync(Timeout.InfiniteTimeSpan, signature, Signature, session.Token)
                .ConfigureAwait(false))
            {
                await session.CancelAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The session ended first.
        }
    }

    private static void EnsureWebhookSecret()
    {
        var plugin = Plugin.Instance;
        if (plugin is not null && string.IsNullOrEmpty(plugin.Configuration.WebhookSecret))
        {
            plugin.Configuration.WebhookSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            plugin.SaveConfiguration();
        }
    }

    private async Task ListenAsync(Action connected, CancellationToken cancellationToken)
    {
        var config = Plugin.Config;
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("X-API-KEY", config.ProtectApiKey.Trim());
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(20);
        if (config.AllowSelfSigned)
        {
            socket.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        }

        _status.State = "Connecting";
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await socket.ConnectAsync(
                ProtectClient.BuildUri(config.ProtectHost, "wss", "/subscribe/events"), timeout.Token).ConfigureAwait(false);
        }

        connected();
        _status.State = "Connected";
        _logger.LogInformation("[DoorPip] Listening for Protect events on {Host}", config.ProtectHost);
        _ = _alerts.RefreshNamesAsync();

        var tracker = new ProtectEventTracker();
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            message.SetLength(0);
            WebSocketReceiveResult part;
            do
            {
                part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken).ConfigureAwait(false);
                if (part.MessageType == WebSocketMessageType.Close)
                {
                    throw new WebSocketException("Protect closed the connection");
                }

                message.Write(buffer, 0, part.Count);
            }
            while (!part.EndOfMessage);

            Handle(tracker, Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length));
        }
    }

    private void Handle(ProtectEventTracker tracker, string json)
    {
        if (Plugin.Config.DebugLogging)
        {
            _logger.LogInformation("[DoorPip] Event: {Json}", json);
        }

        try
        {
            foreach (var trigger in tracker.Process(json))
            {
                _alerts.Raise(trigger.CameraId, trigger.Kind);
            }
        }
        catch (JsonException ex)
        {
            _logger.LogDebug(ex, "[DoorPip] Ignored a message that is not JSON");
        }
    }
}
