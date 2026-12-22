using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Security;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.DoorPip.Protect;

/// <summary>Talks to the official local Protect Integration API.</summary>
public sealed class ProtectClient : IDisposable
{
    private const string ApiPath = "/proxy/protect/integration/v1";
    private readonly HttpClient _strict = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly HttpClient _selfSigned = new(new SocketsHttpHandler
    {
        // Used for the Protect console only, which ships with a self-signed certificate.
        SslOptions = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (_, _, _, _) => true
        }
    })
    { Timeout = TimeSpan.FromSeconds(10) };

    public static Uri BuildUri(string host, string scheme, string path)
    {
        var bare = host.Trim().TrimEnd('/');
        var marker = bare.IndexOf("://", StringComparison.Ordinal);
        if (marker >= 0)
        {
            bare = bare[(marker + 3)..];
        }

        // A bare IPv6 address has several colons and needs brackets. Give a port as [address]:port.
        if (!bare.StartsWith('[') && bare.Count(c => c == ':') > 1)
        {
            bare = "[" + bare + "]";
        }

        return new Uri(scheme + "://" + bare + ApiPath + path);
    }

    public async Task<IReadOnlyList<CameraInfo>> GetCamerasAsync(CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(
            await SendAsync(HttpMethod.Get, "/cameras", null, cancellationToken).ConfigureAwait(false));
        var cameras = new List<CameraInfo>();
        foreach (var camera in document.RootElement.EnumerateArray())
        {
            var id = camera.GetProperty("id").GetString();
            if (id is not null)
            {
                var name = camera.TryGetProperty("name", out var value) ? value.GetString() : null;
                cameras.Add(new CameraInfo(id, string.IsNullOrWhiteSpace(name) ? id : name));
            }
        }

        return cameras;
    }

    public Task<byte[]> GetSnapshotAsync(string cameraId, CancellationToken cancellationToken)
        => SendAsync(HttpMethod.Get, "/cameras/" + Uri.EscapeDataString(cameraId) + "/snapshot", null, cancellationToken);

    /// <summary>Gets the camera's RTSPS address, asking Protect to enable that quality if it is off.</summary>
    public async Task<string> GetStreamUrlAsync(string cameraId, string quality, CancellationToken cancellationToken)
    {
        var path = "/cameras/" + Uri.EscapeDataString(cameraId) + "/rtsps-stream";
        var existing = ReadStreamUrl(
            await SendAsync(HttpMethod.Get, path, null, cancellationToken).ConfigureAwait(false), quality);
        if (existing is not null)
        {
            return existing;
        }

        var body = JsonSerializer.Serialize(new Dictionary<string, string[]> { ["qualities"] = new[] { quality } });
        return ReadStreamUrl(
                await SendAsync(HttpMethod.Post, path, body, cancellationToken).ConfigureAwait(false), quality)
            ?? throw new InvalidOperationException("Protect returned no " + quality + " stream for camera " + cameraId);
    }

    public void Dispose()
    {
        _strict.Dispose();
        _selfSigned.Dispose();
    }

    private static string? ReadStreamUrl(byte[] json, string quality)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty(quality, out var url)
            && url.ValueKind == JsonValueKind.String
                ? url.GetString()
                : null;
    }

    private async Task<byte[]> SendAsync(HttpMethod method, string path, string? json, CancellationToken cancellationToken)
    {
        var config = Plugin.Config;
        if (string.IsNullOrWhiteSpace(config.ProtectHost) || string.IsNullOrWhiteSpace(config.ProtectApiKey))
        {
            throw new InvalidOperationException("Set the Protect address and API key first.");
        }

        using var request = new HttpRequestMessage(method, BuildUri(config.ProtectHost, "https", path));
        request.Headers.TryAddWithoutValidation("X-API-KEY", config.ProtectApiKey.Trim());
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        var client = config.AllowSelfSigned ? _selfSigned : _strict;
        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                "Protect answered " + (int)response.StatusCode + " to " + method + " " + path, null, response.StatusCode);
        }

        return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
    }
}
