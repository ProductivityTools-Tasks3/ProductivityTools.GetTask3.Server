using System;
using System.Collections.Generic;

namespace ProductivityTools.GetTask3.App.Queries.Models
{
    public class UserTreeNodeView
    {
        public int ElementId { get; set; }
        public int? ParentId { get; set; }
        public string Name { get; set; }
        public string Type { get; set; }
        public string Status { get; set; }
        public string InboxName { get; set; }
        public DateTime Created { get; set; }
        public DateTime? Initialization { get; set; }
        public DateTime? Started { get; set; }
        public DateTime? Finished { get; set; }
        public List<UserTreeNodeView> Elements { get; set; } = new List<UserTreeNodeView>();
    }

    public class TaskSearchItemView
    {
        public int ElementId { get; set; }
        public int? ParentId { get; set; }
        public string Path { get; set; }
        public string Name { get; set; }
        public string Type { get; set; }
        public string Status { get; set; }
        public string InboxName { get; set; }
        public DateTime Created { get; set; }
        public DateTime? Finished { get; set; }
        public string Preview { get; set; }
    }

    public class TaskSearchResultView
    {
        public int TotalCount { get; set; }
        public List<TaskSearchItemView> Items { get; set; } = new List<TaskSearchItemView>();
    }

    public class FinishedByDayView
    {
        public string Date { get; set; }
        public int Count { get; set; }
    }

    public class FinishedTaskSummaryView
    {
        public int ElementId { get; set; }
        public int? ParentId { get; set; }
        public string Path { get; set; }
        public string Name { get; set; }
        public DateTime? Finished { get; set; }
    }

    public class Last7DaysStatsView
    {
        public int? RootElementId { get; set; }
        public int OpenCount { get; set; }
        public int InProgressCount { get; set; }
        public int DelayedCount { get; set; }
        public int FinishedLast7DaysCount { get; set; }
        public List<FinishedByDayView> FinishedByDay { get; set; } = new List<FinishedByDayView>();
        public List<FinishedTaskSummaryView> FinishedTasks { get; set; } = new List<FinishedTaskSummaryView>();
    }
}
