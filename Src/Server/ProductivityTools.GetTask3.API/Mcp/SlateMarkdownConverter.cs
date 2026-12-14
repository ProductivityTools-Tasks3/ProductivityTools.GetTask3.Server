using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ProductivityTools.GetTask3.API.Mcp
{
    /// <summary>
    /// Converts between GetTask3's Plate/Slate JSON AST (Block 0 = title, body blocks = p/h1-h6/ul/ol/blockquote/code_block)
    /// and Markdown/PlainText so AI agents can read, create, update, and safely append to task details.
    /// </summary>
    public static class SlateMarkdownConverter
    {
        private static readonly JsonSerializerOptions CompactJsonOptions = new JsonSerializerOptions
        {
            WriteIndented = false
        };

        private static readonly Regex HeadingRegex = new Regex(@"^(#{1,6})\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex UnorderedListRegex = new Regex(@"^([ \t]*)[-*+]\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex OrderedListRegex = new Regex(@"^([ \t]*)\d+\.\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex BlockquoteRegex = new Regex(@"^>\s?(.*)$", RegexOptions.Compiled);
        private static readonly Regex InlineTokenRegex = new Regex(
            @"`([^`]+)`|\[([^\]]+)\]\((https?://[^\s)]+)\)|\*\*([^*]+)\*\*|~~([^~]+)~~|\*([^*]+)\*",
            RegexOptions.Compiled);

        private static readonly HashSet<string> BlockTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "p", "paragraph", "title", "h1", "h2", "h3", "h4", "h5", "h6",
            "ul", "ol", "li", "lic", "tr", "table", "blockquote",
            "code_block", "code-block", "code_line", "check_item", "todo", "action_item"
        };

        public static string ToMarkdown(string slateContentJson, string fallbackPlainText = null)
        {
            if (string.IsNullOrWhiteSpace(slateContentJson))
            {
                return fallbackPlainText ?? string.Empty;
            }

            try
            {
                using var doc = JsonDocument.Parse(slateContentJson);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    return !string.IsNullOrWhiteSpace(fallbackPlainText) ? fallbackPlainText : slateContentJson;
                }

                var blocks = new List<string>();
                foreach (var node in doc.RootElement.EnumerateArray())
                {
                    var rendered = RenderBlockToMarkdown(node, listDepth: 0);
                    if (rendered != null)
                    {
                        blocks.Add(rendered);
                    }
                }

                return string.Join("\n\n", blocks).Trim();
            }
            catch
            {
                return !string.IsNullOrWhiteSpace(fallbackPlainText) ? fallbackPlainText : slateContentJson;
            }
        }

        public static string ExtractTitle(string slateContentJson, string fallbackName = null)
        {
            if (!string.IsNullOrWhiteSpace(slateContentJson))
            {
                try
                {
                    using var doc = JsonDocument.Parse(slateContentJson);
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var node in doc.RootElement.EnumerateArray())
                        {
                            var type = GetNodeType(node);
                            if (type == "title" || type == "h1" || type == "headingone")
                            {
                                var text = ExtractInlinePlainText(node).Trim();
                                if (!string.IsNullOrEmpty(text))
                                {
                                    return text;
                                }
                            }
                        }

                        var first = doc.RootElement.EnumerateArray().FirstOrDefault();
                        if (first.ValueKind == JsonValueKind.Object)
                        {
                            var firstText = ExtractInlinePlainText(first).Trim();
                            if (!string.IsNullOrEmpty(firstText))
                            {
                                return firstText;
                            }
                        }
                    }
                }
                catch
                {
                    // Fall back to element name
                }
            }

            return string.IsNullOrWhiteSpace(fallbackName) ? "Task" : fallbackName.Trim();
        }

        public static string ExtractPlainText(string slateContentJson)
        {
            if (string.IsNullOrWhiteSpace(slateContentJson))
            {
                return string.Empty;
            }

            try
            {
                using var doc = JsonDocument.Parse(slateContentJson);
                var lines = new List<string>();
                var currentLine = new StringBuilder();

                void FlushLine()
                {
                    lines.Add(currentLine.ToString().TrimEnd());
                    currentLine.Clear();
                }

                void Process(JsonElement node)
                {
                    if (node.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var child in node.EnumerateArray())
                        {
                            Process(child);
                        }
                        return;
                    }

                    if (node.ValueKind != JsonValueKind.Object)
                    {
                        return;
                    }

                    if (node.TryGetProperty("text", out var textProp) && textProp.ValueKind == JsonValueKind.String)
                    {
                        currentLine.Append(textProp.GetString());
                    }

                    var type = GetNodeType(node);
                    if (node.TryGetProperty("children", out var childrenProp) && childrenProp.ValueKind == JsonValueKind.Array)
                    {
                        bool isBlock = BlockTypes.Contains(type);
                        bool isTableCell = type == "td" || type == "th" || type == "table-cell";

                        foreach (var child in childrenProp.EnumerateArray())
                        {
                            Process(child);
                            if (isTableCell)
                            {
                                currentLine.Append(' ');
                            }
                        }

                        if (isBlock)
                        {
                            FlushLine();
                        }
                    }
                }

                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var node in doc.RootElement.EnumerateArray())
                    {
                        Process(node);
                        FlushLine();
                    }
                }
                else
                {
                    Process(doc.RootElement);
                    FlushLine();
                }

                var result = new List<string>();
                bool previousEmpty = false;
                foreach (var line in lines)
                {
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        if (!previousEmpty && result.Count > 0)
                        {
                            result.Add(string.Empty);
                            previousEmpty = true;
                        }
                    }
                    else
                    {
                        result.Add(line);
                        previousEmpty = false;
                    }
                }

                return string.Join("\n", result).Trim();
            }
            catch
            {
                return slateContentJson.Trim();
            }
        }

        public static (string SlateJson, string PlainText, string ResolvedTitle) FromMarkdown(string title, string markdown)
        {
            var normalizedBody = (markdown ?? string.Empty).Replace("\r\n", "\n");
            var resolvedTitle = string.IsNullOrWhiteSpace(title) ? null : title.Trim();

            // If caller didn't specify a separate title, lift a leading '# Title' heading if present
            if (resolvedTitle == null)
            {
                var lines = normalizedBody.Split('\n');
                int firstNonEmptyIdx = Array.FindIndex(lines, l => !string.IsNullOrWhiteSpace(l));
                if (firstNonEmptyIdx >= 0)
                {
                    var match = HeadingRegex.Match(lines[firstNonEmptyIdx].Trim());
                    if (match.Success && match.Groups[1].Value.Length == 1)
                    {
                        resolvedTitle = match.Groups[2].Value.Trim();
                        normalizedBody = string.Join("\n", lines.Skip(firstNonEmptyIdx + 1));
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(resolvedTitle))
            {
                resolvedTitle = "Task";
            }

            var root = new JsonArray
            {
                CreateElement("title", new JsonArray { CreateTextLeaf(resolvedTitle) })
            };

            var bodyBlocks = ParseMarkdownBlocks(normalizedBody);
            if (bodyBlocks.Count == 0)
            {
                root.Add(CreateElement("p", new JsonArray { CreateTextLeaf(string.Empty) }));
            }
            else
            {
                foreach (var block in bodyBlocks)
                {
                    root.Add(block);
                }
            }

            var slateJson = root.ToJsonString(CompactJsonOptions);
            var plainText = ExtractPlainText(slateJson);
            return (slateJson, plainText, resolvedTitle);
        }

        public static string UpdateTitleOnly(string existingSlateJson, string newTitle)
        {
            var safeTitle = string.IsNullOrWhiteSpace(newTitle) ? "Task" : newTitle.Trim();
            JsonArray root = null;
            if (!string.IsNullOrWhiteSpace(existingSlateJson))
            {
                try
                {
                    root = JsonNode.Parse(existingSlateJson) as JsonArray;
                }
                catch
                {
                    root = null;
                }
            }

            var titleBlock = CreateElement("title", new JsonArray { CreateTextLeaf(safeTitle) });
            if (root == null || root.Count == 0)
            {
                return new JsonArray
                {
                    titleBlock,
                    CreateElement("p", new JsonArray { CreateTextLeaf(string.Empty) })
                }.ToJsonString(CompactJsonOptions);
            }

            if (root[0] is JsonObject firstObj &&
                string.Equals(firstObj["type"]?.GetValue<string>(), "title", StringComparison.OrdinalIgnoreCase))
            {
                root[0] = titleBlock;
            }
            else
            {
                root.Insert(0, titleBlock);
            }

            return root.ToJsonString(CompactJsonOptions);
        }

        public static (string SlateJson, string PlainText) AppendMarkdown(
            string existingSlateJson,
            string fallbackTitle,
            string markdownToAppend)
        {
            JsonArray root = null;
            if (!string.IsNullOrWhiteSpace(existingSlateJson))
            {
                try
                {
                    root = JsonNode.Parse(existingSlateJson) as JsonArray;
                }
                catch
                {
                    root = null;
                }
            }

            if (root == null)
            {
                var (initialJson, _, _) = FromMarkdown(fallbackTitle, existingSlateJson ?? string.Empty);
                root = JsonNode.Parse(initialJson) as JsonArray ?? new JsonArray();
            }

            // Drop a single trailing empty paragraph so appended text flows naturally
            if (root.Count > 1 && IsEmptyParagraph(root[root.Count - 1]))
            {
                root.RemoveAt(root.Count - 1);
            }

            var appendedBlocks = ParseMarkdownBlocks((markdownToAppend ?? string.Empty).Replace("\r\n", "\n"));
            foreach (var block in appendedBlocks)
            {
                root.Add(block);
            }

            if (root.Count == 0)
            {
                root.Add(CreateElement("title", new JsonArray { CreateTextLeaf(string.IsNullOrWhiteSpace(fallbackTitle) ? "Task" : fallbackTitle.Trim()) }));
                root.Add(CreateElement("p", new JsonArray { CreateTextLeaf(string.Empty) }));
            }

            var slateJson = root.ToJsonString(CompactJsonOptions);
            var plainText = ExtractPlainText(slateJson);
            return (slateJson, plainText);
        }

        private static bool IsEmptyParagraph(JsonNode node)
        {
            if (node is not JsonObject obj)
            {
                return false;
            }

            var type = obj["type"]?.GetValue<string>()?.ToLowerInvariant();
            if (type != "p" && type != "paragraph")
            {
                return false;
            }

            if (obj["children"] is not JsonArray children || children.Count != 1)
            {
                return false;
            }

            if (children[0] is not JsonObject leaf || leaf["text"] == null)
            {
                return false;
            }

            return string.IsNullOrEmpty(leaf["text"]?.GetValue<string>());
        }

        private static List<JsonObject> ParseMarkdownBlocks(string markdown)
        {
            var blocks = new List<JsonObject>();
            if (string.IsNullOrWhiteSpace(markdown))
            {
                return blocks;
            }

            var lines = markdown.Split('\n');
            int i = 0;

            while (i < lines.Length)
            {
                var line = lines[i];
                if (string.IsNullOrWhiteSpace(line))
                {
                    i++;
                    continue;
                }

                // Fenced code block
                if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    i++;
                    var codeLines = new JsonArray();
                    while (i < lines.Length && !lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal))
                    {
                        codeLines.Add(CreateElement("code_line", new JsonArray { CreateTextLeaf(lines[i]) }));
                        i++;
                    }
                    if (i < lines.Length)
                    {
                        i++; // consume closing fence
                    }
                    if (codeLines.Count == 0)
                    {
                        codeLines.Add(CreateElement("code_line", new JsonArray { CreateTextLeaf(string.Empty) }));
                    }
                    blocks.Add(CreateElement("code_block", codeLines));
                    continue;
                }

                // Heading
                var headingMatch = HeadingRegex.Match(line.Trim());
                if (headingMatch.Success)
                {
                    int level = headingMatch.Groups[1].Value.Length;
                    blocks.Add(CreateElement($"h{level}", ParseInlineMarkdown(headingMatch.Groups[2].Value.Trim())));
                    i++;
                    continue;
                }

                // Unordered or ordered list (including multi-level nested lists and mixed ul/ol nesting)
                if (TryMatchListLine(line, out _, out _, out _))
                {
                    var listBlocks = ParseListBlocks(lines, ref i);
                    blocks.AddRange(listBlocks);
                    continue;
                }

                // Blockquote
                if (BlockquoteRegex.IsMatch(line))
                {
                    var quoteLines = new List<string>();
                    while (i < lines.Length)
                    {
                        var m = BlockquoteRegex.Match(lines[i]);
                        if (!m.Success)
                        {
                            break;
                        }
                        quoteLines.Add(m.Groups[1].Value);
                        i++;
                    }
                    blocks.Add(CreateElement("blockquote", ParseInlineMarkdown(string.Join("\n", quoteLines))));
                    continue;
                }

                // Regular paragraph (each non-empty line becomes a paragraph to preserve explicit line breaks)
                blocks.Add(CreateElement("p", ParseInlineMarkdown(line)));
                i++;
            }

            return blocks;
        }

        private sealed class ListLevel
        {
            public ListLevel(int indent, string listType, JsonObject listNode, JsonArray items, JsonObject lastItem)
            {
                Indent = indent;
                ListType = listType;
                ListNode = listNode;
                Items = items;
                LastItem = lastItem;
            }

            public int Indent { get; }
            public string ListType { get; }
            public JsonObject ListNode { get; }
            public JsonArray Items { get; }
            public JsonObject LastItem { get; set; }
        }

        private static int ComputeIndentWidth(string rawIndent)
        {
            int width = 0;
            foreach (char c in rawIndent)
            {
                width += c == '\t' ? 4 : 1;
            }
            return width;
        }

        private static bool TryMatchListLine(string line, out int indent, out string listType, out string content)
        {
            var unorderedMatch = UnorderedListRegex.Match(line);
            if (unorderedMatch.Success)
            {
                indent = ComputeIndentWidth(unorderedMatch.Groups[1].Value);
                listType = "ul";
                content = unorderedMatch.Groups[2].Value;
                return true;
            }

            var orderedMatch = OrderedListRegex.Match(line);
            if (orderedMatch.Success)
            {
                indent = ComputeIndentWidth(orderedMatch.Groups[1].Value);
                listType = "ol";
                content = orderedMatch.Groups[2].Value;
                return true;
            }

            indent = 0;
            listType = null;
            content = null;
            return false;
        }

        private static List<JsonObject> ParseListBlocks(string[] lines, ref int index)
        {
            var resultBlocks = new List<JsonObject>();
            var stack = new List<ListLevel>();

            while (index < lines.Length)
            {
                if (string.IsNullOrWhiteSpace(lines[index]))
                {
                    // Allow blank lines inside a list only when followed by a nested item deeper than the root level
                    if (stack.Count > 0)
                    {
                        int lookahead = index + 1;
                        while (lookahead < lines.Length && string.IsNullOrWhiteSpace(lines[lookahead]))
                        {
                            lookahead++;
                        }
                        if (lookahead < lines.Length &&
                            TryMatchListLine(lines[lookahead], out int nextIndent, out _, out _) &&
                            nextIndent > stack[0].Indent)
                        {
                            index = lookahead;
                            continue;
                        }
                    }
                    break;
                }

                if (!TryMatchListLine(lines[index], out int indent, out string listType, out string itemText))
                {
                    break;
                }

                var lic = CreateElement("lic", ParseInlineMarkdown(itemText));
                var li = CreateElement("li", new JsonArray { lic });

                if (stack.Count == 0)
                {
                    var items = new JsonArray { li };
                    var rootList = CreateElement(listType, items);
                    resultBlocks.Add(rootList);
                    stack.Add(new ListLevel(indent, listType, rootList, items, li));
                    index++;
                    continue;
                }

                while (stack.Count > 1 && stack[stack.Count - 1].Indent > indent)
                {
                    stack.RemoveAt(stack.Count - 1);
                }

                var top = stack[stack.Count - 1];

                if (indent > top.Indent)
                {
                    // Nest under top.LastItem (Plate structure: li -> [lic, ul/ol])
                    var parentChildren = (JsonArray)top.LastItem["children"];
                    JsonObject existingSublist = null;
                    if (parentChildren.Count > 1 &&
                        parentChildren[parentChildren.Count - 1] is JsonObject trailingChild &&
                        string.Equals(trailingChild["type"]?.GetValue<string>(), listType, StringComparison.OrdinalIgnoreCase))
                    {
                        existingSublist = trailingChild;
                    }

                    if (existingSublist != null)
                    {
                        var subItems = (JsonArray)existingSublist["children"];
                        subItems.Add(li);
                        stack.Add(new ListLevel(indent, listType, existingSublist, subItems, li));
                    }
                    else
                    {
                        var subItems = new JsonArray { li };
                        var sublist = CreateElement(listType, subItems);
                        parentChildren.Add(sublist);
                        stack.Add(new ListLevel(indent, listType, sublist, subItems, li));
                    }
                }
                else if (string.Equals(top.ListType, listType, StringComparison.OrdinalIgnoreCase))
                {
                    top.Items.Add(li);
                    top.LastItem = li;
                }
                else if (stack.Count == 1)
                {
                    // Switched list type (ul <-> ol) at top level: start a new sibling list block
                    var items = new JsonArray { li };
                    var newRootList = CreateElement(listType, items);
                    resultBlocks.Add(newRootList);
                    stack[0] = new ListLevel(indent, listType, newRootList, items, li);
                }
                else
                {
                    // Switched list type at a nested level: attach sibling sublist under parent li
                    stack.RemoveAt(stack.Count - 1);
                    var parent = stack[stack.Count - 1];
                    var parentChildren = (JsonArray)parent.LastItem["children"];
                    var subItems = new JsonArray { li };
                    var sublist = CreateElement(listType, subItems);
                    parentChildren.Add(sublist);
                    stack.Add(new ListLevel(indent, listType, sublist, subItems, li));
                }

                index++;
            }

            return resultBlocks;
        }

        private static JsonArray ParseInlineMarkdown(string text)
        {
            var children = new JsonArray();
            if (string.IsNullOrEmpty(text))
            {
                children.Add(CreateTextLeaf(string.Empty));
                return children;
            }

            int lastIndex = 0;
            foreach (Match match in InlineTokenRegex.Matches(text))
            {
                if (match.Index > lastIndex)
                {
                    children.Add(CreateTextLeaf(text.Substring(lastIndex, match.Index - lastIndex)));
                }

                if (match.Groups[1].Success)
                {
                    children.Add(CreateTextLeaf(match.Groups[1].Value, code: true));
                }
                else if (match.Groups[2].Success && match.Groups[3].Success)
                {
                    var link = new JsonObject
                    {
                        ["type"] = "a",
                        ["url"] = match.Groups[3].Value,
                        ["children"] = new JsonArray { CreateTextLeaf(match.Groups[2].Value) }
                    };
                    children.Add(link);
                }
                else if (match.Groups[4].Success)
                {
                    children.Add(CreateTextLeaf(match.Groups[4].Value, bold: true));
                }
                else if (match.Groups[5].Success)
                {
                    children.Add(CreateTextLeaf(match.Groups[5].Value, strikethrough: true));
                }
                else if (match.Groups[6].Success)
                {
                    children.Add(CreateTextLeaf(match.Groups[6].Value, italic: true));
                }

                lastIndex = match.Index + match.Length;
            }

            if (lastIndex < text.Length)
            {
                children.Add(CreateTextLeaf(text.Substring(lastIndex)));
            }

            if (children.Count == 0)
            {
                children.Add(CreateTextLeaf(string.Empty));
            }

            return children;
        }

        private static JsonObject CreateElement(string type, JsonArray children)
        {
            return new JsonObject
            {
                ["type"] = type,
                ["children"] = children
            };
        }

        private static JsonObject CreateTextLeaf(
            string text,
            bool bold = false,
            bool italic = false,
            bool strikethrough = false,
            bool code = false)
        {
            var leaf = new JsonObject
            {
                ["text"] = text ?? string.Empty
            };
            if (bold) leaf["bold"] = true;
            if (italic) leaf["italic"] = true;
            if (strikethrough) leaf["strikethrough"] = true;
            if (code) leaf["code"] = true;
            return leaf;
        }

        private static string GetNodeType(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object &&
                element.TryGetProperty("type", out var typeProp) &&
                typeProp.ValueKind == JsonValueKind.String)
            {
                return typeProp.GetString()?.ToLowerInvariant() ?? string.Empty;
            }
            return string.Empty;
        }

        private static string RenderBlockToMarkdown(JsonElement element, int listDepth)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (element.TryGetProperty("text", out _))
            {
                return RenderInlineToMarkdown(element);
            }

            var type = GetNodeType(element);
            bool hasChildren = element.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array;

            switch (type)
            {
                case "title":
                case "h1":
                case "headingone":
                    return $"# {RenderChildrenInline(children, hasChildren).Trim()}";
                case "h2":
                case "headingtwo":
                    return $"## {RenderChildrenInline(children, hasChildren).Trim()}";
                case "h3":
                case "headingthree":
                    return $"### {RenderChildrenInline(children, hasChildren).Trim()}";
                case "h4":
                    return $"#### {RenderChildrenInline(children, hasChildren).Trim()}";
                case "h5":
                    return $"##### {RenderChildrenInline(children, hasChildren).Trim()}";
                case "h6":
                    return $"###### {RenderChildrenInline(children, hasChildren).Trim()}";

                case "p":
                case "paragraph":
                    return RenderChildrenInline(children, hasChildren);

                case "blockquote":
                {
                    var inner = RenderChildrenInline(children, hasChildren);
                    var lines = inner.Split('\n').Select(l => $"> {l}");
                    return string.Join("\n", lines);
                }

                case "code_block":
                case "code-block":
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("```");
                    if (hasChildren)
                    {
                        foreach (var child in children.EnumerateArray())
                        {
                            sb.AppendLine(ExtractInlinePlainText(child));
                        }
                    }
                    sb.Append("```");
                    return sb.ToString();
                }

                case "ul":
                case "unorderedlist":
                    return RenderListToMarkdown(children, hasChildren, ordered: false, listDepth);

                case "ol":
                case "orderedlist":
                    return RenderListToMarkdown(children, hasChildren, ordered: true, listDepth);

                case "check_item":
                case "todo":
                case "action_item":
                {
                    bool isChecked = element.TryGetProperty("checked", out var checkedProp) && checkedProp.ValueKind == JsonValueKind.True;
                    return $"- [{(isChecked ? "x" : " ")}] {RenderChildrenInline(children, hasChildren).Trim()}";
                }

                case "img":
                case "image":
                {
                    string src = null;
                    if (element.TryGetProperty("url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String)
                        src = urlProp.GetString();
                    else if (element.TryGetProperty("src", out var srcProp) && srcProp.ValueKind == JsonValueKind.String)
                        src = srcProp.GetString();
                    return string.IsNullOrWhiteSpace(src) ? null : $"![image]({src})";
                }

                case "table":
                    return RenderTableToMarkdown(children, hasChildren);

                default:
                    return hasChildren ? RenderChildrenInline(children, hasChildren) : null;
            }
        }

        private static string RenderListToMarkdown(JsonElement children, bool hasChildren, bool ordered, int listDepth)
        {
            if (!hasChildren)
            {
                return string.Empty;
            }

            var lines = new List<string>();
            var indent = new string(' ', listDepth * 2);
            int idx = 1;

            foreach (var item in children.EnumerateArray())
            {
                var itemType = GetNodeType(item);
                if (itemType != "li" && itemType != "list-item")
                {
                    var fallback = RenderBlockToMarkdown(item, listDepth);
                    if (!string.IsNullOrEmpty(fallback))
                    {
                        lines.Add(fallback);
                    }
                    continue;
                }

                var bullet = ordered ? $"{idx}. " : "- ";
                idx++;

                if (item.TryGetProperty("children", out var itemChildren) && itemChildren.ValueKind == JsonValueKind.Array)
                {
                    var inlineParts = new List<string>();
                    var nestedLists = new List<string>();

                    foreach (var child in itemChildren.EnumerateArray())
                    {
                        var childType = GetNodeType(child);
                        if (childType == "ul" || childType == "unorderedlist" || childType == "ol" || childType == "orderedlist")
                        {
                            var nested = RenderBlockToMarkdown(child, listDepth + 1);
                            if (!string.IsNullOrEmpty(nested))
                            {
                                nestedLists.Add(nested);
                            }
                        }
                        else
                        {
                            inlineParts.Add(RenderInlineToMarkdown(child));
                        }
                    }

                    lines.Add($"{indent}{bullet}{string.Join("", inlineParts).Trim()}");
                    lines.AddRange(nestedLists);
                }
            }

            return string.Join("\n", lines);
        }

        private static string RenderTableToMarkdown(JsonElement children, bool hasChildren)
        {
            if (!hasChildren)
            {
                return string.Empty;
            }

            var rows = new List<List<string>>();
            foreach (var row in children.EnumerateArray())
            {
                if (!row.TryGetProperty("children", out var cells) || cells.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var rowCells = new List<string>();
                foreach (var cell in cells.EnumerateArray())
                {
                    var cellText = RenderChildrenInline(
                        cell.TryGetProperty("children", out var cellChildren) ? cellChildren : default,
                        cell.TryGetProperty("children", out _) && cellChildren.ValueKind == JsonValueKind.Array);
                    rowCells.Add(cellText.Replace("\n", " ").Replace("|", "\\|").Trim());
                }
                if (rowCells.Count > 0)
                {
                    rows.Add(rowCells);
                }
            }

            if (rows.Count == 0)
            {
                return string.Empty;
            }

            int colCount = rows.Max(r => r.Count);
            var sb = new StringBuilder();
            for (int r = 0; r < rows.Count; r++)
            {
                var padded = rows[r].Concat(Enumerable.Repeat(string.Empty, colCount - rows[r].Count));
                sb.AppendLine($"| {string.Join(" | ", padded)} |");
                if (r == 0)
                {
                    sb.AppendLine($"| {string.Join(" | ", Enumerable.Repeat("---", colCount))} |");
                }
            }

            return sb.ToString().TrimEnd();
        }

        private static string RenderChildrenInline(JsonElement children, bool hasChildren)
        {
            if (!hasChildren)
            {
                return string.Empty;
            }

            var sb = new StringBuilder();
            foreach (var child in children.EnumerateArray())
            {
                sb.Append(RenderInlineToMarkdown(child));
            }
            return sb.ToString();
        }

        private static string RenderInlineToMarkdown(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                return string.Empty;
            }

            if (element.TryGetProperty("text", out var textProp) && textProp.ValueKind == JsonValueKind.String)
            {
                var text = textProp.GetString() ?? string.Empty;
                if (text.Length == 0)
                {
                    return string.Empty;
                }

                bool isBold = element.TryGetProperty("bold", out var b) && b.ValueKind == JsonValueKind.True;
                bool isItalic = element.TryGetProperty("italic", out var it) && it.ValueKind == JsonValueKind.True;
                bool isStrike = (element.TryGetProperty("strikethrough", out var st) && st.ValueKind == JsonValueKind.True)
                             || (element.TryGetProperty("strike", out var s) && s.ValueKind == JsonValueKind.True);
                bool isCode = element.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.True;

                if (isCode) return $"`{text}`";
                if (isBold && isItalic) return $"***{text}***";
                if (isBold) return $"**{text}**";
                if (isItalic) return $"*{text}*";
                if (isStrike) return $"~~{text}~~";
                return text;
            }

            var type = GetNodeType(element);
            bool hasChildren = element.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array;

            if (type == "a" || type == "link")
            {
                string url = null;
                if (element.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String)
                    url = u.GetString();
                else if (element.TryGetProperty("href", out var h) && h.ValueKind == JsonValueKind.String)
                    url = h.GetString();

                var label = RenderChildrenInline(children, hasChildren);
                if (!string.IsNullOrWhiteSpace(url))
                {
                    return $"[{(string.IsNullOrWhiteSpace(label) ? url : label)}]({url})";
                }
                return label;
            }

            if (type == "img" || type == "image")
            {
                string src = element.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
                return string.IsNullOrWhiteSpace(src) ? string.Empty : $"![image]({src})";
            }

            return RenderChildrenInline(children, hasChildren);
        }

        private static string ExtractInlinePlainText(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                return string.Empty;
            }

            if (element.TryGetProperty("text", out var textProp) && textProp.ValueKind == JsonValueKind.String)
            {
                return textProp.GetString() ?? string.Empty;
            }

            if (element.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            {
                var sb = new StringBuilder();
                foreach (var child in children.EnumerateArray())
                {
                    sb.Append(ExtractInlinePlainText(child));
                }
                return sb.ToString();
            }

            return string.Empty;
        }
    }
}
