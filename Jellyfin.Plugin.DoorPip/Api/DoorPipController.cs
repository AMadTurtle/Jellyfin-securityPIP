using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.DoorPip.Alerts;
using Jellyfin.Plugin.DoorPip.Protect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DoorPip.Api;

public sealed class AlertDto
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("cameraId")]
    public string CameraId { get; set; } = string.Empty;

    [JsonPropertyName("cameraName")]
    public string CameraName { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the trigger, such as Ring. A browser lets rings through while popups are snoozed.</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = string.Empty;

    [JsonPropertyName("secondsLeft")]
    public double SecondsLeft { get; set; }

    [JsonPropertyName("corner")]
    public int Corner { get; set; }

    [JsonPropertyName("widthPercent")]
    public int WidthPercent { get; set; }

    [JsonPropertyName("live")]
    public bool Live { get; set; }

    /// <summary>Gets or sets a value indicating whether the browser should pause what is playing.</summary>
    [JsonPropertyName("pause")]
    public bool Pause { get; set; }
}

public sealed class CameraDto
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;
}

public sealed class StatusDto
{
    [JsonPropertyName("state")]
    public string State { get; set; } = string.Empty;

    [JsonPropertyName("lastEvent")]
    public string LastEvent { get; set; } = string.Empty;

    [JsonPropertyName("recentEvents")]
    public IReadOnlyList<string> RecentEvents { get; set; } = Array.Empty<string>();
}

[ApiController]
[Route("DoorPip")]
public class DoorPipController : ControllerBase
{
    private const string AdminPolicy = "RequiresElevation";
    private const int MaxOfferLength = 64 * 1024;
    private readonly AlertService _alerts;
    private readonly ProtectClient _protect;
    private readonly Go2RtcClient _go2Rtc;
    private readonly ProtectEventStatus _status;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<DoorPipController> _logger;

    public DoorPipController(
        AlertService alerts,
        ProtectClient protect,
        Go2RtcClient go2Rtc,
        ProtectEventStatus status,
        IHostApplicationLifetime lifetime,
        ILogger<DoorPipController> logger)
    {
        _alerts = alerts;
        _protect = protect;
        _go2Rtc = go2Rtc;
        _status = status;
        _lifetime = lifetime;
        _logger = logger;
    }

    /// <summary>The popup script. It holds no settings or secrets.</summary>
    [HttpGet("client.js")]
    [AllowAnonymous]
    public ActionResult GetScript()
    {
        var stream = typeof(Plugin).Assembly.GetManifestResourceStream("DoorPip.client.js");
        return stream is null ? NotFound() : File(stream, "application/javascript");
    }

    /// <summary>Holds the request open until there is a new alert, or answers 204 after 25 seconds.</summary>
    [HttpGet("alert")]
    [Authorize]
    public async Task<ActionResult> WaitForAlert([FromQuery] string? after, CancellationToken cancellationToken)
    {
        if (!MayWatch())
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        Response.Headers.CacheControl = "no-store";
        Alert? alert;
        // Jellyfin waits for open requests before it stops, so this one ends as soon as it starts stopping.
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.ApplicationStopping);
        try
        {
            alert = await _alerts.WaitAsync(after, TimeSpan.FromSeconds(25), waiting.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The browser closed the tab or moved on. Nothing to answer, and nothing to log.
            return new EmptyResult();
        }
        catch (OperationCanceledException) when (_lifetime.ApplicationStopping.IsCancellationRequested)
        {
            return NoContent();
        }

        if (alert is null)
        {
            return NoContent();
        }

        var config = Plugin.Config;
        return Ok(new AlertDto
        {
            Id = alert.Id,
            CameraId = alert.CameraId,
            CameraName = alert.CameraName,
            Title = alert.Title,
            Kind = alert.Kind.ToString(),
            SecondsLeft = Math.Max(0, (alert.Expires - DateTimeOffset.UtcNow).TotalSeconds),
            Corner = Math.Clamp(config.Corner, 0, 3),
            WidthPercent = Math.Clamp(config.WidthPercent, 10, 60),
            Live = Go2RtcClient.IsConfigured,
            // Only a fresh ring pauses, so reopening a tab during an old ring's popup doesn't stop the film again.
            Pause = alert.Kind == TriggerKind.Ring && config.PauseOnRing
                && DateTimeOffset.UtcNow - alert.Raised < TimeSpan.FromSeconds(10)
        });
    }

    /// <summary>Only the camera in the active alert can be seen, and only until it expires.</summary>
    [HttpGet("alert/{id}/snapshot")]
    [Authorize]
    public async Task<ActionResult> GetSnapshot([FromRoute] string id, CancellationToken cancellationToken)
    {
        if (!MayWatch())
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        var alert = _alerts.Find(id);
        if (alert is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "no-store";
        try
        {
            return File(await _alerts.GetSnapshotAsync(alert.CameraId, cancellationToken).ConfigureAwait(false), "image/jpeg");
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            return new EmptyResult();
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[DoorPip] No snapshot: {Reason}", ex.Message);
            return StatusCode(StatusCodes.Status502BadGateway);
        }
    }

    /// <summary>Passes the browser's WebRTC offer to go2rtc, so go2rtc's own API need not be exposed.</summary>
    [HttpPost("alert/{id}/webrtc")]
    [Authorize]
    public async Task<ActionResult> StartVideo([FromRoute] string id, CancellationToken cancellationToken)
    {
        if (!MayWatch())
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        var alert = _alerts.Find(id);
        if (alert is null || !Go2RtcClient.IsConfigured)
        {
            return NotFound();
        }

        if (Request.ContentLength is null or > MaxOfferLength)
        {
            return BadRequest();
        }

        try
        {
            using var reader = new StreamReader(Request.Body, Encoding.UTF8);
            var offer = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            return Content(
                await _go2Rtc.ExchangeAsync(alert.CameraId, offer, cancellationToken).ConfigureAwait(false), "application/sdp");
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            return new EmptyResult();
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[DoorPip] No live video: {Reason}", ex.Message);
            return StatusCode(StatusCodes.Status502BadGateway);
        }
    }

    [HttpGet("status")]
    [Authorize(Policy = AdminPolicy)]
    public ActionResult GetStatus()
        => Ok(new StatusDto { State = _status.State, LastEvent = _status.LastEvent, RecentEvents = _status.RecentEvents });

    [HttpGet("cameras")]
    [Authorize(Policy = AdminPolicy)]
    public async Task<ActionResult> GetCameras(CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlyList<CameraInfo> cameras = await _protect.GetCamerasAsync(cancellationToken).ConfigureAwait(false);
            _alerts.UpdateNames(cameras);
            return Ok(cameras.Select(c => new CameraDto { Id = c.Id, Name = c.Name }).ToArray());
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            return new EmptyResult();
        }
        catch (Exception ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, ex.Message);
        }
    }

    [HttpPost("test/{cameraId}")]
    [Authorize(Policy = AdminPolicy)]
    public ActionResult Test([FromRoute] string cameraId)
    {
        _alerts.Show(cameraId, TriggerKind.Ring);
        return NoContent();
    }

    /// <summary>Called by Protect's Alarm Manager. The secret in the address is the password.</summary>
    [HttpGet("hook/{secret}/{cameraId}")]
    [HttpPost("hook/{secret}/{cameraId}")]
    [AllowAnonymous]
    public ActionResult Hook([FromRoute] string secret, [FromRoute] string cameraId)
    {
        var expected = Plugin.Config.WebhookSecret;
        if (string.IsNullOrEmpty(expected)
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(expected)))
        {
            return NotFound();
        }

        _alerts.Raise(cameraId, TriggerKind.Ring);
        return NoContent();
    }

    private bool MayWatch()
    {
        if (!Plugin.Config.EnableWeb)
        {
            return false;
        }

        if (User.IsInRole("Administrator"))
        {
            return true;
        }

        return Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value, out var userId)
            && Plugin.Config.AllowedUserIds.Any(a => Guid.TryParse(a, out var allowed) && allowed == userId);
    }
}
