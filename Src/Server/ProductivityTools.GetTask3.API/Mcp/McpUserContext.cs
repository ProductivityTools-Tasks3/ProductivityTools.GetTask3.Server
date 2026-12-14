using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;

namespace ProductivityTools.GetTask3.API.Mcp
{
    public interface IMcpUserContext
    {
        string GetUserEmail();
        void EnsureScope(string requiredScope);
    }

    public class HttpContextMcpUserContext : IMcpUserContext
    {
        private const string EmailClaimType = "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress";

        private readonly IHttpContextAccessor _httpContextAccessor;
        private readonly IConfiguration _configuration;

        public HttpContextMcpUserContext(IHttpContextAccessor httpContextAccessor, IConfiguration configuration)
        {
            _httpContextAccessor = httpContextAccessor;
            _configuration = configuration;
        }

        public string GetUserEmail()
        {
            var user = _httpContextAccessor.HttpContext?.User;
            if (user?.Identity?.IsAuthenticated == true)
            {
                var email = user.Claims.FirstOrDefault(c =>
                    c.Type == EmailClaimType ||
                    c.Type == ClaimTypes.Email ||
                    c.Type == "email")?.Value;

                if (!string.IsNullOrWhiteSpace(email))
                {
                    return email;
                }
            }

            bool allowAnonymous = _configuration.GetValue<bool>("Mcp:AllowAnonymous", false);
            if (allowAnonymous)
            {
                var defaultEmail = _configuration["Mcp:DefaultUserEmail"];
                if (!string.IsNullOrWhiteSpace(defaultEmail))
                {
                    return defaultEmail;
                }
            }

            throw new UnauthorizedAccessException("Authenticated user email is required to call GetTask3 MCP tools.");
        }

        public void EnsureScope(string requiredScope)
        {
            if (string.IsNullOrWhiteSpace(requiredScope))
            {
                return;
            }

            var user = _httpContextAccessor.HttpContext?.User;
            if (user?.Identity?.IsAuthenticated == true)
            {
                var scopes = new HashSet<string>(StringComparer.Ordinal);
                foreach (var claim in user.Claims.Where(c => c.Type == "scope" || c.Type == "scp"))
                {
                    foreach (var token in claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    {
                        scopes.Add(token);
                    }
                }

                if (scopes.Contains(requiredScope))
                {
                    return;
                }

                throw new UnauthorizedAccessException($"Missing required OAuth scope '{requiredScope}'.");
            }

            if (_configuration.GetValue<bool>("Mcp:AllowAnonymous", false))
            {
                return;
            }

            throw new UnauthorizedAccessException($"Authentication with scope '{requiredScope}' is required.");
        }
    }
}
