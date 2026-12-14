using System;

namespace ProductivityTools.GetTask3.App.Commands.Models
{
    public class CreateElementForUserRequest
    {
        public string Name { get; set; }
        public int? ParentId { get; set; }
        public int? InboxElementId { get; set; }
        public string Details { get; set; }
        public string DetailsType { get; set; }
        public string ExternalId { get; set; }
        public string SourceUrl { get; set; }
        public bool IsBag { get; set; }
    }

    public class CreateElementForUserResult
    {
        public int ElementId { get; set; }
        public int? ParentId { get; set; }
        public string InboxName { get; set; }
        public string Name { get; set; }
        public string Type { get; set; }
        public string Status { get; set; }
        public bool AlreadyExisted { get; set; }
    }

    public class ElementMutationResult
    {
        public int ElementId { get; set; }
        public int? ParentId { get; set; }
        public int? PreviousParentId { get; set; }
        public string Name { get; set; }
        public string Type { get; set; }
        public string Status { get; set; }
        public string InboxName { get; set; }
        public DateTime? Initialization { get; set; }
        public DateTime? Started { get; set; }
        public DateTime? Finished { get; set; }
    }
}
