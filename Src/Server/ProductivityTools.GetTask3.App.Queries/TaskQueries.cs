using AutoMapper;
using ProductivityTools.DateTimeTools;
using ProductivityTools.GetTask3.App.Queries.Models;
using ProductivityTools.GetTask3.Contract;
using ProductivityTools.GetTask3.Contract.Responses;
using ProductivityTools.GetTask3.CoreObjects;
using ProductivityTools.GetTask3.CoreObjects.Tomato;
using ProductivityTools.GetTask3.Domain;
using ProductivityTools.GetTask3.Infrastructure;
using ProductivityTools.GetTask3.Infrastructure.Objects;
using ProductivityTools.GetTask3.Infrastructure.Repositories;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace ProductivityTools.GetTask3.App.Queries
{
    public interface ITaskQueries
    {
        ElementView GetTaskList(int? bagId, string path, string userName);
        ElementView GetTaskListFinishedThisWeek(int? bagId, string path, string userName);
        ElementView GetTaskListFinishedLast7Days(int? bagId, string path, string userName);
        int? GetParent(int elementId);
        TomatoView GetTomato();
        int GetRootRequest(int elementId, string path, string userName);
        TomatoReportView GetTomatoReport(DateTime date);
        List<InboxItem> GetInboxes(string userEmail);
        UserTreeNodeView GetUserTree(string userEmail, int? rootElementId = null, bool includeFinishedToday = true, bool includeDelayed = false);
        UserElementRow GetElementForUser(int elementId, string userEmail);
        TaskSearchResultView SearchElementsForUser(string userEmail, string query, int? rootElementId = null, bool includeFinished = false, int limit = 25, Func<string, string> detailsPlainTextExtractor = null);
        Last7DaysStatsView GetLast7DaysStatsForUser(string userEmail, int? rootElementId = null);
    }

    public class TaskQueries : ITaskQueries
    {
        private readonly IMapper _mapper;
        private readonly IDateTimePT _dateTime;
        ITaskRepository _taskRepository;
        ITomatoRepository tomatoRepository;

        public TaskQueries(ITaskRepository taskRepository, ITomatoRepository tomatoRepository, IMapper mapper, IDateTimePT dateTime = null)
        {
            _taskRepository = taskRepository;
            this.tomatoRepository = tomatoRepository;
            _mapper = mapper;
            _dateTime = dateTime ?? new DateTimePT();
        }


        public ElementView GetTaskList(int? bagId, string path, string userName)
        {
            var r = GetTaskListInternal(bagId, path, userName, SearchConditions.GetTodaysList);
            return r;
        }

        public ElementView GetTaskListFinishedThisWeek(int? bagId, string path, string userName)
        {
            var r = GetTaskListInternal(bagId, path, userName, SearchConditions.GetFinshedThisWeek);
            return r;
        }

        public ElementView GetTaskListFinishedLast7Days(int? bagId, string path, string userName)
        {
            var r = GetTaskListInternal(bagId, path, userName, SearchConditions.GetFinshedLast7Days);
            return r;
        }

        //pw:change it to handlers
        private ElementView GetTaskListInternal(int? bagId, string path, string userName, string searchConditions)
        {
            if (bagId.HasValue && !string.IsNullOrEmpty(path))
            {
                bagId = FindCorrectRoot(bagId.Value, path, userName);
            }
            else if (bagId.HasValue == false)
            {
                //get root of the user
                var userRootElement = _taskRepository.GetRootForUser(userName);
                bagId = userRootElement.ElementId;
            }
            else if(bagId.HasValue && string.IsNullOrEmpty(path))
            {

            }

            Infrastructure.Element element = _taskRepository.GetStructure(searchConditions, bagId.Value, userName);
            ElementView st = _mapper.Map<Infrastructure.Element, ElementView>(element);
            return st;
        }

        //public ElementView GetTaskListFinishedThisWeek(int? bagId, string path, string userName)
        //{

        //    if (bagId.HasValue && !string.IsNullOrEmpty(path))
        //    {
        //        bagId = FindCorrectRoot(bagId.Value, path, userName);
        //    }
        //    else if (bagId.HasValue == false)
        //    {
        //        //get root of the user
        //        var userRootElement = _taskRepository.GetRootForUser(userName);
        //        bagId = userRootElement.ElementId;
        //    }
        //    else if (bagId.HasValue && string.IsNullOrEmpty(path))
        //    {

        //    }

        //    Infrastructure.Element element = _taskRepository.GetStructure(SearchConditions.GetFinshedThisWeek, bagId.Value, userName);
        //    ElementView st = _mapper.Map<Infrastructure.Element, ElementView>(element);
        //    return st;
        //}

        public int GetRootRequest(int elementId, string path, string userName)
        {
            var result = FindCorrectRoot(elementId, path, userName);
            return result;
        }

        private int FindCorrectRoot(int elementId, string path, string userName)
        {
            if (path.StartsWith("\\"))
            {
                var r = FindAbsolute(path);
                return r;
            }
            if (!path.StartsWith("\\"))
            {
                var r = FindRelative(elementId, path, userName);
                return r;
            }

            throw new Exception("This won't happen");
        }

        private int FindRelative(int bagId, string path,string userName)
        {
            var element = _taskRepository.GetNode(SearchConditions.GetTodaysList, bagId, userName);
            string[] parts = path.Split("\\");
            foreach (var part in parts)
            {
                if (part == "..")
                {
                    element = _taskRepository.GetNode(SearchConditions.GetTodaysList, element.ParentId.Value,userName);
                }
                else
                {
                    //pw: add returning errors;
                    element = element.Elements.SingleOrDefault(x => x.Name == part);
                    element = _taskRepository.GetNode(SearchConditions.GetTodaysList, element.ElementId, userName);
                }
            }

            return element.ElementId;
        }

        private int FindAbsolute(string path)
        {
            throw new NotImplementedException();
        }

        public int? GetParent(int elementId)
        {
            var element = _taskRepository.Get(elementId);
            return element?.ParentId;
        }

        public TomatoView GetTomato()
        {
            var tomato = tomatoRepository.GetCurrent();
            TomatoView result = _mapper.Map<Infrastructure.Tomato, TomatoView>(tomato);
            return result;
        }

        public TomatoReportView GetTomatoReport(DateTime date)
        {
            List<Infrastructure.Tomato> tomatoList = tomatoRepository.GetTomatoReport(date);
            var result = new TomatoReportView();
            result.Tomatoes = _mapper.Map<List<Infrastructure.Tomato>, List<TomatoView>>(tomatoList);
            return result;
        }

        public List<InboxItem> GetInboxes(string userEmail)
        {
            return _taskRepository.GetInboxesForUser(userEmail);
        }

        public UserTreeNodeView GetUserTree(string userEmail, int? rootElementId = null, bool includeFinishedToday = true, bool includeDelayed = false)
        {
            if (rootElementId.HasValue)
            {
                if (rootElementId.Value <= 0)
                {
                    throw new KeyNotFoundException($"Element {rootElementId.Value} was not found.");
                }

                var ownership = _taskRepository.CheckOwnership(rootElementId.Value, userEmail);
                if (!ownership.IsOwned || ownership.HasDeletedAncestor)
                {
                    throw new KeyNotFoundException($"Element {rootElementId.Value} was not found.");
                }
            }

            var now = _dateTime.Now;
            var todayStart = now.Date;
            var tomorrowStart = todayStart.AddDays(1);
            var endOfToday = tomorrowStart.AddSeconds(-1);

            var rows = _taskRepository.GetTreeElementsForUser(
                userEmail,
                rootElementId,
                includeFinishedToday,
                includeDelayed,
                todayStart,
                tomorrowStart,
                endOfToday);

            if (rows.Count == 0)
            {
                if (rootElementId.HasValue)
                {
                    throw new KeyNotFoundException($"Element {rootElementId.Value} was not found.");
                }
                return null;
            }

            ElementMetadataRow root;
            if (rootElementId.HasValue)
            {
                root = rows.SingleOrDefault(r => r.ElementId == rootElementId.Value);
                if (root == null)
                {
                    throw new KeyNotFoundException($"Element {rootElementId.Value} was not found.");
                }
            }
            else
            {
                root = rows.FirstOrDefault(r => r.Type == (int)ElementType.User);
                if (root == null)
                {
                    return null;
                }
            }

            bool ShouldIncludeChild(ElementMetadataRow row)
            {
                if (row.Status == (int)Status.Deleted)
                {
                    return false;
                }

                if (row.Status == (int)Status.Finished)
                {
                    return includeFinishedToday &&
                           row.Finished.HasValue &&
                           row.Finished.Value >= todayStart &&
                           row.Finished.Value < tomorrowStart;
                }

                if (!includeDelayed && row.Initialization.HasValue && row.Initialization.Value > endOfToday)
                {
                    return false;
                }

                return true;
            }

            var childrenByParent = rows
                .Where(r => r.ElementId != root.ElementId && r.ParentId.HasValue && ShouldIncludeChild(r))
                .GroupBy(r => r.ParentId.Value)
                .ToDictionary(
                    g => g.Key,
                    g => g.OrderBy(x => x.Type == (int)ElementType.TaskBag ? 0 : 1)
                          .ThenBy(x => x.ElementId)
                          .ToList());

            UserTreeNodeView BuildNode(ElementMetadataRow row)
            {
                var dto = new UserTreeNodeView
                {
                    ElementId = row.ElementId,
                    ParentId = row.ParentId,
                    Name = row.Name,
                    Type = ((ElementType)row.Type).ToString(),
                    Status = ((Status)row.Status).ToString(),
                    InboxName = string.IsNullOrWhiteSpace(row.InboxName) ? null : row.InboxName.Trim(),
                    Created = row.Created,
                    Initialization = row.Initialization,
                    Started = row.Started,
                    Finished = row.Finished,
                    Elements = new List<UserTreeNodeView>()
                };

                if (childrenByParent.TryGetValue(row.ElementId, out var children))
                {
                    foreach (var child in children)
                    {
                        dto.Elements.Add(BuildNode(child));
                    }
                }

                return dto;
            }

            return BuildNode(root);
        }

        public UserElementRow GetElementForUser(int elementId, string userEmail)
        {
            if (elementId <= 0)
            {
                throw new ArgumentException("Valid elementId is required.", nameof(elementId));
            }

            return _taskRepository.GetElementWithPathForUser(elementId, userEmail);
        }

        public TaskSearchResultView SearchElementsForUser(
            string userEmail,
            string query,
            int? rootElementId = null,
            bool includeFinished = false,
            int limit = 25,
            Func<string, string> detailsPlainTextExtractor = null)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                throw new ArgumentException("Search query cannot be empty.", nameof(query));
            }

            var tokens = NormalizeForSearch(query)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (tokens.Count == 0)
            {
                throw new ArgumentException("Search query cannot be empty.", nameof(query));
            }

            string anchorPathPrefix = string.Empty;
            if (rootElementId.HasValue)
            {
                if (rootElementId.Value <= 0 ||
                    !TryResolveOwnedRootPathPrefix(rootElementId.Value, userEmail, out anchorPathPrefix))
                {
                    throw new KeyNotFoundException($"Root element {rootElementId.Value} was not found.");
                }
            }

            var clampedLimit = Math.Clamp(limit <= 0 ? 25 : limit, 1, 100);
            var nodeMap = new Dictionary<int, (int? ParentId, string Name, int Type)>();
            var matched = new List<TaskSearchItemView>();
            int totalCount = 0;
            int anchorId = rootElementId ?? 0;

            foreach (var row in _taskRepository.EnumerateSearchElementsForUser(userEmail, rootElementId, includeFinished))
            {
                nodeMap[row.ElementId] = (row.ParentId, row.Name ?? string.Empty, row.Type);
                if (anchorId == 0 && row.Type == (int)ElementType.User)
                {
                    anchorId = row.ElementId;
                }

                if (row.Type == (int)ElementType.User)
                {
                    continue;
                }
                if (!includeFinished && row.Status == (int)Status.Finished)
                {
                    continue;
                }

                var nameInboxNorm = NormalizeForSearch($"{row.Name} {row.InboxName}");
                bool nameMatched = tokens.All(t => nameInboxNorm.Contains(t, StringComparison.Ordinal));
                string plain = null;

                if (!nameMatched)
                {
                    if (string.IsNullOrWhiteSpace(row.Details))
                    {
                        continue;
                    }

                    plain = detailsPlainTextExtractor != null
                        ? (detailsPlainTextExtractor(row.Details) ?? string.Empty)
                        : row.Details;

                    var haystack = string.IsNullOrEmpty(plain)
                        ? nameInboxNorm
                        : $"{nameInboxNorm} {NormalizeForSearch(plain)}";

                    if (!tokens.All(t => haystack.Contains(t, StringComparison.Ordinal)))
                    {
                        continue;
                    }
                }

                totalCount++;
                if (matched.Count < clampedLimit)
                {
                    if (plain == null)
                    {
                        plain = detailsPlainTextExtractor != null
                            ? (detailsPlainTextExtractor(row.Details) ?? string.Empty)
                            : (row.Details ?? string.Empty);
                    }

                    var preview = plain.Length > 240 ? plain.Substring(0, 240).TrimEnd() + "..." : plain;
                    matched.Add(new TaskSearchItemView
                    {
                        ElementId = row.ElementId,
                        ParentId = row.ParentId,
                        Name = row.Name,
                        Type = ((ElementType)row.Type).ToString(),
                        Status = ((Status)row.Status).ToString(),
                        InboxName = string.IsNullOrWhiteSpace(row.InboxName) ? null : row.InboxName.Trim(),
                        Created = row.Created,
                        Finished = row.Finished,
                        Preview = preview
                    });
                }
            }

            if (rootElementId.HasValue && nodeMap.Count == 0)
            {
                throw new KeyNotFoundException($"Root element {rootElementId.Value} was not found.");
            }

            var pathCache = new Dictionary<int, string>();
            foreach (var item in matched)
            {
                item.Path = ResolvePath(item.ElementId, nodeMap, anchorId, anchorPathPrefix, pathCache);
            }

            return new TaskSearchResultView
            {
                TotalCount = totalCount,
                Items = matched
            };
        }

        public Last7DaysStatsView GetLast7DaysStatsForUser(string userEmail, int? rootElementId = null)
        {
            string anchorPathPrefix = string.Empty;
            if (rootElementId.HasValue)
            {
                if (rootElementId.Value <= 0 ||
                    !TryResolveOwnedRootPathPrefix(rootElementId.Value, userEmail, out anchorPathPrefix))
                {
                    throw new KeyNotFoundException($"Root element {rootElementId.Value} was not found.");
                }
            }

            var now = _dateTime.Now;
            var endOfToday = now.AddDays(1).Date.AddSeconds(-1);
            var cutoffDate = now.Date.AddDays(-7);
            var cutoffInclusiveStart = now.Date.AddDays(-6);

            var rows = _taskRepository.GetLast7DaysStatsElementsForUser(userEmail, rootElementId, cutoffInclusiveStart);
            if (rows.Count == 0)
            {
                if (rootElementId.HasValue)
                {
                    throw new KeyNotFoundException($"Root element {rootElementId.Value} was not found.");
                }
                return new Last7DaysStatsView { RootElementId = rootElementId };
            }

            var nodeMap = rows.ToDictionary(
                r => r.ElementId,
                r => (r.ParentId, r.Name ?? string.Empty, r.Type));

            int anchorId = rootElementId ?? rows.FirstOrDefault(r => r.Type == (int)ElementType.User)?.ElementId ?? 0;

            var tasks = rows
                .Where(r => r.Type == (int)ElementType.Task)
                .ToList();

            var openActive = tasks.Where(t => t.Status != (int)Status.Finished && (!t.Initialization.HasValue || t.Initialization.Value <= endOfToday)).ToList();
            var delayed = tasks.Where(t => t.Status != (int)Status.Finished && t.Initialization.HasValue && t.Initialization.Value > endOfToday).ToList();
            var finishedLast7Days = tasks
                .Where(t => t.Status == (int)Status.Finished && t.Finished.HasValue && t.Finished.Value.Date > cutoffDate)
                .OrderByDescending(t => t.Finished)
                .ToList();

            var finishedByDay = finishedLast7Days
                .GroupBy(t => t.Finished.Value.Date)
                .OrderByDescending(g => g.Key)
                .Select(g => new FinishedByDayView
                {
                    Date = g.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Count = g.Count()
                })
                .ToList();

            var pathCache = new Dictionary<int, string>();
            return new Last7DaysStatsView
            {
                RootElementId = rootElementId,
                OpenCount = openActive.Count,
                InProgressCount = openActive.Count(t => t.Status == (int)Status.InProgress),
                DelayedCount = delayed.Count,
                FinishedLast7DaysCount = finishedLast7Days.Count,
                FinishedByDay = finishedByDay,
                FinishedTasks = finishedLast7Days.Select(t => new FinishedTaskSummaryView
                {
                    ElementId = t.ElementId,
                    ParentId = t.ParentId,
                    Path = ResolvePath(t.ElementId, nodeMap, anchorId, anchorPathPrefix, pathCache),
                    Name = t.Name,
                    Finished = t.Finished
                }).ToList()
            };
        }

        private bool TryResolveOwnedRootPathPrefix(int rootElementId, string userEmail, out string pathPrefix)
        {
            pathPrefix = string.Empty;
            if (rootElementId <= 0 || string.IsNullOrWhiteSpace(userEmail))
            {
                return false;
            }

            var ancestors = _taskRepository.GetAncestors(rootElementId);
            if (ancestors.Count == 0 || ancestors.Any(a => a.Status == (int)Status.Deleted))
            {
                return false;
            }

            var nullParentIds = ancestors
                .Where(a => a.ParentId == null)
                .Select(a => a.ElementId)
                .ToHashSet();

            bool isOwned = ancestors.Any(u =>
                u.Type == (int)ElementType.User &&
                string.Equals(u.Name, userEmail, StringComparison.OrdinalIgnoreCase) &&
                u.ParentId.HasValue &&
                nullParentIds.Contains(u.ParentId.Value));

            if (!isOwned)
            {
                return false;
            }

            var ordered = ancestors.OrderBy(a => a.Depth).ToList();
            if (ordered[0].Type == (int)ElementType.User)
            {
                pathPrefix = string.Empty;
                return true;
            }

            var segments = new List<string>();
            foreach (var ancestor in ordered)
            {
                if (ancestor.Type == (int)ElementType.User)
                {
                    break;
                }
                segments.Add(ancestor.Name ?? string.Empty);
            }
            segments.Reverse();

            pathPrefix = string.Join(" / ", segments);
            return true;
        }

        private static string ResolvePath(
            int elementId,
            Dictionary<int, (int? ParentId, string Name, int Type)> nodeMap,
            int anchorId,
            string anchorPathPrefix,
            Dictionary<int, string> cache)
        {
            if (cache.TryGetValue(elementId, out var cached))
            {
                return cached;
            }

            var segments = new List<string>();
            var visited = new HashSet<int>();
            int? currentId = elementId;
            string prefix = null;

            while (currentId.HasValue && visited.Add(currentId.Value) && nodeMap.TryGetValue(currentId.Value, out var node))
            {
                if (currentId.Value == anchorId)
                {
                    if (node.Type != (int)ElementType.User)
                    {
                        prefix = anchorPathPrefix;
                    }
                    break;
                }

                if (node.Type == (int)ElementType.User)
                {
                    break;
                }

                segments.Add(node.Name ?? string.Empty);
                currentId = node.ParentId;
            }

            segments.Reverse();
            string resolved;
            if (!string.IsNullOrEmpty(prefix))
            {
                resolved = segments.Count > 0 ? $"{prefix} / {string.Join(" / ", segments)}" : prefix;
            }
            else if (segments.Count > 0)
            {
                resolved = string.Join(" / ", segments);
            }
            else
            {
                resolved = nodeMap.TryGetValue(elementId, out var self) ? (self.Name ?? string.Empty) : string.Empty;
            }

            cache[elementId] = resolved;
            return resolved;
        }

        private static string NormalizeForSearch(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                return string.Empty;
            }

            var decomposed = input.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length);
            foreach (var c in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                {
                    continue;
                }

                if (c == 'ł' || c == 'Ł')
                {
                    sb.Append('l');
                }
                else
                {
                    sb.Append(char.ToLowerInvariant(c));
                }
            }

            return sb.ToString();
        }
    }
}
