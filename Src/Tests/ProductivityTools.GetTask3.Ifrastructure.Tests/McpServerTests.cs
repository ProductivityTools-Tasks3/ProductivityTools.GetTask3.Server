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
            var todayStart = new DateTime(2026, 12, 14, 0, 0, 0);
            var tomorrowStart = new DateTime(2026, 12, 15, 0, 0, 0);
            var endOfToday = new DateTime(2026, 12, 14, 23, 59, 59);
            var cutoffStart = new DateTime(2026, 12, 8, 0, 0, 0);

            // 1. Tree SQL: full user tree (default: includeFinishedToday=true, includeDelayed=false)
            var treeFullSql = repo.BuildTreeElementsSqlQuery(
                suspiciousEmail, null, includeFinishedToday: true, includeDelayed: false, todayStart, tomorrowStart, endOfToday).ToQueryString();
            AssertCteQueryStructure(treeFullSql, "UserTree", expectDetailsInCte: false, expectDetailsInOuter: false);
            Assert.IsTrue(treeFullSql.Contains("@p0") || treeFullSql.Contains("@__p_0"), treeFullSql);
            Assert.IsFalse(treeFullSql.Contains("WHERE u.[Name] = 'a' OR '1'='1'"), treeFullSql);
            Assert.IsTrue(treeFullSql.Contains("u.[Type] = 4"), treeFullSql);
            Assert.IsTrue(treeFullSql.Contains("c.[Status] <> 40"), treeFullSql);
            Assert.IsTrue(treeFullSql.Contains("c.[Initialization] <="), treeFullSql);
            Assert.IsTrue(treeFullSql.Contains("c.[Finished] >="), treeFullSql);
            Assert.IsFalse(treeFullSql.Contains("NVARCHAR(MAX)", StringComparison.OrdinalIgnoreCase), treeFullSql);

            // 2. Tree SQL: rootElementId-anchored, excludeFinishedToday, excludeDelayed
            var treeRootSql = repo.BuildTreeElementsSqlQuery(
                suspiciousEmail, 49189, includeFinishedToday: false, includeDelayed: false, todayStart, tomorrowStart, endOfToday).ToQueryString();
            AssertCteQueryStructure(treeRootSql, "UserTree", expectDetailsInCte: false, expectDetailsInOuter: false);
            Assert.IsTrue(treeRootSql.Contains("WHERE u.ElementId = @p0") || treeRootSql.Contains("WHERE u.ElementId = @__p_0"), treeRootSql);
            Assert.IsFalse(treeRootSql.Contains("WHERE u.ElementId = 49189"), treeRootSql);
            Assert.IsFalse(treeRootSql.Contains("u.[Type] = 4"), treeRootSql);
            Assert.IsTrue(treeRootSql.Contains("c.[Status] <> 30"), treeRootSql);
            Assert.IsTrue(treeRootSql.Contains("c.[Initialization] <="), treeRootSql);
            Assert.IsFalse(treeRootSql.Contains("c.[Finished] >="), treeRootSql);

            // 3. Tree SQL: rootElementId-anchored, includeDelayed=true (no Initialization filter)
            var treeDelayedSql = repo.BuildTreeElementsSqlQuery(
                suspiciousEmail, 49189, includeFinishedToday: false, includeDelayed: true, todayStart, tomorrowStart, endOfToday).ToQueryString();
            AssertCteQueryStructure(treeDelayedSql, "UserTree", expectDetailsInCte: false, expectDetailsInOuter: false);
            Assert.IsTrue(treeDelayedSql.Contains("c.[Status] <> 30"), treeDelayedSql);
            Assert.IsFalse(treeDelayedSql.Contains("c.[Initialization] <="), treeDelayedSql);

            // 4. Last7DaysStats SQL: full user tree & rootElementId-anchored
            var statsFullSql = repo.BuildLast7DaysStatsElementsSqlQuery(suspiciousEmail, null, cutoffStart).ToQueryString();
            AssertCteQueryStructure(statsFullSql, "UserTree", expectDetailsInCte: false, expectDetailsInOuter: false);
            Assert.IsTrue(statsFullSql.Contains("u.[Type] = 4"), statsFullSql);
            Assert.IsTrue(statsFullSql.Contains("c.[Status] <> 40"), statsFullSql);
            Assert.IsTrue(statsFullSql.Contains("c.[Finished] IS NOT NULL AND c.[Finished] >="), statsFullSql);
            Assert.IsFalse(statsFullSql.Contains("NVARCHAR(MAX)", StringComparison.OrdinalIgnoreCase), statsFullSql);

            var statsRootSql = repo.BuildLast7DaysStatsElementsSqlQuery(suspiciousEmail, 49189, cutoffStart).ToQueryString();
            AssertCteQueryStructure(statsRootSql, "UserTree", expectDetailsInCte: false, expectDetailsInOuter: false);
            Assert.IsTrue(statsRootSql.Contains("WHERE u.ElementId = @p0") || statsRootSql.Contains("WHERE u.ElementId = @__p_0"), statsRootSql);
            Assert.IsFalse(statsRootSql.Contains("WHERE u.ElementId = 49189"), statsRootSql);
            Assert.IsFalse(statsRootSql.Contains("u.[Type] = 4"), statsRootSql);
            Assert.IsTrue(statsRootSql.Contains("c.[Finished] IS NOT NULL AND c.[Finished] >="), statsRootSql);

            // 5. Search SQL: active-only (prunes Status=30 in CTE; Details ONLY in outer JOIN, never inside CTE!)
            var searchActiveSql = repo.BuildSearchElementsSqlQuery(suspiciousEmail, null, includeFinished: false).ToQueryString();
            AssertCteQueryStructure(searchActiveSql, "UserTree", expectDetailsInCte: false, expectDetailsInOuter: true);
            Assert.IsTrue(searchActiveSql.Contains("c.[Status] <> 40"), searchActiveSql);
            Assert.IsTrue(searchActiveSql.Contains("c.[Status] <> 30"), searchActiveSql);
            Assert.IsTrue(searchActiveSql.Contains("INNER JOIN [gt].[Element] e ON e.ElementId = ut.ElementId"), searchActiveSql);
            Assert.IsFalse(searchActiveSql.Contains("NVARCHAR(MAX)", StringComparison.OrdinalIgnoreCase), searchActiveSql);

            // 6. Search SQL: rootElementId-anchored + includeFinished=true
            var searchRootFinishedSql = repo.BuildSearchElementsSqlQuery(suspiciousEmail, 49189, includeFinished: true).ToQueryString();
            AssertCteQueryStructure(searchRootFinishedSql, "UserTree", expectDetailsInCte: false, expectDetailsInOuter: true);
            Assert.IsTrue(searchRootFinishedSql.Contains("WHERE u.ElementId = @p0") || searchRootFinishedSql.Contains("WHERE u.ElementId = @__p_0"), searchRootFinishedSql);
            Assert.IsFalse(searchRootFinishedSql.Contains("WHERE u.ElementId = 49189"), searchRootFinishedSql);
            Assert.IsFalse(searchRootFinishedSql.Contains("u.[Type] = 4"), searchRootFinishedSql);
            Assert.IsFalse(searchRootFinishedSql.Contains("c.[Status] <> 30"), searchRootFinishedSql);

            // 7. Ancestors & IsSelfOrDescendant SQL
            var ancestorsSql = repo.BuildAncestorsSqlQuery(49189).ToQueryString();
            AssertCteQueryStructure(ancestorsSql, "Ancestors", expectDetailsInCte: false, expectDetailsInOuter: false);
            Assert.IsTrue(ancestorsSql.Contains("@p0") || ancestorsSql.Contains("@__p_0"), ancestorsSql);
            Assert.IsFalse(ancestorsSql.Contains("WHERE ElementId = 49189"), ancestorsSql);

            var descSql = repo.BuildIsSelfOrDescendantSqlQuery(42, 10).ToQueryString();
            AssertCteQueryStructure(descSql, "Ancestors", expectDetailsInCte: false, expectDetailsInOuter: false);
            Assert.IsTrue(descSql.Contains("@p0") || descSql.Contains("@__p_0"), descSql);
            Assert.IsFalse(descSql.Contains("WHERE ElementId = 42"), descSql);
        }

        private static void AssertCteQueryStructure(string sql, string cteName, bool expectDetailsInCte, bool expectDetailsInOuter)
        {
            var marker = $"WITH {cteName} AS (";
            var startIdx = sql.IndexOf(marker, StringComparison.Ordinal);
            Assert.IsTrue(startIdx >= 0, $"Expected '{marker}' in SQL:\n{sql}");
            Assert.IsFalse(sql.Contains("FROM (\n"), $"CTE must not be wrapped inside a derived table subquery:\n{sql}");

            int openParenIdx = startIdx + marker.Length - 1;
            int depth = 0;
            int closeParenIdx = -1;
            for (int i = openParenIdx; i < sql.Length; i++)
            {
                if (sql[i] == '(') depth++;
                else if (sql[i] == ')')
                {
                    depth--;
                    if (depth == 0)
                    {
                        closeParenIdx = i;
                        break;
                    }
                }
            }

            Assert.IsTrue(closeParenIdx > openParenIdx, $"Unbalanced CTE parentheses in SQL:\n{sql}");
            var cteBody = sql.Substring(openParenIdx + 1, closeParenIdx - openParenIdx - 1);
            var outerQuery = sql.Substring(closeParenIdx + 1);

            Assert.AreEqual(expectDetailsInCte, cteBody.Contains("Details", StringComparison.OrdinalIgnoreCase), $"Unexpected Details presence in CTE body:\n{cteBody}");
            Assert.AreEqual(expectDetailsInOuter, outerQuery.Contains("Details", StringComparison.OrdinalIgnoreCase), $"Unexpected Details presence in outer query:\n{outerQuery}");
            Assert.IsFalse(cteBody.Contains("[Path]", StringComparison.OrdinalIgnoreCase), $"CTE body must not compute [Path]:\n{cteBody}");
        }

        [TestMethod]
        public void GetTree_RootElementId_FilteringAndSubtreeScoping_MatchesSemantics()
        {
            var fixedNow = new DateTime(2026, 12, 14, 15, 30, 0);
            var env = CreateEnvironment(UserA, new FixedDateTimePT(fixedNow));
            using (env.Context)
            {
                var workBag = PersistNode(env.Context, env.Mapper, "Work", ElementType.TaskBag, env.Ids.UserAMainBagId);
                var targetBag = PersistNode(env.Context, env.Mapper, "Sprint", ElementType.TaskBag, workBag.ElementId);
                var otherBag = PersistNode(env.Context, env.Mapper, "Other", ElementType.TaskBag, env.Ids.UserAMainBagId);

                var activeTask = PersistNode(env.Context, env.Mapper, "ActiveTask", ElementType.Task, targetBag.ElementId);
                var inProgressTask = PersistNode(env.Context, env.Mapper, "InProgressTask", ElementType.Task, targetBag.ElementId, status: Status.InProgress);
                var finishedToday = PersistNode(env.Context, env.Mapper, "FinishedToday", ElementType.Task, targetBag.ElementId, status: Status.Finished, finished: new DateTime(2026, 12, 14, 9, 0, 0));
                var finishedYesterday = PersistNode(env.Context, env.Mapper, "FinishedYesterday", ElementType.Task, targetBag.ElementId, status: Status.Finished, finished: new DateTime(2026, 12, 13, 23, 59, 59));
                var delayedTask = PersistNode(env.Context, env.Mapper, "FutureSprintTask", ElementType.Task, targetBag.ElementId, initialization: new DateTime(2026, 12, 20, 9, 0, 0));
                var deletedTask = PersistNode(env.Context, env.Mapper, "DeletedTask", ElementType.Task, targetBag.ElementId, status: Status.Deleted);
                var deletedFolder = PersistNode(env.Context, env.Mapper, "DeletedFolder", ElementType.TaskBag, targetBag.ElementId, status: Status.Deleted);
                var taskUnderDeleted = PersistNode(env.Context, env.Mapper, "HiddenChild", ElementType.Task, deletedFolder.ElementId);
                var outsideTask = PersistNode(env.Context, env.Mapper, "OutsideTask", ElementType.Task, otherBag.ElementId);

                // Default: rootElementId=targetBag, includeFinishedToday=true, includeDelayed=false
                using (var doc = JsonDocument.Parse(env.Tools.GetTree(rootElementId: targetBag.ElementId, includeFinishedToday: true, includeDelayed: false)))
                {
                    Assert.AreEqual(targetBag.ElementId, doc.RootElement.GetProperty("elementId").GetInt32());
                    var json = doc.RootElement.ToString();
                    Assert.IsTrue(json.Contains("ActiveTask"), json);
                    Assert.IsTrue(json.Contains("InProgressTask"), json);
                    Assert.IsTrue(json.Contains("FinishedToday"), json);
                    Assert.IsFalse(json.Contains("FinishedYesterday"), json);
                    Assert.IsFalse(json.Contains("FutureSprintTask"), json);
                    Assert.IsFalse(json.Contains("DeletedTask"), json);
                    Assert.IsFalse(json.Contains("HiddenChild"), json);
                    Assert.IsFalse(json.Contains("OutsideTask"), json);
                }

                // includeFinishedToday=false excludes FinishedToday
                using (var doc = JsonDocument.Parse(env.Tools.GetTree(rootElementId: targetBag.ElementId, includeFinishedToday: false, includeDelayed: false)))
                {
                    var json = doc.RootElement.ToString();
                    Assert.IsTrue(json.Contains("ActiveTask"), json);
                    Assert.IsFalse(json.Contains("FinishedToday"), json);
                }

                // includeDelayed=true includes FutureSprintTask
                using (var doc = JsonDocument.Parse(env.Tools.GetTree(rootElementId: targetBag.ElementId, includeFinishedToday: true, includeDelayed: true)))
                {
                    var json = doc.RootElement.ToString();
                    Assert.IsTrue(json.Contains("FutureSprintTask"), json);
                    Assert.IsFalse(json.Contains("FinishedYesterday"), json);
                }

                // Delayed node itself as rootElementId is still returned
                using (var doc = JsonDocument.Parse(env.Tools.GetTree(rootElementId: delayedTask.ElementId, includeFinishedToday: true, includeDelayed: false)))
                {
                    Assert.AreEqual(delayedTask.ElementId, doc.RootElement.GetProperty("elementId").GetInt32());
                    Assert.AreEqual("FutureSprintTask", doc.RootElement.GetProperty("name").GetString());
                }

                // Invalid / deleted / under-deleted roots throw KeyNotFoundException
                Assert.ThrowsException<KeyNotFoundException>(() => env.Tools.GetTree(rootElementId: deletedTask.ElementId));
                Assert.ThrowsException<KeyNotFoundException>(() => env.Tools.GetTree(rootElementId: taskUnderDeleted.ElementId));
                Assert.ThrowsException<KeyNotFoundException>(() => env.Tools.GetTree(rootElementId: 0));
                Assert.ThrowsException<KeyNotFoundException>(() => env.Tools.GetTree(rootElementId: -1));
                Assert.ThrowsException<KeyNotFoundException>(() => env.Tools.GetTree(rootElementId: 999999));

                // Unused vars check
                Assert.IsTrue(activeTask.ElementId > 0 && inProgressTask.ElementId > 0 && finishedToday.ElementId > 0 && finishedYesterday.ElementId > 0 && outsideTask.ElementId > 0);
            }
        }

        [TestMethod]
        public void SearchTasks_PolishDiacritics_RootScoping_AndFullPathReconstruction()
        {
            var fixedNow = new DateTime(2026, 12, 14, 15, 30, 0);
            var env = CreateEnvironment(UserA, new FixedDateTimePT(fixedNow));
            using (env.Context)
            {
                var workBag = PersistNode(env.Context, env.Mapper, "Work", ElementType.TaskBag, env.Ids.UserAMainBagId);
                var deepInbox = PersistNode(env.Context, env.Mapper, "ProjektŁódź", ElementType.TaskBag, workBag.ElementId, inboxName: "LodzInbox");
                var subBag = PersistNode(env.Context, env.Mapper, "Etap1", ElementType.TaskBag, deepInbox.ElementId);
                var siblingBag = PersistNode(env.Context, env.Mapper, "Inne", ElementType.TaskBag, env.Ids.UserAMainBagId);

                // Created via MCP tool so Details contains System.Text.Json \uXXXX escapes for Polish characters
                int mcpTaskId;
                using (var doc = JsonDocument.Parse(env.Tools.CreateTask(
                    name: "Zażółć gęślą jaźń",
                    parentId: subBag.ElementId,
                    markdown: "Szczegóły wyjazdu do **Łodzi** oraz lista źródeł.")))
                {
                    mcpTaskId = doc.RootElement.GetProperty("elementId").GetInt32();
                }

                // Finished task with Polish text inside same nested subtree
                var finishedPolish = PersistNode(
                    env.Context,
                    env.Mapper,
                    "Zamknięta Łódź",
                    ElementType.Task,
                    subBag.ElementId,
                    status: Status.Finished,
                    finished: new DateTime(2026, 12, 1, 12, 0, 0),
                    details: "[{\"type\":\"title\",\"children\":[{\"text\":\"Zamknięta Łódź\"}]},{\"type\":\"p\",\"children\":[{\"text\":\"archiwalne źródło\"}]}]");

                // Outside subtree task that also matches "łódź"
                PersistNode(env.Context, env.Mapper, "Łódź poza zakresem", ElementType.Task, siblingBag.ElementId);

                var deletedFolder = PersistNode(env.Context, env.Mapper, "Usunięty", ElementType.TaskBag, workBag.ElementId, status: Status.Deleted);
                var hiddenTask = PersistNode(env.Context, env.Mapper, "Ukryta Łódź", ElementType.Task, deletedFolder.ElementId);

                // 1. ASCII query with ł->l and diacritics matches Name + JSON-escaped Details inside nested rootElementId and reconstructs FULL path
                using (var doc = JsonDocument.Parse(env.Tools.SearchTasks("zazolc lodzi zrodel", rootElementId: deepInbox.ElementId, includeFinished: false)))
                {
                    Assert.AreEqual(1, doc.RootElement.GetProperty("totalCount").GetInt32());
                    var item = doc.RootElement.GetProperty("items")[0];
                    Assert.AreEqual(mcpTaskId, item.GetProperty("elementId").GetInt32());
                    Assert.AreEqual("Main / Work / ProjektŁódź / Etap1 / Zażółć gęślą jaźń", item.GetProperty("path").GetString());
                    Assert.IsTrue(item.GetProperty("preview").GetString().Contains("Łodzi"));
                }

                // 2. Searching for the nested rootElementId bag itself returns its exact full path
                using (var doc = JsonDocument.Parse(env.Tools.SearchTasks("lodzinbox", rootElementId: deepInbox.ElementId, includeFinished: false)))
                {
                    Assert.AreEqual(1, doc.RootElement.GetProperty("totalCount").GetInt32());
                    var item = doc.RootElement.GetProperty("items")[0];
                    Assert.AreEqual(deepInbox.ElementId, item.GetProperty("elementId").GetInt32());
                    Assert.AreEqual("Main / Work / ProjektŁódź", item.GetProperty("path").GetString());
                }

                // 3. includeFinished=false excludes finishedPolish, includeFinished=true includes it with full path
                using (var doc = JsonDocument.Parse(env.Tools.SearchTasks("zamknieta lodz", rootElementId: deepInbox.ElementId, includeFinished: false)))
                {
                    Assert.AreEqual(0, doc.RootElement.GetProperty("totalCount").GetInt32());
                }
                using (var doc = JsonDocument.Parse(env.Tools.SearchTasks("zamknieta lodz", rootElementId: deepInbox.ElementId, includeFinished: true)))
                {
                    Assert.AreEqual(1, doc.RootElement.GetProperty("totalCount").GetInt32());
                    var item = doc.RootElement.GetProperty("items")[0];
                    Assert.AreEqual(finishedPolish.ElementId, item.GetProperty("elementId").GetInt32());
                    Assert.AreEqual("Main / Work / ProjektŁódź / Etap1 / Zamknięta Łódź", item.GetProperty("path").GetString());
                }

                // 4. Full-tree search (rootElementId=null) finds sibling outside deepInbox too, never deleted
                using (var doc = JsonDocument.Parse(env.Tools.SearchTasks("lodz", rootElementId: null, includeFinished: false)))
                {
                    var ids = doc.RootElement.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("elementId").GetInt32()).ToList();
                    CollectionAssert.Contains(ids, deepInbox.ElementId);
                    CollectionAssert.Contains(ids, mcpTaskId);
                    CollectionAssert.DoesNotContain(ids, hiddenTask.ElementId);
                    CollectionAssert.DoesNotContain(ids, finishedPolish.ElementId);
                }

                // 5. Invalid / deleted roots throw KeyNotFoundException
                Assert.ThrowsException<KeyNotFoundException>(() => env.Tools.SearchTasks("lodz", rootElementId: deletedFolder.ElementId));
                Assert.ThrowsException<KeyNotFoundException>(() => env.Tools.SearchTasks("lodz", rootElementId: hiddenTask.ElementId));
                Assert.ThrowsException<KeyNotFoundException>(() => env.Tools.SearchTasks("lodz", rootElementId: 0));
            }
        }

        [TestMethod]
        public void GetLast7DaysStats_ExactCutoffBoundary_AndNestedRootPathReconstruction()
        {
            var fixedNow = new DateTime(2026, 12, 14, 15, 30, 0);
            var env = CreateEnvironment(UserA, new FixedDateTimePT(fixedNow));
            using (env.Context)
            {
                var workBag = PersistNode(env.Context, env.Mapper, "Work", ElementType.TaskBag, env.Ids.UserAMainBagId);
                var sprintBag = PersistNode(env.Context, env.Mapper, "Sprint42", ElementType.TaskBag, workBag.ElementId);
                var subBag = PersistNode(env.Context, env.Mapper, "Backend", ElementType.TaskBag, sprintBag.ElementId);
                var otherBag = PersistNode(env.Context, env.Mapper, "Other", ElementType.TaskBag, env.Ids.UserAMainBagId);

                // Inside Sprint42:
                PersistNode(env.Context, env.Mapper, "OpenTask", ElementType.Task, subBag.ElementId);
                PersistNode(env.Context, env.Mapper, "InProgTask", ElementType.Task, subBag.ElementId, status: Status.InProgress);
                PersistNode(env.Context, env.Mapper, "DelayedSprintTask", ElementType.Task, subBag.ElementId, initialization: new DateTime(2026, 12, 15, 0, 0, 0));

                // Exact boundary tests for now = 2026-12-14:
                // cutoffDate = 2026-12-07 -> Finished.Date > 2026-12-07 <=> Finished >= 2026-12-08 00:00:00
                var finishedOnBoundaryInclusive = PersistNode(
                    env.Context, env.Mapper, "BoundaryInclusive", ElementType.Task, subBag.ElementId,
                    status: Status.Finished, finished: new DateTime(2026, 12, 8, 0, 0, 0));
                var finishedJustOutsideCutoff = PersistNode(
                    env.Context, env.Mapper, "BoundaryExclusive", ElementType.Task, subBag.ElementId,
                    status: Status.Finished, finished: new DateTime(2026, 12, 7, 23, 59, 59));
                var finishedToday = PersistNode(
                    env.Context, env.Mapper, "FinishedTodayTask", ElementType.Task, subBag.ElementId,
                    status: Status.Finished, finished: new DateTime(2026, 12, 14, 11, 0, 0));

                // Outside Sprint42:
                var outsideFinished = PersistNode(
                    env.Context, env.Mapper, "OutsideFinished", ElementType.Task, otherBag.ElementId,
                    status: Status.Finished, finished: new DateTime(2026, 12, 14, 10, 0, 0));

                // 1. Scoped to nested Sprint42 bag
                using (var doc = JsonDocument.Parse(env.Tools.GetLast7DaysStats(rootElementId: sprintBag.ElementId)))
                {
                    Assert.AreEqual(sprintBag.ElementId, doc.RootElement.GetProperty("rootElementId").GetInt32());
                    Assert.AreEqual(2, doc.RootElement.GetProperty("openCount").GetInt32());
                    Assert.AreEqual(1, doc.RootElement.GetProperty("inProgressCount").GetInt32());
                    Assert.AreEqual(1, doc.RootElement.GetProperty("delayedCount").GetInt32());
                    Assert.AreEqual(2, doc.RootElement.GetProperty("finishedLast7DaysCount").GetInt32());

                    var finishedTasks = doc.RootElement.GetProperty("finishedTasks").EnumerateArray().ToList();
                    Assert.AreEqual(2, finishedTasks.Count);
                    Assert.AreEqual(finishedToday.ElementId, finishedTasks[0].GetProperty("elementId").GetInt32());
                    Assert.AreEqual("Main / Work / Sprint42 / Backend / FinishedTodayTask", finishedTasks[0].GetProperty("path").GetString());
                    Assert.AreEqual(finishedOnBoundaryInclusive.ElementId, finishedTasks[1].GetProperty("elementId").GetInt32());
                    Assert.AreEqual("Main / Work / Sprint42 / Backend / BoundaryInclusive", finishedTasks[1].GetProperty("path").GetString());
                    Assert.IsFalse(finishedTasks.Any(t => t.GetProperty("elementId").GetInt32() == finishedJustOutsideCutoff.ElementId));
                    Assert.IsFalse(finishedTasks.Any(t => t.GetProperty("elementId").GetInt32() == outsideFinished.ElementId));
                }

                // 2. Full user tree (rootElementId=null) vs explicit rootElementId=userAId produce identical counts and paths
                using (var fullDoc = JsonDocument.Parse(env.Tools.GetLast7DaysStats(rootElementId: null)))
                using (var userRootDoc = JsonDocument.Parse(env.Tools.GetLast7DaysStats(rootElementId: env.Ids.UserAId)))
                {
                    Assert.AreEqual(3, fullDoc.RootElement.GetProperty("finishedLast7DaysCount").GetInt32());
                    Assert.AreEqual(3, userRootDoc.RootElement.GetProperty("finishedLast7DaysCount").GetInt32());
                    Assert.AreEqual(
                        fullDoc.RootElement.GetProperty("openCount").GetInt32(),
                        userRootDoc.RootElement.GetProperty("openCount").GetInt32());
                    Assert.AreEqual(
                        fullDoc.RootElement.GetProperty("delayedCount").GetInt32(),
                        userRootDoc.RootElement.GetProperty("delayedCount").GetInt32());

                    var fullPaths = fullDoc.RootElement.GetProperty("finishedTasks").EnumerateArray()
                        .Select(t => t.GetProperty("path").GetString()).ToList();
                    var userRootPaths = userRootDoc.RootElement.GetProperty("finishedTasks").EnumerateArray()
                        .Select(t => t.GetProperty("path").GetString()).ToList();
                    CollectionAssert.AreEqual(fullPaths, userRootPaths);
                    CollectionAssert.Contains(fullPaths, "Main / Other / OutsideFinished");
                    CollectionAssert.Contains(fullPaths, "Main / Work / Sprint42 / Backend / BoundaryInclusive");
                }

                // 3. Deleted / invalid rootElementId throws KeyNotFoundException
                var deletedBag = PersistNode(env.Context, env.Mapper, "DeletedBag", ElementType.TaskBag, workBag.ElementId, status: Status.Deleted);
                Assert.ThrowsException<KeyNotFoundException>(() => env.Tools.GetLast7DaysStats(rootElementId: deletedBag.ElementId));
                Assert.ThrowsException<KeyNotFoundException>(() => env.Tools.GetLast7DaysStats(rootElementId: 0));
            }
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
                    .WithToolsFromAssembly(typeof(GetTaskMcpTools).Assembly)
                    .WithResourcesFromAssembly(typeof(GetTaskMcpResources).Assembly);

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
                            "gettask_open_task",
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

        [TestMethod]
        public async Task StreamableHttpMcpEndpoint_SupportsMcpAppResourceAndOpenTask()
        {
            var env = CreateEnvironment(UserA);
            using (env.Context)
            {
                int taskId;
                using (var created = JsonDocument.Parse(env.Tools.CreateTask(
                    name: "Panel MCP App",
                    inboxElementId: env.Ids.UserAInboxId,
                    markdown: "## Notatka\n- Sprawdzić **aux_pane**")))
                {
                    taskId = created.RootElement.GetProperty("elementId").GetInt32();
                }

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
                    .WithToolsFromAssembly(typeof(GetTaskMcpTools).Assembly)
                    .WithResourcesFromAssembly(typeof(GetTaskMcpResources).Assembly);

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

                    // 1. initialize declares capabilities.resources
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
                        var caps = doc.RootElement.GetProperty("result").GetProperty("capabilities");
                        Assert.IsTrue(caps.TryGetProperty("resources", out var resCap), $"Missing capabilities.resources: {initJson}");
                        Assert.AreEqual(JsonValueKind.Object, resCap.ValueKind);
                    }

                    // 2. resources/list contains ui://gettask3/task-app.html with MIME and _meta
                    var listResJson = await SendMcpRequestAsync(client, new
                    {
                        jsonrpc = "2.0",
                        id = 2,
                        method = "resources/list",
                        @params = new { }
                    });
                    using (var doc = JsonDocument.Parse(listResJson))
                    {
                        var resources = doc.RootElement.GetProperty("result").GetProperty("resources").EnumerateArray().ToList();
                        var appRes = resources.FirstOrDefault(r => r.GetProperty("uri").GetString() == GetTaskMcpResources.TaskAppResourceUri);
                        Assert.AreEqual(JsonValueKind.Object, appRes.ValueKind, $"Missing UI resource in {listResJson}");
                        Assert.AreEqual(GetTaskMcpResources.TaskAppMimeType, appRes.GetProperty("mimeType").GetString());
                        Assert.IsFalse(appRes.GetProperty("_meta").GetProperty("ui").GetProperty("prefersBorder").GetBoolean());
                    }

                    // 3. resources/read returns self-contained HTML under 10 MiB
                    var readResJson = await SendMcpRequestAsync(client, new
                    {
                        jsonrpc = "2.0",
                        id = 3,
                        method = "resources/read",
                        @params = new { uri = GetTaskMcpResources.TaskAppResourceUri }
                    });
                    using (var doc = JsonDocument.Parse(readResJson))
                    {
                        var content = doc.RootElement.GetProperty("result").GetProperty("contents")[0];
                        Assert.AreEqual(GetTaskMcpResources.TaskAppResourceUri, content.GetProperty("uri").GetString());
                        Assert.AreEqual(GetTaskMcpResources.TaskAppMimeType, content.GetProperty("mimeType").GetString());
                        var html = content.GetProperty("text").GetString();
                        Assert.IsFalse(string.IsNullOrWhiteSpace(html));
                        Assert.IsTrue(Encoding.UTF8.GetByteCount(html) < 10 * 1024 * 1024);
                        Assert.IsTrue(html.Contains("ui/initialize"));
                        Assert.IsTrue(html.Contains("ui/notifications/initialized"));
                        Assert.IsTrue(html.Contains("ui/notifications/tool-result"));
                        Assert.IsFalse(html.Contains("<script src="));
                    }

                    // 4. tools/list: gettask_open_task has expected _meta; gettask_get_task remains untouched
                    var toolsJson = await SendMcpRequestAsync(client, new
                    {
                        jsonrpc = "2.0",
                        id = 4,
                        method = "tools/list",
                        @params = new { }
                    });
                    using (var doc = JsonDocument.Parse(toolsJson))
                    {
                        var tools = doc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
                        var openTool = tools.Single(t => t.GetProperty("name").GetString() == "gettask_open_task");
                        var meta = openTool.GetProperty("_meta");
                        Assert.AreEqual(
                            GetTaskMcpResources.TaskAppResourceUri,
                            meta.GetProperty("ui").GetProperty("resourceUri").GetString());
                        var entrypoints = meta.GetProperty("com.google.antigravity/ui").GetProperty("entrypoints").EnumerateArray().ToList();
                        Assert.AreEqual(1, entrypoints.Count);
                        Assert.AreEqual("aux_pane", entrypoints[0].GetProperty("type").GetString());
                        Assert.AreEqual("getTask3", entrypoints[0].GetProperty("title").GetString());
                        Assert.IsTrue(entrypoints[0].GetProperty("hideFloatingComposer").GetBoolean());

                        var getTool = tools.Single(t => t.GetProperty("name").GetString() == "gettask_get_task");
                        Assert.IsFalse(
                            getTool.TryGetProperty("_meta", out var getMeta) &&
                            getMeta.ValueKind == JsonValueKind.Object &&
                            getMeta.TryGetProperty("com.google.antigravity/ui", out _),
                            "gettask_get_task must not declare an aux_pane entrypoint.");
                    }

                    // 5. tools/call gettask_open_task({}) returns empty state + inboxes
                    var emptyCallJson = await SendMcpRequestAsync(client, new
                    {
                        jsonrpc = "2.0",
                        id = 5,
                        method = "tools/call",
                        @params = new
                        {
                            name = "gettask_open_task",
                            arguments = new { }
                        }
                    });
                    using (var doc = JsonDocument.Parse(emptyCallJson))
                    {
                        var result = doc.RootElement.GetProperty("result");
                        Assert.IsFalse(string.IsNullOrWhiteSpace(result.GetProperty("content")[0].GetProperty("text").GetString()));
                        var sc = result.GetProperty("structuredContent");
                        Assert.AreEqual("empty", sc.GetProperty("mode").GetString());
                        Assert.AreEqual(JsonValueKind.Null, sc.GetProperty("task").ValueKind);
                        Assert.AreEqual(1, sc.GetProperty("inboxes").GetArrayLength());
                    }

                    // 6. tools/call gettask_open_task({ elementId }) returns content + structuredContent matching task
                    var taskCallJson = await SendMcpRequestAsync(client, new
                    {
                        jsonrpc = "2.0",
                        id = 6,
                        method = "tools/call",
                        @params = new
                        {
                            name = "gettask_open_task",
                            arguments = new { elementId = taskId }
                        }
                    });
                    using (var doc = JsonDocument.Parse(taskCallJson))
                    {
                        var result = doc.RootElement.GetProperty("result");
                        var text = result.GetProperty("content")[0].GetProperty("text").GetString();
                        Assert.IsTrue(text.Contains(taskId.ToString()), text);
                        Assert.IsTrue(text.Contains("Panel MCP App"), text);

                        var sc = result.GetProperty("structuredContent");
                        Assert.AreEqual("task", sc.GetProperty("mode").GetString());
                        var task = sc.GetProperty("task");
                        Assert.AreEqual(taskId, task.GetProperty("elementId").GetInt32());
                        Assert.AreEqual("Panel MCP App", task.GetProperty("name").GetString());
                        Assert.AreEqual("New", task.GetProperty("status").GetString());
                        Assert.IsTrue(task.GetProperty("markdown").GetString().Contains("Sprawdzić **aux_pane**"));
                    }
                }
                finally
                {
                    await app.StopAsync();
                    await app.DisposeAsync();
                }

                // Ownership / missing guard directly on OpenTask
                Assert.ThrowsException<KeyNotFoundException>(() => env.Tools.OpenTask(env.Ids.UserBTaskId));
                Assert.ThrowsException<KeyNotFoundException>(() => env.Tools.OpenTask(999999));
            }
        }

        [TestMethod]
        public void GetTaskMcpResources_LoadsEmbeddedHtml_AndSupportsConfigOverride()
        {
            var embedded = GetTaskMcpResources.LoadTaskAppHtml();
            Assert.IsFalse(string.IsNullOrWhiteSpace(embedded));
            Assert.IsTrue(embedded.Contains("<!DOCTYPE html>"));

            var tempFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"gettask3-app-{Guid.NewGuid():N}.html");
            try
            {
                const string customHtml = "<!DOCTYPE html><html><body>override</body></html>";
                System.IO.File.WriteAllText(tempFile, customHtml, Encoding.UTF8);
                var config = new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string>
                    {
                        [GetTaskMcpResources.TaskAppHtmlConfigKey] = tempFile
                    })
                    .Build();

                Assert.AreEqual(customHtml, GetTaskMcpResources.LoadTaskAppHtml(config));
            }
            finally
            {
                if (System.IO.File.Exists(tempFile))
                {
                    System.IO.File.Delete(tempFile);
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

        private sealed class FixedDateTimePT : IDateTimePT
        {
            public FixedDateTimePT(DateTime now) => Now = now;
            public DateTime Now { get; }
        }

        private static McpTestEnv CreateEnvironment(string defaultEmail, IDateTimePT dateTimeOverride = null)
        {
            var options = new DbContextOptionsBuilder<TaskContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options;
            var context = new TaskContext(options);
            var mapper = CreateMapper();
            var dateTime = dateTimeOverride ?? new DateTimePT();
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

            var ids = SeedTree(context, mapper, dateTime.Now);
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
            DateTime? initialization = null,
            Status status = Status.New,
            DateTime? finished = null,
            string details = null)
        {
            var domain = new Domain.Element(name, details, "Slate", type, parentId);
            if (!string.IsNullOrEmpty(inboxName))
            {
                domain.SetInboxName(inboxName);
            }
            if (initialization.HasValue)
            {
                domain.Delay(initialization.Value);
            }
            if (status == Status.InProgress)
            {
                domain.Start(DateTime.Now);
            }
            else if (status == Status.Finished)
            {
                domain.Finish(finished ?? DateTime.Now);
            }
            else if (status == Status.Deleted)
            {
                domain.Delete();
            }

            var entity = mapper.Map<Infrastructure.Element>(domain);
            context.Element.Add(entity);
            context.SaveChanges();
            context.Entry(entity).State = EntityState.Detached;
            return entity;
        }

        private static TestIds SeedTree(TaskContext context, IMapper mapper, DateTime? nowOverride = null)
        {
            var now = nowOverride ?? DateTime.Now;
            var root = PersistNode(context, mapper, "root", ElementType.TaskBag, null);
            var userA = PersistNode(context, mapper, UserA, ElementType.User, root.ElementId);
            var mainBag = PersistNode(context, mapper, "Main", ElementType.TaskBag, userA.ElementId);
            var inboxA = PersistNode(context, mapper, "iPawelPC", ElementType.TaskBag, mainBag.ElementId, inboxName: "iPawelPC");
            var delayedTask = PersistNode(context, mapper, "DelayedTask", ElementType.Task, inboxA.ElementId, initialization: now.AddDays(10));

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
