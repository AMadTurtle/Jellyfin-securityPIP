using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.DoorPip.Protect;

namespace Jellyfin.Plugin.DoorPip.Alerts;

/// <summary>Registers Protect streams with go2rtc and passes WebRTC offers to it.</summary>
public sealed class Go2RtcClient : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly ConcurrentDictionary<string, DateTimeOffset> _registered = new();
    private readonly ProtectClient _protect;

    public Go2RtcClient(ProtectClient protect)
    {
        _protect = protect;
    }

    public static bool IsConfigured => !string.IsNullOrWhiteSpace(Plugin.Config.Go2RtcUrl);

    private static string BaseUrl => Plugin.Config.Go2RtcUrl.Trim().TrimEnd('/');

    /// <summary>go2rtc wants rtspx:// for Protect's self-signed RTSPS, without the enableSrtp suffix.</summary>
    public static string ToGo2RtcSource(string rtspsUrl)
    {
        var query = rtspsUrl.IndexOf('?', StringComparison.Ordinal);
        var url = query >= 0 ? rtspsUrl[..query] : rtspsUrl;
        return url.StartsWith("rtsps://", StringComparison.OrdinalIgnoreCase)
            ? string.Concat("rtspx://", url.AsSpan(8))
            : url;
    }

    /// <summary>Makes the stream available and returns the page a TV can open.</summary>
    public async Task<string> PreparePageAsync(string cameraId, CancellationToken cancellationToken)
    {
        var name = await RegisterAsync(cameraId, false, cancellationToken).ConfigureAwait(false);
        return BaseUrl + "/stream.html?src=" + name + "&mode=webrtc,mse";
    }

    /// <summary>Exchanges a browser's SDP offer for go2rtc's answer.</summary>
    public async Task<string> ExchangeAsync(string cameraId, string offer, CancellationToken cancellationToken)
    {
        var name = await RegisterAsync(cameraId, false, cancellationToken).ConfigureAwait(false);
        using var first = await PostOfferAsync(name, offer, cancellationToken).ConfigureAwait(false);
        if (first.IsSuccessStatusCode)
        {
            return await first.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }

        // go2rtc forgets streams when it restarts, and Protect can change a stream's address.
        await RegisterAsync(cameraId, true, cancellationToken).ConfigureAwait(false);
        using var second = await PostOfferAsync(name, offer, cancellationToken).ConfigureAwait(false);
        second.EnsureSuccessStatusCode();
        return await second.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Dispose() => _http.Dispose();

    private Task<HttpResponseMessage> PostOfferAsync(string name, string offer, CancellationToken cancellationToken)
    {
        var content = new StringContent(offer, Encoding.UTF8);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/sdp");
        return _http.PostAsync(new Uri(BaseUrl + "/api/webrtc?src=" + name), content, cancellationToken);
    }

    private async Task<string> RegisterAsync(string cameraId, bool force, CancellationToken cancellationToken)
    {
        var quality = Plugin.Config.StreamQuality is "high" or "low" ? Plugin.Config.StreamQuality : "medium";
        var name = "doorpip_" + WebUtility.UrlEncode(cameraId) + "_" + quality;
        var key = BaseUrl + " " + name;
        if (!force && _registered.TryGetValue(key, out var at) && DateTimeOffset.UtcNow - at < TimeSpan.FromMinutes(5))
        {
            return name;
        }

        var stream = await _protect.GetStreamUrlAsync(cameraId, quality, cancellationToken).ConfigureAwait(false);
        var uri = new Uri(BaseUrl + "/api/streams?name=" + name + "&src=" + Uri.EscapeDataString(ToGo2RtcSource(stream)));
        using var response = await _http.PutAsync(uri, null, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        _registered[key] = DateTimeOffset.UtcNow;
        return name;
    }
}
