using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.DoorPip.Protect;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DoorPip.Alerts;

/// <summary>Sends popups to Android TV devices running PiPup.</summary>
public sealed class TvPopupSender : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private readonly ProtectClient _protect;
    private readonly Go2RtcClient _go2Rtc;
    private readonly ILogger<TvPopupSender> _logger;

    public TvPopupSender(ProtectClient protect, Go2RtcClient go2Rtc, ILogger<TvPopupSender> logger)
    {
        _protect = protect;
        _go2Rtc = go2Rtc;
        _logger = logger;
    }

    public async Task SendAsync(Alert alert, int seconds)
    {
        var tvs = Plugin.Config.TvAddresses.Select(a => a.Trim()).Where(a => a.Length > 0).ToArray();
        if (tvs.Length == 0)
        {
            return;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var page = await TryGetPageAsync(alert, timeout.Token).ConfigureAwait(false);
        var picture = page is null
            ? await _protect.GetSnapshotAsync(alert.CameraId, timeout.Token).ConfigureAwait(false)
            : null;
        await Task.WhenAll(tvs.Select(tv => SendOneAsync(tv, alert, seconds, page, picture, timeout.Token))).ConfigureAwait(false);
    }

    public void Dispose() => _http.Dispose();

    private async Task<string?> TryGetPageAsync(Alert alert, CancellationToken cancellationToken)
    {
        if (!Go2RtcClient.IsConfigured)
        {
            return null;
        }

        if (Uri.TryCreate(Plugin.Config.Go2RtcUrl.Trim(), UriKind.Absolute, out var uri) && uri.IsLoopback)
        {
            _logger.LogWarning("[DoorPip] The go2rtc address is localhost, which TVs can't reach. Sending a picture instead");
            return null;
        }

        try
        {
            return await _go2Rtc.PreparePageAsync(alert.CameraId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[DoorPip] No live video ({Reason}). Sending a picture instead", ex.Message);
            return null;
        }
    }

    private async Task SendOneAsync(
        string tv, Alert alert, int seconds, string? page, byte[]? picture, CancellationToken cancellationToken)
    {
        try
        {
            var target = new Uri("http://" + (tv.Contains(':', StringComparison.Ordinal) ? tv : tv + ":7979") + "/notify");
            using var content = page is not null
                ? BuildLive(alert, seconds, page)
                : BuildPicture(alert, seconds, picture!);
            using var response = await _http.PostAsync(target, content, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[DoorPip] TV {Tv} did not take the popup: {Reason}", tv, ex.Message);
        }
    }

    private static int Corner => Math.Clamp(Plugin.Config.Corner, 0, 3);

    // PiPup lays out on a 1920-wide screen on most devices.
    private static int Width => Math.Clamp(Plugin.Config.WidthPercent, 10, 60) * 1920 / 100;

    private static HttpContent BuildLive(Alert alert, int seconds, string page)
    {
        var payload = new Dictionary<string, object>
        {
            ["duration"] = seconds,
            ["position"] = Corner,
            ["title"] = alert.Title,
            ["titleSize"] = 18,
            ["titleColor"] = "#FFFFFF",
            ["message"] = alert.CameraName,
            ["messageSize"] = 14,
            ["messageColor"] = "#FFFFFF",
            ["backgroundColor"] = "#CC000000",
            ["media"] = new Dictionary<string, object>
            {
                ["web"] = new Dictionary<string, object> { ["uri"] = page, ["width"] = Width, ["height"] = Width * 9 / 16 }
            }
        };
        return new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
    }

    private static HttpContent BuildPicture(Alert alert, int seconds, byte[] picture)
    {
        var image = new ByteArrayContent(picture);
        image.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        return new MultipartFormDataContent
        {
            { new StringContent(seconds.ToString(CultureInfo.InvariantCulture)), "duration" },
            { new StringContent(Corner.ToString(CultureInfo.InvariantCulture)), "position" },
            { new StringContent(alert.Title), "title" },
            { new StringContent(alert.CameraName), "message" },
            { new StringContent(Width.ToString(CultureInfo.InvariantCulture)), "imageWidth" },
            { image, "image", "snapshot.jpg" }
        };
    }
}
