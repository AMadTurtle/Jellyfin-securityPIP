using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.DoorPip.Configuration;
using Jellyfin.Plugin.DoorPip.Protect;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DoorPip.Alerts;

public sealed record Alert(string Id, string CameraId, string CameraName, TriggerKind Kind, DateTimeOffset Raised, DateTimeOffset Expires)
{
    public string Title => Kind switch
    {
        TriggerKind.Ring => "Doorbell",
        TriggerKind.Person => "Person detected",
        TriggerKind.Package => "Package detected",
        TriggerKind.Vehicle => "Vehicle detected",
        TriggerKind.Animal => "Animal detected",
        _ => "Motion detected"
    };
}

/// <summary>Decides which triggers become popups and hands them to TVs and browsers.</summary>
public sealed class AlertService : IDisposable
{
    private static readonly TimeSpan SnapshotAge = TimeSpan.FromMilliseconds(800);
    private static readonly TimeSpan NamesMaxAge = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan NamesRetry = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan NameWait = TimeSpan.FromSeconds(2);
    private readonly ProtectClient _protect;
    private readonly TvPopupSender _tv;
    private readonly ProtectEventStatus _status;
    private readonly ILogger<AlertService> _logger;
    private readonly CooldownGate _cooldown = new();
    private readonly SemaphoreSlim _snapshotLock = new(1, 1);
    private readonly object _lock = new();
    private volatile IReadOnlyDictionary<string, string> _names = new Dictionary<string, string>();
    private DateTimeOffset _namesLoaded = DateTimeOffset.MinValue;
    private DateTimeOffset _namesTried = DateTimeOffset.MinValue;
    private Task _namesRefresh = Task.CompletedTask;
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Alert? _current;
    private (string Camera, DateTimeOffset Taken, byte[] Data)? _snapshot;

    public AlertService(ProtectClient protect, TvPopupSender tv, ProtectEventStatus status, ILogger<AlertService> logger)
    {
        _protect = protect;
        _tv = tv;
        _status = status;
        _logger = logger;
    }

    /// <summary>Raises a popup if the camera, trigger and cooldown allow it, and records the outcome.</summary>
    /// <returns>Why no popup was shown, or null if one was.</returns>
    public string? Raise(string cameraId, TriggerKind kind)
    {
        var config = Plugin.Config;
        string? reason = null;
        if (!config.CameraIds.Contains(cameraId, StringComparer.Ordinal))
        {
            reason = "this camera isn't ticked in DoorPip's settings";
        }
        else if (!IsEnabled(config, kind))
        {
            reason = Describe(kind) + " popups are turned off";
        }
        else if (!_cooldown.TryPass(cameraId, kind, TimeSpan.FromSeconds(config.CooldownSeconds), DateTimeOffset.UtcNow))
        {
            reason = "the camera's cooldown hasn't ended";
        }

        var name = _names.TryGetValue(cameraId, out var known) ? known : cameraId;
        _status.Record(
            cameraId,
            Describe(kind) + " on " + name + " at " + DateTime.Now.ToString("g", CultureInfo.CurrentCulture)
                + (reason is null ? ": shown" : ": not shown, " + reason));

        if (reason is null)
        {
            Show(cameraId, kind);
        }
        else if (config.DebugLogging)
        {
            _logger.LogInformation("[DoorPip] {Event} on {Camera} not shown: {Reason}", Describe(kind), name, reason);
        }
        else
        {
            _logger.LogDebug("[DoorPip] {Event} on {Camera} not shown: {Reason}", Describe(kind), name, reason);
        }

        return reason;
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

    /// <summary>Replaces the camera names, for example when the settings page lists the cameras.</summary>
    public void UpdateNames(IEnumerable<CameraInfo> cameras)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var camera in cameras)
        {
            names[camera.Id] = camera.Name;
        }

        lock (_lock)
        {
            _names = names;
            _namesLoaded = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>Reloads the camera names, unless that is already under way.</summary>
    public Task RefreshNamesAsync()
    {
        lock (_lock)
        {
            if (_namesRefresh.IsCompleted)
            {
                _namesTried = DateTimeOffset.UtcNow;
                _namesRefresh = Task.Run(LoadNamesAsync);
            }

            return _namesRefresh;
        }
    }

    public void Dispose() => _snapshotLock.Dispose();

    private static string Describe(TriggerKind kind) => kind == TriggerKind.Ring ? "Doorbell ring" : kind.ToString();

    private static bool IsEnabled(PluginConfiguration config, TriggerKind kind) => kind switch
    {
        TriggerKind.Ring => config.TriggerRing,
        TriggerKind.Person => config.TriggerPerson,
        TriggerKind.Package => config.TriggerPackage,
        TriggerKind.Vehicle => config.TriggerVehicle,
        TriggerKind.Animal => config.TriggerAnimal,
        TriggerKind.Motion => config.TriggerMotion,
        _ => false
    };

    private Alert? GetActive()
    {
        lock (_lock)
        {
            return _current is not null && _current.Expires > DateTimeOffset.UtcNow ? _current : null;
        }
    }

    private async Task LoadNamesAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            UpdateNames(await _protect.GetCamerasAsync(timeout.Token).ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[DoorPip] Could not read camera names");
        }
    }

    private async Task<string> GetNameAsync(string cameraId)
    {
        bool known;
        bool due;
        Task pending;
        lock (_lock)
        {
            var now = DateTimeOffset.UtcNow;
            known = _names.ContainsKey(cameraId);
            due = now - _namesTried > NamesRetry && (!known || now - _namesLoaded > NamesMaxAge);
            pending = _namesRefresh;
        }

        var refresh = due ? RefreshNamesAsync() : pending;
        if (!known && !refresh.IsCompleted)
        {
            // A new camera waits briefly for its name. A known one keeps its old name until the reload is done.
            try
            {
                await refresh.WaitAsync(NameWait).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Show the popup without the name.
            }
        }

        return _names.TryGetValue(cameraId, out var name) ? name : "Camera";
    }

    private async Task ShowAsync(string cameraId, TriggerKind kind)
    {
        try
        {
            var name = await GetNameAsync(cameraId).ConfigureAwait(false);
            var seconds = Math.Clamp(Plugin.Config.DurationSeconds, 5, 300);
            var now = DateTimeOffset.UtcNow;
            var alert = new Alert(Guid.NewGuid().ToString("N"), cameraId, name, kind, now, now.AddSeconds(seconds));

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
}
