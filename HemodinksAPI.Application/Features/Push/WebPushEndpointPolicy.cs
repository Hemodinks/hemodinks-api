using System.Security.Cryptography;
using System.Text;

namespace HemodinksAPI.Application.Features.Push;

// #460: a API faz requisição para o endpoint informado pelo navegador. Só aceita HTTPS na porta padrão dos
// serviços de push dos navegadores (evita SSRF para rede interna ou hosts arbitrários).
public static class WebPushEndpointPolicy
{
    public const int MaxLength = 1024;

    private static readonly string[] ExactHosts =
    [
        "fcm.googleapis.com",                // Chrome, Edge (Android), Opera, Samsung
        "updates.push.services.mozilla.com", // Firefox
        "web.push.apple.com",                // Safari / iOS (PWA)
    ];

    private static readonly string[] HostSuffixes =
    [
        ".notify.windows.com", // Edge (Windows)
        ".push.apple.com",
    ];

    public static bool TryNormalize(string? endpoint, out string normalized)
    {
        normalized = string.Empty;
        var value = endpoint?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > MaxLength) return false;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Fragment) || uri.HostNameType != UriHostNameType.Dns)
        {
            return false;
        }

        var host = uri.IdnHost.ToLowerInvariant();
        var allowed = ExactHosts.Contains(host, StringComparer.Ordinal)
            || HostSuffixes.Any(suffix => host.EndsWith(suffix, StringComparison.Ordinal) && host.Length > suffix.Length);
        if (!allowed) return false;

        normalized = uri.AbsoluteUri;
        return normalized.Length <= MaxLength;
    }

    public static string Hash(string normalizedEndpoint) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedEndpoint))).ToLowerInvariant();
}
