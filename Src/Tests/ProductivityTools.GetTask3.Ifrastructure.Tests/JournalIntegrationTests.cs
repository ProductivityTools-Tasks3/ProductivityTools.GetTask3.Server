using AutoMapper;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProductivityTools.DateTimeTools;
using ProductivityTools.GetTask3.API.Controllers;
using ProductivityTools.GetTask3.App.Commands;
using ProductivityTools.GetTask3.App.Commands.Models;
using ProductivityTools.GetTask3.App.Queries;
using ProductivityTools.GetTask3.Contract.Requests;
using ProductivityTools.GetTask3.CoreObjects;
using ProductivityTools.GetTask3.CoreObjects.Tomato;
using ProductivityTools.GetTask3.Infrastructure;
using ProductivityTools.GetTask3.Infrastructure.Objects;
using ProductivityTools.GetTask3.Infrastructure.Repositories;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;

namespace ProductivityTools.GetTask3.Ifrastructure.Tests
{
    [TestClass]
    public class JournalIntegrationTests
    {
        private const string UserA = "pawel@example.com";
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

        private static TaskContext CreateInMemoryContext()
        {
            var options = new DbContextOptionsBuilder<TaskContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options;
            return new TaskContext(options);
        }

        private static (TaskContext Context, TaskRepository Repository, TaskController Controller, TestTreeIds Ids) CreateTestHarness(string authenticatedEmail = UserA)
        {
            var context = CreateInMemoryContext();
            var mapper = CreateMapper();
            var dateTime = new DateTimePT();
            var repository = new TaskRepository(context, mapper, dateTime);
            var unitOfWork = new TaskUnitOfWork(context, repository, null, null);
            var queries = new TaskQueries(repository, null, mapper, dateTime);
            var commands = new TaskCommands(unitOfWork, dateTime, mapper);

            var ids = SeedTree(context, mapper);

            var controller = new TaskController(queries, commands);
            SetUserEmail(controller, authenticatedEmail);

            return (context, repository, controller, ids);
        }

        private static void SetUserEmail(ControllerBase controller, string email)
        {
            var claims = string.IsNullOrEmpty(email)
                ? Array.Empty<Claim>()
                : new[] { new Claim(ClaimTypes.Email, email) };

            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"))
                }
            };
        }

        private class TestTreeIds
        {
            public int RootId { get; set; }
            public int UserAId { get; set; }
            public int UserAMainBagId { get; set; }
            public int UserAInboxId { get; set; }
            public int UserADelayedInboxId { get; set; }
            public int UserAClearedBagId { get; set; }
            public int UserADeletedInboxId { get; set; }
            public int UserADeletedParentBagId { get; set; }
            public int UserAInboxUnderDeletedParentId { get; set; }
            public int UserBId { get; set; }
            public int UserBInboxId { get; set; }
        }

        private static Infrastructure.Element PersistNode(
            TaskContext context,
            IMapper mapper,
            string name,
            ElementType type,
            int? parentId,
            string inboxName = null,
            Status status = Status.New,
            DateTime? initialization = null)
        {
            var domain = new Domain.Element(name, null, null, type, parentId);
            if (!string.IsNullOrEmpty(inboxName))
            {
                domain.SetInboxName(inboxName);
            }
            if (status == Status.Deleted)
            {
                domain.Delete();
            }
            else if (status == Status.Finished)
            {
                domain.Finish(DateTime.Now.AddDays(-5));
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

        private static TestTreeIds SeedTree(TaskContext context, IMapper mapper)
        {
            var root = PersistNode(context, mapper, "root", ElementType.TaskBag, null);
            var userA = PersistNode(context, mapper, UserA, ElementType.User, root.ElementId);
            var mainBag = PersistNode(context, mapper, "Main", ElementType.TaskBag, userA.ElementId);
            var inboxA = PersistNode(context, mapper, "iPawelPC", ElementType.TaskBag, mainBag.ElementId, inboxName: "iPawelPC");
            var delayedInbox = PersistNode(
                context,
                mapper,
                "FutureBag",
                ElementType.TaskBag,
                mainBag.ElementId,
                inboxName: "LaterInbox",
                initialization: DateTime.Now.AddDays(30));
            var clearedBag = PersistNode(context, mapper, "RegularBag", ElementType.TaskBag, mainBag.ElementId, inboxName: null);
            var deletedInbox = PersistNode(context, mapper, "OldInbox", ElementType.TaskBag, mainBag.ElementId, inboxName: "OldInbox", status: Status.Deleted);
            var deletedParent = PersistNode(context, mapper, "DeletedFolder", ElementType.TaskBag, userA.ElementId, status: Status.Deleted);
            var inboxUnderDeleted = PersistNode(context, mapper, "HiddenInbox", ElementType.TaskBag, deletedParent.ElementId, inboxName: "HiddenInbox");

            var userB = PersistNode(context, mapper, UserB, ElementType.User, root.ElementId);
            var inboxB = PersistNode(context, mapper, "GosiaInbox", ElementType.TaskBag, userB.ElementId, inboxName: "GosiaInbox");

            return new TestTreeIds
            {
                RootId = root.ElementId,
                UserAId = userA.ElementId,
                UserAMainBagId = mainBag.ElementId,
                UserAInboxId = inboxA.ElementId,
                UserADelayedInboxId = delayedInbox.ElementId,
                UserAClearedBagId = clearedBag.ElementId,
                UserADeletedInboxId = deletedInbox.ElementId,
                UserADeletedParentBagId = deletedParent.ElementId,
                UserAInboxUnderDeletedParentId = inboxUnderDeleted.ElementId,
                UserBId = userB.ElementId,
                UserBInboxId = inboxB.ElementId
            };
        }

        private static string ExtractJsonStringProperty(object value, string propertyName)
        {
            var json = JsonSerializer.Serialize(value);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.GetProperty(propertyName).GetString();
        }

        [TestMethod]
        public void GetInboxes_ReturnsUserNonDeletedInboxesIncludingDelayedWithPath()
        {
            var (context, _, controller, ids) = CreateTestHarness(UserA);
            using (context)
            {
                var actionResult = controller.GetInboxes();
                var ok = actionResult.Result as OkObjectResult;
                Assert.IsNotNull(ok);
                Assert.AreEqual(StatusCodes.Status200OK, ok.StatusCode);

                var inboxes = ok.Value as List<InboxItem>;
                Assert.IsNotNull(inboxes);
                Assert.AreEqual(2, inboxes.Count);

                // Ordered by InboxName: iPawelPC, LaterInbox
                Assert.AreEqual(ids.UserAInboxId, inboxes[0].ElementId);
                Assert.AreEqual("iPawelPC", inboxes[0].InboxName);
                Assert.AreEqual("iPawelPC", inboxes[0].Name);
                Assert.AreEqual((int)ElementType.TaskBag, inboxes[0].Type);
                Assert.AreEqual("Main / iPawelPC", inboxes[0].Path);

                Assert.AreEqual(ids.UserADelayedInboxId, inboxes[1].ElementId);
                Assert.AreEqual("LaterInbox", inboxes[1].InboxName);
                Assert.AreEqual("Main / FutureBag", inboxes[1].Path);

                // Excludes deleted inbox, inbox under deleted parent, cleared bag, and UserB inbox
                Assert.IsFalse(inboxes.Any(i => i.ElementId == ids.UserADeletedInboxId));
                Assert.IsFalse(inboxes.Any(i => i.ElementId == ids.UserAInboxUnderDeletedParentId));
                Assert.IsFalse(inboxes.Any(i => i.ElementId == ids.UserAClearedBagId));
                Assert.IsFalse(inboxes.Any(i => i.ElementId == ids.UserBInboxId));
            }
        }

        [TestMethod]
        public void GetInboxes_ReturnsEmptyListGracefullyWhenUserHasNoUserNode()
        {
            var (context, _, controller, _) = CreateTestHarness("unknown@example.com");
            using (context)
            {
                var actionResult = controller.GetInboxes();
                var ok = actionResult.Result as OkObjectResult;
                Assert.IsNotNull(ok);

                var inboxes = ok.Value as List<InboxItem>;
                Assert.IsNotNull(inboxes);
                Assert.AreEqual(0, inboxes.Count);
            }
        }

        [TestMethod]
        public void AddToInbox_HappyPath_CreatesTaskAndPersistsExternalMetadata()
        {
            var (context, _, controller, ids) = CreateTestHarness(UserA);
            using (context)
            {
                var detailsJson = "[{\"type\":\"title\",\"children\":[{\"text\":\"Zażółć gęślą jaźń\"}]},{\"type\":\"p\",\"children\":[{\"text\":\"Zadanie utworzone w \"},{\"type\":\"a\",\"url\":\"https://journal.productivitytools.top/List?treeId=15&pageId=842\",\"children\":[{\"text\":\"notatce\"}]},{\"text\":\"\"}]}]";
                var request = new AddToInboxRequest
                {
                    InboxElementId = ids.UserAInboxId,
                    Name = "  Zażółć gęślą jaźń  ",
                    Details = detailsJson,
                    DetailsType = "Slate",
                    ExternalId = "journal:11111111-1111-1111-1111-111111111111",
                    SourceUrl = "https://journal.productivitytools.top/List?treeId=15&pageId=842"
                };

                var result = controller.AddToInbox(request) as OkObjectResult;
                Assert.IsNotNull(result);
                Assert.AreEqual(StatusCodes.Status200OK, result.StatusCode);

                var response = result.Value as AddToInboxResponse;
                Assert.IsNotNull(response);
                Assert.IsTrue(response.ElementId > 0);
                Assert.AreEqual(ids.UserAInboxId, response.ParentId);
                Assert.AreEqual("iPawelPC", response.InboxName);
                Assert.AreEqual((int)Status.New, response.Status);
                Assert.IsFalse(response.AlreadyExisted);

                var saved = context.Element.AsNoTracking().Single(e => e.ElementId == response.ElementId);
                Assert.AreEqual("Zażółć gęślą jaźń", saved.Name);
                Assert.AreEqual(detailsJson, saved.Details);
                Assert.AreEqual("Slate", saved.DetailsType);
                Assert.AreEqual(ElementType.Task, saved.Type);
                Assert.AreEqual(Status.New, saved.Status);
                Assert.AreEqual(ids.UserAInboxId, saved.ParentId);
                Assert.AreEqual(request.ExternalId, saved.ExternalId);
                Assert.AreEqual(request.SourceUrl, saved.SourceUrl);
            }
        }

        [TestMethod]
        public void AddToInbox_DuplicateExternalId_ReturnsExistingWithoutInsertingDuplicate()
        {
            var (context, _, controller, ids) = CreateTestHarness(UserA);
            using (context)
            {
                var request = new AddToInboxRequest
                {
                    InboxElementId = ids.UserAInboxId,
                    Name = "Task 1",
                    Details = "[{\"type\":\"title\",\"children\":[{\"text\":\"Task 1\"}]}]",
                    DetailsType = "Slate",
                    ExternalId = "journal:22222222-2222-2222-2222-222222222222",
                    SourceUrl = "https://journal.productivitytools.top/List?treeId=15&pageId=842"
                };

                var first = (controller.AddToInbox(request) as OkObjectResult)?.Value as AddToInboxResponse;
                Assert.IsNotNull(first);
                Assert.IsFalse(first.AlreadyExisted);

                var second = (controller.AddToInbox(request) as OkObjectResult)?.Value as AddToInboxResponse;
                Assert.IsNotNull(second);
                Assert.IsTrue(second.AlreadyExisted);
                Assert.AreEqual(first.ElementId, second.ElementId);
                Assert.AreEqual(ids.UserAInboxId, second.ParentId);
                Assert.AreEqual("iPawelPC", second.InboxName);
                Assert.AreEqual((int)Status.New, second.Status);

                var count = context.Element.Count(e => e.ExternalId == request.ExternalId);
                Assert.AreEqual(1, count);
            }
        }

        [TestMethod]
        public void AddToInbox_DuplicateExternalIdOwnedByAnotherUser_Returns409Conflict()
        {
            var (context, _, controller, ids) = CreateTestHarness(UserA);
            using (context)
            {
                var externalId = "journal:33333333-3333-3333-3333-333333333333";
                var first = controller.AddToInbox(new AddToInboxRequest
                {
                    InboxElementId = ids.UserAInboxId,
                    Name = "UserA task",
                    ExternalId = externalId
                }) as OkObjectResult;
                Assert.IsNotNull(first);

                SetUserEmail(controller, UserB);
                var conflict = controller.AddToInbox(new AddToInboxRequest
                {
                    InboxElementId = ids.UserBInboxId,
                    Name = "UserB task",
                    ExternalId = externalId
                }) as ConflictObjectResult;

                Assert.IsNotNull(conflict);
                Assert.AreEqual(StatusCodes.Status409Conflict, conflict.StatusCode);
                Assert.AreEqual("EXTERNAL_ID_CONFLICT", ExtractJsonStringProperty(conflict.Value, "code"));
            }
        }

        [TestMethod]
        public void AddToInbox_MissingOrDeletedInbox_Returns404InboxDeleted()
        {
            var (context, _, controller, ids) = CreateTestHarness(UserA);
            using (context)
            {
                // Missing inbox
                var missingResult = controller.AddToInbox(new AddToInboxRequest
                {
                    InboxElementId = 999999,
                    Name = "Task"
                }) as NotFoundObjectResult;
                Assert.IsNotNull(missingResult);
                Assert.AreEqual(StatusCodes.Status404NotFound, missingResult.StatusCode);
                Assert.AreEqual("INBOX_DELETED", ExtractJsonStringProperty(missingResult.Value, "code"));

                // Directly deleted inbox
                var deletedResult = controller.AddToInbox(new AddToInboxRequest
                {
                    InboxElementId = ids.UserADeletedInboxId,
                    Name = "Task"
                }) as NotFoundObjectResult;
                Assert.IsNotNull(deletedResult);
                Assert.AreEqual(StatusCodes.Status404NotFound, deletedResult.StatusCode);
                Assert.AreEqual("INBOX_DELETED", ExtractJsonStringProperty(deletedResult.Value, "code"));

                // Inbox under deleted parent bag
                var deletedAncestorResult = controller.AddToInbox(new AddToInboxRequest
                {
                    InboxElementId = ids.UserAInboxUnderDeletedParentId,
                    Name = "Task"
                }) as NotFoundObjectResult;
                Assert.IsNotNull(deletedAncestorResult);
                Assert.AreEqual(StatusCodes.Status404NotFound, deletedAncestorResult.StatusCode);
                Assert.AreEqual("INBOX_DELETED", ExtractJsonStringProperty(deletedAncestorResult.Value, "code"));
            }
        }

        [TestMethod]
        public void AddToInbox_ClearedInboxName_Returns409InboxCleared()
        {
            var (context, _, controller, ids) = CreateTestHarness(UserA);
            using (context)
            {
                var result = controller.AddToInbox(new AddToInboxRequest
                {
                    InboxElementId = ids.UserAClearedBagId,
                    Name = "Task"
                }) as ConflictObjectResult;

                Assert.IsNotNull(result);
                Assert.AreEqual(StatusCodes.Status409Conflict, result.StatusCode);
                Assert.AreEqual("INBOX_CLEARED", ExtractJsonStringProperty(result.Value, "code"));
            }
        }

        [TestMethod]
        public void AddToInbox_NonOwnedInbox_Returns403Forbidden()
        {
            var (context, _, controller, ids) = CreateTestHarness(UserA);
            using (context)
            {
                var result = controller.AddToInbox(new AddToInboxRequest
                {
                    InboxElementId = ids.UserBInboxId,
                    Name = "Unauthorized task"
                }) as ObjectResult;

                Assert.IsNotNull(result);
                Assert.AreEqual(StatusCodes.Status403Forbidden, result.StatusCode);
                Assert.AreEqual("FORBIDDEN", ExtractJsonStringProperty(result.Value, "code"));

                // Also root node itself is not owned
                var rootResult = controller.AddToInbox(new AddToInboxRequest
                {
                    InboxElementId = ids.RootId,
                    Name = "Root task"
                }) as ObjectResult;
                Assert.IsNotNull(rootResult);
                Assert.AreEqual(StatusCodes.Status403Forbidden, rootResult.StatusCode);
            }
        }

        [TestMethod]
        public void AddToInbox_EmptyName_Returns400BadRequest()
        {
            var (context, _, controller, ids) = CreateTestHarness(UserA);
            using (context)
            {
                var result = controller.AddToInbox(new AddToInboxRequest
                {
                    InboxElementId = ids.UserAInboxId,
                    Name = "   "
                }) as BadRequestObjectResult;

                Assert.IsNotNull(result);
                Assert.AreEqual(StatusCodes.Status400BadRequest, result.StatusCode);
                Assert.AreEqual("INVALID_NAME", ExtractJsonStringProperty(result.Value, "code"));
            }
        }

        [TestMethod]
        public void AddToInbox_NameLongerThan250Chars_TrimsAndTruncatesSafely()
        {
            var (context, _, controller, ids) = CreateTestHarness(UserA);
            using (context)
            {
                var longName = "  " + new string('ą', 300) + "  ";
                var result = controller.AddToInbox(new AddToInboxRequest
                {
                    InboxElementId = ids.UserAInboxId,
                    Name = longName
                }) as OkObjectResult;

                Assert.IsNotNull(result);
                var response = result.Value as AddToInboxResponse;
                Assert.IsNotNull(response);

                var saved = context.Element.AsNoTracking().Single(e => e.ElementId == response.ElementId);
                Assert.AreEqual(250, saved.Name.Length);
                Assert.AreEqual(new string('ą', 250), saved.Name);
                Assert.AreEqual("Slate", saved.DetailsType);
                Assert.IsTrue(saved.Details.Contains("\"type\":\"title\""));
            }
        }

        [TestMethod]
        public void AddToInbox_ConcurrentUniqueIndexRace_RequeriesAndReturnsAlreadyExisted()
        {
            var mapper = CreateMapper();
            var context = CreateInMemoryContext();
            using (context)
            {
                var ids = SeedTree(context, mapper);
                var dateTime = new DateTimePT();
                var repository = new TaskRepository(context, mapper, dateTime);
                var externalId = "journal:44444444-4444-4444-4444-444444444444";

                // Simulate another request inserting the exact same ExternalId right before Commit() fails
                var racingUow = new RaceSimulatingUnitOfWork(context, repository, mapper, ids.UserAInboxId, externalId);
                var commands = new TaskCommands(racingUow, dateTime, mapper);

                var cmdResult = commands.AddToInbox(new AddToInboxRequest
                {
                    InboxElementId = ids.UserAInboxId,
                    Name = "Raced Task",
                    ExternalId = externalId
                }, UserA);

                Assert.AreEqual(AddToInboxOutcome.Success, cmdResult.Outcome);
                Assert.IsTrue(cmdResult.Response.AlreadyExisted);
                Assert.AreEqual(racingUow.InsertedByRaceElementId, cmdResult.Response.ElementId);
                Assert.AreEqual("iPawelPC", cmdResult.Response.InboxName);
                Assert.IsTrue(racingUow.RejectChangesCalled);
            }
        }

        [TestMethod]
        public void TaskController_UnifiedCommands_EnforceOwnershipAndPreserveHttpResponses()
        {
            var (context, _, controller, ids) = CreateTestHarness(UserA);
            using (context)
            {
                // Create a task under UserA's inbox
                var addResult = controller.AddToInbox(new AddToInboxRequest
                {
                    InboxElementId = ids.UserAInboxId,
                    Name = "Controller Task"
                }) as OkObjectResult;
                Assert.IsNotNull(addResult);
                var taskId = ((AddToInboxResponse)addResult.Value).ElementId;

                // Happy path for UserA on all unified TaskController mutation endpoints
                controller.Start(new StartRequest { ElementId = taskId });
                Assert.AreEqual(Status.InProgress, context.Element.AsNoTracking().Single(e => e.ElementId == taskId).Status);

                controller.Finish(new FinishRequest { ElementId = taskId });
                Assert.AreEqual(Status.Finished, context.Element.AsNoTracking().Single(e => e.ElementId == taskId).Status);

                controller.Undone(new UndoneRequest { ElementId = taskId });
                Assert.AreEqual(Status.New, context.Element.AsNoTracking().Single(e => e.ElementId == taskId).Status);

                var futureDate = new DateTime(2027, 3, 10);
                controller.Delay(new DelayItemRequest { ElementId = taskId, InitializationDate = futureDate });
                Assert.AreEqual(futureDate, context.Element.AsNoTracking().Single(e => e.ElementId == taskId).Initialization);

                Assert.IsTrue(controller.ChangeType(new ChangeTypeRequest { ElementId = taskId, Type = "TaskBag" }));
                Assert.AreEqual(ElementType.TaskBag, context.Element.AsNoTracking().Single(e => e.ElementId == taskId).Type);

                controller.SetInboxName(new SetInboxNameRequest { ElementId = taskId, InboxName = "NewInbox" });
                Assert.AreEqual("NewInbox", context.Element.AsNoTracking().Single(e => e.ElementId == taskId).InboxName);

                controller.ClearInboxName(new ClearInboxNameRequest { ElementId = taskId });
                Assert.IsNull(context.Element.AsNoTracking().Single(e => e.ElementId == taskId).InboxName);

                controller.Move(new MoveRequest { ElementIds = new[] { taskId }, Target = ids.UserAMainBagId });
                Assert.AreEqual(ids.UserAMainBagId, context.Element.AsNoTracking().Single(e => e.ElementId == taskId).ParentId);

                controller.Save(new UpdateRequest
                {
                    ElementId = taskId,
                    ParentId = ids.UserAMainBagId,
                    Name = "Updated Controller Task",
                    Details = "[{\"type\":\"title\",\"children\":[{\"text\":\"Updated Controller Task\"}]}]",
                    DetailsType = "Slate"
                });
                Assert.AreEqual("Updated Controller Task", context.Element.AsNoTracking().Single(e => e.ElementId == taskId).Name);

                var removeResult = controller.Remove(new RemoveRequest { ElementId = taskId }) as OkResult;
                Assert.IsNotNull(removeResult);
                Assert.AreEqual(Status.Deleted, context.Element.AsNoTracking().Single(e => e.ElementId == taskId).Status);

                // Cross-user ownership & root/cycle guards now protect TaskController too
                Assert.ThrowsException<UnauthorizedAccessException>(() => controller.Finish(new FinishRequest { ElementId = ids.UserBInboxId }));
                Assert.ThrowsException<UnauthorizedAccessException>(() => controller.Remove(new RemoveRequest { ElementId = ids.UserBInboxId }));
                Assert.ThrowsException<UnauthorizedAccessException>(() => controller.Move(new MoveRequest { ElementIds = new[] { ids.UserBInboxId }, Target = ids.UserAMainBagId }));
                Assert.ThrowsException<InvalidOperationException>(() => controller.Finish(new FinishRequest { ElementId = ids.UserAId }));
                Assert.ThrowsException<InvalidOperationException>(() => controller.Move(new MoveRequest { ElementIds = new[] { ids.UserAMainBagId }, Target = ids.UserAInboxId }));
            }
        }

        [TestMethod]
        public void GetElement_HappyPath_ReturnsOwnedElementWithExpectedFields()
        {
            var (context, _, controller, ids) = CreateTestHarness(UserA);
            using (context)
            {
                var detailsJson = "[{\"type\":\"title\",\"children\":[{\"text\":\"Refreshed Task\"}]},{\"type\":\"p\",\"children\":[{\"text\":\"Updated via MCP\"}]}]";
                var addResult = controller.AddToInbox(new AddToInboxRequest
                {
                    InboxElementId = ids.UserAInboxId,
                    Name = "Refreshed Task",
                    Details = detailsJson,
                    DetailsType = "Slate"
                }) as OkObjectResult;
                Assert.IsNotNull(addResult);
                var taskId = ((AddToInboxResponse)addResult.Value).ElementId;

                var futureDate = new DateTime(2027, 4, 15, 9, 30, 0);
                controller.Start(new StartRequest { ElementId = taskId });
                controller.Delay(new DelayItemRequest { ElementId = taskId, InitializationDate = futureDate });

                var taskActionResult = controller.GetElement(taskId) as OkObjectResult;
                Assert.IsNotNull(taskActionResult);
                Assert.AreEqual(StatusCodes.Status200OK, taskActionResult.StatusCode);

                using (var doc = JsonDocument.Parse(JsonSerializer.Serialize(taskActionResult.Value)))
                {
                    var root = doc.RootElement;
                    Assert.AreEqual(taskId, root.GetProperty("elementId").GetInt32());
                    Assert.AreEqual(ids.UserAInboxId, root.GetProperty("parentId").GetInt32());
                    Assert.AreEqual("Refreshed Task", root.GetProperty("name").GetString());
                    Assert.AreEqual(detailsJson, root.GetProperty("details").GetString());
                    Assert.AreEqual("Slate", root.GetProperty("detailsType").GetString());
                    Assert.AreEqual(JsonValueKind.Null, root.GetProperty("inboxName").ValueKind);
                    Assert.AreEqual("Task", root.GetProperty("type").GetString());
                    Assert.AreEqual("InProgress", root.GetProperty("status").GetString());
                    Assert.AreNotEqual(default(DateTime), root.GetProperty("created").GetDateTime());
                    Assert.AreEqual(futureDate, root.GetProperty("initialization").GetDateTime());
                    Assert.AreNotEqual(JsonValueKind.Null, root.GetProperty("started").ValueKind);
                    Assert.AreEqual(JsonValueKind.Null, root.GetProperty("finished").ValueKind);
                }

                // Inbox bag returns trimmed inboxName and TaskBag type
                var inboxActionResult = controller.GetElement(ids.UserAInboxId) as OkObjectResult;
                Assert.IsNotNull(inboxActionResult);
                using (var doc = JsonDocument.Parse(JsonSerializer.Serialize(inboxActionResult.Value)))
                {
                    var root = doc.RootElement;
                    Assert.AreEqual(ids.UserAInboxId, root.GetProperty("elementId").GetInt32());
                    Assert.AreEqual(ids.UserAMainBagId, root.GetProperty("parentId").GetInt32());
                    Assert.AreEqual("iPawelPC", root.GetProperty("name").GetString());
                    Assert.AreEqual("iPawelPC", root.GetProperty("inboxName").GetString());
                    Assert.AreEqual("TaskBag", root.GetProperty("type").GetString());
                    Assert.AreEqual("New", root.GetProperty("status").GetString());
                }
            }
        }

        [TestMethod]
        public void GetElement_MissingDeletedOrOtherUser_Returns404NotFound()
        {
            var (context, _, controller, ids) = CreateTestHarness(UserA);
            using (context)
            {
                var notFoundIds = new[]
                {
                    0,
                    -5,
                    999999,
                    ids.UserADeletedInboxId,
                    ids.UserAInboxUnderDeletedParentId,
                    ids.UserBInboxId,
                    ids.RootId
                };

                foreach (var id in notFoundIds)
                {
                    var result = controller.GetElement(id) as NotFoundObjectResult;
                    Assert.IsNotNull(result, $"Expected 404 NotFound for elementId={id}");
                    Assert.AreEqual(StatusCodes.Status404NotFound, result.StatusCode);
                    Assert.AreEqual("NOT_FOUND", ExtractJsonStringProperty(result.Value, "code"));
                }
            }
        }

        [TestMethod]
        public void GetElement_MissingEmailClaim_Returns401Unauthorized()
        {
            var (context, _, controller, ids) = CreateTestHarness(authenticatedEmail: null);
            using (context)
            {
                var result = controller.GetElement(ids.UserAInboxId) as UnauthorizedObjectResult;
                Assert.IsNotNull(result);
                Assert.AreEqual(StatusCodes.Status401Unauthorized, result.StatusCode);
                Assert.AreEqual("UNAUTHORIZED", ExtractJsonStringProperty(result.Value, "code"));
            }
        }

        [TestMethod]
        public void MissingEmailClaim_Returns401UnauthorizedForInboxesAndAddToInbox()
        {
            var (context, _, controller, ids) = CreateTestHarness(authenticatedEmail: null);
            using (context)
            {
                var inboxesResult = controller.GetInboxes().Result as UnauthorizedObjectResult;
                Assert.IsNotNull(inboxesResult);
                Assert.AreEqual(StatusCodes.Status401Unauthorized, inboxesResult.StatusCode);

                var addResult = controller.AddToInbox(new AddToInboxRequest
                {
                    InboxElementId = ids.UserAInboxId,
                    Name = "Task"
                }) as UnauthorizedObjectResult;
                Assert.IsNotNull(addResult);
                Assert.AreEqual(StatusCodes.Status401Unauthorized, addResult.StatusCode);
            }
        }

        [TestMethod]
        public void SqlServerQueries_AreParameterizedAndUseVerbatimRecursiveCte()
        {
            var options = new DbContextOptionsBuilder<TaskContext>()
                .UseSqlServer("Server=localhost;Database=Dummy;Trusted_Connection=True;")
                .Options;

            using var context = new TaskContext(options);
            var repo = new TaskRepository(context, CreateMapper(), new DateTimePT());

            var suspiciousEmail = "a' OR '1'='1";
            var inboxesSql = repo.BuildInboxesSqlQuery(suspiciousEmail).ToQueryString();
            Assert.IsTrue(inboxesSql.Contains("WITH UserTree AS"), "Expected recursive CTE in Inboxes SQL:\n" + inboxesSql);
            Assert.IsTrue(inboxesSql.Contains("@p0") || inboxesSql.Contains("@__p_0"), "Expected SQL parameter in Inboxes SQL:\n" + inboxesSql);
            Assert.IsFalse(inboxesSql.Contains("WHERE u.[Name] = 'a' OR '1'='1'"), "Email must never be concatenated directly into SQL");
            Assert.IsFalse(inboxesSql.Contains("FROM (\n"), "CTE must not be wrapped inside a subquery");

            var ownershipSql = repo.BuildOwnershipCheckSqlQuery(42, suspiciousEmail).ToQueryString();
            Assert.IsTrue(ownershipSql.Contains("WITH Ancestors AS"), "Expected recursive CTE in Ownership SQL:\n" + ownershipSql);
            Assert.IsTrue(ownershipSql.Contains("@p0") || ownershipSql.Contains("@__p_0"), "Expected SQL parameter in Ownership SQL:\n" + ownershipSql);
            Assert.IsFalse(ownershipSql.Contains("WHERE ElementId = 42"), "ElementId must be parameterized, not interpolated");
        }

        private class RaceSimulatingUnitOfWork : ITaskUnitOfWork
        {
            private readonly TaskContext _context;
            private readonly IMapper _mapper;
            private readonly int _inboxId;
            private readonly string _externalId;

            public ITaskRepository TaskRepository { get; }
            public ITomatoRepository TomatoRepository => null;
            public int InsertedByRaceElementId { get; private set; }
            public bool RejectChangesCalled { get; private set; }

            public RaceSimulatingUnitOfWork(TaskContext context, ITaskRepository repository, IMapper mapper, int inboxId, string externalId)
            {
                _context = context;
                TaskRepository = repository;
                _mapper = mapper;
                _inboxId = inboxId;
                _externalId = externalId;
            }

            public void Commit()
            {
                // Detach pending entity and insert a competing row with the same ExternalId, then throw DbUpdateException
                RejectChanges();
                var domain = new Domain.Element("Raced Task", null, "Slate", ElementType.Task, _inboxId);
                domain.SetExternalSource(_externalId, null);
                var winner = _mapper.Map<Infrastructure.Element>(domain);
                _context.Element.Add(winner);
                _context.SaveChanges();
                _context.Entry(winner).State = EntityState.Detached;
                InsertedByRaceElementId = winner.ElementId;

                throw new DbUpdateException("Simulated unique index violation UX_Element_ExternalId");
            }

            public void RejectChanges()
            {
                RejectChangesCalled = true;
                foreach (var entry in _context.ChangeTracker.Entries().Where(e => e.State != EntityState.Unchanged).ToList())
                {
                    entry.State = EntityState.Detached;
                }
            }

            public void Dispose() => _context.Dispose();
        }
    }
}
