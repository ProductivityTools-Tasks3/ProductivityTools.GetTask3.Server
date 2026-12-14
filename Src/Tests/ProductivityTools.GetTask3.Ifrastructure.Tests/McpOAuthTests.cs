using AutoMapper;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModelContextProtocol.Protocol;
using ProductivityTools.DateTimeTools;
using ProductivityTools.GetTask3.API.Controllers;
using ProductivityTools.GetTask3.API.Mcp;
using ProductivityTools.GetTask3.API.OAuth;
using ProductivityTools.GetTask3.App.Commands;
using ProductivityTools.GetTask3.App.Queries;
using ProductivityTools.GetTask3.CoreObjects;
using ProductivityTools.GetTask3.Infrastructure;
using ProductivityTools.GetTask3.Infrastructure.Objects;
using ProductivityTools.GetTask3.Infrastructure.Repositories;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ProductivityTools.GetTask3.Ifrastructure.Tests
{
    [TestClass]
    public class McpOAuthTests
    {
        private const string RegisteredUser = "pwujczyk@gmail.com";
        private const string UnregisteredUser = "intruder@example.com";

        private static IMapper CreateMapper()
        {
            var config = new MapperConfiguration(cfg =>
            {
                cfg.AddProfile(new TomatoProfie());
                cfg.AddProfile(new ElementProfile());
                cfg.AddProfile(new App.Queries.AutoMapper.ElementProfile());
            });
            return config.CreateMapper();
        }

        [TestMethod]
        public async Task FullOAuth21Flow_SecuresMcpEndpoint_EnforcesPkceScopesAndRefreshRotation()
        {
            var store = new InMemoryOAuthStore();
            var dbOptions = new DbContextOptionsBuilder<TaskContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options;
            using var taskContext = new TaskContext(dbOptions);
            var mapper = CreateMapper();
            var dateTime = new DateTimePT();
            var repository = new TaskRepository(taskContext, mapper, dateTime);
            var unitOfWork = new TaskUnitOfWork(taskContext, repository, null, null);
            var queries = new TaskQueries(repository, null, mapper, dateTime);
            var commands = new TaskCommands(unitOfWork, dateTime, mapper);

            // Seed root -> RegisteredUser -> Main -> iPawelPC (inbox)
            var root = Persist(taskContext, mapper, "root", ElementType.TaskBag, null);
            var user = Persist(taskContext, mapper, RegisteredUser, ElementType.User, root.ElementId);
            var mainBag = Persist(taskContext, mapper, "Main", ElementType.TaskBag, user.ElementId);
            var inbox = Persist(taskContext, mapper, "iPawelPC", ElementType.TaskBag, mainBag.ElementId, inboxName: "iPawelPC");

            WebApplication app = null;

            try
            {
                var builder = WebApplication.CreateBuilder();
                builder.WebHost.UseUrls("http://127.0.0.1:0");

                var config = new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string>
                    {
                        ["GetTask3:WebBaseUrl"] = "https://pt-tasks.web.app",
                        ["Mcp:AllowAnonymous"] = "false",
                        ["OAuth:Issuer"] = "https://tasks-api.productivitytools.top",
                        ["OAuth:Resource"] = "https://tasks-api.productivitytools.top/mcp",
                        ["OAuth:SigningKey"] = "unit-test-super-secret-signing-key-32bytes!!"
                    })
                    .Build();

                builder.Services.AddSingleton<IConfiguration>(config);
                builder.Services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();
                builder.Services.AddSingleton<IOAuthStore>(store);
                builder.Services.AddSingleton<IOAuthSigningKeyProvider, OAuthSigningKeyProvider>();
                builder.Services.AddHttpClient(McpClientResolver.HttpClientName);
                builder.Services.AddScoped<IMcpClientResolver, McpClientResolver>();
                builder.Services.AddScoped<McpOAuthService>();
                builder.Services.AddSingleton<ITaskRepository>(repository);
                builder.Services.AddSingleton<ITaskQueries>(queries);
                builder.Services.AddSingleton<IGTaskCommands>(commands);
                builder.Services.AddScoped<IMcpUserContext, HttpContextMcpUserContext>();

                builder.Services.AddControllers()
                    .AddApplicationPart(typeof(OAuthController).Assembly);

                builder.Services.AddCors(o =>
                {
                    o.AddPolicy("McpPublicCors", p => p.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader().WithExposedHeaders("WWW-Authenticate", "Mcp-Session-Id"));
                });

                // Fake Firebase JWT scheme for /oauth/approve + real McpOAuth JWT scheme for /mcp
                builder.Services
                    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                    .AddScheme<AuthenticationSchemeOptions, FakeFirebaseAuthHandler>(JwtBearerDefaults.AuthenticationScheme, _ => { })
                    .AddJwtBearer(OAuthConstants.McpAuthenticationScheme, _ => { });

                builder.Services.AddOptions<JwtBearerOptions>(OAuthConstants.McpAuthenticationScheme)
                    .Configure<IOAuthSigningKeyProvider>((options, keyProvider) =>
                    {
                        options.MapInboundClaims = false;
                        options.TokenValidationParameters = new TokenValidationParameters
                        {
                            ValidateIssuer = true,
                            ValidIssuer = "https://tasks-api.productivitytools.top",
                            ValidateAudience = true,
                            ValidAudiences = new[]
                            {
                                "https://tasks-api.productivitytools.top/mcp",
                                "https://tasks-api.productivitytools.top"
                            },
                            ValidateIssuerSigningKey = true,
                            IssuerSigningKeyResolver = (t, st, kid, p) => keyProvider.GetValidationKeys(),
                            ValidateLifetime = true,
                            ClockSkew = TimeSpan.FromSeconds(5)
                        };
                        options.Events = new JwtBearerEvents
                        {
                            OnChallenge = ctx =>
                            {
                                ctx.HandleResponse();
                                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                                ctx.Response.Headers["WWW-Authenticate"] =
                                    "Bearer resource_metadata=\"https://tasks-api.productivitytools.top/.well-known/oauth-protected-resource\", scope=\"mcp:read mcp:write\"";
                                return Task.CompletedTask;
                            }
                        };
                    });

                builder.Services.AddAuthorization(options =>
                {
                    options.AddPolicy(OAuthConstants.McpAuthorizationPolicy, policy =>
                    {
                        policy.AddAuthenticationSchemes(OAuthConstants.McpAuthenticationScheme);
                        policy.RequireAuthenticatedUser();
                    });
                });

                builder.Services
                    .AddMcpServer(o => o.ServerInfo = new Implementation { Name = "GetTask3", Version = "1.0.0" })
                    .WithHttpTransport(o => o.Stateless = true)
                    .WithToolsFromAssembly(typeof(GetTaskMcpTools).Assembly);

                app = builder.Build();
                app.UseRouting();
                app.UseCors("McpPublicCors");
                app.UseAuthentication();
                app.UseAuthorization();
                app.MapControllers();
                app.MapMcp("/mcp")
                    .RequireCors("McpPublicCors")
                    .RequireAuthorization(OAuthConstants.McpAuthorizationPolicy);

                await app.StartAsync();

                var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>().Addresses.First();
                using var handler = new HttpClientHandler { AllowAutoRedirect = false };
                using var client = new HttpClient(handler) { BaseAddress = new Uri(address) };

                // 1. Unauthenticated /mcp MUST return 401 + RFC 9728 WWW-Authenticate
                var unauthResp = await PostMcpRawAsync(client, null, new { jsonrpc = "2.0", id = 1, method = "tools/list", @params = new { } });
                Assert.AreEqual(HttpStatusCode.Unauthorized, unauthResp.StatusCode);
                var wwwAuth = unauthResp.Headers.WwwAuthenticate.ToString();
                Assert.IsTrue(wwwAuth.Contains("resource_metadata=\"https://tasks-api.productivitytools.top/.well-known/oauth-protected-resource\""), wwwAuth);

                // 2. Discovery metadata endpoints (RFC 9728 & RFC 8414)
                var prmJson = await client.GetStringAsync("/.well-known/oauth-protected-resource");
                using (var doc = JsonDocument.Parse(prmJson))
                {
                    Assert.AreEqual("https://tasks-api.productivitytools.top/mcp", doc.RootElement.GetProperty("resource").GetString());
                    Assert.AreEqual("https://tasks-api.productivitytools.top", doc.RootElement.GetProperty("authorization_servers")[0].GetString());
                }

                var prmMcpJson = await client.GetStringAsync("/.well-known/oauth-protected-resource/mcp");
                Assert.IsTrue(prmMcpJson.Contains("https://tasks-api.productivitytools.top/mcp"));

                var asmJson = await client.GetStringAsync("/.well-known/oauth-authorization-server");
                using (var doc = JsonDocument.Parse(asmJson))
                {
                    Assert.AreEqual("https://tasks-api.productivitytools.top/oauth/authorize", doc.RootElement.GetProperty("authorization_endpoint").GetString());
                    Assert.AreEqual("https://tasks-api.productivitytools.top/oauth/token", doc.RootElement.GetProperty("token_endpoint").GetString());
                    Assert.AreEqual("https://tasks-api.productivitytools.top/oauth/register", doc.RootElement.GetProperty("registration_endpoint").GetString());
                    Assert.AreEqual("https://tasks-api.productivitytools.top/oauth/revoke", doc.RootElement.GetProperty("revocation_endpoint").GetString());
                    Assert.IsTrue(doc.RootElement.GetProperty("client_id_metadata_document_supported").GetBoolean());
                }

                // 3. DCR rejects unsafe non-HTTPS non-loopback redirect URI
                var badRegResp = await client.PostAsync("/oauth/register",
                    new StringContent(JsonSerializer.Serialize(new { client_name = "Evil", redirect_uris = new[] { "http://evil.example.com/cb" } }), Encoding.UTF8, "application/json"));
                Assert.AreEqual(HttpStatusCode.BadRequest, badRegResp.StatusCode);

                // 4. DCR succeeds for HTTPS + loopback redirect URIs
                var regResp = await client.PostAsync("/oauth/register",
                    new StringContent(JsonSerializer.Serialize(new
                    {
                        client_name = "Jetski GetTask3 Test",
                        redirect_uris = new[]
                        {
                            "https://antigravity.google/oauth-callback",
                            "https://claude.ai/api/mcp/auth_callback",
                            "http://127.0.0.1/callback"
                        }
                    }), Encoding.UTF8, "application/json"));
                Assert.AreEqual(HttpStatusCode.Created, regResp.StatusCode);
                string clientId;
                using (var regDoc = JsonDocument.Parse(await regResp.Content.ReadAsStringAsync()))
                {
                    clientId = regDoc.RootElement.GetProperty("client_id").GetString();
                    Assert.IsTrue(clientId.StartsWith("gt3_client_"));
                }

                // 5. GET /oauth/authorize redirects to GetTask3.Web /oauth/consent
                var codeVerifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk-extra-entropy-12345";
                var codeChallenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));
                var redirectUri = "https://antigravity.google/oauth-callback";

                var authResp = await client.GetAsync(
                    $"/oauth/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(redirectUri)}&scope=mcp:read%20mcp:write&state=st-99&code_challenge={Uri.EscapeDataString(codeChallenge)}&code_challenge_method=S256&resource={Uri.EscapeDataString("https://tasks-api.productivitytools.top/mcp")}");
                Assert.AreEqual(HttpStatusCode.Redirect, authResp.StatusCode);
                var consentLocation = authResp.Headers.Location.OriginalString;
                Assert.IsTrue(consentLocation.StartsWith("https://pt-tasks.web.app/oauth/consent?"), consentLocation);
                Assert.IsTrue(consentLocation.Contains("client_name=Jetski%20GetTask3%20Test"), consentLocation);

                // 5b. Unregistered Firebase user gets 403 Forbidden on POST /oauth/approve
                using var unregApproveReq = CreateApproveRequest(clientId, redirectUri, codeChallenge, "st-unreg", UnregisteredUser);
                var unregApproveResp = await client.SendAsync(unregApproveReq);
                Assert.AreEqual(HttpStatusCode.Forbidden, unregApproveResp.StatusCode);

                // 6. POST /oauth/approve with registered Firebase user
                using var approveReq = CreateApproveRequest(clientId, redirectUri, codeChallenge, "st-99", RegisteredUser);
                var approveResp = await client.SendAsync(approveReq);
                Assert.AreEqual(HttpStatusCode.OK, approveResp.StatusCode);

                string authCode;
                using (var doc = JsonDocument.Parse(await approveResp.Content.ReadAsStringAsync()))
                {
                    var cbUrl = new Uri(doc.RootElement.GetProperty("redirectUrl").GetString());
                    Assert.AreEqual("antigravity.google", cbUrl.Host);
                    var qs = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(cbUrl.Query);
                    Assert.AreEqual("st-99", qs["state"].ToString());
                    authCode = qs["code"].ToString();
                    Assert.IsTrue(authCode.StartsWith("gt3_code_"));
                }

                // 7. Wrong PKCE verifier fails AND consumes single-use code
                var badVerifierResp = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code",
                    ["code"] = authCode,
                    ["redirect_uri"] = redirectUri,
                    ["client_id"] = clientId,
                    ["code_verifier"] = "wrong-verifier-with-enough-length-000000000000000000000"
                }));
                Assert.AreEqual(HttpStatusCode.BadRequest, badVerifierResp.StatusCode);

                // Issue fresh code for valid exchange
                using var approveReq2 = CreateApproveRequest(clientId, redirectUri, codeChallenge, "st-100", RegisteredUser);
                var approveResp2 = await client.SendAsync(approveReq2);
                string authCode2;
                using (var doc = JsonDocument.Parse(await approveResp2.Content.ReadAsStringAsync()))
                {
                    var cbUrl = new Uri(doc.RootElement.GetProperty("redirectUrl").GetString());
                    authCode2 = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(cbUrl.Query)["code"].ToString();
                }

                // 8. Valid PKCE exchange returns access_token + refresh_token
                var tokenResp = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code",
                    ["code"] = authCode2,
                    ["redirect_uri"] = redirectUri,
                    ["client_id"] = clientId,
                    ["code_verifier"] = codeVerifier
                }));
                Assert.AreEqual(HttpStatusCode.OK, tokenResp.StatusCode);
                Assert.AreEqual("no-store", tokenResp.Headers.CacheControl.ToString());

                string accessToken;
                string refreshToken;
                using (var doc = JsonDocument.Parse(await tokenResp.Content.ReadAsStringAsync()))
                {
                    accessToken = doc.RootElement.GetProperty("access_token").GetString();
                    refreshToken = doc.RootElement.GetProperty("refresh_token").GetString();
                    Assert.IsTrue(refreshToken.StartsWith("gt3_rt_"));
                    Assert.AreEqual("Bearer", doc.RootElement.GetProperty("token_type").GetString());
                    Assert.AreEqual("mcp:read mcp:write", doc.RootElement.GetProperty("scope").GetString());
                }

                // Code replay MUST fail
                var replayResp = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code",
                    ["code"] = authCode2,
                    ["redirect_uri"] = redirectUri,
                    ["client_id"] = clientId,
                    ["code_verifier"] = codeVerifier
                }));
                Assert.AreEqual(HttpStatusCode.BadRequest, replayResp.StatusCode);

                // 9. Authorized /mcp call succeeds for write AND read
                var createResp = await PostMcpRawAsync(client, accessToken, new
                {
                    jsonrpc = "2.0",
                    id = 10,
                    method = "tools/call",
                    @params = new
                    {
                        name = "gettask_create_task",
                        arguments = new
                        {
                            inboxElementId = inbox.ElementId,
                            name = "Autoryzowane zadanie",
                            markdown = "Działa OAuth 2.1!"
                        }
                    }
                });
                Assert.AreEqual(HttpStatusCode.OK, createResp.StatusCode);
                var createBody = await createResp.Content.ReadAsStringAsync();
                Assert.IsTrue(createBody.Contains("Autoryzowane zadanie"), createBody);

                // 10. Refresh token rotation: narrow to read-only (mcp:read)
                var refreshResp = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = refreshToken,
                    ["client_id"] = clientId,
                    ["scope"] = "mcp:read"
                }));
                Assert.AreEqual(HttpStatusCode.OK, refreshResp.StatusCode);
                string readOnlyAccessToken;
                string rotatedRefreshToken;
                using (var doc = JsonDocument.Parse(await refreshResp.Content.ReadAsStringAsync()))
                {
                    readOnlyAccessToken = doc.RootElement.GetProperty("access_token").GetString();
                    rotatedRefreshToken = doc.RootElement.GetProperty("refresh_token").GetString();
                    Assert.AreEqual("mcp:read", doc.RootElement.GetProperty("scope").GetString());
                }

                // Old refresh token MUST be rejected after rotation
                var reusedRefreshResp = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = refreshToken,
                    ["client_id"] = clientId
                }));
                Assert.AreEqual(HttpStatusCode.BadRequest, reusedRefreshResp.StatusCode);

                // Attempting to widen scope from mcp:read back to mcp:write MUST fail with invalid_scope
                var widenResp = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = rotatedRefreshToken,
                    ["client_id"] = clientId,
                    ["scope"] = "mcp:write"
                }));
                Assert.AreEqual(HttpStatusCode.BadRequest, widenResp.StatusCode);
                Assert.IsTrue((await widenResp.Content.ReadAsStringAsync()).Contains("invalid_scope"));

                // Read-only token allows gettask_get_tree, blocks gettask_create_task
                var roTreeResp = await PostMcpRawAsync(client, readOnlyAccessToken, new
                {
                    jsonrpc = "2.0",
                    id = 11,
                    method = "tools/call",
                    @params = new { name = "gettask_get_tree", arguments = new { } }
                });
                Assert.AreEqual(HttpStatusCode.OK, roTreeResp.StatusCode);
                Assert.IsTrue((await roTreeResp.Content.ReadAsStringAsync()).Contains("iPawelPC"));

                var roWriteResp = await PostMcpRawAsync(client, readOnlyAccessToken, new
                {
                    jsonrpc = "2.0",
                    id = 12,
                    method = "tools/call",
                    @params = new
                    {
                        name = "gettask_create_task",
                        arguments = new { inboxElementId = inbox.ElementId, name = "Blocked" }
                    }
                });
                var roWriteBody = await roWriteResp.Content.ReadAsStringAsync();
                Assert.IsTrue(roWriteBody.Contains("\"isError\":true") || roWriteBody.Contains("mcp:write"), roWriteBody);

                // 11. Revoke rotated refresh token -> subsequent refresh fails
                var revokeResp = await client.PostAsync("/oauth/revoke", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["token"] = rotatedRefreshToken
                }));
                Assert.AreEqual(HttpStatusCode.OK, revokeResp.StatusCode);

                var afterRevokeResp = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = rotatedRefreshToken,
                    ["client_id"] = clientId
                }));
                Assert.AreEqual(HttpStatusCode.BadRequest, afterRevokeResp.StatusCode);
            }
            finally
            {
                if (app != null)
                {
                    await app.StopAsync();
                    await app.DisposeAsync();
                }
            }
        }

        [TestMethod]
        public async Task McpClientResolver_BlocksSsrfPrivateCimdHosts_AndAllowsLoopbackEphemeralPorts()
        {
            var store = new InMemoryOAuthStore();
            var services = new ServiceCollection();
            services.AddHttpClient(McpClientResolver.HttpClientName);
            using var sp = services.BuildServiceProvider();
            var resolver = new McpClientResolver(store, sp.GetRequiredService<IHttpClientFactory>());

            // SSRF guards on CIMD URLs
            var blockedUrls = new[]
            {
                "https://localhost/oauth/client.json",
                "https://127.0.0.1/oauth/client.json",
                "https://10.0.0.1/oauth/client.json",
                "https://169.254.169.254/latest/meta-data",
                "https://192.168.1.5/client.json",
                "https://172.16.0.1/client.json"
            };

            foreach (var url in blockedUrls)
            {
                var ex = await Assert.ThrowsExceptionAsync<OAuthException>(() => resolver.ResolveClientAsync(url));
                Assert.AreEqual("invalid_client", ex.Error, $"Expected SSRF rejection for {url}");
            }

            // RFC 8252 §7.3 loopback ephemeral port matching
            var loopbackClient = new ResolvedOAuthClient
            {
                ClientId = "gt3_client_loopback",
                ClientName = "CLI",
                RedirectUris = new List<string> { "http://127.0.0.1/callback" }
            };
            Assert.IsTrue(resolver.IsRedirectUriAllowed(loopbackClient, "http://127.0.0.1:54321/callback"));
            Assert.IsFalse(resolver.IsRedirectUriAllowed(loopbackClient, "http://127.0.0.1:54321/other"));
            Assert.IsFalse(resolver.IsRedirectUriAllowed(loopbackClient, "http://evil.example.com/callback"));
            Assert.IsFalse(resolver.IsSafeRedirectUriFormat("https://example.com/cb#fragment"));
            Assert.IsFalse(resolver.IsSafeRedirectUriFormat("javascript:alert(1)"));
        }

        [TestMethod]
        public async Task OAuthSigningKeyProvider_AndEfOAuthStore_PersistAndReloadAutoGeneratedKey()
        {
            var dbName = Guid.NewGuid().ToString();
            var dbOptions = new DbContextOptionsBuilder<TaskContext>()
                .UseInMemoryDatabase(dbName)
                .Options;

            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string>())
                .Build();

            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(config);
            services.AddScoped(_ => new TaskContext(dbOptions));
            services.AddScoped<IOAuthStore, EfOAuthStore>();
            using var sp = services.BuildServiceProvider();

            var provider1 = new OAuthSigningKeyProvider(config, sp.GetRequiredService<IServiceScopeFactory>());
            var key1 = provider1.GetActiveSigningKey();
            Assert.IsNotNull(key1);
            Assert.IsTrue(key1.KeyId.StartsWith("gt3-"));

            // Reload from persisted store via fresh provider instance
            var provider2 = new OAuthSigningKeyProvider(config, sp.GetRequiredService<IServiceScopeFactory>());
            var key2 = provider2.GetActiveSigningKey();
            Assert.AreEqual(key1.KeyId, key2.KeyId);
            CollectionAssert.AreEqual(key1.Key, key2.Key);

            // Verify EfOAuthStore code consumption + refresh token revocation
            using var scope = sp.CreateScope();
            var efStore = scope.ServiceProvider.GetRequiredService<IOAuthStore>();
            var now = DateTime.UtcNow;
            await efStore.SaveAuthorizationCodeAsync(new OAuthAuthorizationCode
            {
                CodeHash = "hash-1",
                ClientId = "c1",
                UserEmail = RegisteredUser,
                RedirectUri = "https://example.com/cb",
                Scope = OAuthConstants.DefaultScope,
                CodeChallenge = "ch",
                CodeChallengeMethod = "S256",
                CreatedAt = now,
                ExpiresAt = now.AddMinutes(5)
            });

            var firstConsume = await efStore.ConsumeAuthorizationCodeAsync("hash-1", now);
            Assert.IsNotNull(firstConsume);
            var secondConsume = await efStore.ConsumeAuthorizationCodeAsync("hash-1", now);
            Assert.IsNull(secondConsume);

            await efStore.SaveRefreshTokenAsync(new OAuthRefreshToken
            {
                TokenHash = "rt-1",
                ClientId = "c1",
                UserEmail = RegisteredUser,
                Scope = OAuthConstants.DefaultScope,
                CreatedAt = now,
                ExpiresAt = now.AddDays(30)
            });
            await efStore.RevokeRefreshTokenAsync("rt-1", now);
            var revoked = await efStore.GetRefreshTokenAsync("rt-1");
            Assert.IsNotNull(revoked.RevokedAt);
        }

        private static HttpRequestMessage CreateApproveRequest(
            string clientId,
            string redirectUri,
            string codeChallenge,
            string state,
            string email)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/oauth/approve")
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    client_id = clientId,
                    redirect_uri = redirectUri,
                    scope = "mcp:read mcp:write",
                    state,
                    code_challenge = codeChallenge,
                    code_challenge_method = "S256",
                    resource = "https://tasks-api.productivitytools.top/mcp"
                }), Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", $"fake-firebase:{email}");
            return req;
        }

        private static async Task<HttpResponseMessage> PostMcpRawAsync(HttpClient client, string bearerToken, object payload)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/mcp")
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            if (!string.IsNullOrWhiteSpace(bearerToken))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
            }
            return await client.SendAsync(req);
        }

        private static Infrastructure.Element Persist(
            TaskContext context,
            IMapper mapper,
            string name,
            ElementType type,
            int? parentId,
            string inboxName = null)
        {
            var domain = new Domain.Element(name, null, "Slate", type, parentId);
            if (!string.IsNullOrEmpty(inboxName))
            {
                domain.SetInboxName(inboxName);
            }
            var entity = mapper.Map<Infrastructure.Element>(domain);
            context.Element.Add(entity);
            context.SaveChanges();
            context.Entry(entity).State = EntityState.Detached;
            return entity;
        }

        private sealed class FakeFirebaseAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
        {
            public FakeFirebaseAuthHandler(
                IOptionsMonitor<AuthenticationSchemeOptions> options,
                ILoggerFactory logger,
                UrlEncoder encoder)
                : base(options, logger, encoder) { }

            protected override Task<AuthenticateResult> HandleAuthenticateAsync()
            {
                var header = Request.Headers["Authorization"].FirstOrDefault();
                if (string.IsNullOrWhiteSpace(header) || !header.StartsWith("Bearer fake-firebase:", StringComparison.Ordinal))
                {
                    return Task.FromResult(AuthenticateResult.NoResult());
                }

                var email = header.Substring("Bearer fake-firebase:".Length);
                var claims = new[]
                {
                    new Claim("http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress", email)
                };
                var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));
                return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
            }
        }

        private sealed class InMemoryOAuthStore : IOAuthStore
        {
            private readonly ConcurrentDictionary<string, OAuthSigningKey> _keys = new();
            private readonly ConcurrentDictionary<string, OAuthClient> _clients = new();
            private readonly ConcurrentDictionary<string, OAuthAuthorizationCode> _codes = new();
            private readonly ConcurrentDictionary<string, OAuthRefreshToken> _refreshTokens = new();

            public Task<List<OAuthSigningKey>> GetActiveSigningKeysAsync(CancellationToken ct = default)
                => Task.FromResult(_keys.Values.Where(k => k.IsActive).OrderByDescending(k => k.CreatedAt).ToList());

            public Task SaveSigningKeyAsync(OAuthSigningKey key, CancellationToken ct = default)
            {
                _keys[key.KeyId] = key;
                return Task.CompletedTask;
            }

            public Task<OAuthClient> GetClientAsync(string clientId, CancellationToken ct = default)
                => Task.FromResult(_clients.TryGetValue(clientId, out var c) ? c : null);

            public Task SaveClientAsync(OAuthClient client, CancellationToken ct = default)
            {
                _clients[client.ClientId] = client;
                return Task.CompletedTask;
            }

            public Task SaveAuthorizationCodeAsync(OAuthAuthorizationCode code, CancellationToken ct = default)
            {
                _codes[code.CodeHash] = code;
                return Task.CompletedTask;
            }

            public Task<OAuthAuthorizationCode> ConsumeAuthorizationCodeAsync(string codeHash, DateTime utcNow, CancellationToken ct = default)
            {
                if (!_codes.TryGetValue(codeHash, out var code))
                {
                    return Task.FromResult<OAuthAuthorizationCode>(null);
                }
                lock (code)
                {
                    if (code.UsedAt != null || code.ExpiresAt <= utcNow)
                    {
                        return Task.FromResult<OAuthAuthorizationCode>(null);
                    }
                    code.UsedAt = utcNow;
                    return Task.FromResult(code);
                }
            }

            public Task SaveRefreshTokenAsync(OAuthRefreshToken token, CancellationToken ct = default)
            {
                _refreshTokens[token.TokenHash] = token;
                return Task.CompletedTask;
            }

            public Task<OAuthRefreshToken> GetRefreshTokenAsync(string tokenHash, CancellationToken ct = default)
                => Task.FromResult(_refreshTokens.TryGetValue(tokenHash, out var t) ? t : null);

            public Task RevokeRefreshTokenAsync(string tokenHash, DateTime utcNow, CancellationToken ct = default)
            {
                if (_refreshTokens.TryGetValue(tokenHash, out var t) && t.RevokedAt == null)
                {
                    t.RevokedAt = utcNow;
                }
                return Task.CompletedTask;
            }
        }
    }
}
