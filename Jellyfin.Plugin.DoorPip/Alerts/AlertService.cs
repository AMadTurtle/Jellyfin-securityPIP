using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.DoorPip.Configuration;
using Jellyfin.Plugin.DoorPip.Protect;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DoorPip.Alerts;

public sealed record Alert(string Id, string CameraId, string CameraName, TriggerKind Kind, DateTimeOffset Expires)
{
    public string Title => Kind switch
    {
        TriggerKind.Ring => "Doorbell",
        TriggerKind.Person => "Person detected",
        TriggerKind.Package => "Package detected",
        TriggerKind.Vehicle => "Vehicle detected",
        _ => "Animal detected"
    };
}

/// <summary>Decides which triggers become popups and hands them to TVs and browsers.</summary>
public sealed class AlertService : IDisposable
{
    private static readonly TimeSpan SnapshotAge = TimeSpan.FromMilliseconds(800);
    private readonly ProtectClient _protect;
    private readonly TvPopupSender _tv;
    private readonly ILogger<AlertService> _logger;
    private readonly CooldownGate _cooldown = new();
    private readonly SemaphoreSlim _snapshotLock = new(1, 1);
    private readonly object _lock = new();
    private IReadOnlyDictionary<string, string> _names = new Dictionary<string, string>();
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Alert? _current;
    private (string Camera, DateTimeOffset Taken, byte[] Data)? _snapshot;

    public AlertService(ProtectClient protect, TvPopupSender tv, ILogger<AlertService> logger)
    {
        _protect = protect;
        _tv = tv;
        _logger = logger;
    }

    /// <summary>Raises a popup if the camera, trigger and cooldown allow it.</summary>
    public void Raise(string cameraId, TriggerKind kind)
    {
        var config = Plugin.Config;
        if (!config.CameraIds.Contains(cameraId, StringComparer.Ordinal) || !IsEnabled(config, kind))
        {
            return;
        }

        if (!_cooldown.TryPass(cameraId, kind, TimeSpan.FromSeconds(config.CooldownSeconds), DateTimeOffset.UtcNow))
        {
            return;
        }

        Show(cameraId, kind);
    }

    /// <summary>Shows a popup now, skipping filters. Used by the test button.</summary>
    public void Show(string cameraId, TriggerKind kind) => _ = ShowAsync(cameraId, kind);

    public Alert? Find(string id)
    {
        var current = GetActive();
        return current?.Id == id ? current : null;
    }

    /// <summary>Waits until there is an active alert other than the one the browser already has.</summary>
    public async Task<Alert?> WaitAsync(string? after, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (true)
        {
            Task changed;
            lock (_lock)
            {
                changed = _changed.Task;
            }

            var current = GetActive();
            if (current is not null && current.Id != after)
            {
                return current;
            }

            var left = deadline - DateTimeOffset.UtcNow;
            if (left <= TimeSpan.Zero)
            {
                return null;
            }

            try
            {
                await changed.WaitAsync(left, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return null;
            }
        }
    }

    /// <summary>Gets a fresh picture, shared between viewers so the console is asked about once a second.</summary>
    public async Task<byte[]> GetSnapshotAsync(string cameraId, CancellationToken cancellationToken)
    {
        await _snapshotLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_snapshot is { } cached && cached.Camera == cameraId && DateTimeOffset.UtcNow - cached.Taken < SnapshotAge)
            {
                return cached.Data;
            }

            var data = await _protect.GetSnapshotAsync(cameraId, cancellationToken).ConfigureAwait(false);
            _snapshot = (cameraId, DateTimeOffset.UtcNow, data);
            return data;
        }
        finally
        {
            _snapshotLock.Release();
        }
    }

    public void Dispose() => _snapshotLock.Dispose();

    private static bool IsEnabled(PluginConfiguration config, TriggerKind kind) => kind switch
    {
        TriggerKind.Ring => config.TriggerRing,
        TriggerKind.Person => config.TriggerPerson,
        TriggerKind.Package => config.TriggerPackage,
        TriggerKind.Vehicle => config.TriggerVehicle,
        TriggerKind.Animal => config.TriggerAnimal,
        _ => false
    };

    private Alert? GetActive()
    {
        lock (_lock)
        {
            return _current is not null && _current.Expires > DateTimeOffset.UtcNow ? _current : null;
        }
    }

    private async Task ShowAsync(string cameraId, TriggerKind kind)
    {
        try
        {
            var name = await GetNameAsync(cameraId).ConfigureAwait(false);
            var seconds = Math.Clamp(Plugin.Config.DurationSeconds, 5, 300);
            var alert = new Alert(
                Guid.NewGuid().ToString("N"), cameraId, name, kind, DateTimeOffset.UtcNow.AddSeconds(seconds));

            TaskCompletionSource previous;
            lock (_lock)
            {
                _current = alert;
                previous = _changed;
                _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            previous.TrySetResult();
            _logger.LogInformation("[DoorPip] {Title} on {Camera}", alert.Title, alert.CameraName);
            await _tv.SendAsync(alert, seconds).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[DoorPip] Could not show the popup");
        }
    }

    private async Task<string> GetNameAsync(string cameraId)
    {
        if (_names.TryGetValue(cameraId, out var name))
        {
            return name;
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var cameras = await _protect.GetCamerasAsync(timeout.Token).ConfigureAwait(false);
            _names = cameras.ToDictionary(c => c.Id, c => c.Name);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[DoorPip] Could not read camera names");
        }

        return _names.TryGetValue(cameraId, out name) ? name : "Camera";
    }
}
