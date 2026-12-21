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
    private const int PiPupPort = 7979;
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

    private static int Corner => Math.Clamp(Plugin.Config.Corner, 0, 3);

    // PiPup lays out on a 1920-wide screen on most devices.
    private static int Width => Math.Clamp(Plugin.Config.WidthPercent, 10, 60) * 1920 / 100;

    /// <summary>
    /// Turns what was typed in the settings into PiPup's address. Accepts a host, host:port, an IPv6 address,
    /// or an http(s) address; port 7979 is used when none is given.
    /// </summary>
    public static Uri? BuildNotifyUri(string address)
    {
        var text = address.Trim();
        if (text.Length == 0)
        {
            return null;
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            // A bare IPv6 address has several colons and needs brackets before a port can follow it.
            if (!text.StartsWith('[') && text.Count(c => c == ':') > 1)
            {
                text = "[" + text + "]";
            }

            text = "http://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(uri.Host))
        {
            return null;
        }

        return new UriBuilder(uri.Scheme, uri.Host, uri.IsDefaultPort ? PiPupPort : uri.Port, "/notify").Uri;
    }

    public async Task SendAsync(Alert alert, int seconds)
    {
        var targets = new List<(string Address, Uri Uri)>();
        foreach (var address in Plugin.Config.TvAddresses.Where(a => !string.IsNullOrWhiteSpace(a)))
        {
            if (BuildNotifyUri(address) is { } uri)
            {
                targets.Add((address.Trim(), uri));
            }
            else
            {
                _logger.LogWarning("[DoorPip] Skipped the TV address \"{Address}\": use a host, host:port or http address", address);
            }
        }

        if (targets.Count == 0)
        {
            return;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var page = await TryGetPageAsync(alert, timeout.Token).ConfigureAwait(false);
        byte[]? picture = null;
        if (page is null)
        {
            try
            {
                picture = await _protect.GetSnapshotAsync(alert.CameraId, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("[DoorPip] TVs got no popup: the camera gave no picture ({Reason})", ex.Message);
                return;
            }
        }

        await Task.WhenAll(targets.Select(t => SendOneAsync(t.Address, t.Uri, alert, seconds, page, picture, timeout.Token)))
            .ConfigureAwait(false);
    }

    public void Dispose() => _http.Dispose();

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
        string address, Uri target, Alert alert, int seconds, string? page, byte[]? picture, CancellationToken cancellationToken)
    {
        try
        {
            using var content = page is not null
                ? BuildLive(alert, seconds, page)
                : BuildPicture(alert, seconds, picture!);
            using var response = await _http.PostAsync(target, content, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[DoorPip] TV {Tv} did not take the popup: {Reason}", address, ex.Message);
        }
    }
}
