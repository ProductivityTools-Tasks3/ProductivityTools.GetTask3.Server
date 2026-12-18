using Microsoft.Extensions.Configuration;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.ComponentModel;
using System.IO;
using System.Text;

namespace ProductivityTools.GetTask3.API.Mcp
{
    [McpServerResourceType]
    public class GetTaskMcpResources
    {
        public const string TaskAppResourceUri = "ui://gettask3/task-app.html";
        public const string TaskAppMimeType = "text/html;profile=mcp-app";
        public const string TaskAppHtmlEnvVar = "GETTASK3_APP_HTML";
        public const string TaskAppHtmlConfigKey = "Mcp:TaskAppHtmlPath";
        private const string TaskAppEmbeddedResourceName = "ProductivityTools.GetTask3.API.Mcp.task-app.html";

        private readonly IConfiguration _configuration;

        public GetTaskMcpResources(IConfiguration configuration)
        {
            _configuration = configuration;
        }

        [McpServerResource(
            UriTemplate = TaskAppResourceUri,
            Name = "gettask3_task_app",
            Title = "getTask3",
            MimeType = TaskAppMimeType)]
        [Description("Interactive MCP App UI for viewing, searching, and editing GetTask3 tasks in the side pane.")]
        [McpMeta("ui", JsonValue = """{"prefersBorder":false}""")]
        public ResourceContents GetTaskAppHtml()
        {
            return new TextResourceContents
            {
                Uri = TaskAppResourceUri,
                MimeType = TaskAppMimeType,
                Text = LoadTaskAppHtml(_configuration)
            };
        }

        public static string LoadTaskAppHtml(IConfiguration configuration = null)
        {
            var overridePath = configuration?[TaskAppHtmlConfigKey];
            if (string.IsNullOrWhiteSpace(overridePath))
            {
                overridePath = Environment.GetEnvironmentVariable(TaskAppHtmlEnvVar);
            }

            if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
            {
                return File.ReadAllText(overridePath, Encoding.UTF8);
            }

            var assembly = typeof(GetTaskMcpResources).Assembly;
            using var stream = assembly.GetManifestResourceStream(TaskAppEmbeddedResourceName);
            if (stream == null)
            {
                throw new InvalidOperationException(
                    $"Embedded MCP App resource '{TaskAppEmbeddedResourceName}' was not found in assembly '{assembly.FullName}'.");
            }

            using var reader = new StreamReader(stream, Encoding.UTF8);
            var html = reader.ReadToEnd();
            if (string.IsNullOrWhiteSpace(html))
            {
                throw new InvalidOperationException(
                    $"Embedded MCP App resource '{TaskAppEmbeddedResourceName}' is empty.");
            }

            return html;
        }
    }
}
