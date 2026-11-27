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
        Infrastructure.Element GetByIdNoTracking(int elementId);
        Infrastructure.Element GetByExternalIdNoTracking(string externalId);
        void AddDirect(Infrastructure.Element entity);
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
    }
}
