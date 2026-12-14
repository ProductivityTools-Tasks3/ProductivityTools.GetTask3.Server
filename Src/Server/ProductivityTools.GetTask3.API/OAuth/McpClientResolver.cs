using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ProductivityTools.GetTask3.API.OAuth
{
    public interface IMcpClientResolver
    {
        Task<ResolvedOAuthClient> ResolveClientAsync(string clientId, CancellationToken cancellationToken = default);
        bool IsRedirectUriAllowed(ResolvedOAuthClient client, string redirectUri);
        bool IsSafeRedirectUriFormat(string redirectUri);
    }

    /// <summary>
    /// Resolves MCP OAuth 2.1 clients via either:
    /// 1) Dynamic Client Registration (RFC 7591) stored in IOAuthStore, or
    /// 2) Client ID Metadata Document (CIMD, e.g. https://antigravity.google/oauth/client-metadata.json).
    /// </summary>
    public sealed class McpClientResolver : IMcpClientResolver
    {
        public const string HttpClientName = "McpCimdClient";

        private static readonly TimeSpan CimdCacheTtl = TimeSpan.FromMinutes(15);
        private static readonly ConcurrentDictionary<string, (ResolvedOAuthClient Client, DateTime ExpiresAt)> CimdCache =
            new ConcurrentDictionary<string, (ResolvedOAuthClient, DateTime)>(StringComparer.Ordinal);

        private readonly IOAuthStore _store;
        private readonly IHttpClientFactory _httpClientFactory;

        public McpClientResolver(IOAuthStore store, IHttpClientFactory httpClientFactory)
        {
            _store = store;
            _httpClientFactory = httpClientFactory;
        }

        public async Task<ResolvedOAuthClient> ResolveClientAsync(string clientId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(clientId))
            {
                return null;
            }

            // 1. Check dynamically registered clients in DB first
            var registered = await _store.GetClientAsync(clientId, cancellationToken);
            if (registered != null)
            {
                var uris = DeserializeRedirectUris(registered.RedirectUrisJson);
                return new ResolvedOAuthClient
                {
                    ClientId = registered.ClientId,
                    ClientName = string.IsNullOrWhiteSpace(registered.ClientName) ? registered.ClientId : registered.ClientName,
                    RedirectUris = uris,
                    IsCimd = false
                };
            }

            // 2. Client ID Metadata Document (CIMD): HTTPS URL with non-empty path
            if (Uri.TryCreate(clientId, UriKind.Absolute, out var cimdUri) &&
                string.Equals(cimdUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrEmpty(cimdUri.AbsolutePath) &&
                cimdUri.AbsolutePath != "/")
            {
                return await FetchCimdClientAsync(cimdUri, cancellationToken);
            }

            return null;
        }

        public bool IsSafeRedirectUriFormat(string redirectUri)
        {
            if (string.IsNullOrWhiteSpace(redirectUri) ||
                !Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(uri.Fragment))
            {
                return false;
            }

            if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                return !string.IsNullOrWhiteSpace(uri.Host);
            }

            // RFC 8252 §7.3 allows http:// ONLY for loopback interfaces (localhost, 127.0.0.1, ::1)
            if (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            {
                return IsLoopbackHost(uri.Host);
            }

            return false;
        }

        public bool IsRedirectUriAllowed(ResolvedOAuthClient client, string redirectUri)
        {
            if (client == null || client.RedirectUris == null || !IsSafeRedirectUriFormat(redirectUri))
            {
                return false;
            }

            // Exact match first
            if (client.RedirectUris.Any(u => string.Equals(u, redirectUri, StringComparison.Ordinal)))
            {
                return true;
            }

            // RFC 8252 §7.3: loopback redirect URIs may use an ephemeral port
            if (Uri.TryCreate(redirectUri, UriKind.Absolute, out var candidate) &&
                string.Equals(candidate.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                IsLoopbackHost(candidate.Host))
            {
                foreach (var registered in client.RedirectUris)
                {
                    if (Uri.TryCreate(registered, UriKind.Absolute, out var regUri) &&
                        string.Equals(regUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                        IsLoopbackHost(regUri.Host) &&
                        string.Equals(regUri.Host, candidate.Host, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(regUri.AbsolutePath, candidate.AbsolutePath, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private async Task<ResolvedOAuthClient> FetchCimdClientAsync(Uri cimdUri, CancellationToken cancellationToken)
        {
            var cacheKey = cimdUri.AbsoluteUri;
            if (CimdCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresAt > DateTime.UtcNow)
            {
                return cached.Client;
            }

            // SSRF defense: block loopback / private / link-local hosts before making outbound request
            if (IsLoopbackHost(cimdUri.Host) || await ResolvesToPrivateIpAsync(cimdUri.Host))
            {
                throw new OAuthException("invalid_client", "Client metadata URL must target a public HTTPS host.");
            }

            var httpClient = _httpClientFactory.CreateClient(HttpClientName);
            using var response = await httpClient.GetAsync(cimdUri, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(body) || body.Length > 64 * 1024)
            {
                return null;
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            // Per CIMD spec, client_id in document MUST exactly match the document URL
            if (!root.TryGetProperty("client_id", out var docClientIdProp) ||
                docClientIdProp.ValueKind != JsonValueKind.String ||
                !string.Equals(docClientIdProp.GetString(), cacheKey, StringComparison.Ordinal))
            {
                return null;
            }

            var redirectUris = new List<string>();
            if (root.TryGetProperty("redirect_uris", out var urisProp) && urisProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in urisProp.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        var val = item.GetString();
                        if (IsSafeRedirectUriFormat(val))
                        {
                            redirectUris.Add(val);
                        }
                    }
                }
            }

            if (redirectUris.Count == 0)
            {
                return null;
            }

            var clientName = root.TryGetProperty("client_name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String
                ? nameProp.GetString()
                : cimdUri.Host;

            var resolved = new ResolvedOAuthClient
            {
                ClientId = cacheKey,
                ClientName = string.IsNullOrWhiteSpace(clientName) ? cimdUri.Host : clientName,
                RedirectUris = redirectUris,
                IsCimd = true
            };

            CimdCache[cacheKey] = (resolved, DateTime.UtcNow.Add(CimdCacheTtl));
            return resolved;
        }

        private static List<string> DeserializeRedirectUris(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return new List<string>();
            }
            try
            {
                return JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
            }
            catch
            {
                return new List<string>();
            }
        }

        private static bool IsLoopbackHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host))
            {
                return false;
            }

            var trimmed = host.Trim('[', ']');
            return string.Equals(trimmed, "localhost", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(trimmed, "127.0.0.1", StringComparison.Ordinal) ||
                   string.Equals(trimmed, "::1", StringComparison.Ordinal);
        }

        private static async Task<bool> ResolvesToPrivateIpAsync(string host)
        {
            try
            {
                var addresses = await Dns.GetHostAddressesAsync(host);
                foreach (var ip in addresses)
                {
                    if (IsPrivateOrLocalIp(ip))
                    {
                        return true;
                    }
                }
                return addresses.Length == 0;
            }
            catch
            {
                return true;
            }
        }

        private static bool IsPrivateOrLocalIp(IPAddress ip)
        {
            if (IPAddress.IsLoopback(ip))
            {
                return true;
            }

            if (ip.IsIPv4MappedToIPv6)
            {
                ip = ip.MapToIPv4();
            }

            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                var bytes = ip.GetAddressBytes();
                return bytes[0] == 10 ||
                       bytes[0] == 127 ||
                       bytes[0] == 0 ||
                       (bytes[0] == 169 && bytes[1] == 254) ||
                       (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) ||
                       (bytes[0] == 192 && bytes[1] == 168);
            }

            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast ||
                       (ip.GetAddressBytes()[0] & 0xfe) == 0xfc; // fc00::/7 unique local
            }

            return true;
        }
    }
}
