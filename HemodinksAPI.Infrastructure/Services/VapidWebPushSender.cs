using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Cryptography;
using HemodinksAPI.Application.Features.Push;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace HemodinksAPI.Infrastructure.Services;

public sealed class PushOptions
{
    public const string SectionName = "Push";

    // Chave pública VAPID: ponto P-256 não comprimido (65 bytes) em base64url.
    public string? VapidPublicKey { get; set; }

    // Chave privada VAPID: escalar P-256 (32 bytes) em base64url. Secret: nunca em log.
    public string? VapidPrivateKey { get; set; }

    // Contato exigido pelos serviços de push: "mailto:..." ou URL https.
    public string? Subject { get; set; }
}

// #460: Web Push sem conteúdo (RFC 8030) com autenticação VAPID (RFC 8292): JWT ES256 assinado pela biblioteca
// padrão de tokens. Sem chaves válidas o recurso fica desligado (IsEnabled = false).
public sealed class VapidWebPushSender : IWebPushSender, IDisposable
{
    public const string HttpClientName = "WebPush";
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(12);
    private static readonly TimeSpan TokenReuse = TimeSpan.FromHours(1);

    private readonly IHttpClientFactory _clients;
    private readonly TimeProvider _time;
    private readonly ECDsa? _key;
    private readonly string? _subject;
    private readonly object _signLock = new();
    private readonly ConcurrentDictionary<string, (string Token, DateTime ReuseUntil)> _tokens = new(StringComparer.Ordinal);

    public VapidWebPushSender(IHttpClientFactory clients, IOptions<PushOptions> options, ILogger<VapidWebPushSender> logger, TimeProvider? time = null)
    {
        _clients = clients;
        _time = time ?? TimeProvider.System;
        var value = options.Value;
        var publicKey = value.VapidPublicKey?.Trim();
        var privateKey = value.VapidPrivateKey?.Trim();
        var subject = value.Subject?.Trim();
        if (string.IsNullOrEmpty(publicKey) && string.IsNullOrEmpty(privateKey)) return;

        if (!IsValidSubject(subject) || !TryCreateKey(publicKey, privateKey, out var key))
        {
            logger.LogWarning("Push desligado: configuracao VAPID invalida (Push:VapidPublicKey, Push:VapidPrivateKey, Push:Subject).");
            return;
        }

        _key = key;
        _subject = subject;
        PublicKey = publicKey;
    }

    public bool IsEnabled => _key != null;

    public string? PublicKey { get; }

    public async Task<WebPushSendResult> SendAsync(string endpoint, CancellationToken cancellationToken)
    {
        if (_key == null || !WebPushEndpointPolicy.TryNormalize(endpoint, out var normalized)) return WebPushSendResult.Failed;
        var uri = new Uri(normalized);
        using var request = new HttpRequestMessage(HttpMethod.Post, uri);
        request.Headers.TryAddWithoutValidation("Authorization", $"vapid t={GetToken(uri)}, k={PublicKey}");
        request.Headers.TryAddWithoutValidation("TTL", "86400");
        request.Headers.TryAddWithoutValidation("Urgency", "normal");
        request.Content = new ByteArrayContent([]);

        using var client = _clients.CreateClient(HttpClientName);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        return response.StatusCode switch
        {
            HttpStatusCode.Created or HttpStatusCode.OK or HttpStatusCode.Accepted or HttpStatusCode.NoContent => WebPushSendResult.Sent,
            HttpStatusCode.NotFound or HttpStatusCode.Gone => WebPushSendResult.Gone,
            _ => WebPushSendResult.Failed
        };
    }

    private string GetToken(Uri endpoint)
    {
        var audience = endpoint.GetLeftPart(UriPartial.Authority);
        var now = _time.GetUtcNow().UtcDateTime;
        if (_tokens.TryGetValue(audience, out var cached) && cached.ReuseUntil > now) return cached.Token;

        // Assinatura serializada: a mesma instância de ECDsa não é usada por envios paralelos ao mesmo tempo.
        lock (_signLock)
        {
            if (_tokens.TryGetValue(audience, out cached) && cached.ReuseUntil > now) return cached.Token;
            var handler = new JwtSecurityTokenHandler { SetDefaultTimesOnTokenCreation = false };
            var token = handler.CreateEncodedJwt(new SecurityTokenDescriptor
            {
                Audience = audience,
                Expires = now.Add(TokenLifetime),
                Claims = new Dictionary<string, object> { ["sub"] = _subject! },
                SigningCredentials = new SigningCredentials(new ECDsaSecurityKey(_key!), SecurityAlgorithms.EcdsaSha256)
            });
            _tokens[audience] = (token, now.Add(TokenReuse));
            return token;
        }
    }

    private static bool IsValidSubject(string? subject) =>
        !string.IsNullOrEmpty(subject)
        && (subject.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && subject.Length > 7
            || Uri.TryCreate(subject, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps);

    private static bool TryCreateKey(string? publicKey, string? privateKey, out ECDsa? key)
    {
        key = null;
        try
        {
            var q = Base64UrlEncoder.DecodeBytes(publicKey ?? string.Empty);
            var d = Base64UrlEncoder.DecodeBytes(privateKey ?? string.Empty);
            if (q.Length != 65 || q[0] != 0x04 || d.Length != 32) return false;
            var created = ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                D = d,
                Q = new ECPoint { X = q[1..33], Y = q[33..65] }
            });
            key = created;
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
        {
            return false;
        }
    }

    public void Dispose() => _key?.Dispose();
}
