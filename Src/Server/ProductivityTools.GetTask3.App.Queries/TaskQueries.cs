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
            var allRows = _taskRepository.GetAllNonDeletedElementsForUser(userEmail);
            if (allRows.Count == 0)
            {
                return null;
            }

            var byId = allRows.ToDictionary(r => r.ElementId);
            UserElementRow root;
            if (rootElementId.HasValue)
            {
                if (rootElementId.Value <= 0 || !byId.TryGetValue(rootElementId.Value, out root))
                {
                    throw new KeyNotFoundException($"Element {rootElementId.Value} was not found.");
                }
            }
            else
            {
                root = allRows.First(r => r.Type == (int)ElementType.User);
            }

            var now = _dateTime.Now;
            var endOfToday = now.AddDays(1).Date.AddSeconds(-1);
            var todayDate = now.Date;

            bool ShouldIncludeChild(UserElementRow row)
            {
                if (row.Status == (int)Status.Deleted)
                {
                    return false;
                }

                if (row.Status == (int)Status.Finished)
                {
                    return includeFinishedToday && row.Finished.HasValue && row.Finished.Value.Date == todayDate;
                }

                if (!includeDelayed && row.Initialization.HasValue && row.Initialization.Value > endOfToday)
                {
                    return false;
                }

                return true;
            }

            var childrenByParent = allRows
                .Where(r => r.ParentId.HasValue && ShouldIncludeChild(r))
                .GroupBy(r => r.ParentId.Value)
                .ToDictionary(
                    g => g.Key,
                    g => g.OrderBy(x => x.Type == (int)ElementType.TaskBag ? 0 : 1)
                          .ThenBy(x => x.ElementId)
                          .ToList());

            UserTreeNodeView BuildNode(UserElementRow row)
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

            var allRows = _taskRepository.GetAllNonDeletedElementsForUser(userEmail);
            if (allRows.Count == 0)
            {
                return new TaskSearchResultView();
            }

            HashSet<int> allowedIds = null;
            if (rootElementId.HasValue)
            {
                if (rootElementId.Value <= 0 || !allRows.Any(r => r.ElementId == rootElementId.Value))
                {
                    throw new KeyNotFoundException($"Root element {rootElementId.Value} was not found.");
                }
                allowedIds = CollectSubtreeIds(allRows, rootElementId.Value);
            }

            var clampedLimit = Math.Clamp(limit <= 0 ? 25 : limit, 1, 100);
            var matched = new List<TaskSearchItemView>();
            int totalCount = 0;

            foreach (var row in allRows)
            {
                if (row.Type == (int)ElementType.User)
                {
                    continue;
                }
                if (allowedIds != null && !allowedIds.Contains(row.ElementId))
                {
                    continue;
                }
                if (!includeFinished && row.Status == (int)Status.Finished)
                {
                    continue;
                }

                var plain = detailsPlainTextExtractor != null
                    ? (detailsPlainTextExtractor(row.Details) ?? string.Empty)
                    : (row.Details ?? string.Empty);

                var haystack = NormalizeForSearch($"{row.Name} {row.InboxName} {plain}");
                if (!tokens.All(t => haystack.Contains(t, StringComparison.Ordinal)))
                {
                    continue;
                }

                totalCount++;
                if (matched.Count < clampedLimit)
                {
                    var preview = plain.Length > 240 ? plain.Substring(0, 240).TrimEnd() + "..." : plain;
                    matched.Add(new TaskSearchItemView
                    {
                        ElementId = row.ElementId,
                        ParentId = row.ParentId,
                        Path = row.Path,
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

            return new TaskSearchResultView
            {
                TotalCount = totalCount,
                Items = matched
            };
        }

        public Last7DaysStatsView GetLast7DaysStatsForUser(string userEmail, int? rootElementId = null)
        {
            var allRows = _taskRepository.GetAllNonDeletedElementsForUser(userEmail);
            if (allRows.Count == 0)
            {
                return new Last7DaysStatsView { RootElementId = rootElementId };
            }

            HashSet<int> allowedIds = null;
            if (rootElementId.HasValue)
            {
                if (rootElementId.Value <= 0 || !allRows.Any(r => r.ElementId == rootElementId.Value))
                {
                    throw new KeyNotFoundException($"Root element {rootElementId.Value} was not found.");
                }
                allowedIds = CollectSubtreeIds(allRows, rootElementId.Value);
            }

            var now = _dateTime.Now;
            var endOfToday = now.AddDays(1).Date.AddSeconds(-1);
            var cutoffDate = now.Date.AddDays(-7);

            var tasks = allRows
                .Where(r => r.Type == (int)ElementType.Task)
                .Where(r => allowedIds == null || allowedIds.Contains(r.ElementId))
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
                    Path = t.Path,
                    Name = t.Name,
                    Finished = t.Finished
                }).ToList()
            };
        }

        private static HashSet<int> CollectSubtreeIds(List<UserElementRow> allRows, int rootId)
        {
            var childrenByParent = allRows
                .Where(r => r.ParentId.HasValue)
                .GroupBy(r => r.ParentId.Value)
                .ToDictionary(g => g.Key, g => g.Select(x => x.ElementId).ToList());

            var result = new HashSet<int>();
            var queue = new Queue<int>();
            queue.Enqueue(rootId);
            while (queue.Count > 0)
            {
                var id = queue.Dequeue();
                if (!result.Add(id))
                {
                    continue;
                }
                if (childrenByParent.TryGetValue(id, out var children))
                {
                    foreach (var childId in children)
                    {
                        queue.Enqueue(childId);
                    }
                }
            }
            return result;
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
