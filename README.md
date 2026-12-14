# ProductivityTools.GetTask3.Server

 ```
 application with phsyical root failed to load corecrl exception message: Managed server didnt initalize after 120000ms restart
```

```
Otwórz IIS Manager na serwerze.
Przejdź do Application Pools i wybierz pulę aplikacji, z której korzysta serwis.
Kliknij w Advanced Settings (Ustawienia zaawansowane):
Zmień Idle Time-out (minutes) z domyślnych 20 na 0.
Zmień Start Mode (w sekcji Process Model) na AlwaysRunning.
Przejdź na wykaz witryn, kliknij na swoją aplikację prawym przyciskiem myszy -> Manage Website -> Advanced Settings:
Opcję Preload Enabled ustaw na True.
```

## MCP Server (Streamable HTTP + OAuth 2.1)

GetTask3 exposes a stateless Streamable HTTP MCP server at `/mcp` (`https://tasks-api.productivitytools.top/mcp`) secured by OAuth 2.1 + PKCE (`S256`), RFC 9728 Protected Resource Metadata, RFC 8414 Authorization Server Metadata, Dynamic Client Registration (RFC 7591), and Client ID Metadata Documents (CIMD).

### Endpoints
- `POST /mcp` — Streamable HTTP MCP endpoint (`McpOAuth` Bearer JWT, scopes `mcp:read` / `mcp:write`)
- `GET /.well-known/oauth-protected-resource` and `/.well-known/oauth-protected-resource/mcp`
- `GET /.well-known/oauth-authorization-server` and `/.well-known/openid-configuration`
- `POST /oauth/register` — Dynamic Client Registration (DCR)
- `GET /oauth/authorize` — Validates PKCE + client and redirects to `{GetTask3:WebBaseUrl}/oauth/consent`
- `POST /oauth/approve` — Exchanges Firebase ID token + user consent for a single-use authorization code
- `POST /oauth/token` — `authorization_code` (PKCE `S256`) and rotating `refresh_token` grants
- `POST /oauth/revoke` — Revokes refresh tokens

### Configuration (`appsettings.json`)
- `GetTask3:WebBaseUrl` — Frontend base URL for task deep-links and `/oauth/consent` (default: `https://pt-tasks.web.app`)
- `OAuth:Issuer` — Canonical OAuth issuer origin (default: `https://tasks-api.productivitytools.top`)
- `OAuth:Resource` — Canonical MCP resource indicator (default: `https://tasks-api.productivitytools.top/mcp`)
- `OAuth:ConsentBaseUrl` — Optional override for consent UI origin (defaults to `GetTask3:WebBaseUrl`)
- `OAuth:SigningKey` — Optional HMAC-SHA256 signing secret (if omitted, a 256-bit key is auto-generated and persisted in `[gt].[OAuthSigningKey]` on first startup — no secrets need to be stored in git)
- `Mcp:AllowAnonymous` — Must stay `false` in production (`true` only for local dev testing with `Mcp:DefaultUserEmail`)

### Database Migration
`ProductivityTools.GetTask3.Server.DbUp` automatically runs `Scripts/015.McpOAuth.sql` during deployment to create `[gt].[OAuthSigningKey]`, `[gt].[OAuthClient]`, `[gt].[OAuthAuthorizationCode]`, and `[gt].[OAuthRefreshToken]`.

