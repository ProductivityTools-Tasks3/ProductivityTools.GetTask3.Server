using AutoMapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModelContextProtocol.Protocol;
using ProductivityTools.DateTimeTools;
using ProductivityTools.GetTask3.API.Mcp;
using ProductivityTools.GetTask3.API.OAuth;
using ProductivityTools.GetTask3.App.Commands;
using ProductivityTools.GetTask3.App.Queries;
using ProductivityTools.GetTask3.CoreObjects;
using ProductivityTools.GetTask3.CoreObjects.Tomato;
using ProductivityTools.GetTask3.Infrastructure;
using ProductivityTools.GetTask3.Infrastructure.Repositories;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace ProductivityTools.GetTask3.Ifrastructure.Tests
{
    [TestClass]
    public class McpServerTests
    {
        private const string UserA = "pwujczyk@gmail.com";
        private const string UserB = "gosia@example.com";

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
        public void SlateMarkdownConverter_RoundTripsRichMarkdown_AndExtractsPlainText()
        {
            var markdown = """
                ## Szczegóły

                - Punkt **pierwszy** z `kodem`
                - Punkt z [linkiem](https://pt-tasks.web.app)

                1. Krok jeden
                2. Krok dwa

                > Ważny cytat

                ```
                Console.WriteLine("Hi");
                ```
                """;

            var (slateJson, plainText, resolvedTitle) = SlateMarkdownConverter.FromMarkdown("Zadanie tygodniowe", markdown);

            Assert.AreEqual("Zadanie tygodniowe", resolvedTitle);
            Assert.IsTrue(slateJson.Contains("\"type\":\"title\""));
            Assert.IsTrue(slateJson.Contains("\"type\":\"h2\""));
            Assert.IsTrue(slateJson.Contains("\"type\":\"ul\""));
            Assert.IsTrue(slateJson.Contains("\"type\":\"ol\""));
            Assert.IsTrue(slateJson.Contains("\"type\":\"code_block\""));
            Assert.IsTrue(slateJson.Contains("\"type\":\"a\""));
            Assert.IsTrue(plainText.Contains("Zadanie tygodniowe"));
            Assert.IsTrue(plainText.Contains("Punkt pierwszy z kodem"));

            var backToMd = SlateMarkdownConverter.ToMarkdown(slateJson);
            Assert.IsTrue(backToMd.Contains("# Zadanie tygodniowe"));
            Assert.IsTrue(backToMd.Contains("## Szczegóły"));
            Assert.IsTrue(backToMd.Contains("**pierwszy**"));
            Assert.IsTrue(backToMd.Contains("[linkiem](https://pt-tasks.web.app)"));
            Assert.IsTrue(backToMd.Contains("Console.WriteLine(\"Hi\");"));
        }

        [TestMethod]
        public void SlateMarkdownConverter_AppendMarkdown_AndUpdateTitleOnly_PreserveExistingRichNodes()
        {
            var existingSlate = """
                [
                  {"type":"title","children":[{"text":"Kupić prezent"}]},
                  {"type":"p","children":[{"text":"Zadanie utworzone w "},{"type":"a","url":"https://journal.productivitytools.top/List?treeId=15&pageId=842","children":[{"text":"notatce"}]},{"text":""}]}
                ]
                """;

            var titleUpdated = SlateMarkdownConverter.UpdateTitleOnly(existingSlate, "Kupić prezent urodzinowy");
            using (var doc = JsonDocument.Parse(titleUpdated))
            {
                Assert.AreEqual("Kupić prezent urodzinowy", doc.RootElement[0].GetProperty("children")[0].GetProperty("text").GetString());
                Assert.AreEqual(
                    "https://journal.productivitytools.top/List?treeId=15&pageId=842",
                    doc.RootElement[1].GetProperty("children")[1].GetProperty("url").GetString());
            }

            var (appendedSlate, plainText) = SlateMarkdownConverter.AppendMarkdown(
                titleUpdated,
                "Kupić prezent urodzinowy",
                "## Pomysły\n- Książka\n  - Sci-Fi");

            using (var doc = JsonDocument.Parse(appendedSlate))
            {
                Assert.AreEqual(
                    "https://journal.productivitytools.top/List?treeId=15&pageId=842",
                    doc.RootElement[1].GetProperty("children")[1].GetProperty("url").GetString());
            }
            Assert.IsTrue(plainText.Contains("Sci-Fi"));

            var md = SlateMarkdownConverter.ToMarkdown(appendedSlate);
            Assert.IsTrue(md.Contains("# Kupić prezent urodzinowy"));
            Assert.IsTrue(md.Contains("[notatce](https://journal.productivitytools.top/List?treeId=15&pageId=842)"));
            Assert.IsTrue(md.Contains("## Pomysły"));
            Assert.IsTrue(md.Contains("- Książka"));
            Assert.IsTrue(md.Contains("  - Sci-Fi"));
        }

        [TestMethod]
        public void SlateMarkdownConverter_NestedLists_ParsesMultiLevelAndMixedLists_AndRoundTrips()
        {
            var markdown = """
                - level 1
                   - level 2a
                      - level 3
                   - level 2b
                - level 1b
                	- tab nested

                1. Krok pierwszy
                   - Podpunkt A
                   - Podpunkt B
                2. Krok drugi
                   1. Podkrok 2.1
                """;

            var (slateJson, plainText, resolvedTitle) = SlateMarkdownConverter.FromMarkdown("Lista zagnieżdżona", markdown);
            Assert.AreEqual("Lista zagnieżdżona", resolvedTitle);
            Assert.IsTrue(plainText.Contains("level 1"));
            Assert.IsTrue(plainText.Contains("level 2a"));
            Assert.IsTrue(plainText.Contains("level 3"));
            Assert.IsTrue(plainText.Contains("Podkrok 2.1"));

            using (var doc = JsonDocument.Parse(slateJson))
            {
                var root = doc.RootElement;
                Assert.AreEqual(3, root.GetArrayLength());
                Assert.AreEqual("title", root[0].GetProperty("type").GetString());

                var ul = root[1];
                Assert.AreEqual("ul", ul.GetProperty("type").GetString());
                var topItems = ul.GetProperty("children");
                Assert.AreEqual(2, topItems.GetArrayLength());

                var firstLi = topItems[0];
                Assert.AreEqual("li", firstLi.GetProperty("type").GetString());
                Assert.AreEqual("lic", firstLi.GetProperty("children")[0].GetProperty("type").GetString());

                var level2Ul = firstLi.GetProperty("children")[1];
                Assert.AreEqual("ul", level2Ul.GetProperty("type").GetString());
                Assert.AreEqual(2, level2Ul.GetProperty("children").GetArrayLength());

                var level3Ul = level2Ul.GetProperty("children")[0].GetProperty("children")[1];
                Assert.AreEqual("ul", level3Ul.GetProperty("type").GetString());
                Assert.AreEqual("level 3", level3Ul.GetProperty("children")[0].GetProperty("children")[0].GetProperty("children")[0].GetProperty("text").GetString());

                var tabSubUl = topItems[1].GetProperty("children")[1];
                Assert.AreEqual("ul", tabSubUl.GetProperty("type").GetString());
                Assert.AreEqual("tab nested", tabSubUl.GetProperty("children")[0].GetProperty("children")[0].GetProperty("children")[0].GetProperty("text").GetString());

                var ol = root[2];
                Assert.AreEqual("ol", ol.GetProperty("type").GetString());
                Assert.AreEqual("ul", ol.GetProperty("children")[0].GetProperty("children")[1].GetProperty("type").GetString());
                Assert.AreEqual("ol", ol.GetProperty("children")[1].GetProperty("children")[1].GetProperty("type").GetString());
            }

            var renderedMd = SlateMarkdownConverter.ToMarkdown(slateJson);
            var expectedLines = new[]
            {
                "# Lista zagnieżdżona",
                "- level 1",
                "  - level 2a",
                "    - level 3",
                "  - level 2b",
                "- level 1b",
                "  - tab nested",
                "1. Krok pierwszy",
                "  - Podpunkt A",
                "  - Podpunkt B",
                "2. Krok drugi",
                "  1. Podkrok 2.1"
            };
            foreach (var expected in expectedLines)
            {
                Assert.IsTrue(renderedMd.Contains(expected), $"Expected Markdown to contain '{expected}', got:\n{renderedMd}");
            }

            var (roundTrippedSlate, _, _) = SlateMarkdownConverter.FromMarkdown(null, renderedMd);
            Assert.AreEqual(renderedMd, SlateMarkdownConverter.ToMarkdown(roundTrippedSlate));
        }

        [TestMethod]
        public void HttpContextMcpUserContext_ResolvesAuthenticatedEmail_Scopes_AndAnonymousFallback()
        {
            var configAllow = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string>
                {
                    ["Mcp:AllowAnonymous"] = "true",
                    ["Mcp:DefaultUserEmail"] = UserA
                })
                .Build();

            var accessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
            var ctx = new HttpContextMcpUserContext(accessor, configAllow);
            Assert.AreEqual(UserA, ctx.GetUserEmail());
            ctx.EnsureScope(OAuthConstants.ScopeWrite); // allowed when AllowAnonymous=true and unauthenticated

            accessor.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim("http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress", "other@example.com"),
                new Claim("scope", OAuthConstants.ScopeRead)
            }, "McpOAuth"));
            Assert.AreEqual("other@example.com", ctx.GetUserEmail());
            ctx.EnsureScope(OAuthConstants.ScopeRead);
            Assert.ThrowsException<UnauthorizedAccessException>(() => ctx.EnsureScope(OAuthConstants.ScopeWrite));

            var configStrict = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string>
                {
                    ["Mcp:AllowAnonymous"] = "false",
                    ["Mcp:DefaultUserEmail"] = UserA
                })
                .Build();
            accessor.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());
            var strictCtx = new HttpContextMcpUserContext(accessor, configStrict);
            Assert.ThrowsException<UnauthorizedAccessException>(() => strictCtx.GetUserEmail());
            Assert.ThrowsException<UnauthorizedAccessException>(() => strictCtx.EnsureScope(OAuthConstants.ScopeRead));
        }

        [TestMethod]
        public void GetTaskMcpTools_FullReadWriteWorkflow_WorksAndPreservesExternalMetadata()
        {
            var env = CreateEnvironment(UserA);
            using (env.Context)
            {
                var tools = env.Tools;

                // 1. List inboxes
                using (var doc = JsonDocument.Parse(tools.ListInboxes()))
                {
                    Assert.AreEqual(1, doc.RootElement.GetProperty("count").GetInt32());
                    var inbox = doc.RootElement.GetProperty("inboxes")[0];
                    Assert.AreEqual(env.Ids.UserAInboxId, inbox.GetProperty("elementId").GetInt32());
                    Assert.AreEqual("iPawelPC", inbox.GetProperty("inboxName").GetString());
                }

                // 2. Get tree (default hides delayed bag/task, includes active)
                using (var doc = JsonDocument.Parse(tools.GetTree(includeDelayed: false)))
                {
                    Assert.AreEqual(env.Ids.UserAId, doc.RootElement.GetProperty("elementId").GetInt32());
                    var treeStr = doc.RootElement.ToString();
                    Assert.IsTrue(treeStr.Contains("Main"));
                    Assert.IsTrue(treeStr.Contains("iPawelPC"));
                    Assert.IsFalse(treeStr.Contains("DelayedTask"));
                }
                using (var doc = JsonDocument.Parse(tools.GetTree(includeDelayed: true)))
                {
                    Assert.IsTrue(doc.RootElement.ToString().Contains("DelayedTask"));
                }

                // 3. Create task in inbox with Markdown + externalId idempotency
                var extId = "journal:aaaa1111-2222-3333-4444-555566667777";
                var srcUrl = "https://journal.productivitytools.top/List?treeId=15&pageId=842";
                int createdTaskId;
                using (var doc = JsonDocument.Parse(tools.CreateTask(
                    name: "Zażółć gęślą jaźń",
                    inboxElementId: env.Ids.UserAInboxId,
                    markdown: "Zadanie utworzone w [notatce](https://journal.productivitytools.top/List?treeId=15&pageId=842)\n- Podpunkt 1\n  - Zagnieżdżony",
                    externalId: extId,
                    sourceUrl: srcUrl)))
                {
                    createdTaskId = doc.RootElement.GetProperty("elementId").GetInt32();
                    Assert.IsTrue(createdTaskId > 0);
                    Assert.AreEqual(env.Ids.UserAInboxId, doc.RootElement.GetProperty("parentId").GetInt32());
                    Assert.AreEqual("iPawelPC", doc.RootElement.GetProperty("inboxName").GetString());
                    Assert.IsFalse(doc.RootElement.GetProperty("alreadyExisted").GetBoolean());
                    Assert.AreEqual($"https://pt-tasks.web.app/?task={createdTaskId}", doc.RootElement.GetProperty("url").GetString());
                }

                // Duplicate externalId returns existing task idempotently
                using (var doc = JsonDocument.Parse(tools.CreateTask(
                    name: "Zażółć gęślą jaźń",
                    inboxElementId: env.Ids.UserAInboxId,
                    externalId: extId)))
                {
                    Assert.AreEqual(createdTaskId, doc.RootElement.GetProperty("elementId").GetInt32());
                    Assert.IsTrue(doc.RootElement.GetProperty("alreadyExisted").GetBoolean());
                }

                // 4. Append to task preserves existing back-link, ExternalId, and SourceUrl
                tools.AppendToTask(createdTaskId, "## Notatki\n- Dodatkowa uwaga");
                using (var doc = JsonDocument.Parse(tools.GetTask(createdTaskId)))
                {
                    var md = doc.RootElement.GetProperty("markdown").GetString();
                    Assert.IsTrue(md.Contains("[notatce](https://journal.productivitytools.top/List?treeId=15&pageId=842)"));
                    Assert.IsTrue(md.Contains("  - Zagnieżdżony"));
                    Assert.IsTrue(md.Contains("## Notatki"));
                    Assert.IsTrue(md.Contains("- Dodatkowa uwaga"));
                    Assert.AreEqual(extId, doc.RootElement.GetProperty("externalId").GetString());
                    Assert.AreEqual(srcUrl, doc.RootElement.GetProperty("sourceUrl").GetString());
                    Assert.AreEqual("Main / iPawelPC / Zażółć gęślą jaźń", doc.RootElement.GetProperty("path").GetString());
                }

                // 5. Update title only preserves body blocks AND truncates >250 chars
                var longTitle = new string('ć', 280);
                tools.UpdateTask(createdTaskId, name: longTitle);
                using (var doc = JsonDocument.Parse(tools.GetTask(createdTaskId)))
                {
                    Assert.AreEqual(250, doc.RootElement.GetProperty("name").GetString().Length);
                    Assert.IsTrue(doc.RootElement.GetProperty("markdown").GetString().Contains("Dodatkowa uwaga"));
                }

                // 6. Search (diacritic-insensitive)
                using (var doc = JsonDocument.Parse(tools.SearchTasks("dodatkowa uwaga")))
                {
                    Assert.AreEqual(1, doc.RootElement.GetProperty("totalCount").GetInt32());
                    Assert.AreEqual(createdTaskId, doc.RootElement.GetProperty("items")[0].GetProperty("elementId").GetInt32());
                }

                // 7. Start, Finish, Last7DaysStats, Undone, Delay
                using (var doc = JsonDocument.Parse(tools.StartTask(createdTaskId)))
                {
                    Assert.AreEqual("InProgress", doc.RootElement.GetProperty("status").GetString());
                }
                using (var doc = JsonDocument.Parse(tools.FinishTask(createdTaskId)))
                {
                    Assert.AreEqual("Finished", doc.RootElement.GetProperty("status").GetString());
                }
                using (var doc = JsonDocument.Parse(tools.GetLast7DaysStats()))
                {
                    Assert.IsTrue(doc.RootElement.GetProperty("finishedLast7DaysCount").GetInt32() >= 1);
                    Assert.IsTrue(doc.RootElement.GetProperty("delayedCount").GetInt32() >= 1);
                }
                using (var doc = JsonDocument.Parse(tools.UndoneTask(createdTaskId)))
                {
                    Assert.AreEqual("New", doc.RootElement.GetProperty("status").GetString());
                }
                using (var doc = JsonDocument.Parse(tools.DelayTask(createdTaskId, "2027-01-15")))
                {
                    Assert.IsTrue(doc.RootElement.GetProperty("initialization").GetString().StartsWith("2027-01-15"));
                }

                // 8. Create bag, Move task into bag, ChangeType, Set/Clear inbox name, Remove task
                int newBagId;
                using (var doc = JsonDocument.Parse(tools.CreateTask("Projekt X", parentId: env.Ids.UserAMainBagId, isBag: true)))
                {
                    newBagId = doc.RootElement.GetProperty("elementId").GetInt32();
                    Assert.AreEqual("TaskBag", doc.RootElement.GetProperty("type").GetString());
                }

                using (var doc = JsonDocument.Parse(tools.MoveTask(createdTaskId, newBagId)))
                {
                    Assert.AreEqual(newBagId, doc.RootElement.GetProperty("parentId").GetInt32());
                    Assert.IsTrue(doc.RootElement.GetProperty("moved").GetBoolean());
                }

                using (var doc = JsonDocument.Parse(tools.ChangeType(createdTaskId, "TaskList")))
                {
                    Assert.AreEqual("TaskList", doc.RootElement.GetProperty("type").GetString());
                }

                using (var doc = JsonDocument.Parse(tools.SetInboxName(newBagId, "ProjektInbox")))
                {
                    Assert.AreEqual("ProjektInbox", doc.RootElement.GetProperty("inboxName").GetString());
                }

                using (var doc = JsonDocument.Parse(tools.ClearInboxName(newBagId)))
                {
                    Assert.IsTrue(doc.RootElement.GetProperty("cleared").GetBoolean());
                }

                using (var doc = JsonDocument.Parse(tools.RemoveTask(createdTaskId)))
                {
                    Assert.AreEqual("Deleted", doc.RootElement.GetProperty("status").GetString());
                    Assert.IsTrue(doc.RootElement.GetProperty("removed").GetBoolean());
                }

                Assert.ThrowsException<KeyNotFoundException>(() => tools.GetTask(createdTaskId));
            }
        }

        [TestMethod]
        public void GetTaskMcpTools_EnforcesOwnershipIsolation_RootGuards_AndCyclePrevention()
        {
            var env = CreateEnvironment(UserA);
            using (env.Context)
            {
                var tools = env.Tools;

                // Cross-user isolation: UserA cannot read or mutate UserB's elements
                Assert.ThrowsException<KeyNotFoundException>(() => tools.GetTask(env.Ids.UserBInboxId));
                Assert.ThrowsException<KeyNotFoundException>(() => tools.GetTree(env.Ids.UserBInboxId));
                Assert.ThrowsException<KeyNotFoundException>(() => tools.SearchTasks("Gosia", rootElementId: env.Ids.UserBInboxId));
                Assert.ThrowsException<KeyNotFoundException>(() => tools.GetLast7DaysStats(env.Ids.UserBInboxId));
                Assert.ThrowsException<UnauthorizedAccessException>(() => tools.CreateTask("Hacked", inboxElementId: env.Ids.UserBInboxId));
                Assert.ThrowsException<UnauthorizedAccessException>(() => tools.CreateTask("Hacked", parentId: env.Ids.UserBInboxId));
                Assert.ThrowsException<UnauthorizedAccessException>(() => tools.UpdateTask(env.Ids.UserBTaskId, name: "Hacked"));
                Assert.ThrowsException<UnauthorizedAccessException>(() => tools.AppendToTask(env.Ids.UserBTaskId, "Hacked"));
                Assert.ThrowsException<UnauthorizedAccessException>(() => tools.StartTask(env.Ids.UserBTaskId));
                Assert.ThrowsException<UnauthorizedAccessException>(() => tools.FinishTask(env.Ids.UserBTaskId));
                Assert.ThrowsException<UnauthorizedAccessException>(() => tools.UndoneTask(env.Ids.UserBTaskId));
                Assert.ThrowsException<UnauthorizedAccessException>(() => tools.DelayTask(env.Ids.UserBTaskId, "2027-01-01"));
                Assert.ThrowsException<UnauthorizedAccessException>(() => tools.MoveTask(env.Ids.UserBTaskId, env.Ids.UserAInboxId));
                Assert.ThrowsException<UnauthorizedAccessException>(() => tools.MoveTask(env.Ids.UserADelayedTaskId, env.Ids.UserBInboxId));
                Assert.ThrowsException<UnauthorizedAccessException>(() => tools.RemoveTask(env.Ids.UserBTaskId));
                Assert.ThrowsException<UnauthorizedAccessException>(() => tools.ChangeType(env.Ids.UserBTaskId, "TaskBag"));
                Assert.ThrowsException<UnauthorizedAccessException>(() => tools.SetInboxName(env.Ids.UserBTaskId, "Hijack"));
                Assert.ThrowsException<UnauthorizedAccessException>(() => tools.ClearInboxName(env.Ids.UserBInboxId));

                // Root User node protection: cannot finish, start, undone, delay, remove, move, update, append, or changeType
                Assert.ThrowsException<InvalidOperationException>(() => tools.FinishTask(env.Ids.UserAId));
                Assert.ThrowsException<InvalidOperationException>(() => tools.StartTask(env.Ids.UserAId));
                Assert.ThrowsException<InvalidOperationException>(() => tools.UndoneTask(env.Ids.UserAId));
                Assert.ThrowsException<InvalidOperationException>(() => tools.DelayTask(env.Ids.UserAId, "2027-01-01"));
                Assert.ThrowsException<InvalidOperationException>(() => tools.RemoveTask(env.Ids.UserAId));
                Assert.ThrowsException<InvalidOperationException>(() => tools.MoveTask(env.Ids.UserAId, env.Ids.UserAMainBagId));
                Assert.ThrowsException<InvalidOperationException>(() => tools.UpdateTask(env.Ids.UserAId, name: "RenamedRoot"));
                Assert.ThrowsException<InvalidOperationException>(() => tools.AppendToTask(env.Ids.UserAId, "text"));
                Assert.ThrowsException<InvalidOperationException>(() => tools.ChangeType(env.Ids.UserAId, "TaskBag"));

                // Cannot change any element's type to User or NotDefined
                Assert.ThrowsException<ArgumentException>(() => tools.ChangeType(env.Ids.UserADelayedTaskId, "User"));
                Assert.ThrowsException<ArgumentException>(() => tools.ChangeType(env.Ids.UserADelayedTaskId, "NotDefined"));

                // Move cycle guards: cannot move onto self or onto descendant
                Assert.ThrowsException<InvalidOperationException>(() => tools.MoveTask(env.Ids.UserAMainBagId, env.Ids.UserAMainBagId));
                Assert.ThrowsException<InvalidOperationException>(() => tools.MoveTask(env.Ids.UserAMainBagId, env.Ids.UserAInboxId));
                Assert.ThrowsException<InvalidOperationException>(() => tools.MoveTask(env.Ids.UserAMainBagId, env.Ids.UserADelayedTaskId));
            }
        }

        [TestMethod]
        public void SqlServerMcpQueries_AreParameterizedAndUseVerbatimRecursiveCte()
        {
            var options = new DbContextOptionsBuilder<TaskContext>()
                .UseSqlServer("Server=localhost;Database=Dummy;Trusted_Connection=True;")
                .Options;

            using var context = new TaskContext(options);
            var repo = new TaskRepository(context, CreateMapper(), new DateTimePT());

            var suspiciousEmail = "a' OR '1'='1";
            var elementsSql = repo.BuildUserElementsSqlQuery(suspiciousEmail).ToQueryString();
            Assert.IsTrue(elementsSql.Contains("WITH UserTree AS"), elementsSql);
            Assert.IsTrue(elementsSql.Contains("@p0") || elementsSql.Contains("@__p_0"), elementsSql);
            Assert.IsFalse(elementsSql.Contains("WHERE u.[Name] = 'a' OR '1'='1'"), elementsSql);

            var descSql = repo.BuildIsSelfOrDescendantSqlQuery(42, 10).ToQueryString();
            Assert.IsTrue(descSql.Contains("WITH Ancestors AS"), descSql);
            Assert.IsTrue(descSql.Contains("@p0") || descSql.Contains("@__p_0"), descSql);
            Assert.IsFalse(descSql.Contains("WHERE ElementId = 42"), descSql);
        }

        [TestMethod]
        public async Task StreamableHttpMcpEndpoint_HandlesInitializeListToolsAndToolCall()
        {
            var env = CreateEnvironment(UserA);
            using (env.Context)
            {
                var builder = WebApplication.CreateBuilder();
                builder.WebHost.UseUrls("http://127.0.0.1:0");
                builder.Services.AddSingleton<IConfiguration>(env.Configuration);
                builder.Services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();
                builder.Services.AddSingleton<ITaskQueries>(env.Queries);
                builder.Services.AddSingleton<IGTaskCommands>(env.Commands);
                builder.Services.AddScoped<IMcpUserContext, HttpContextMcpUserContext>();

                builder.Services
                    .AddMcpServer(options =>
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
                    .WithToolsFromAssembly(typeof(GetTaskMcpTools).Assembly);

                var app = builder.Build();
                app.MapMcp("/mcp");
                await app.StartAsync();

                try
                {
                    var address = app.Services
                        .GetRequiredService<IServer>()
                        .Features
                        .Get<IServerAddressesFeature>()
                        .Addresses
                        .First();

                    using var client = new HttpClient { BaseAddress = new Uri(address) };

                    // 1. initialize
                    var initJson = await SendMcpRequestAsync(client, new
                    {
                        jsonrpc = "2.0",
                        id = 1,
                        method = "initialize",
                        @params = new
                        {
                            protocolVersion = "2025-03-26",
                            capabilities = new { },
                            clientInfo = new { name = "test-client", version = "1.0.0" }
                        }
                    });

                    using (var doc = JsonDocument.Parse(initJson))
                    {
                        var serverName = doc.RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString();
                        Assert.AreEqual("GetTask3", serverName);
                    }

                    // 2. tools/list
                    var toolsJson = await SendMcpRequestAsync(client, new
                    {
                        jsonrpc = "2.0",
                        id = 2,
                        method = "tools/list",
                        @params = new { }
                    });

                    using (var doc = JsonDocument.Parse(toolsJson))
                    {
                        var toolNames = doc.RootElement
                            .GetProperty("result")
                            .GetProperty("tools")
                            .EnumerateArray()
                            .Select(t => t.GetProperty("name").GetString())
                            .ToList();

                        var expectedTools = new[]
                        {
                            "gettask_get_tree",
                            "gettask_list_inboxes",
                            "gettask_get_task",
                            "gettask_search_tasks",
                            "gettask_get_last7days_stats",
                            "gettask_create_task",
                            "gettask_update_task",
                            "gettask_append_to_task",
                            "gettask_start_task",
                            "gettask_finish_task",
                            "gettask_undone_task",
                            "gettask_delay_task",
                            "gettask_move_task",
                            "gettask_remove_task",
                            "gettask_change_type",
                            "gettask_set_inbox_name",
                            "gettask_clear_inbox_name"
                        };

                        foreach (var expected in expectedTools)
                        {
                            CollectionAssert.Contains(toolNames, expected);
                        }
                    }

                    // 3. tools/call (gettask_create_task)
                    var callJson = await SendMcpRequestAsync(client, new
                    {
                        jsonrpc = "2.0",
                        id = 3,
                        method = "tools/call",
                        @params = new
                        {
                            name = "gettask_create_task",
                            arguments = new
                            {
                                inboxElementId = env.Ids.UserAInboxId,
                                name = "Zadanie z HTTP MCP",
                                markdown = "- Krok 1\n  - Podkrok 1.1"
                            }
                        }
                    });

                    using (var doc = JsonDocument.Parse(callJson))
                    {
                        var contentText = doc.RootElement
                            .GetProperty("result")
                            .GetProperty("content")[0]
                            .GetProperty("text")
                            .GetString();

                        Assert.IsTrue(contentText.Contains("Zadanie z HTTP MCP"), contentText);
                        Assert.IsTrue(contentText.Contains("iPawelPC"), contentText);
                    }
                }
                finally
                {
                    await app.StopAsync();
                    await app.DisposeAsync();
                }
            }
        }

        private static async Task<string> SendMcpRequestAsync(HttpClient client, object payload)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/mcp")
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

            using var resp = await client.SendAsync(req);
            var body = await resp.Content.ReadAsStringAsync();
            Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode, $"MCP request failed with {resp.StatusCode}: {body}");

            var mediaType = resp.Content.Headers.ContentType?.MediaType;
            if (string.Equals(mediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
            {
                var dataLine = body
                    .Split('\n')
                    .Select(l => l.Trim())
                    .FirstOrDefault(l => l.StartsWith("data:", StringComparison.Ordinal));
                Assert.IsNotNull(dataLine, $"Expected SSE data line in response: {body}");
                return dataLine.Substring("data:".Length).Trim();
            }

            return body;
        }

        private sealed class TestIds
        {
            public int RootId { get; set; }
            public int UserAId { get; set; }
            public int UserAMainBagId { get; set; }
            public int UserAInboxId { get; set; }
            public int UserADelayedTaskId { get; set; }
            public int UserBId { get; set; }
            public int UserBInboxId { get; set; }
            public int UserBTaskId { get; set; }
        }

        private sealed class McpTestEnv
        {
            public TaskContext Context { get; set; }
            public IConfiguration Configuration { get; set; }
            public IMapper Mapper { get; set; }
            public IDateTimePT DateTime { get; set; }
            public TaskRepository Repository { get; set; }
            public TaskUnitOfWork UnitOfWork { get; set; }
            public TaskQueries Queries { get; set; }
            public TaskCommands Commands { get; set; }
            public GetTaskMcpTools Tools { get; set; }
            public TestIds Ids { get; set; }
        }

        private static McpTestEnv CreateEnvironment(string defaultEmail)
        {
            var options = new DbContextOptionsBuilder<TaskContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options;
            var context = new TaskContext(options);
            var mapper = CreateMapper();
            var dateTime = new DateTimePT();
            var repository = new TaskRepository(context, mapper, dateTime);
            var unitOfWork = new TaskUnitOfWork(context, repository, null, null);
            var queries = new TaskQueries(repository, null, mapper, dateTime);
            var commands = new TaskCommands(unitOfWork, dateTime, mapper);

            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string>
                {
                    ["GetTask3:WebBaseUrl"] = "https://pt-tasks.web.app",
                    ["Mcp:AllowAnonymous"] = "true",
                    ["Mcp:DefaultUserEmail"] = defaultEmail
                })
                .Build();

            var ids = SeedTree(context, mapper);
            var accessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
            var userContext = new HttpContextMcpUserContext(accessor, config);
            var tools = new GetTaskMcpTools(queries, commands, userContext, config);

            return new McpTestEnv
            {
                Context = context,
                Configuration = config,
                Mapper = mapper,
                DateTime = dateTime,
                Repository = repository,
                UnitOfWork = unitOfWork,
                Queries = queries,
                Commands = commands,
                Tools = tools,
                Ids = ids
            };
        }

        private static Infrastructure.Element PersistNode(
            TaskContext context,
            IMapper mapper,
            string name,
            ElementType type,
            int? parentId,
            string inboxName = null,
            DateTime? initialization = null)
        {
            var domain = new Domain.Element(name, null, "Slate", type, parentId);
            if (!string.IsNullOrEmpty(inboxName))
            {
                domain.SetInboxName(inboxName);
            }
            if (initialization.HasValue)
            {
                domain.Delay(initialization.Value);
            }

            var entity = mapper.Map<Infrastructure.Element>(domain);
            context.Element.Add(entity);
            context.SaveChanges();
            context.Entry(entity).State = EntityState.Detached;
            return entity;
        }

        private static TestIds SeedTree(TaskContext context, IMapper mapper)
        {
            var root = PersistNode(context, mapper, "root", ElementType.TaskBag, null);
            var userA = PersistNode(context, mapper, UserA, ElementType.User, root.ElementId);
            var mainBag = PersistNode(context, mapper, "Main", ElementType.TaskBag, userA.ElementId);
            var inboxA = PersistNode(context, mapper, "iPawelPC", ElementType.TaskBag, mainBag.ElementId, inboxName: "iPawelPC");
            var delayedTask = PersistNode(context, mapper, "DelayedTask", ElementType.Task, inboxA.ElementId, initialization: DateTime.Now.AddDays(10));

            var userB = PersistNode(context, mapper, UserB, ElementType.User, root.ElementId);
            var inboxB = PersistNode(context, mapper, "GosiaInbox", ElementType.TaskBag, userB.ElementId, inboxName: "GosiaInbox");
            var taskB = PersistNode(context, mapper, "GosiaTask", ElementType.Task, inboxB.ElementId);

            return new TestIds
            {
                RootId = root.ElementId,
                UserAId = userA.ElementId,
                UserAMainBagId = mainBag.ElementId,
                UserAInboxId = inboxA.ElementId,
                UserADelayedTaskId = delayedTask.ElementId,
                UserBId = userB.ElementId,
                UserBInboxId = inboxB.ElementId,
                UserBTaskId = taskB.ElementId
            };
        }
    }
}
