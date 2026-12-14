using AutoMapper;
using Microsoft.EntityFrameworkCore;
using ProductivityTools.DateTimeTools;
using ProductivityTools.GetTask3.CoreObjects;
using ProductivityTools.GetTask3.CoreObjects.Tomato;
using ProductivityTools.GetTask3.Infrastructure.Base;
using ProductivityTools.GetTask3.Infrastructure.Objects;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;

namespace ProductivityTools.GetTask3.Infrastructure.Repositories
{
    public interface ITaskRepository : IRepository<Infrastructure.Element>
    {
        //Returns tree object with the tasks
        Infrastructure.Element GetStructure(string filter, int root, string userName);
        //Used to find correct root when using path. It allows to go up and down if used ..\directory
        Infrastructure.Element GetNode(string filter, int nodeId, string userName);
        Infrastructure.Element GetRootForUser(string userName);
        //used to Tomato. We take elements and add them to the tomato. It is also used to perform save. Then we use only one element in the list
        List<Infrastructure.Element> GetElements(List<int> elementids, string userName);
        //used in defined tasks
        List<Element> GetTaskBags(int? rootId);
        List<InboxItem> GetInboxesForUser(string userEmail);
        ElementOwnershipCheck CheckOwnership(int elementId, string userEmail);
        List<ElementAncestorRow> GetAncestors(int elementId);
        Infrastructure.Element GetUserRootNoTracking(string userEmail);
        List<ElementMetadataRow> GetTreeElementsForUser(string userEmail, int? rootElementId, bool includeFinishedToday, bool includeDelayed, DateTime todayStart, DateTime tomorrowStart, DateTime endOfToday);
        List<ElementMetadataRow> GetLast7DaysStatsElementsForUser(string userEmail, int? rootElementId, DateTime cutoffInclusiveStart);
        IEnumerable<ElementSearchRow> EnumerateSearchElementsForUser(string userEmail, int? rootElementId, bool includeFinished);
        UserElementRow GetElementWithPathForUser(int elementId, string userEmail);
        bool IsSelfOrDescendant(int candidateDescendantId, int ancestorId);
        Infrastructure.Element GetByIdNoTracking(int elementId);
        Infrastructure.Element GetByExternalIdNoTracking(string externalId);
        void AddDirect(Infrastructure.Element entity);
        void UpdateDirect(Infrastructure.Element entity);
    }

    public class TaskRepository : Repository<Infrastructure.Element>, ITaskRepository
    {

        private readonly IDateTimePT _dateTimePT;

        public TaskRepository(TaskContext context, IMapper mapper, IDateTimePT dateTime) : base(context, mapper)
        {
            _dateTimePT = dateTime;
        }
        private void ValidateOwnership(int nodeId, string userName)
        {
            var x = _taskContext.ValidateOwnership(nodeId, userName);
            if (x == false)
            {
                throw new UnauthorizedAccessException($"{userName} does not have access to the tree node:{nodeId}");
            }
        }

        public Infrastructure.Element GetRootForUser(string userName)
        {
            var userElement = _taskContext.Element.AsNoTracking().Where(l => l.Name == userName && l.Type == CoreObjects.ElementType.User).SingleOrDefault();
            if (userElement == null)
            {
                throw new Exception("Missing user");
            }
            else return userElement;
        }

        public Infrastructure.Element GetNode(string filter, int nodeId, string userName)
        {
            ValidateOwnership(nodeId, userName);
            var result = GetInternal(nodeId);
            result.Elements = GetChildElements(filter, result.ElementId);
            //var r = _mapper.Map<Domain.Element>(result);
            return result;
        }



        //pw: make it nice repository
        public Infrastructure.Element GetStructure(string filter, int rootId, string userName)
        {
            ValidateOwnership(rootId, userName);
            var result = GetInternal(rootId);
            if (result == null) return null;

            //we take all parents id to know where recursion should be called. Not all parents id will be retriven, as some maybe in wrong date, or have different status
            var parentIds = _taskContext.Element.Where(x => x.ParentId != null).Select(x => x.ParentId.Value).Distinct().ToList();
            List<Element> childElements = GetElementsInfrastructure(parentIds, filter, result.ElementId);
            result.Elements = childElements;
            //var r = _mapper.Map<Domain.Element>(result);
            return result;
        }

        public List<Infrastructure.Element> GetElements(List<int> elementids,string userName)
        {
            elementids.ForEach(x => ValidateOwnership(x, userName));
            var elements = _dbSet.Where(x => elementids.Contains(x.ElementId)).ToList();
            elements.ForEach(x => { _taskContext.Entry(x).State = EntityState.Detached; });
            //var r = _mapper.Map<List<Domain.Element>>(elements);
            return elements;
        }

        //private void FillWithtomato(List<Element> childElements, Tomato tomato)
        //{
        //    //pw: change it to mapping
        //    var tomatoelements = childElements.Where(x => tomato.Items.Select(item => item.ElementId).Contains(x.ElementId)).ToList();
        //    tomatoelements.ForEach(x =>
        //    {
        //        //pw: change it to mapper
        //        //x.Tomato = new Domain.Tomato { TomatoId = tomato.TomatoId, Created = tomato.Created, Finished = tomato.Finished };
        //    });
        //}

        private Infrastructure.Element GetInternal(int? id)
        {
            Element element = null;
            if (id == null)
            {
                var x = _taskContext.Element.AsNoTracking().ToList();
                element = _taskContext.Element.AsNoTracking().SingleOrDefault(x => x.ParentId == null);
            }
            else
            {
                element = _taskContext.Element.AsNoTracking().SingleOrDefault(x => x.ElementId == id);
            }
            return element;
        }


        public List<Element> GetTaskBags(int? rootId)
        {
            var result = new List<Element>();
            GetTaskBagsRecurse(result, rootId);
            return result;
        }

        private void GetTaskBagsRecurse(List<Element> elements, int? rootId)
        {
            var current = GetInternal(rootId);
            if (current == null)
            {
                throw new Exception("No task no bags found");
            }
            elements.Add(current);
            var childBags = _taskContext.Element.AsNoTracking().Where(l => l.ParentId == current.ElementId && l.Type == CoreObjects.ElementType.TaskBag).ToList();

            foreach (var childBag in childBags)
            {
                GetTaskBagsRecurse(elements, childBag.ElementId);
            }
        }



        private List<Element> GetChildElements(string filter, int? rootId)
        {
            if (filter == SearchConditions.GetTodaysList)
            {
                var elements = _taskContext.Element.Where(l => l.Status != Status.Deleted &&

                        (l.ParentId == rootId && l.Status != Status.Finished && l.Initialization <= _dateTimePT.Now.AddDays(1).Date.AddSeconds(-1)) ||
                        (l.ParentId == rootId && l.Status == Status.Finished && l.Finished.Value.Date == _dateTimePT.Now.Date))
                   .Include(x => x.TomatoElements).ThenInclude(i => i.Tomato)
               .ToList();
                return elements;
            }

            if (filter == SearchConditions.GetFinshedThisWeek)
            {
                int days = ((int)DateTime.Now.DayOfWeek);
                var date = DateTime.Now.SubtrackDays(days).Date;
                var elements = _taskContext.Element.Where(l => l.Status != Status.Deleted &&
                 (
                     (l.ParentId == rootId && l.Status != Status.Finished && l.Initialization <= _dateTimePT.Now.AddDays(1).Date.AddSeconds(-1)) ||
                     (l.ParentId == rootId && l.Status == Status.Finished && date < l.Finished.Value.Date)
                 )).ToList();
                return elements;
            }

            if (filter == SearchConditions.GetFinshedLast7Days)
            {
                int days = 7;
                var date = _dateTimePT.Now.SubtrackDays(days).Date;
                var elements = _taskContext.Element.Where(l => l.Status != Status.Deleted &&
                 (
                     (l.ParentId == rootId && l.Status != Status.Finished && l.Initialization <= _dateTimePT.Now.AddDays(1).Date.AddSeconds(-1)) ||
                     (l.ParentId == rootId && l.Status == Status.Finished && l.Finished != null && date < l.Finished.Value.Date)
                 )).ToList();
                return elements;
            }

            throw new Exception();
        }

        private List<Element> GetElementsInfrastructure(List<int> allParentsIds, string filter, int? rootId = null)
        {
            List<Element> result = new List<Element>();
            var elements = GetChildElements(filter, rootId);

            foreach (var element in elements)
            {
                if (allParentsIds.Contains(element.ElementId))
                {
                    element.Elements = GetElementsInfrastructure(allParentsIds, filter, element.ElementId);
                }
                result.Add(element);
            }
            return result;
        }

        public IQueryable<InboxItem> BuildInboxesSqlQuery(string userEmail)
        {
            return _taskContext.Database.SqlQuery<InboxItem>($@"
WITH UserTree AS (
    SELECT
        u.ElementId,
        u.ParentId,
        ISNULL(u.[Name], N'') AS [Name],
        u.InboxName,
        u.[Type],
        u.[Status],
        CAST(N'' AS NVARCHAR(MAX)) AS [Path]
    FROM [gt].[Element] u
    INNER JOIN [gt].[Element] r ON u.ParentId = r.ElementId
    WHERE u.[Name] = {userEmail}
      AND u.[Type] = 4
      AND u.[Status] <> 40
      AND r.ParentId IS NULL

    UNION ALL

    SELECT
        c.ElementId,
        c.ParentId,
        ISNULL(c.[Name], N'') AS [Name],
        c.InboxName,
        c.[Type],
        c.[Status],
        CASE
            WHEN LEN(ut.[Path]) = 0 THEN CAST(ISNULL(c.[Name], N'') AS NVARCHAR(MAX))
            ELSE ut.[Path] + N' / ' + CAST(ISNULL(c.[Name], N'') AS NVARCHAR(MAX))
        END AS [Path]
    FROM [gt].[Element] c
    INNER JOIN UserTree ut ON c.ParentId = ut.ElementId
    WHERE c.[Status] <> 40
)
SELECT
    ElementId,
    LTRIM(RTRIM(InboxName)) AS InboxName,
    [Name],
    [Type],
    CASE WHEN LEN([Path]) = 0 THEN [Name] ELSE [Path] END AS [Path]
FROM UserTree
WHERE InboxName IS NOT NULL
  AND LTRIM(RTRIM(InboxName)) <> N''
ORDER BY LTRIM(RTRIM(InboxName)), ElementId");
        }

        public IQueryable<ElementOwnershipCheck> BuildOwnershipCheckSqlQuery(int elementId, string userEmail)
        {
            return _taskContext.Database.SqlQuery<ElementOwnershipCheck>($@"
WITH Ancestors AS (
    SELECT ElementId, ParentId, [Name], [Type], [Status]
    FROM [gt].[Element]
    WHERE ElementId = {elementId}

    UNION ALL

    SELECT p.ElementId, p.ParentId, p.[Name], p.[Type], p.[Status]
    FROM [gt].[Element] p
    INNER JOIN Ancestors a ON p.ElementId = a.ParentId
)
SELECT
    CAST(CASE WHEN EXISTS (
        SELECT 1
        FROM Ancestors u
        INNER JOIN Ancestors r ON u.ParentId = r.ElementId
        WHERE u.[Type] = 4
          AND u.[Name] = {userEmail}
          AND r.ParentId IS NULL
    ) THEN 1 ELSE 0 END AS BIT) AS IsOwned,
    CAST(CASE WHEN EXISTS (
        SELECT 1
        FROM Ancestors
        WHERE [Status] = 40
    ) THEN 1 ELSE 0 END AS BIT) AS HasDeletedAncestor");
        }

        public List<InboxItem> GetInboxesForUser(string userEmail)
        {
            if (string.IsNullOrWhiteSpace(userEmail))
            {
                return new List<InboxItem>();
            }

            if (_taskContext.Database.IsRelational())
            {
                return BuildInboxesSqlQuery(userEmail).AsEnumerable().ToList();
            }

            var allElements = _taskContext.Element.AsNoTracking().ToList();
            var rootIds = allElements
                .Where(e => e.ParentId == null)
                .Select(e => e.ElementId)
                .ToHashSet();

            var userRoot = allElements.SingleOrDefault(e =>
                e.Type == ElementType.User &&
                e.Status != Status.Deleted &&
                e.ParentId.HasValue &&
                rootIds.Contains(e.ParentId.Value) &&
                string.Equals(e.Name, userEmail, StringComparison.OrdinalIgnoreCase));

            if (userRoot == null)
            {
                return new List<InboxItem>();
            }

            var childrenByParent = allElements
                .Where(e => e.ParentId.HasValue && e.Status != Status.Deleted)
                .GroupBy(e => e.ParentId.Value)
                .ToDictionary(g => g.Key, g => g.ToList());

            var results = new List<InboxItem>();
            var visited = new HashSet<int>();
            var stack = new Stack<(Element Node, string Path)>();
            stack.Push((userRoot, string.Empty));

            while (stack.Count > 0)
            {
                var (current, currentPath) = stack.Pop();
                if (!visited.Add(current.ElementId))
                {
                    continue;
                }

                var trimmedInbox = current.InboxName?.Trim();
                if (!string.IsNullOrEmpty(trimmedInbox))
                {
                    var nodeName = current.Name ?? string.Empty;
                    results.Add(new InboxItem
                    {
                        ElementId = current.ElementId,
                        InboxName = trimmedInbox,
                        Name = nodeName,
                        Type = (int)current.Type,
                        Path = string.IsNullOrEmpty(currentPath) ? nodeName : currentPath,
                    });
                }

                if (childrenByParent.TryGetValue(current.ElementId, out var children))
                {
                    foreach (var child in children)
                    {
                        var childName = child.Name ?? string.Empty;
                        var nextPath = string.IsNullOrEmpty(currentPath)
                            ? childName
                            : $"{currentPath} / {childName}";
                        stack.Push((child, nextPath));
                    }
                }
            }

            return results
                .OrderBy(i => i.InboxName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(i => i.ElementId)
                .ToList();
        }

        public ElementOwnershipCheck CheckOwnership(int elementId, string userEmail)
        {
            if (string.IsNullOrWhiteSpace(userEmail))
            {
                return new ElementOwnershipCheck { IsOwned = false, HasDeletedAncestor = false };
            }

            if (_taskContext.Database.IsRelational())
            {
                return BuildOwnershipCheckSqlQuery(elementId, userEmail)
                    .AsEnumerable()
                    .SingleOrDefault() ?? new ElementOwnershipCheck { IsOwned = false, HasDeletedAncestor = false };
            }

            var byId = _taskContext.Element.AsNoTracking().ToDictionary(e => e.ElementId);
            var visited = new HashSet<int>();
            var ancestors = new List<Element>();

            int? currentId = elementId;
            while (currentId.HasValue && visited.Add(currentId.Value) && byId.TryGetValue(currentId.Value, out var node))
            {
                ancestors.Add(node);
                currentId = node.ParentId;
            }

            var ancestorIdsWithNullParent = ancestors
                .Where(a => a.ParentId == null)
                .Select(a => a.ElementId)
                .ToHashSet();

            bool isOwned = ancestors.Any(u =>
                u.Type == ElementType.User &&
                string.Equals(u.Name, userEmail, StringComparison.OrdinalIgnoreCase) &&
                u.ParentId.HasValue &&
                ancestorIdsWithNullParent.Contains(u.ParentId.Value));

            bool hasDeletedAncestor = ancestors.Any(a => a.Status == Status.Deleted);

            return new ElementOwnershipCheck
            {
                IsOwned = isOwned,
                HasDeletedAncestor = hasDeletedAncestor,
            };
        }

        public Infrastructure.Element GetUserRootNoTracking(string userEmail)
        {
            if (string.IsNullOrWhiteSpace(userEmail))
            {
                return null;
            }

            if (_taskContext.Database.IsRelational())
            {
                return (from u in _taskContext.Element.AsNoTracking()
                        join r in _taskContext.Element.AsNoTracking() on u.ParentId equals r.ElementId
                        where u.Type == ElementType.User
                           && u.Status != Status.Deleted
                           && r.ParentId == null
                           && u.Name == userEmail
                        select u).SingleOrDefault();
            }

            var all = _taskContext.Element.AsNoTracking().ToList();
            var rootIds = all.Where(e => e.ParentId == null).Select(e => e.ElementId).ToHashSet();
            return all.SingleOrDefault(u =>
                u.Type == ElementType.User &&
                u.Status != Status.Deleted &&
                u.ParentId.HasValue &&
                rootIds.Contains(u.ParentId.Value) &&
                string.Equals(u.Name, userEmail, StringComparison.OrdinalIgnoreCase));
        }

        private const string UserRootAnchorSql = @"
    INNER JOIN [gt].[Element] r ON u.ParentId = r.ElementId
    WHERE u.[Name] = {0}
      AND u.[Type] = 4
      AND u.[Status] <> 40
      AND r.ParentId IS NULL";

        private const string ElementRootAnchorSql = @"
    WHERE u.ElementId = {0}
      AND u.[Status] <> 40";

        public IQueryable<ElementAncestorRow> BuildAncestorsSqlQuery(int elementId)
        {
            return _taskContext.Database.SqlQuery<ElementAncestorRow>($@"
WITH Ancestors AS (
    SELECT
        ElementId,
        ParentId,
        ISNULL([Name], N'') AS [Name],
        [Type],
        [Status],
        0 AS Depth
    FROM [gt].[Element]
    WHERE ElementId = {elementId}

    UNION ALL

    SELECT
        p.ElementId,
        p.ParentId,
        ISNULL(p.[Name], N'') AS [Name],
        p.[Type],
        p.[Status],
        a.Depth + 1 AS Depth
    FROM [gt].[Element] p
    INNER JOIN Ancestors a ON p.ElementId = a.ParentId
)
SELECT ElementId, ParentId, [Name], [Type], [Status], Depth
FROM Ancestors
ORDER BY Depth");
        }

        public List<ElementAncestorRow> GetAncestors(int elementId)
        {
            if (elementId <= 0)
            {
                return new List<ElementAncestorRow>();
            }

            if (_taskContext.Database.IsRelational())
            {
                return BuildAncestorsSqlQuery(elementId).AsEnumerable().ToList();
            }

            var byId = _taskContext.Element.AsNoTracking().ToDictionary(e => e.ElementId);
            var ancestors = new List<ElementAncestorRow>();
            var visited = new HashSet<int>();
            int? currentId = elementId;
            int depth = 0;

            while (currentId.HasValue && visited.Add(currentId.Value) && byId.TryGetValue(currentId.Value, out var node))
            {
                ancestors.Add(new ElementAncestorRow
                {
                    ElementId = node.ElementId,
                    ParentId = node.ParentId,
                    Name = node.Name ?? string.Empty,
                    Type = (int)node.Type,
                    Status = (int)node.Status,
                    Depth = depth++
                });
                currentId = node.ParentId;
            }

            return ancestors;
        }

        public IQueryable<ElementMetadataRow> BuildTreeElementsSqlQuery(
            string userEmail,
            int? rootElementId,
            bool includeFinishedToday,
            bool includeDelayed,
            DateTime todayStart,
            DateTime tomorrowStart,
            DateTime endOfToday)
        {
            string anchorClause = rootElementId.HasValue ? ElementRootAnchorSql : UserRootAnchorSql;
            object anchorArg = rootElementId.HasValue ? (object)rootElementId.Value : userEmail;

            string childFilterClause;
            object[] args;

            if (includeFinishedToday && !includeDelayed)
            {
                childFilterClause = @"
      AND (
          (c.[Status] <> 30 AND (c.[Initialization] IS NULL OR c.[Initialization] <= {1}))
          OR (c.[Status] = 30 AND c.[Finished] >= {2} AND c.[Finished] < {3})
      )";
                args = new[] { anchorArg, endOfToday, todayStart, tomorrowStart };
            }
            else if (includeFinishedToday && includeDelayed)
            {
                childFilterClause = @"
      AND (
          c.[Status] <> 30
          OR (c.[Finished] >= {1} AND c.[Finished] < {2})
      )";
                args = new[] { anchorArg, todayStart, tomorrowStart };
            }
            else if (!includeFinishedToday && !includeDelayed)
            {
                childFilterClause = @"
      AND c.[Status] <> 30
      AND (c.[Initialization] IS NULL OR c.[Initialization] <= {1})";
                args = new[] { anchorArg, endOfToday };
            }
            else
            {
                childFilterClause = @"
      AND c.[Status] <> 30";
                args = new[] { anchorArg };
            }

            var sql = $@"
WITH UserTree AS (
    SELECT
        u.ElementId,
        u.ParentId,
        ISNULL(u.[Name], N'') AS [Name],
        u.InboxName,
        u.[Type],
        u.[Status],
        u.Created,
        u.Initialization,
        u.Started,
        u.Finished
    FROM [gt].[Element] u{anchorClause}

    UNION ALL

    SELECT
        c.ElementId,
        c.ParentId,
        ISNULL(c.[Name], N'') AS [Name],
        c.InboxName,
        c.[Type],
        c.[Status],
        c.Created,
        c.Initialization,
        c.Started,
        c.Finished
    FROM [gt].[Element] c
    INNER JOIN UserTree ut ON c.ParentId = ut.ElementId
    WHERE c.[Status] <> 40{childFilterClause}
)
SELECT
    ElementId,
    ParentId,
    [Name],
    InboxName,
    [Type],
    [Status],
    Created,
    Initialization,
    Started,
    Finished
FROM UserTree";

            return _taskContext.Database.SqlQuery<ElementMetadataRow>(FormattableStringFactory.Create(sql, args));
        }

        public List<ElementMetadataRow> GetTreeElementsForUser(
            string userEmail,
            int? rootElementId,
            bool includeFinishedToday,
            bool includeDelayed,
            DateTime todayStart,
            DateTime tomorrowStart,
            DateTime endOfToday)
        {
            if (string.IsNullOrWhiteSpace(userEmail))
            {
                return new List<ElementMetadataRow>();
            }

            if (_taskContext.Database.IsRelational())
            {
                return BuildTreeElementsSqlQuery(
                        userEmail,
                        rootElementId,
                        includeFinishedToday,
                        includeDelayed,
                        todayStart,
                        tomorrowStart,
                        endOfToday)
                    .AsEnumerable()
                    .ToList();
            }

            bool ChildPredicate(Element c)
            {
                if (c.Status == Status.Deleted)
                {
                    return false;
                }

                if (c.Status == Status.Finished)
                {
                    return includeFinishedToday &&
                           c.Finished.HasValue &&
                           c.Finished.Value >= todayStart &&
                           c.Finished.Value < tomorrowStart;
                }

                if (!includeDelayed && c.Initialization.HasValue && c.Initialization.Value > endOfToday)
                {
                    return false;
                }

                return true;
            }

            return TraverseInMemorySubtree(userEmail, rootElementId, ChildPredicate, ToMetadataRow);
        }

        public IQueryable<ElementMetadataRow> BuildLast7DaysStatsElementsSqlQuery(
            string userEmail,
            int? rootElementId,
            DateTime cutoffInclusiveStart)
        {
            string anchorClause = rootElementId.HasValue ? ElementRootAnchorSql : UserRootAnchorSql;
            object anchorArg = rootElementId.HasValue ? (object)rootElementId.Value : userEmail;

            var sql = $@"
WITH UserTree AS (
    SELECT
        u.ElementId,
        u.ParentId,
        ISNULL(u.[Name], N'') AS [Name],
        u.InboxName,
        u.[Type],
        u.[Status],
        u.Created,
        u.Initialization,
        u.Started,
        u.Finished
    FROM [gt].[Element] u{anchorClause}

    UNION ALL

    SELECT
        c.ElementId,
        c.ParentId,
        ISNULL(c.[Name], N'') AS [Name],
        c.InboxName,
        c.[Type],
        c.[Status],
        c.Created,
        c.Initialization,
        c.Started,
        c.Finished
    FROM [gt].[Element] c
    INNER JOIN UserTree ut ON c.ParentId = ut.ElementId
    WHERE c.[Status] <> 40
      AND (
          c.[Status] <> 30
          OR (c.[Finished] IS NOT NULL AND c.[Finished] >= {{1}})
      )
)
SELECT
    ElementId,
    ParentId,
    [Name],
    InboxName,
    [Type],
    [Status],
    Created,
    Initialization,
    Started,
    Finished
FROM UserTree";

            return _taskContext.Database.SqlQuery<ElementMetadataRow>(
                FormattableStringFactory.Create(sql, anchorArg, cutoffInclusiveStart));
        }

        public List<ElementMetadataRow> GetLast7DaysStatsElementsForUser(
            string userEmail,
            int? rootElementId,
            DateTime cutoffInclusiveStart)
        {
            if (string.IsNullOrWhiteSpace(userEmail))
            {
                return new List<ElementMetadataRow>();
            }

            if (_taskContext.Database.IsRelational())
            {
                return BuildLast7DaysStatsElementsSqlQuery(userEmail, rootElementId, cutoffInclusiveStart)
                    .AsEnumerable()
                    .ToList();
            }

            bool ChildPredicate(Element c) =>
                c.Status != Status.Deleted &&
                (c.Status != Status.Finished || (c.Finished.HasValue && c.Finished.Value >= cutoffInclusiveStart));

            return TraverseInMemorySubtree(userEmail, rootElementId, ChildPredicate, ToMetadataRow);
        }

        public IQueryable<ElementSearchRow> BuildSearchElementsSqlQuery(
            string userEmail,
            int? rootElementId,
            bool includeFinished)
        {
            const string activeOnlyFilter = @"
      AND c.[Status] <> 30";

            string anchorClause = rootElementId.HasValue ? ElementRootAnchorSql : UserRootAnchorSql;
            string statusFilterClause = includeFinished ? string.Empty : activeOnlyFilter;
            object anchorArg = rootElementId.HasValue ? (object)rootElementId.Value : userEmail;

            var sql = $@"
WITH UserTree AS (
    SELECT
        u.ElementId,
        u.ParentId,
        ISNULL(u.[Name], N'') AS [Name],
        u.InboxName,
        u.[Type],
        u.[Status],
        u.Created,
        u.Finished
    FROM [gt].[Element] u{anchorClause}

    UNION ALL

    SELECT
        c.ElementId,
        c.ParentId,
        ISNULL(c.[Name], N'') AS [Name],
        c.InboxName,
        c.[Type],
        c.[Status],
        c.Created,
        c.Finished
    FROM [gt].[Element] c
    INNER JOIN UserTree ut ON c.ParentId = ut.ElementId
    WHERE c.[Status] <> 40{statusFilterClause}
)
SELECT
    ut.ElementId,
    ut.ParentId,
    ut.[Name],
    ut.InboxName,
    ut.[Type],
    ut.[Status],
    ut.Created,
    ut.Finished,
    e.Details
FROM UserTree ut
INNER JOIN [gt].[Element] e ON e.ElementId = ut.ElementId";

            return _taskContext.Database.SqlQuery<ElementSearchRow>(
                FormattableStringFactory.Create(sql, anchorArg));
        }

        public IEnumerable<ElementSearchRow> EnumerateSearchElementsForUser(
            string userEmail,
            int? rootElementId,
            bool includeFinished)
        {
            if (string.IsNullOrWhiteSpace(userEmail))
            {
                return Enumerable.Empty<ElementSearchRow>();
            }

            if (_taskContext.Database.IsRelational())
            {
                return BuildSearchElementsSqlQuery(userEmail, rootElementId, includeFinished).AsEnumerable();
            }

            bool ChildPredicate(Element c) =>
                c.Status != Status.Deleted &&
                (includeFinished || c.Status != Status.Finished);

            return TraverseInMemorySubtree(userEmail, rootElementId, ChildPredicate, ToSearchRow);
        }

        private List<TRow> TraverseInMemorySubtree<TRow>(
            string userEmail,
            int? rootElementId,
            Func<Element, bool> childPredicate,
            Func<Element, TRow> selector)
        {
            var allElements = _taskContext.Element.AsNoTracking().ToList();
            Element anchor;
            if (rootElementId.HasValue)
            {
                anchor = allElements.SingleOrDefault(e => e.ElementId == rootElementId.Value && e.Status != Status.Deleted);
            }
            else
            {
                var rootIds = allElements.Where(e => e.ParentId == null).Select(e => e.ElementId).ToHashSet();
                anchor = allElements.SingleOrDefault(e =>
                    e.Type == ElementType.User &&
                    e.Status != Status.Deleted &&
                    e.ParentId.HasValue &&
                    rootIds.Contains(e.ParentId.Value) &&
                    string.Equals(e.Name, userEmail, StringComparison.OrdinalIgnoreCase));
            }

            if (anchor == null)
            {
                return new List<TRow>();
            }

            var childrenByParent = allElements
                .Where(e => e.ParentId.HasValue && childPredicate(e))
                .GroupBy(e => e.ParentId.Value)
                .ToDictionary(g => g.Key, g => g.ToList());

            var results = new List<TRow>();
            var visited = new HashSet<int>();
            var queue = new Queue<Element>();
            queue.Enqueue(anchor);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (!visited.Add(current.ElementId))
                {
                    continue;
                }

                results.Add(selector(current));

                if (childrenByParent.TryGetValue(current.ElementId, out var children))
                {
                    foreach (var child in children)
                    {
                        queue.Enqueue(child);
                    }
                }
            }

            return results;
        }

        private static ElementMetadataRow ToMetadataRow(Element element)
        {
            return new ElementMetadataRow
            {
                ElementId = element.ElementId,
                ParentId = element.ParentId,
                Name = element.Name ?? string.Empty,
                InboxName = element.InboxName,
                Type = (int)element.Type,
                Status = (int)element.Status,
                Created = element.Created,
                Initialization = element.Initialization,
                Started = element.Started,
                Finished = element.Finished
            };
        }

        private static ElementSearchRow ToSearchRow(Element element)
        {
            return new ElementSearchRow
            {
                ElementId = element.ElementId,
                ParentId = element.ParentId,
                Name = element.Name ?? string.Empty,
                InboxName = element.InboxName,
                Type = (int)element.Type,
                Status = (int)element.Status,
                Created = element.Created,
                Finished = element.Finished,
                Details = element.Details
            };
        }

        public UserElementRow GetElementWithPathForUser(int elementId, string userEmail)
        {
            if (elementId <= 0 || string.IsNullOrWhiteSpace(userEmail))
            {
                return null;
            }

            var ancestors = GetAncestors(elementId);
            if (ancestors.Count == 0 || ancestors.Any(a => a.Status == (int)Status.Deleted))
            {
                return null;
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
                return null;
            }

            var element = GetByIdNoTracking(elementId);
            if (element == null || element.Status == Status.Deleted)
            {
                return null;
            }

            var segments = new List<string>();
            foreach (var ancestor in ancestors.OrderBy(a => a.Depth))
            {
                if (ancestor.Type == (int)ElementType.User)
                {
                    break;
                }
                segments.Add(ancestor.Name ?? string.Empty);
            }
            segments.Reverse();

            return new UserElementRow
            {
                ElementId = element.ElementId,
                ParentId = element.ParentId,
                Name = element.Name ?? string.Empty,
                Details = element.Details,
                DetailsType = element.DetailsType,
                InboxName = element.InboxName,
                ExternalId = element.ExternalId,
                SourceUrl = element.SourceUrl,
                Type = (int)element.Type,
                Status = (int)element.Status,
                Created = element.Created,
                Initialization = element.Initialization,
                Started = element.Started,
                Finished = element.Finished,
                Path = segments.Count > 0 ? string.Join(" / ", segments) : (element.Name ?? string.Empty)
            };
        }

        public IQueryable<int> BuildIsSelfOrDescendantSqlQuery(int candidateDescendantId, int ancestorId)
        {
            return _taskContext.Database.SqlQuery<int>($@"
WITH Ancestors AS (
    SELECT ElementId, ParentId
    FROM [gt].[Element]
    WHERE ElementId = {candidateDescendantId}

    UNION ALL

    SELECT p.ElementId, p.ParentId
    FROM [gt].[Element] p
    INNER JOIN Ancestors a ON p.ElementId = a.ParentId
)
SELECT CASE WHEN EXISTS (SELECT 1 FROM Ancestors WHERE ElementId = {ancestorId}) THEN 1 ELSE 0 END AS Value");
        }

        public bool IsSelfOrDescendant(int candidateDescendantId, int ancestorId)
        {
            if (candidateDescendantId == ancestorId)
            {
                return true;
            }

            if (_taskContext.Database.IsRelational())
            {
                return BuildIsSelfOrDescendantSqlQuery(candidateDescendantId, ancestorId)
                    .AsEnumerable()
                    .FirstOrDefault() == 1;
            }

            var byId = _taskContext.Element.AsNoTracking().ToDictionary(e => e.ElementId);
            var visited = new HashSet<int>();
            int? currentId = candidateDescendantId;
            while (currentId.HasValue && visited.Add(currentId.Value))
            {
                if (currentId.Value == ancestorId)
                {
                    return true;
                }
                currentId = byId.TryGetValue(currentId.Value, out var node) ? node.ParentId : null;
            }

            return false;
        }

        public Infrastructure.Element GetByIdNoTracking(int elementId)
        {
            return _taskContext.Element.AsNoTracking().SingleOrDefault(e => e.ElementId == elementId);
        }

        public Infrastructure.Element GetByExternalIdNoTracking(string externalId)
        {
            return _taskContext.Element.AsNoTracking().SingleOrDefault(e => e.ExternalId == externalId);
        }

        public void AddDirect(Infrastructure.Element entity)
        {
            _taskContext.Element.Add(entity);
        }

        public void UpdateDirect(Infrastructure.Element entity)
        {
            var tracked = _taskContext.ChangeTracker.Entries<Infrastructure.Element>()
                .FirstOrDefault(e => e.Entity.ElementId == entity.ElementId);
            if (tracked != null)
            {
                tracked.State = EntityState.Detached;
            }

            _taskContext.Element.Update(entity);
        }
    }
}
