using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AutoMapper;
using FirebaseAdmin;
using Google.Apis.Auth.OAuth2;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Logging;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Protocol;
using ProductivityTools.GetTask3.API.Mcp;
using ProductivityTools.GetTask3.API.OAuth;
using ProductivityTools.GetTask3.App.Commands;
using ProductivityTools.GetTask3.App.Queries;
using ProductivityTools.GetTask3.Configuration;
using ProductivityTools.GetTask3.Handlers;
using ProductivityTools.GetTask3.SignalRHubs;

namespace ProductivityTools.GetTask3.API
{
    public class Startup
    {
        readonly string MyAllowSpecificOrigins = "_myAllowSpecificOrigins";

        public Startup(IConfiguration configuration)
        {
            Configuration = configuration;
        }

        public IConfiguration Configuration { get; }

        // This method gets called by the runtime. Use this method to add services to the container.
        public void ConfigureServices(IServiceCollection services)
        {
            if (FirebaseApp.DefaultInstance == null)
            {
                string masterconfpath = Environment.GetEnvironmentVariable("MasterConfigurationPath");
                if (!string.IsNullOrWhiteSpace(masterconfpath))
                {
                    FirebaseApp.Create(new AppOptions()
                    {
                        Credential = GoogleCredential.FromFile(Path.Combine(masterconfpath, "ProductivityTools.GetTask3.ServiceAccount.json")),
                    });
                }
            }

            services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();

            services.AddHttpClient(McpClientResolver.HttpClientName, client =>
            {
                client.Timeout = TimeSpan.FromSeconds(5);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("GetTask3-McpOAuth/1.0");
            });

            services.AddScoped<IOAuthStore, EfOAuthStore>();
            services.AddSingleton<IOAuthSigningKeyProvider, OAuthSigningKeyProvider>();
            services.AddScoped<IMcpClientResolver, McpClientResolver>();
            services.AddScoped<McpOAuthService>();

            services
             .AddAuthentication(options =>
             {
                 options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                 options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
             })
             .AddJwtBearer(options =>
             {
                 options.Authority = "https://securetoken.google.com/ptprojectsweb";
                 options.TokenValidationParameters = new TokenValidationParameters
                 {
                     ValidateIssuer = true,
                     ValidIssuer = "https://securetoken.google.com/ptprojectsweb",
                     ValidateAudience = true,
                     ValidAudience = "ptprojectsweb",
                     ValidateLifetime = true
                 };
             })
             .AddJwtBearer(OAuthConstants.McpAuthenticationScheme, _ => { });

            services.AddOptions<JwtBearerOptions>(OAuthConstants.McpAuthenticationScheme)
                .Configure<IOAuthSigningKeyProvider, IConfiguration>((options, keyProvider, config) =>
                {
                    var configuredIssuer = config["OAuth:Issuer"]?.TrimEnd('/');
                    var configuredResource = config["OAuth:Resource"]?.TrimEnd('/');
                    var validIssuers = string.IsNullOrWhiteSpace(configuredIssuer)
                        ? new[] { "https://tasks-api.productivitytools.top" }
                        : new[] { configuredIssuer };
                    var validAudiences = new List<string>();
                    if (!string.IsNullOrWhiteSpace(configuredResource))
                    {
                        validAudiences.Add(configuredResource);
                    }
                    if (!string.IsNullOrWhiteSpace(configuredIssuer))
                    {
                        validAudiences.Add(configuredIssuer);
                        if (string.IsNullOrWhiteSpace(configuredResource))
                        {
                            validAudiences.Add($"{configuredIssuer}/mcp");
                        }
                    }

                    options.MapInboundClaims = false;
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true,
                        ValidIssuers = validIssuers,
                        ValidateAudience = validAudiences.Count > 0,
                        ValidAudiences = validAudiences,
                        ValidateIssuerSigningKey = true,
                        IssuerSigningKeyResolver = (token, securityToken, kid, parameters) => keyProvider.GetValidationKeys(),
                        ValidateLifetime = true,
                        ClockSkew = TimeSpan.FromSeconds(30)
                    };
                    options.Events = new JwtBearerEvents
                    {
                        OnChallenge = context =>
                        {
                            context.HandleResponse();
                            var req = context.Request;
                            var origin = $"{req.Scheme}://{req.Host}";
                            var issuer = string.IsNullOrWhiteSpace(configuredIssuer) ? origin : configuredIssuer;
                            var metadataUrl = $"{issuer}/.well-known/oauth-protected-resource";
                            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                            context.Response.Headers["WWW-Authenticate"] =
                                $"Bearer resource_metadata=\"{metadataUrl}\", scope=\"{OAuthConstants.DefaultScope}\"";
                            return Task.CompletedTask;
                        }
                    };
                });

            services.AddAuthorization(options =>
            {
                options.AddPolicy(OAuthConstants.McpAuthorizationPolicy, policy =>
                {
                    policy.AddAuthenticationSchemes(OAuthConstants.McpAuthenticationScheme);
                    policy.RequireAuthenticatedUser();
                });
            });

            services.AddScoped<IMcpUserContext, HttpContextMcpUserContext>();
            services.AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation
                {
                    Name = "GetTask3",
                    Version = "1.0.0"
                };
            })
            .WithHttpTransport(options =>
            {
                options.Stateless = true;
            })
            .WithToolsFromAssembly()
            .WithResourcesFromAssembly();

            IdentityModelEventSource.ShowPII = true;
            services.AddControllers();

            services.AddMvc(x => x.AllowEmptyInputInBodyModelBinding = true).SetCompatibilityVersion(CompatibilityVersion.Version_3_0);

            services.AddCors(options =>
            {
                options.AddPolicy(MyAllowSpecificOrigins,
                    builder =>
                    {
                        //builder.WithOrigins("http://localhost:3000", "https://task3web.z13.web.core.windows.net","https://ptservicestatus-309299231472.us-central1.run.app").AllowAnyMethod().AllowAnyHeader();
                        builder.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader();
                    });

                options.AddPolicy("McpPublicCors", builder =>
                {
                    builder
                        .AllowAnyOrigin()
                        .AllowAnyMethod()
                        .AllowAnyHeader()
                        .WithExposedHeaders("WWW-Authenticate", "Mcp-Session-Id");
                });
            });

            services.AddSignalR();
            services.ConfigureServicesQueries();
            services.ConfigureServicesConfig();
            services.ConfigureServicesCommands();
            services.ConfigureSingalRServices();
            services.ConfigureServicesHandlers();

            services.AddLogging(opt =>
                     {
                         opt.AddConsole();
                         opt.AddDebug();
                     });

            services.AddAutoMapper(AppDomain.CurrentDomain.GetAssemblies());
        }

        // This method gets called by the runtime. Use this method to configure the HTTP request pipeline.
        public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
        {
            var forwardedHeadersOptions = new ForwardedHeadersOptions
            {
                ForwardedHeaders = ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost
            };
            forwardedHeadersOptions.KnownNetworks.Clear();
            forwardedHeadersOptions.KnownProxies.Clear();
            app.UseForwardedHeaders(forwardedHeadersOptions);

            if (env.IsDevelopment())
            {
                app.UseDeveloperExceptionPage();
            }
            else
            {
                // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
                app.UseHsts();
            }

            //app.UseHttpsRedirection();
            app.UseRouting();
            app.UseCors(MyAllowSpecificOrigins);
            app.UseAuthentication();
            app.UseAuthorization();

            //pw: signalR
            app.ConfigureSignalR();

            var allowAnonymousMcp = Configuration.GetValue<bool>("Mcp:AllowAnonymous", false);

            app.UseEndpoints(endpoints =>
            {
                endpoints.MapControllers();
                endpoints.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}");
                var mcpEndpoint = endpoints.MapMcp("/mcp").RequireCors("McpPublicCors");
                if (!allowAnonymousMcp)
                {
                    mcpEndpoint.RequireAuthorization(OAuthConstants.McpAuthorizationPolicy);
                }
            });
        }
    }
}
