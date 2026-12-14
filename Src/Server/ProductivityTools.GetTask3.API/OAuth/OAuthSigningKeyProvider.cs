using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using ProductivityTools.GetTask3.Infrastructure.Objects;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ProductivityTools.GetTask3.API.OAuth
{
    public interface IOAuthSigningKeyProvider
    {
        SymmetricSecurityKey GetActiveSigningKey();
        IReadOnlyList<SecurityKey> GetValidationKeys();
    }

    /// <summary>
    /// Provides a persistent HMAC-SHA256 signing key for MCP OAuth access tokens.
    /// Uses OAuth:SigningKey from config/env if configured; otherwise loads or
    /// auto-generates a 256-bit key in [gt].[OAuthSigningKey] so zero secrets are stored in git.
    /// </summary>
    public sealed class OAuthSigningKeyProvider : IOAuthSigningKeyProvider
    {
        private readonly IConfiguration _configuration;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly object _sync = new object();
        private SymmetricSecurityKey _activeKey;
        private IReadOnlyList<SecurityKey> _validationKeys;

        public OAuthSigningKeyProvider(IConfiguration configuration, IServiceScopeFactory scopeFactory)
        {
            _configuration = configuration;
            _scopeFactory = scopeFactory;
        }

        public SymmetricSecurityKey GetActiveSigningKey()
        {
            EnsureLoaded();
            return _activeKey;
        }

        public IReadOnlyList<SecurityKey> GetValidationKeys()
        {
            EnsureLoaded();
            return _validationKeys;
        }

        private void EnsureLoaded()
        {
            if (_activeKey != null)
            {
                return;
            }

            lock (_sync)
            {
                if (_activeKey != null)
                {
                    return;
                }

                var configuredSecret = _configuration["OAuth:SigningKey"];
                if (!string.IsNullOrWhiteSpace(configuredSecret))
                {
                    var keyBytes = DeriveKeyBytes(configuredSecret);
                    var key = new SymmetricSecurityKey(keyBytes) { KeyId = "cfg-v1" };
                    _activeKey = key;
                    _validationKeys = new SecurityKey[] { key };
                    return;
                }

                using var scope = _scopeFactory.CreateScope();
                var store = scope.ServiceProvider.GetRequiredService<IOAuthStore>();

                var existingKeys = store.GetActiveSigningKeysAsync().GetAwaiter().GetResult();
                if (existingKeys == null || existingKeys.Count == 0)
                {
                    var randomBytes = RandomNumberGenerator.GetBytes(32);
                    var newEntity = new OAuthSigningKey
                    {
                        KeyId = $"gt3-{Guid.NewGuid():N}".Substring(0, 16),
                        SecretBase64 = Convert.ToBase64String(randomBytes),
                        IsActive = true,
                        CreatedAt = DateTime.UtcNow
                    };

                    try
                    {
                        store.SaveSigningKeyAsync(newEntity).GetAwaiter().GetResult();
                        existingKeys = new List<OAuthSigningKey> { newEntity };
                    }
                    catch
                    {
                        // Concurrent startup race — re-read the key persisted by the winning instance
                        existingKeys = store.GetActiveSigningKeysAsync().GetAwaiter().GetResult();
                    }
                }

                var loaded = existingKeys
                    .Select(k => new SymmetricSecurityKey(Convert.FromBase64String(k.SecretBase64)) { KeyId = k.KeyId })
                    .ToList();

                _activeKey = loaded[0];
                _validationKeys = loaded.Cast<SecurityKey>().ToList();
            }
        }

        private static byte[] DeriveKeyBytes(string secret)
        {
            try
            {
                var decoded = Convert.FromBase64String(secret);
                if (decoded.Length >= 32)
                {
                    return decoded;
                }
            }
            catch
            {
                // Not base64; hash UTF-8 secret into 32-byte key
            }

            return SHA256.HashData(Encoding.UTF8.GetBytes(secret));
        }
    }
}
