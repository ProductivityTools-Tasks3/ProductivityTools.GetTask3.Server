using System;

namespace ProductivityTools.GetTask3.Infrastructure.Objects
{
    public class OAuthSigningKey
    {
        public string KeyId { get; set; }
        public string SecretBase64 { get; set; }
        public bool IsActive { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public class OAuthClient
    {
        public string ClientId { get; set; }
        public string ClientName { get; set; }
        public string RedirectUrisJson { get; set; }
        public string GrantTypes { get; set; }
        public string ResponseTypes { get; set; }
        public string TokenEndpointAuthMethod { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public class OAuthAuthorizationCode
    {
        public string CodeHash { get; set; }
        public string ClientId { get; set; }
        public string UserEmail { get; set; }
        public string RedirectUri { get; set; }
        public string Scope { get; set; }
        public string Resource { get; set; }
        public string CodeChallenge { get; set; }
        public string CodeChallengeMethod { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime ExpiresAt { get; set; }
        public DateTime? UsedAt { get; set; }
    }

    public class OAuthRefreshToken
    {
        public string TokenHash { get; set; }
        public string ClientId { get; set; }
        public string UserEmail { get; set; }
        public string Scope { get; set; }
        public string Resource { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime ExpiresAt { get; set; }
        public DateTime? RevokedAt { get; set; }
    }
}
