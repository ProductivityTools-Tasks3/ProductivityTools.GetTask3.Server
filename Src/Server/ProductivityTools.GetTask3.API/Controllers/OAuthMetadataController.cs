using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Mvc;
using ProductivityTools.GetTask3.API.OAuth;

namespace ProductivityTools.GetTask3.API.Controllers
{
    [ApiController]
    [AllowAnonymous]
    [EnableCors("McpPublicCors")]
    public sealed class OAuthMetadataController : ControllerBase
    {
        private readonly McpOAuthService _oauthService;

        public OAuthMetadataController(McpOAuthService oauthService)
        {
            _oauthService = oauthService;
        }

        [HttpGet("/.well-known/oauth-protected-resource")]
        [HttpGet("/.well-known/oauth-protected-resource/mcp")]
        public IActionResult GetProtectedResourceMetadata()
        {
            var origin = GetRequestOrigin();
            var issuer = _oauthService.GetIssuer(origin);
            var resource = _oauthService.GetResource(origin);

            return Ok(new
            {
                resource,
                authorization_servers = new[] { issuer },
                scopes_supported = OAuthConstants.SupportedScopes,
                bearer_methods_supported = new[] { "header" }
            });
        }

        [HttpGet("/.well-known/oauth-authorization-server")]
        [HttpGet("/.well-known/openid-configuration")]
        public IActionResult GetAuthorizationServerMetadata()
        {
            var origin = GetRequestOrigin();
            var issuer = _oauthService.GetIssuer(origin);

            return Ok(new
            {
                issuer,
                authorization_endpoint = $"{issuer}/oauth/authorize",
                token_endpoint = $"{issuer}/oauth/token",
                registration_endpoint = $"{issuer}/oauth/register",
                revocation_endpoint = $"{issuer}/oauth/revoke",
                response_types_supported = new[] { "code" },
                grant_types_supported = new[] { "authorization_code", "refresh_token" },
                token_endpoint_auth_methods_supported = new[] { "none", "client_secret_post" },
                code_challenge_methods_supported = new[] { "S256" },
                scopes_supported = OAuthConstants.SupportedScopes,
                client_id_metadata_document_supported = true
            });
        }

        private string GetRequestOrigin()
        {
            return $"{Request.Scheme}://{Request.Host}";
        }
    }
}
