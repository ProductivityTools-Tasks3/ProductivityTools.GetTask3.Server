using System;

namespace ProductivityTools.GetTask3.Infrastructure.Objects
{
    public class UserElementRow
    {
        public int ElementId { get; set; }
        public int? ParentId { get; set; }
        public string Name { get; set; }
        public string Details { get; set; }
        public string DetailsType { get; set; }
        public string InboxName { get; set; }
        public string ExternalId { get; set; }
        public string SourceUrl { get; set; }
        public int Type { get; set; }
        public int Status { get; set; }
        public DateTime Created { get; set; }
        public DateTime? Initialization { get; set; }
        public DateTime? Started { get; set; }
        public DateTime? Finished { get; set; }
        public string Path { get; set; }
    }

    public class ElementMetadataRow
    {
        public int ElementId { get; set; }
        public int? ParentId { get; set; }
        public string Name { get; set; }
        public string InboxName { get; set; }
        public int Type { get; set; }
        public int Status { get; set; }
        public DateTime Created { get; set; }
        public DateTime? Initialization { get; set; }
        public DateTime? Started { get; set; }
        public DateTime? Finished { get; set; }
    }

    public class ElementSearchRow
    {
        public int ElementId { get; set; }
        public int? ParentId { get; set; }
        public string Name { get; set; }
        public string InboxName { get; set; }
        public int Type { get; set; }
        public int Status { get; set; }
        public DateTime Created { get; set; }
        public DateTime? Finished { get; set; }
        public string Details { get; set; }
    }

    public class ElementAncestorRow
    {
        public int ElementId { get; set; }
        public int? ParentId { get; set; }
        public string Name { get; set; }
        public int Type { get; set; }
        public int Status { get; set; }
        public int Depth { get; set; }
    }
}
