using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ProductivityTools.GetTask3.App.Commands;
using ProductivityTools.GetTask3.App.Commands.Models;
using ProductivityTools.GetTask3.App.Queries;
using ProductivityTools.GetTask3.Contract;
using ProductivityTools.GetTask3.Contract.Requests;
using ProductivityTools.GetTask3.Contract.Responses;
using ProductivityTools.GetTask3.CoreObjects;
using ProductivityTools.GetTask3.CoreObjects.Tomato;
using ProductivityTools.GetTask3.Infrastructure.Objects;

namespace ProductivityTools.GetTask3.API.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class TaskController : GTController
    {
        ITaskQueries Queries;
        IGTaskCommands Commands;


        public TaskController(ITaskQueries gTaskAppQuery, IGTaskCommands gTaskApp)
        {
            this.Queries = gTaskAppQuery;
            this.Commands = gTaskApp;
        }

        // GET api/values
        [HttpGet]
        [Route("Demo")]
        public ActionResult<IEnumerable<string>> Get()
        {
            return new string[] { "value1", "value2" };
        }

        [HttpGet]
        [Route("Echo")]
        public string Echo(string name)
        {
            return $"Welcome request performed at {DateTime.Now} with param {name} on server {System.Environment.MachineName} to Application Transfers";
        }


        [HttpPost]
        [Route("Date")]
        public string GetTasks()
        {
            return DateTime.Now.ToString();
        }

        [HttpPost]
        [Authorize]
        [Route(Consts.TodayList)]
        public ElementView GetTasks([FromBody] ListRequest request = null)
        {
            string userName = "pwujczyk@google.com";
            //pw: perform mapping in this layer
            var x = Queries.GetTaskList(request?.ElementId, request.Path, base.UserEmail);
            return x;
        }

        [HttpPost]
        [Authorize]
        [Route(Consts.ThisWeekFinishedList)]
        public ElementView GetTasksFinishedThisWeek([FromBody] ListRequest request = null)
        {
            //pw: perform mapping in this layer
            string userName = "pwujczyk";
            var x = Queries.GetTaskListFinishedThisWeek(request.ElementId.Value, request.Path, userName);
            return x;
        }

        [HttpPost]
        [Authorize]
        [Route(Consts.ThisWeekFinishedListForUser)]
        public ElementView GetTasksFinishedThisWeekForUser([FromBody] ListRequest request = null)
        {
            //pw: perform mapping in this layer
            string userName = "pwujczyk";
            var x = Queries.GetTaskListFinishedThisWeek(null, null, request.UserEmail);
            return x;
        }

        [HttpPost]
        [Authorize]
        [Route("Last7DaysList")]
        public ElementView GetTasksLast7Days([FromBody] ListRequest request = null)
        {
            var x = Queries.GetTaskListFinishedLast7Days(request?.ElementId, request?.Path, base.UserEmail);
            return x;
        }

        [HttpPost]
        [Route(Consts.GetRoot)]
        [Authorize]
        public int? GetRoot([FromBody] GetRootRequest request)
        {
            var x = Queries.GetRootRequest(request.ElementId.Value, request.Path,base.UserEmail);
            return x;
        }

        [HttpPost]
        [Route("Add")]
        [Authorize]
        //returns elementId
        public int Add([FromBody] AddRequest request)
        {
            var r = Commands.Add(request.Name, request.Details, request.DetailsType, request.ParentId, request.Finished);
            return r;
        }

        [HttpPost]
        [Route("AddBag")]
        [Authorize]
        public void AddBag([FromBody] AddRequest request)
        {
            Commands.AddBag(request.Name, request.Details, request.DetailsType, request.ParentId);
        }

        [HttpPost]
        [Route(Consts.Finish)]
        [Authorize]
        public void Finish([FromBody] FinishRequest request)
        {
            Commands.Finish(request.ElementId, base.UserEmail);
        }


        [HttpPost]
        [Route(Consts.Start)]
        [Authorize]
        public void Start([FromBody] StartRequest request)
        {
            Commands.Start(request.ElementId, base.UserEmail);
        }

        [HttpPost]
        [Route(Consts.ChangeType)]
        [Authorize]
        public bool ChangeType([FromBody] ChangeTypeRequest request)
        {
            ElementType type=(ElementType)Enum.Parse(typeof(ElementType), request.Type);
            Commands.ChangeType(request.ElementId, type, base.UserEmail);
            return true;
        }

        [HttpPost]
        [Route(Consts.SetInboxName)]
        [Authorize]
        public void SetInboxName([FromBody] SetInboxNameRequest request)
        {
            Commands.SetInboxName(request.ElementId, request.InboxName, base.UserEmail);
        }

        [HttpPost]
        [Route(Consts.ClearInboxName)]
        [Authorize]
        public void ClearInboxName([FromBody] ClearInboxNameRequest request)
        {
            Commands.ClearInboxName(request.ElementId, base.UserEmail);
        }


        [HttpPost]
        [Route("Undone")]
        [Authorize]
        public void Undone([FromBody] UndoneRequest request)
        {
            Commands.Undone(request.ElementId, base.UserEmail);
        }

        [HttpPost]
        [Route(Consts.Delay)]
        [Authorize]
        public void Delay([FromBody] DelayItemRequest delayItem)
        {
            Commands.Delay(delayItem.ElementId, delayItem.InitializationDate, base.UserEmail);
        }

        [HttpPost]
        [Authorize]
        [Route(Consts.Remove)]
        public IActionResult Remove([FromBody] RemoveRequest removeRequest)
        {
            Commands.Remove(removeRequest.ElementId, base.UserEmail);
            return Ok();
        }

        [HttpPost]
        [Route(Consts.GetParent)]
        [Authorize]
        public int? GetParent([FromBody] int elementId)
        {
            var r = Queries.GetParent(elementId);
            return r;
        }

        [HttpPost]
        [Route(Consts.AddToTomatoById)]
        [Authorize]
        public void AddToTomato([FromBody] AddToTomatoByIdRequest request)
        {
            Commands.AddToTomato(request.ElementItems.ToList(), base.UserEmail);
        }

        [HttpPost]
        [Route(Consts.AddToTomatoByName)]
        [Authorize]
        public void AddToTomatoByName([FromBody] AddToTomatoByNameRequest request)
        {
            Commands.AddToTomato(request.TaskName, request.Details, request.ParentId);
        }

        [HttpPost]
        [Route(Consts.FinishTomato)]
        [Authorize]
        public void FinishTomato([FromBody] FinishTomatoRequest request)
        {
            Commands.FinishTomato(request.FinishAlsoTasks, base.UserEmail);
        }

        [HttpPost]
        [Route(Consts.GetTomato)]
        [Authorize]
        public TomatoView GetTomato()
        {
            var r = Queries.GetTomato();
            return r;
        }

        [HttpPost]
        [Route(Consts.GetTomatoReport)]
        [Authorize]
        public TomatoReportView TomatoReport()
        {
            TomatoReportView r = Queries.GetTomatoReport(DateTime.Now);
            //r.Tomatoes = new List<TomatoView>();
            //r.Tomatoes.Add(new TomatoView() { Created = DateTime.Now.AddMinutes(-20), Finished = DateTime.Now });
            //r.Tomatoes.Add(new TomatoView() { Created = DateTime.Now.AddMinutes(-40), Finished = DateTime.Now.AddMinutes(-20) });

            return r;
        }


        [HttpPost]
        [Route(Consts.Move)]
        [Authorize]
        public void Move(MoveRequest moveRequest)
        {
            Commands.Move(moveRequest.ElementIds, moveRequest.Target, base.UserEmail);
        }


        [HttpPost]
        [Route("Update")]
        [Authorize]
        public void Save(UpdateRequest update)
        {
            Commands.Save(update.ParentId, update.ElementId, update.Name, update.Details, update.DetailsType, base.UserEmail);
        }

        [HttpGet("{elementId:int}")]
        [Authorize]
        public IActionResult GetElement(int elementId)
        {
            var userEmail = TryGetUserEmail();
            if (string.IsNullOrWhiteSpace(userEmail))
            {
                return Unauthorized(new { code = "UNAUTHORIZED", message = "User email claim is missing." });
            }

            if (elementId <= 0)
            {
                return NotFound(new { code = "NOT_FOUND", message = $"Element {elementId} was not found." });
            }

            var row = Queries.GetElementForUser(elementId, userEmail);
            if (row == null)
            {
                return NotFound(new { code = "NOT_FOUND", message = $"Element {elementId} was not found." });
            }

            return Ok(new
            {
                elementId = row.ElementId,
                parentId = row.ParentId,
                name = row.Name,
                details = row.Details,
                detailsType = row.DetailsType,
                inboxName = string.IsNullOrWhiteSpace(row.InboxName) ? null : row.InboxName.Trim(),
                type = ((ElementType)row.Type).ToString(),
                status = ((Status)row.Status).ToString(),
                created = row.Created,
                initialization = row.Initialization,
                started = row.Started,
                finished = row.Finished
            });
        }

        [HttpGet]
        [Route("Inboxes")]
        [Authorize]
        public ActionResult<List<InboxItem>> GetInboxes()
        {
            var userEmail = TryGetUserEmail();
            if (string.IsNullOrWhiteSpace(userEmail))
            {
                return Unauthorized(new { code = "UNAUTHORIZED", message = "User email claim is missing." });
            }

            var inboxes = Queries.GetInboxes(userEmail);
            return Ok(inboxes);
        }

        [HttpPost]
        [Route("AddToInbox")]
        [Authorize]
        public IActionResult AddToInbox([FromBody] AddToInboxRequest request)
        {
            var userEmail = TryGetUserEmail();
            if (string.IsNullOrWhiteSpace(userEmail))
            {
                return Unauthorized(new { code = "UNAUTHORIZED", message = "User email claim is missing." });
            }

            var result = Commands.AddToInbox(request, userEmail);
            switch (result.Outcome)
            {
                case AddToInboxOutcome.Success:
                    return Ok(result.Response);
                case AddToInboxOutcome.InvalidRequest:
                    return BadRequest(new { code = result.ErrorCode, message = result.ErrorMessage });
                case AddToInboxOutcome.Forbidden:
                    return StatusCode(StatusCodes.Status403Forbidden, new { code = result.ErrorCode, message = result.ErrorMessage });
                case AddToInboxOutcome.InboxDeleted:
                    return NotFound(new { code = result.ErrorCode, message = result.ErrorMessage });
                case AddToInboxOutcome.InboxCleared:
                case AddToInboxOutcome.ExternalIdConflict:
                    return Conflict(new { code = result.ErrorCode, message = result.ErrorMessage });
                default:
                    return StatusCode(StatusCodes.Status500InternalServerError, new { code = "INTERNAL_ERROR", message = "Unexpected result." });
            }
        }
    }
}