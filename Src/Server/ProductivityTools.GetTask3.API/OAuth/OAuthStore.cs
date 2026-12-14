using Microsoft.EntityFrameworkCore;
using ProductivityTools.GetTask3.Infrastructure;
using ProductivityTools.GetTask3.Infrastructure.Objects;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ProductivityTools.GetTask3.API.OAuth
{
    public interface IOAuthStore
    {
        Task<List<OAuthSigningKey>> GetActiveSigningKeysAsync(CancellationToken cancellationToken = default);
        Task SaveSigningKeyAsync(OAuthSigningKey key, CancellationToken cancellationToken = default);

        Task<OAuthClient> GetClientAsync(string clientId, CancellationToken cancellationToken = default);
        Task SaveClientAsync(OAuthClient client, CancellationToken cancellationToken = default);

        Task SaveAuthorizationCodeAsync(OAuthAuthorizationCode code, CancellationToken cancellationToken = default);
        Task<OAuthAuthorizationCode> ConsumeAuthorizationCodeAsync(string codeHash, DateTime utcNow, CancellationToken cancellationToken = default);

        Task SaveRefreshTokenAsync(OAuthRefreshToken token, CancellationToken cancellationToken = default);
        Task<OAuthRefreshToken> GetRefreshTokenAsync(string tokenHash, CancellationToken cancellationToken = default);
        Task RevokeRefreshTokenAsync(string tokenHash, DateTime utcNow, CancellationToken cancellationToken = default);
    }

    public sealed class EfOAuthStore : IOAuthStore
    {
        private readonly TaskContext _context;

        public EfOAuthStore(TaskContext context)
        {
            _context = context;
        }

        public async Task<List<OAuthSigningKey>> GetActiveSigningKeysAsync(CancellationToken cancellationToken = default)
        {
            return await _context.OAuthSigningKeys
                .AsNoTracking()
                .Where(k => k.IsActive)
                .OrderByDescending(k => k.CreatedAt)
                .ToListAsync(cancellationToken);
        }

        public async Task SaveSigningKeyAsync(OAuthSigningKey key, CancellationToken cancellationToken = default)
        {
            _context.OAuthSigningKeys.Add(key);
            await _context.SaveChangesAsync(cancellationToken);
        }

        public async Task<OAuthClient> GetClientAsync(string clientId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(clientId))
            {
                return null;
            }
            return await _context.OAuthClients
                .AsNoTracking()
                .SingleOrDefaultAsync(c => c.ClientId == clientId, cancellationToken);
        }

        public async Task SaveClientAsync(OAuthClient client, CancellationToken cancellationToken = default)
        {
            _context.OAuthClients.Add(client);
            await _context.SaveChangesAsync(cancellationToken);
        }

        public async Task SaveAuthorizationCodeAsync(OAuthAuthorizationCode code, CancellationToken cancellationToken = default)
        {
            _context.OAuthAuthorizationCodes.Add(code);
            await _context.SaveChangesAsync(cancellationToken);
        }

        public async Task<OAuthAuthorizationCode> ConsumeAuthorizationCodeAsync(string codeHash, DateTime utcNow, CancellationToken cancellationToken = default)
        {
            var entity = await _context.OAuthAuthorizationCodes
                .SingleOrDefaultAsync(c => c.CodeHash == codeHash, cancellationToken);
            if (entity == null || entity.UsedAt != null || entity.ExpiresAt <= utcNow)
            {
                return null;
            }

            if (_context.Database.IsRelational())
            {
                // Atomically mark as used to prevent concurrent code replay
                var affected = await _context.OAuthAuthorizationCodes
                    .Where(c => c.CodeHash == codeHash && c.UsedAt == null && c.ExpiresAt > utcNow)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.UsedAt, utcNow), cancellationToken);

                if (affected != 1)
                {
                    return null;
                }

                entity.UsedAt = utcNow;
                return entity;
            }

            entity.UsedAt = utcNow;
            await _context.SaveChangesAsync(cancellationToken);
            return entity;
        }

        public async Task SaveRefreshTokenAsync(OAuthRefreshToken token, CancellationToken cancellationToken = default)
        {
            _context.OAuthRefreshTokens.Add(token);
            await _context.SaveChangesAsync(cancellationToken);
        }

        public async Task<OAuthRefreshToken> GetRefreshTokenAsync(string tokenHash, CancellationToken cancellationToken = default)
        {
            return await _context.OAuthRefreshTokens
                .AsNoTracking()
                .SingleOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);
        }

        public async Task RevokeRefreshTokenAsync(string tokenHash, DateTime utcNow, CancellationToken cancellationToken = default)
        {
            if (_context.Database.IsRelational())
            {
                await _context.OAuthRefreshTokens
                    .Where(t => t.TokenHash == tokenHash && t.RevokedAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, utcNow), cancellationToken);
                return;
            }

            var entity = await _context.OAuthRefreshTokens
                .SingleOrDefaultAsync(t => t.TokenHash == tokenHash && t.RevokedAt == null, cancellationToken);
            if (entity != null)
            {
                entity.RevokedAt = utcNow;
                await _context.SaveChangesAsync(cancellationToken);
            }
        }
    }
}
