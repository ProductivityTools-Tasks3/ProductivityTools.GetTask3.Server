using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ProductivityTools.GetTask3.API.OAuth
{
    public static class OAuthConstants
    {
        public const string McpAuthenticationScheme = "McpOAuth";
        public const string McpAuthorizationPolicy = "McpAccess";

        public const string ScopeRead = "mcp:read";
        public const string ScopeWrite = "mcp:write";
        public const string DefaultScope = ScopeRead + " " + ScopeWrite;

        public static readonly string[] SupportedScopes = new[] { ScopeRead, ScopeWrite };

        public static readonly TimeSpan AuthorizationCodeLifetime = TimeSpan.FromMinutes(5);
        public static readonly TimeSpan AccessTokenLifetime = TimeSpan.FromHours(1);
        public static readonly TimeSpan RefreshTokenLifetime = TimeSpan.FromDays(90);
    }

    public sealed class OAuthException : Exception
    {
        public string Error { get; }
        public string ErrorDescription { get; }
        public int StatusCode { get; }

        public OAuthException(string error, string errorDescription, int statusCode = 400)
            : base(errorDescription)
        {
            Error = error;
            ErrorDescription = errorDescription;
            StatusCode = statusCode;
        }
    }

    public sealed class ResolvedOAuthClient
    {
        public string ClientId { get; set; }
        public string ClientName { get; set; }
        public List<string> RedirectUris { get; set; } = new List<string>();
        public bool IsCimd { get; set; }
    }

    public sealed class DynamicClientRegistrationRequest
    {
        [JsonPropertyName("client_name")]
        public string ClientName { get; set; }

        [JsonPropertyName("redirect_uris")]
        public List<string> RedirectUris { get; set; }

        [JsonPropertyName("grant_types")]
        public List<string> GrantTypes { get; set; }

        [JsonPropertyName("response_types")]
        public List<string> ResponseTypes { get; set; }

        [JsonPropertyName("token_endpoint_auth_method")]
        public string TokenEndpointAuthMethod { get; set; }
    }

    public sealed class DynamicClientRegistrationResponse
    {
        [JsonPropertyName("client_id")]
        public string ClientId { get; set; }

        [JsonPropertyName("client_name")]
        public string ClientName { get; set; }

        [JsonPropertyName("redirect_uris")]
        public List<string> RedirectUris { get; set; }

        [JsonPropertyName("grant_types")]
        public List<string> GrantTypes { get; set; }

        [JsonPropertyName("response_types")]
        public List<string> ResponseTypes { get; set; }

        [JsonPropertyName("token_endpoint_auth_method")]
        public string TokenEndpointAuthMethod { get; set; }

        [JsonPropertyName("client_id_issued_at")]
        public long ClientIdIssuedAt { get; set; }
    }

    public sealed class OAuthAuthorizeParams
    {
        public string ResponseType { get; set; }
        public string ClientId { get; set; }
        public string RedirectUri { get; set; }
        public string Scope { get; set; }
        public string State { get; set; }
        public string CodeChallenge { get; set; }
        public string CodeChallengeMethod { get; set; }
        public string Resource { get; set; }
    }

    public sealed class ValidatedAuthorizeRequest
    {
        public ResolvedOAuthClient Client { get; set; }
        public string RedirectUri { get; set; }
        public string Scope { get; set; }
        public string State { get; set; }
        public string CodeChallenge { get; set; }
        public string CodeChallengeMethod { get; set; }
        public string Resource { get; set; }
    }

    public sealed class OAuthApproveRequest
    {
        [JsonPropertyName("client_id")]
        public string ClientId { get; set; }

        [JsonPropertyName("redirect_uri")]
        public string RedirectUri { get; set; }

        [JsonPropertyName("scope")]
        public string Scope { get; set; }

        [JsonPropertyName("state")]
        public string State { get; set; }

        [JsonPropertyName("code_challenge")]
        public string CodeChallenge { get; set; }

        [JsonPropertyName("code_challenge_method")]
        public string CodeChallengeMethod { get; set; }

        [JsonPropertyName("resource")]
        public string Resource { get; set; }
    }

    public sealed class OAuthTokenResponse
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; set; }

        [JsonPropertyName("token_type")]
        public string TokenType { get; set; } = "Bearer";

        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; set; }

        [JsonPropertyName("refresh_token")]
        public string RefreshToken { get; set; }

        [JsonPropertyName("scope")]
        public string Scope { get; set; }
    }
}
