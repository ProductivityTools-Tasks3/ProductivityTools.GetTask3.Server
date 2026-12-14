using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ProductivityTools.GetTask3.Infrastructure.Objects;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ProductivityTools.GetTask3.API.OAuth
{
    public sealed class McpOAuthService
    {
        private const string EmailClaimType = "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress";

        private readonly IOAuthStore _store;
        private readonly IMcpClientResolver _clientResolver;
        private readonly IOAuthSigningKeyProvider _signingKeyProvider;
        private readonly IConfiguration _configuration;
        private readonly JsonWebTokenHandler _tokenHandler = new JsonWebTokenHandler();

        public McpOAuthService(
            IOAuthStore store,
            IMcpClientResolver clientResolver,
            IOAuthSigningKeyProvider signingKeyProvider,
            IConfiguration configuration)
        {
            _store = store;
            _clientResolver = clientResolver;
            _signingKeyProvider = signingKeyProvider;
            _configuration = configuration;
        }

        public string GetIssuer(string fallbackOrigin = null)
        {
            var configured = _configuration["OAuth:Issuer"];
            if (!string.IsNullOrWhiteSpace(configured))
            {
                return configured.TrimEnd('/');
            }
            return (fallbackOrigin ?? "https://tasks-api.productivitytools.top").TrimEnd('/');
        }

        public string GetResource(string fallbackOrigin = null)
        {
            var configured = _configuration["OAuth:Resource"];
            if (!string.IsNullOrWhiteSpace(configured))
            {
                return configured.TrimEnd('/');
            }
            return $"{GetIssuer(fallbackOrigin)}/mcp";
        }

        public string GetConsentBaseUrl()
        {
            var configured = _configuration["OAuth:ConsentBaseUrl"] ?? _configuration["GetTask3:WebBaseUrl"];
            return (string.IsNullOrWhiteSpace(configured) ? "https://pt-tasks.web.app" : configured).TrimEnd('/');
        }

        public async Task<DynamicClientRegistrationResponse> RegisterClientAsync(
            DynamicClientRegistrationRequest request,
            CancellationToken cancellationToken = default)
        {
            if (request == null || request.RedirectUris == null || request.RedirectUris.Count == 0)
            {
                throw new OAuthException("invalid_client_metadata", "At least one redirect_uri is required.");
            }

            var validRedirectUris = new List<string>();
            foreach (var uri in request.RedirectUris.Distinct(StringComparer.Ordinal))
            {
                if (!_clientResolver.IsSafeRedirectUriFormat(uri))
                {
                    throw new OAuthException("invalid_redirect_uri", $"Redirect URI '{uri}' must be HTTPS or an http://localhost loopback URI.");
                }
                validRedirectUris.Add(uri);
            }

            var clientName = string.IsNullOrWhiteSpace(request.ClientName)
                ? "MCP Client"
                : request.ClientName.Trim();
            if (clientName.Length > 200)
            {
                clientName = clientName.Substring(0, 200);
            }

            var grantTypes = (request.GrantTypes != null && request.GrantTypes.Count > 0)
                ? request.GrantTypes.Where(g => g == "authorization_code" || g == "refresh_token").Distinct().ToList()
                : new List<string> { "authorization_code", "refresh_token" };
            if (!grantTypes.Contains("authorization_code"))
            {
                grantTypes.Insert(0, "authorization_code");
            }

            var responseTypes = new List<string> { "code" };
            var clientId = $"gt3_client_{Guid.NewGuid():N}";
            var now = DateTime.UtcNow;

            var entity = new OAuthClient
            {
                ClientId = clientId,
                ClientName = clientName,
                RedirectUrisJson = JsonSerializer.Serialize(validRedirectUris),
                GrantTypes = string.Join(" ", grantTypes),
                ResponseTypes = string.Join(" ", responseTypes),
                TokenEndpointAuthMethod = "none",
                CreatedAt = now
            };

            await _store.SaveClientAsync(entity, cancellationToken);

            return new DynamicClientRegistrationResponse
            {
                ClientId = clientId,
                ClientName = clientName,
                RedirectUris = validRedirectUris,
                GrantTypes = grantTypes,
                ResponseTypes = responseTypes,
                TokenEndpointAuthMethod = "none",
                ClientIdIssuedAt = new DateTimeOffset(now, TimeSpan.Zero).ToUnixTimeSeconds()
            };
        }

        public async Task<ValidatedAuthorizeRequest> ValidateAuthorizeRequestAsync(
            OAuthAuthorizeParams parameters,
            string fallbackOrigin = null,
            CancellationToken cancellationToken = default)
        {
            if (parameters == null)
            {
                throw new OAuthException("invalid_request", "Missing authorization parameters.");
            }

            if (!string.Equals(parameters.ResponseType, "code", StringComparison.Ordinal))
            {
                throw new OAuthException("unsupported_response_type", "Only response_type=code is supported.");
            }

            var client = await _clientResolver.ResolveClientAsync(parameters.ClientId, cancellationToken);
            if (client == null)
            {
                throw new OAuthException("invalid_client", "Unknown or unresolvable client_id.");
            }

            if (!_clientResolver.IsRedirectUriAllowed(client, parameters.RedirectUri))
            {
                throw new OAuthException("invalid_redirect_uri", "redirect_uri is not registered or allowed for this client.");
            }

            if (string.IsNullOrWhiteSpace(parameters.CodeChallenge))
            {
                throw new OAuthException("invalid_request", "PKCE code_challenge is required (OAuth 2.1).");
            }

            if (!string.Equals(parameters.CodeChallengeMethod, "S256", StringComparison.Ordinal))
            {
                throw new OAuthException("invalid_request", "Only code_challenge_method=S256 is supported.");
            }

            var resolvedResource = ValidateAndNormalizeResource(parameters.Resource, fallbackOrigin);
            var normalizedScope = NormalizeRequestedScopes(parameters.Scope);

            return new ValidatedAuthorizeRequest
            {
                Client = client,
                RedirectUri = parameters.RedirectUri,
                Scope = normalizedScope,
                State = parameters.State,
                CodeChallenge = parameters.CodeChallenge,
                CodeChallengeMethod = "S256",
                Resource = resolvedResource
            };
        }

        public async Task<string> ApproveAuthorizationAsync(
            string userEmail,
            OAuthApproveRequest request,
            string fallbackOrigin = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(userEmail))
            {
                throw new OAuthException("access_denied", "Authenticated user email is required.", 401);
            }

            var validated = await ValidateAuthorizeRequestAsync(
                new OAuthAuthorizeParams
                {
                    ResponseType = "code",
                    ClientId = request?.ClientId,
                    RedirectUri = request?.RedirectUri,
                    Scope = request?.Scope,
                    State = request?.State,
                    CodeChallenge = request?.CodeChallenge,
                    CodeChallengeMethod = request?.CodeChallengeMethod,
                    Resource = request?.Resource
                },
                fallbackOrigin,
                cancellationToken);

            var rawCode = GenerateSecureToken("gt3_code_");
            var now = DateTime.UtcNow;

            await _store.SaveAuthorizationCodeAsync(new OAuthAuthorizationCode
            {
                CodeHash = ComputeSha256Hex(rawCode),
                ClientId = validated.Client.ClientId,
                UserEmail = userEmail,
                RedirectUri = validated.RedirectUri,
                Scope = validated.Scope,
                Resource = validated.Resource,
                CodeChallenge = validated.CodeChallenge,
                CodeChallengeMethod = validated.CodeChallengeMethod,
                CreatedAt = now,
                ExpiresAt = now.Add(OAuthConstants.AuthorizationCodeLifetime)
            }, cancellationToken);

            return AppendQueryParams(validated.RedirectUri, new Dictionary<string, string>
            {
                ["code"] = rawCode,
                ["state"] = validated.State
            });
        }

        public async Task<OAuthTokenResponse> ExchangeAuthorizationCodeAsync(
            string code,
            string redirectUri,
            string clientId,
            string codeVerifier,
            string resource = null,
            string fallbackOrigin = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(codeVerifier))
            {
                throw new OAuthException("invalid_request", "code and code_verifier are required.");
            }

            var codeHash = ComputeSha256Hex(code);
            var now = DateTime.UtcNow;
            var stored = await _store.ConsumeAuthorizationCodeAsync(codeHash, now, cancellationToken);
            if (stored == null)
            {
                throw new OAuthException("invalid_grant", "Authorization code is invalid, expired, or already used.");
            }

            if (!string.IsNullOrWhiteSpace(clientId) &&
                !string.Equals(stored.ClientId, clientId, StringComparison.Ordinal))
            {
                throw new OAuthException("invalid_grant", "client_id does not match authorization code.");
            }

            if (!string.Equals(stored.RedirectUri, redirectUri, StringComparison.Ordinal))
            {
                throw new OAuthException("invalid_grant", "redirect_uri does not match authorization code.");
            }

            if (!VerifyPkceS256(codeVerifier, stored.CodeChallenge))
            {
                throw new OAuthException("invalid_grant", "Invalid PKCE code_verifier.");
            }

            var targetResource = !string.IsNullOrWhiteSpace(resource)
                ? ValidateAndNormalizeResource(resource, fallbackOrigin)
                : (stored.Resource ?? GetResource(fallbackOrigin));

            return await IssueTokenPairAsync(stored.ClientId, stored.UserEmail, stored.Scope, targetResource, fallbackOrigin, cancellationToken);
        }

        public async Task<OAuthTokenResponse> RefreshAccessTokenAsync(
            string refreshToken,
            string clientId,
            string requestedScope = null,
            string resource = null,
            string fallbackOrigin = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(refreshToken))
            {
                throw new OAuthException("invalid_request", "refresh_token is required.");
            }

            var tokenHash = ComputeSha256Hex(refreshToken);
            var now = DateTime.UtcNow;
            var stored = await _store.GetRefreshTokenAsync(tokenHash, cancellationToken);
            if (stored == null || stored.RevokedAt != null || stored.ExpiresAt <= now)
            {
                throw new OAuthException("invalid_grant", "Refresh token is invalid, expired, or revoked.");
            }

            if (!string.IsNullOrWhiteSpace(clientId) &&
                !string.Equals(stored.ClientId, clientId, StringComparison.Ordinal))
            {
                throw new OAuthException("invalid_grant", "client_id does not match refresh token.");
            }

            // Narrow scope if requested, never widen beyond originally granted scopes
            var effectiveScope = stored.Scope;
            if (!string.IsNullOrWhiteSpace(requestedScope))
            {
                var grantedSet = new HashSet<string>(stored.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
                var narrowed = requestedScope
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Where(s => grantedSet.Contains(s))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (narrowed.Count == 0)
                {
                    throw new OAuthException("invalid_scope", "Requested scope exceeds originally granted scopes.");
                }
                effectiveScope = string.Join(" ", narrowed);
            }

            var targetResource = !string.IsNullOrWhiteSpace(resource)
                ? ValidateAndNormalizeResource(resource, fallbackOrigin)
                : (stored.Resource ?? GetResource(fallbackOrigin));

            // Rotate refresh token (OAuth 2.1 best practice)
            await _store.RevokeRefreshTokenAsync(tokenHash, now, cancellationToken);

            return await IssueTokenPairAsync(stored.ClientId, stored.UserEmail, effectiveScope, targetResource, fallbackOrigin, cancellationToken);
        }

        public async Task RevokeTokenAsync(string token, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(token))
            {
                return;
            }
            var hash = ComputeSha256Hex(token);
            await _store.RevokeRefreshTokenAsync(hash, DateTime.UtcNow, cancellationToken);
        }

        private async Task<OAuthTokenResponse> IssueTokenPairAsync(
            string clientId,
            string userEmail,
            string scope,
            string resource,
            string fallbackOrigin,
            CancellationToken cancellationToken)
        {
            var now = DateTime.UtcNow;
            var issuer = GetIssuer(fallbackOrigin);
            var audience = string.IsNullOrWhiteSpace(resource) ? GetResource(fallbackOrigin) : resource;
            var signingKey = _signingKeyProvider.GetActiveSigningKey();

            var claims = new Dictionary<string, object>
            {
                [JwtRegisteredClaimNames.Sub] = userEmail,
                [JwtRegisteredClaimNames.Email] = userEmail,
                [EmailClaimType] = userEmail,
                [JwtRegisteredClaimNames.Jti] = Guid.NewGuid().ToString("N"),
                ["scope"] = scope,
                ["client_id"] = clientId
            };

            var descriptor = new SecurityTokenDescriptor
            {
                Issuer = issuer,
                Audience = audience,
                Claims = claims,
                NotBefore = now.AddSeconds(-5),
                IssuedAt = now,
                Expires = now.Add(OAuthConstants.AccessTokenLifetime),
                SigningCredentials = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256)
            };

            var accessToken = _tokenHandler.CreateToken(descriptor);

            var rawRefreshToken = GenerateSecureToken("gt3_rt_");
            await _store.SaveRefreshTokenAsync(new OAuthRefreshToken
            {
                TokenHash = ComputeSha256Hex(rawRefreshToken),
                ClientId = clientId,
                UserEmail = userEmail,
                Scope = scope,
                Resource = audience,
                CreatedAt = now,
                ExpiresAt = now.Add(OAuthConstants.RefreshTokenLifetime)
            }, cancellationToken);

            return new OAuthTokenResponse
            {
                AccessToken = accessToken,
                TokenType = "Bearer",
                ExpiresIn = (int)OAuthConstants.AccessTokenLifetime.TotalSeconds,
                RefreshToken = rawRefreshToken,
                Scope = scope
            };
        }

        private string ValidateAndNormalizeResource(string resource, string fallbackOrigin)
        {
            var canonicalResource = GetResource(fallbackOrigin);
            if (string.IsNullOrWhiteSpace(resource))
            {
                return canonicalResource;
            }

            var trimmed = resource.Trim().TrimEnd('/');
            var issuer = GetIssuer(fallbackOrigin);
            if (string.Equals(trimmed, canonicalResource, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, issuer, StringComparison.OrdinalIgnoreCase))
            {
                return canonicalResource;
            }

            // Also allow matching fallbackOrigin/mcp when running on localhost or secondary host (m900/m710q)
            if (!string.IsNullOrWhiteSpace(fallbackOrigin))
            {
                var originTrimmed = fallbackOrigin.TrimEnd('/');
                if (string.Equals(trimmed, $"{originTrimmed}/mcp", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(trimmed, originTrimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return canonicalResource;
                }
            }

            throw new OAuthException("invalid_target", $"Unsupported resource indicator '{resource}'.");
        }

        public static string NormalizeRequestedScopes(string requestedScope)
        {
            if (string.IsNullOrWhiteSpace(requestedScope))
            {
                return OAuthConstants.DefaultScope;
            }

            var supported = new HashSet<string>(OAuthConstants.SupportedScopes, StringComparer.Ordinal);
            var matched = requestedScope
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(s => supported.Contains(s))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            // Some MCP clients send generic scopes like "openid profile" or "mcp" — default to full MCP scopes
            if (matched.Count == 0)
            {
                return OAuthConstants.DefaultScope;
            }

            // mcp:write implies mcp:read so read tools always work alongside writes
            if (matched.Contains(OAuthConstants.ScopeWrite) && !matched.Contains(OAuthConstants.ScopeRead))
            {
                matched.Insert(0, OAuthConstants.ScopeRead);
            }

            return string.Join(" ", matched);
        }

        public static bool VerifyPkceS256(string codeVerifier, string expectedCodeChallenge)
        {
            if (string.IsNullOrWhiteSpace(codeVerifier) || string.IsNullOrWhiteSpace(expectedCodeChallenge))
            {
                return false;
            }
            if (codeVerifier.Length < 43 || codeVerifier.Length > 128)
            {
                return false;
            }

            var computedBytes = SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier));
            var computedChallenge = Base64UrlEncoder.Encode(computedBytes);
            var a = Encoding.ASCII.GetBytes(computedChallenge);
            var b = Encoding.ASCII.GetBytes(expectedCodeChallenge);
            return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
        }

        public static string ComputeSha256Hex(string input)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        private static string GenerateSecureToken(string prefix)
        {
            var bytes = RandomNumberGenerator.GetBytes(32);
            return prefix + Base64UrlEncoder.Encode(bytes);
        }

        private static string AppendQueryParams(string baseUrl, IDictionary<string, string> queryParams)
        {
            var sb = new StringBuilder(baseUrl);
            bool hasQuery = baseUrl.Contains('?');
            foreach (var kv in queryParams)
            {
                if (string.IsNullOrEmpty(kv.Value))
                {
                    continue;
                }
                sb.Append(hasQuery ? '&' : '?');
                hasQuery = true;
                sb.Append(Uri.EscapeDataString(kv.Key));
                sb.Append('=');
                sb.Append(Uri.EscapeDataString(kv.Value));
            }
            return sb.ToString();
        }
    }
}
