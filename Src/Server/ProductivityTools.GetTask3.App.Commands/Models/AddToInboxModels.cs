namespace ProductivityTools.GetTask3.App.Commands.Models
{
    public class AddToInboxRequest
    {
        public int InboxElementId { get; set; }
        public string Name { get; set; }
        public string Details { get; set; }
        public string DetailsType { get; set; }
        public string ExternalId { get; set; }
        public string SourceUrl { get; set; }
    }

    public class AddToInboxResponse
    {
        public int ElementId { get; set; }
        public int ParentId { get; set; }
        public string InboxName { get; set; }
        public int Status { get; set; }
        public bool AlreadyExisted { get; set; }
    }

    public enum AddToInboxOutcome
    {
        Success,
        InvalidRequest,
        Forbidden,
        InboxDeleted,
        InboxCleared,
        ExternalIdConflict
    }

    public class AddToInboxCommandResult
    {
        public AddToInboxOutcome Outcome { get; set; }
        public AddToInboxResponse Response { get; set; }
        public string ErrorCode { get; set; }
        public string ErrorMessage { get; set; }

        public static AddToInboxCommandResult Ok(AddToInboxResponse response) => new AddToInboxCommandResult
        {
            Outcome = AddToInboxOutcome.Success,
            Response = response
        };

        public static AddToInboxCommandResult Fail(AddToInboxOutcome outcome, string code, string message) => new AddToInboxCommandResult
        {
            Outcome = outcome,
            ErrorCode = code,
            ErrorMessage = message
        };
    }
}
