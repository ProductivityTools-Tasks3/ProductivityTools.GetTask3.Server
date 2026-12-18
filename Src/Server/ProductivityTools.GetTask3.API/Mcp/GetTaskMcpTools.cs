using Microsoft.Extensions.Configuration;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using ProductivityTools.GetTask3.API.OAuth;
using ProductivityTools.GetTask3.App.Commands;
using ProductivityTools.GetTask3.App.Commands.Models;
using ProductivityTools.GetTask3.App.Queries;
using ProductivityTools.GetTask3.CoreObjects;
using ProductivityTools.GetTask3.CoreObjects.Tomato;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ProductivityTools.GetTask3.API.Mcp
{
    [McpServerToolType]
    public class GetTaskMcpTools
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = true
        };

        private readonly ITaskQueries _queries;
        private readonly IGTaskCommands _commands;
        private readonly IMcpUserContext _userContext;
        private readonly IConfiguration _configuration;

        public GetTaskMcpTools(
            ITaskQueries queries,
            IGTaskCommands commands,
            IMcpUserContext userContext,
            IConfiguration configuration)
        {
            _queries = queries;
            _commands = commands;
            _userContext = userContext;
            _configuration = configuration;
        }

        [McpServerTool(Name = "gettask_get_tree", ReadOnly = true, Idempotent = true)]
        [Description("Returns the user's GetTask3 task and bag hierarchy (with elementId, parentId, name, type, status, inboxName, and nested elements). Call this first to discover bag and task IDs.")]
        public string GetTree(
            [Description("Optional root elementId to return only a subtree (omit for full user tree).")] int? rootElementId = null,
            [Description("Whether to include tasks finished today (default: true).")] bool includeFinishedToday = true,
            [Description("Whether to include delayed tasks whose initialization date is in the future (default: false).")] bool includeDelayed = false)
        {
            _userContext.EnsureScope(OAuthConstants.ScopeRead);
            var tree = _queries.GetUserTree(_userContext.GetUserEmail(), rootElementId, includeFinishedToday, includeDelayed);
            if (tree == null)
            {
                return JsonSerializer.Serialize(new { elements = Array.Empty<object>() }, JsonOptions);
            }
            return JsonSerializer.Serialize(tree, JsonOptions);
        }

        [McpServerTool(Name = "gettask_list_inboxes", ReadOnly = true, Idempotent = true)]
        [Description("Lists all configured GetTask3 inboxes for the user (elementId, inboxName, name, type, path), regardless of delayed initialization dates.")]
        public string ListInboxes()
        {
            _userContext.EnsureScope(OAuthConstants.ScopeRead);
            var inboxes = _queries.GetInboxes(_userContext.GetUserEmail());
            return JsonSerializer.Serialize(new { count = inboxes.Count, inboxes }, JsonOptions);
        }

        [McpServerTool(Name = "gettask_get_task", ReadOnly = true, Idempotent = true)]
        [Description("Reads full details and metadata of a GetTask3 task or bag by elementId, converting Plate/Slate Details JSON to clean Markdown.")]
        public string GetTask(
            [Description("The numeric elementId of the task or bag to read.")] int elementId)
        {
            return JsonSerializer.Serialize(BuildTaskPayload(elementId), JsonOptions);
        }

        [McpServerTool(Name = "gettask_open_task", Title = "getTask3", ReadOnly = true, Idempotent = true)]
        [Description("Opens a GetTask3 task in the interactive side pane, or opens the getTask3 search panel when elementId is omitted. Use this when the user wants to view or edit a task interactively; keep using gettask_get_task for background reads.")]
        [McpMeta("ui", JsonValue = """{"resourceUri":"ui://gettask3/task-app.html"}""")]
        [McpMeta("com.google.antigravity/ui", JsonValue = """{"entrypoints":[{"type":"aux_pane","title":"getTask3","hideFloatingComposer":true}]}""")]
        public CallToolResult OpenTask(
            [Description("Optional numeric elementId of the task or bag to open. Omit to open the search/empty view.")] int? elementId = null)
        {
            if (!elementId.HasValue)
            {
                _userContext.EnsureScope(OAuthConstants.ScopeRead);
                var inboxes = _queries.GetInboxes(_userContext.GetUserEmail());
                var emptyPayload = new JsonObject
                {
                    ["mode"] = "empty",
                    ["task"] = null,
                    ["inboxes"] = JsonSerializer.SerializeToNode(inboxes, JsonOptions)
                };

                var summary = inboxes.Count > 0
                    ? $"Opened getTask3 panel (search view, {inboxes.Count} inbox(es) available)."
                    : "Opened getTask3 panel (search view).";

                return new CallToolResult
                {
                    Content = new List<ContentBlock> { new TextContentBlock { Text = summary } },
                    StructuredContent = JsonSerializer.SerializeToElement(emptyPayload)
                };
            }

            var task = BuildTaskPayload(elementId.Value);
            var taskPayload = new JsonObject
            {
                ["mode"] = "task",
                ["task"] = JsonSerializer.SerializeToNode(task, JsonOptions)
            };

            var location = string.IsNullOrWhiteSpace(task.Path) ? task.Name : task.Path;
            return new CallToolResult
            {
                Content = new List<ContentBlock>
                {
                    new TextContentBlock { Text = $"Opened task #{task.ElementId}: \"{task.Name}\" ({task.Status}, {location})." }
                },
                StructuredContent = JsonSerializer.SerializeToElement(taskPayload)
            };
        }

        private TaskDetailsPayload BuildTaskPayload(int elementId)
        {
            _userContext.EnsureScope(OAuthConstants.ScopeRead);
            var row = _queries.GetElementForUser(elementId, _userContext.GetUserEmail());
            if (row == null)
            {
                throw new KeyNotFoundException($"Element {elementId} was not found.");
            }

            return new TaskDetailsPayload
            {
                ElementId = row.ElementId,
                ParentId = row.ParentId,
                Path = row.Path,
                Name = row.Name,
                Type = ((ElementType)row.Type).ToString(),
                Status = ((Status)row.Status).ToString(),
                InboxName = string.IsNullOrWhiteSpace(row.InboxName) ? null : row.InboxName.Trim(),
                Created = row.Created,
                Initialization = row.Initialization,
                Started = row.Started,
                Finished = row.Finished,
                ExternalId = row.ExternalId,
                SourceUrl = row.SourceUrl,
                Url = BuildTaskUrl(row.ElementId),
                Markdown = SlateMarkdownConverter.ToMarkdown(row.Details, row.Name)
            };
        }

        private sealed class TaskDetailsPayload
        {
            public int ElementId { get; set; }
            public int? ParentId { get; set; }
            public string Path { get; set; }
            public string Name { get; set; }
            public string Type { get; set; }
            public string Status { get; set; }
            public string InboxName { get; set; }
            public DateTime Created { get; set; }
            public DateTime? Initialization { get; set; }
            public DateTime? Started { get; set; }
            public DateTime? Finished { get; set; }
            public string ExternalId { get; set; }
            public string SourceUrl { get; set; }
            public string Url { get; set; }
            public string Markdown { get; set; }
        }

        [McpServerTool(Name = "gettask_search_tasks", ReadOnly = true, Idempotent = true)]
        [Description("Searches GetTask3 tasks and bags by keywords (case- and diacritic-insensitive across name and details text).")]
        public string SearchTasks(
            [Description("Search query (space-separated keywords; all keywords must match).")] string query,
            [Description("Optional bag elementId to restrict search to a subtree.")] int? rootElementId = null,
            [Description("Whether to include finished tasks (default: false).")] bool includeFinished = false,
            [Description("Maximum number of results to return, 1-100 (default: 25).")] int limit = 25)
        {
            _userContext.EnsureScope(OAuthConstants.ScopeRead);
            var result = _queries.SearchElementsForUser(
                _userContext.GetUserEmail(),
                query,
                rootElementId,
                includeFinished,
                limit,
                SlateMarkdownConverter.ExtractPlainText);

            return JsonSerializer.Serialize(new
            {
                totalCount = result.TotalCount,
                count = result.Items.Count,
                items = result.Items.Select(i => new
                {
                    elementId = i.ElementId,
                    parentId = i.ParentId,
                    path = i.Path,
                    name = i.Name,
                    type = i.Type,
                    status = i.Status,
                    inboxName = i.InboxName,
                    created = i.Created,
                    finished = i.Finished,
                    preview = i.Preview,
                    url = BuildTaskUrl(i.ElementId)
                })
            }, JsonOptions);
        }

        [McpServerTool(Name = "gettask_get_last7days_stats", ReadOnly = true, Idempotent = true)]
        [Description("Returns 7-day task completion statistics and active/delayed counts for the user's tree or a specific bag subtree.")]
        public string GetLast7DaysStats(
            [Description("Optional bag elementId to scope statistics to a subtree (omit for all user tasks).")] int? rootElementId = null)
        {
            _userContext.EnsureScope(OAuthConstants.ScopeRead);
            var stats = _queries.GetLast7DaysStatsForUser(_userContext.GetUserEmail(), rootElementId);
            return JsonSerializer.Serialize(new
            {
                rootElementId = stats.RootElementId,
                openCount = stats.OpenCount,
                inProgressCount = stats.InProgressCount,
                delayedCount = stats.DelayedCount,
                finishedLast7DaysCount = stats.FinishedLast7DaysCount,
                finishedByDay = stats.FinishedByDay,
                finishedTasks = stats.FinishedTasks.Select(t => new
                {
                    elementId = t.ElementId,
                    parentId = t.ParentId,
                    path = t.Path,
                    name = t.Name,
                    finished = t.Finished,
                    url = BuildTaskUrl(t.ElementId)
                })
            }, JsonOptions);
        }

        [McpServerTool(Name = "gettask_create_task", Destructive = false)]
        [Description("Creates a new GetTask3 task (or bag when isBag=true) under an inboxElementId or parentId, with optional Markdown details and externalId for idempotency.")]
        public string CreateTask(
            [Description("Task or bag title (trimmed and truncated safely to max 250 characters).")] string name,
            [Description("Optional parent bag/element ID from gettask_get_tree. If omitted along with inboxElementId, attaches under the user's root.")] int? parentId = null,
            [Description("Optional target inbox elementId from gettask_list_inboxes (validates that the target is an active inbox).")] int? inboxElementId = null,
            [Description("Optional task details body in Markdown (headings, paragraphs, single- and multi-level nested lists, code blocks, quotes, bold/italic/code/links).")] string markdown = "",
            [Description("Optional unique externalId (max 128 chars) for idempotent creation.")] string externalId = null,
            [Description("Optional source URL (max 500 chars) linking back to external context.")] string sourceUrl = null,
            [Description("When true, creates a TaskBag folder instead of a Task (default: false).")] bool isBag = false)
        {
            _userContext.EnsureScope(OAuthConstants.ScopeWrite);
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("Task name cannot be empty.", nameof(name));
            }

            var (slateJson, _, resolvedTitle) = SlateMarkdownConverter.FromMarkdown(name.Trim(), markdown);
            var created = _commands.CreateElement(new CreateElementForUserRequest
            {
                Name = resolvedTitle,
                ParentId = parentId,
                InboxElementId = inboxElementId,
                Details = slateJson,
                DetailsType = "Slate",
                ExternalId = externalId,
                SourceUrl = sourceUrl,
                IsBag = isBag
            }, _userContext.GetUserEmail());

            return JsonSerializer.Serialize(new
            {
                elementId = created.ElementId,
                parentId = created.ParentId,
                inboxName = created.InboxName,
                name = created.Name,
                type = created.Type,
                status = created.Status,
                alreadyExisted = created.AlreadyExisted,
                url = BuildTaskUrl(created.ElementId)
            }, JsonOptions);
        }

        [McpServerTool(Name = "gettask_update_task", Destructive = true)]
        [Description("Updates a task or bag's title and/or replaces its full Markdown details. If markdown is omitted, updates only the title while preserving existing details body blocks. Prefer gettask_append_to_task when adding notes to existing details.")]
        public string UpdateTask(
            [Description("The numeric elementId of the task or bag.")] int elementId,
            [Description("Optional updated title (omit to keep current title).")] string name = null,
            [Description("Optional replacement details body in Markdown (omit to keep existing body blocks untouched).")] string markdown = null)
        {
            _userContext.EnsureScope(OAuthConstants.ScopeWrite);
            if (name == null && markdown == null)
            {
                throw new ArgumentException("At least one of name or markdown must be provided.");
            }

            var updated = _commands.Update(
                elementId,
                name,
                (resolvedName, existingDetails) => markdown != null
                    ? SlateMarkdownConverter.FromMarkdown(resolvedName, markdown).SlateJson
                    : SlateMarkdownConverter.UpdateTitleOnly(existingDetails, resolvedName),
                _userContext.GetUserEmail());

            return JsonSerializer.Serialize(new
            {
                elementId = updated.ElementId,
                parentId = updated.ParentId,
                name = updated.Name,
                type = updated.Type,
                status = updated.Status,
                url = BuildTaskUrl(updated.ElementId),
                updated = true
            }, JsonOptions);
        }

        [McpServerTool(Name = "gettask_append_to_task", Destructive = false)]
        [Description("Safely appends Markdown blocks to the end of an existing task's Details WITHOUT altering existing title, links (e.g. Journal back-links), tables, or rich formatting.")]
        public string AppendToTask(
            [Description("The numeric elementId of the task or bag.")] int elementId,
            [Description("Markdown content to append to the task details.")] string markdown)
        {
            _userContext.EnsureScope(OAuthConstants.ScopeWrite);
            if (string.IsNullOrWhiteSpace(markdown))
            {
                throw new ArgumentException("Markdown content to append cannot be empty.", nameof(markdown));
            }

            var updated = _commands.Update(
                elementId,
                name: null,
                (resolvedName, existingDetails) => SlateMarkdownConverter.AppendMarkdown(existingDetails, resolvedName, markdown).SlateJson,
                _userContext.GetUserEmail());

            return JsonSerializer.Serialize(new
            {
                elementId = updated.ElementId,
                parentId = updated.ParentId,
                name = updated.Name,
                url = BuildTaskUrl(updated.ElementId),
                updated = true
            }, JsonOptions);
        }

        [McpServerTool(Name = "gettask_start_task", Destructive = false, Idempotent = true)]
        [Description("Marks an owned task as InProgress and records its start timestamp.")]
        public string StartTask(
            [Description("The numeric elementId of the task to start.")] int elementId)
        {
            _userContext.EnsureScope(OAuthConstants.ScopeWrite);
            var updated = _commands.Start(elementId, _userContext.GetUserEmail());
            return JsonSerializer.Serialize(new { elementId = updated.ElementId, name = updated.Name, status = updated.Status, started = updated.Started }, JsonOptions);
        }

        [McpServerTool(Name = "gettask_finish_task", Destructive = false, Idempotent = true)]
        [Description("Marks an owned task as Finished (cannot be called on the user's root node).")]
        public string FinishTask(
            [Description("The numeric elementId of the task to mark finished.")] int elementId)
        {
            _userContext.EnsureScope(OAuthConstants.ScopeWrite);
            var updated = _commands.Finish(elementId, _userContext.GetUserEmail());
            return JsonSerializer.Serialize(new { elementId = updated.ElementId, name = updated.Name, status = updated.Status, finished = updated.Finished }, JsonOptions);
        }

        [McpServerTool(Name = "gettask_undone_task", Destructive = false, Idempotent = true)]
        [Description("Reopens a finished task back to New status and clears its finished timestamp.")]
        public string UndoneTask(
            [Description("The numeric elementId of the task to reopen.")] int elementId)
        {
            _userContext.EnsureScope(OAuthConstants.ScopeWrite);
            var updated = _commands.Undone(elementId, _userContext.GetUserEmail());
            return JsonSerializer.Serialize(new { elementId = updated.ElementId, name = updated.Name, status = updated.Status }, JsonOptions);
        }

        [McpServerTool(Name = "gettask_delay_task", Destructive = false, Idempotent = true)]
        [Description("Delays an owned task until a future initialization date (ISO format yyyy-MM-dd or ISO datetime).")]
        public string DelayTask(
            [Description("The numeric elementId of the task to delay.")] int elementId,
            [Description("Target initialization date in ISO format (e.g. '2026-12-20' or '2026-12-20T09:00:00').")] string initializationDate)
        {
            _userContext.EnsureScope(OAuthConstants.ScopeWrite);
            if (string.IsNullOrWhiteSpace(initializationDate) ||
                !DateTime.TryParse(initializationDate, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedDate))
            {
                throw new ArgumentException("Valid ISO initializationDate (e.g. yyyy-MM-dd) is required.", nameof(initializationDate));
            }

            var updated = _commands.Delay(elementId, parsedDate, _userContext.GetUserEmail());
            return JsonSerializer.Serialize(new { elementId = updated.ElementId, name = updated.Name, initialization = updated.Initialization }, JsonOptions);
        }

        [McpServerTool(Name = "gettask_move_task", Destructive = false, Idempotent = true)]
        [Description("Moves an owned task or bag under a different owned parent bag/element. Prevents moving the root user node, moving onto self, or creating cycles.")]
        public string MoveTask(
            [Description("The numeric elementId of the task or bag to move.")] int elementId,
            [Description("The numeric elementId of the destination parent bag/element.")] int targetParentId)
        {
            _userContext.EnsureScope(OAuthConstants.ScopeWrite);
            var updated = _commands.Move(elementId, targetParentId, _userContext.GetUserEmail());
            return JsonSerializer.Serialize(new
            {
                elementId = updated.ElementId,
                previousParentId = updated.PreviousParentId,
                parentId = updated.ParentId,
                name = updated.Name,
                moved = true
            }, JsonOptions);
        }

        [McpServerTool(Name = "gettask_remove_task", Destructive = true, Idempotent = true)]
        [Description("Soft-deletes an owned task or bag (Status = Deleted). Cannot delete the user's root node.")]
        public string RemoveTask(
            [Description("The numeric elementId of the task or bag to remove.")] int elementId)
        {
            _userContext.EnsureScope(OAuthConstants.ScopeWrite);
            var updated = _commands.Remove(elementId, _userContext.GetUserEmail());
            return JsonSerializer.Serialize(new { elementId = updated.ElementId, name = updated.Name, status = updated.Status, removed = true }, JsonOptions);
        }

        [McpServerTool(Name = "gettask_change_type", Destructive = false, Idempotent = true)]
        [Description("Changes an owned element's type between 'Task', 'TaskBag', and 'TaskList' (cannot modify the user's root node or set type to User).")]
        public string ChangeType(
            [Description("The numeric elementId of the element.")] int elementId,
            [Description("New element type: 'Task', 'TaskBag', or 'TaskList'.")] string type)
        {
            _userContext.EnsureScope(OAuthConstants.ScopeWrite);
            if (!Enum.TryParse<ElementType>(type, ignoreCase: true, out var parsedType))
            {
                throw new ArgumentException("Type must be one of: 'Task', 'TaskBag', 'TaskList'.", nameof(type));
            }

            var updated = _commands.ChangeType(elementId, parsedType, _userContext.GetUserEmail());
            return JsonSerializer.Serialize(new { elementId = updated.ElementId, name = updated.Name, type = updated.Type }, JsonOptions);
        }

        [McpServerTool(Name = "gettask_set_inbox_name", Destructive = false, Idempotent = true)]
        [Description("Assigns or renames the InboxName on an owned GetTask3 element so it acts as a quick-add inbox.")]
        public string SetInboxName(
            [Description("The numeric elementId of the bag or element.")] int elementId,
            [Description("Non-empty inbox name (max 100 characters).")] string inboxName)
        {
            _userContext.EnsureScope(OAuthConstants.ScopeWrite);
            var updated = _commands.SetInboxName(elementId, inboxName, _userContext.GetUserEmail());
            return JsonSerializer.Serialize(new { elementId = updated.ElementId, name = updated.Name, inboxName = updated.InboxName }, JsonOptions);
        }

        [McpServerTool(Name = "gettask_clear_inbox_name", Destructive = false, Idempotent = true)]
        [Description("Removes the InboxName from an owned GetTask3 element so it is no longer listed as an inbox.")]
        public string ClearInboxName(
            [Description("The numeric elementId of the inbox element to clear.")] int elementId)
        {
            _userContext.EnsureScope(OAuthConstants.ScopeWrite);
            var updated = _commands.ClearInboxName(elementId, _userContext.GetUserEmail());
            return JsonSerializer.Serialize(new { elementId = updated.ElementId, name = updated.Name, inboxName = (string)null, cleared = true }, JsonOptions);
        }

        private string BuildTaskUrl(int elementId)
        {
            var webBase = (_configuration["GetTask3:WebBaseUrl"] ?? "https://pt-tasks.web.app").TrimEnd('/');
            return $"{webBase}/?task={elementId}";
        }
    }
}
