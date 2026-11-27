using AutoMapper;
using Microsoft.EntityFrameworkCore;
using ProductivityTools.DateTimeTools;
using ProductivityTools.GetTask3.App.Commands.Models;
using ProductivityTools.GetTask3.CoreObjects.Tomato;
using ProductivityTools.GetTask3.Domain;
using ProductivityTools.GetTask3.Infrastructure;
using ProductivityTools.GetTask3.Infrastructure.Repositories;
using ProductivityTools.GetTask3.SignalRHubs;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace ProductivityTools.GetTask3.App.Commands
{
    public interface IGTaskCommands
    {
        int Add(string name, string details, string detailsType, int? bagId, bool finished);
        AddToInboxCommandResult AddToInbox(AddToInboxRequest request, string userEmail);
        void AddBag(string bagName, string details, string detailsType, int? bagId);
        void Finish(int elementId);
        void Start(int elementId);
        void ChangeType(int elementId, CoreObjects.ElementType type);
        void SetInboxName(int elementId, string inboxName);
        void ClearInboxName(int elementId);

        void Undone(int elementId);
        void Delay(int elementId, DateTime dateTime);
        void Remove(int elementId);
        void AddToTomato(List<int> elementIds, string userName);
        void AddToTomato(string name, string details, int parentId);
        void FinishTomato(bool finishAlsoTasks, string userName);
        void Move(int[] elementIds, int target, string userName);

        void Save(int parentId, int elementId, string name, string details, string detailsType, string userName);
    }


    public class TaskCommands : IGTaskCommands
    {
        ITaskUnitOfWork _taskUnitOfWork;
        IDateTimePT _dateTime;
        protected readonly IMapper _mapper;


        public TaskCommands(ITaskUnitOfWork taskUnitOfWork, IDateTimePT datetime, IMapper mapper)
        {
            _taskUnitOfWork = taskUnitOfWork;
            _dateTime = datetime;
            _mapper = mapper;
        }

        public int Add(string name, string details, string detailsType, int? bagId, bool finished)
        {
            var r = AddElement(name, details, detailsType, CoreObjects.ElementType.Task, bagId, finished);
            return r;
        }

        private const int MaxTaskNameLength = 250;
        private const int MaxExternalIdLength = 128;
        private const int MaxSourceUrlLength = 500;
        private const int MaxDetailsTypeLength = 10;

        public AddToInboxCommandResult AddToInbox(AddToInboxRequest request, string userEmail)
        {
            if (request == null)
            {
                return AddToInboxCommandResult.Fail(AddToInboxOutcome.InvalidRequest, "INVALID_REQUEST", "Request body is required.");
            }

            var trimmedName = request.Name?.Trim();
            if (string.IsNullOrEmpty(trimmedName))
            {
                return AddToInboxCommandResult.Fail(AddToInboxOutcome.InvalidRequest, "INVALID_NAME", "Task name is required.");
            }

            var safeName = TruncateSafely(trimmedName, MaxTaskNameLength);

            var externalId = string.IsNullOrWhiteSpace(request.ExternalId) ? null : request.ExternalId.Trim();
            if (externalId != null && externalId.Length > MaxExternalIdLength)
            {
                return AddToInboxCommandResult.Fail(AddToInboxOutcome.InvalidRequest, "EXTERNAL_ID_TOO_LONG", $"ExternalId must not exceed {MaxExternalIdLength} characters.");
            }

            var sourceUrl = string.IsNullOrWhiteSpace(request.SourceUrl) ? null : request.SourceUrl.Trim();
            if (sourceUrl != null && sourceUrl.Length > MaxSourceUrlLength)
            {
                return AddToInboxCommandResult.Fail(AddToInboxOutcome.InvalidRequest, "SOURCE_URL_TOO_LONG", $"SourceUrl must not exceed {MaxSourceUrlLength} characters.");
            }

            // (a) Idempotency lookup by ExternalId scoped to current user
            if (externalId != null)
            {
                var existingResult = TryBuildExistingExternalIdResult(externalId, request.InboxElementId, userEmail);
                if (existingResult != null)
                {
                    return existingResult;
                }
            }

            // (b) Validate inbox existence, ownership, non-deleted state, and InboxName
            if (request.InboxElementId <= 0)
            {
                return AddToInboxCommandResult.Fail(AddToInboxOutcome.InvalidRequest, "INVALID_INBOX", "InboxElementId must be a positive integer.");
            }

            var inbox = _taskUnitOfWork.TaskRepository.GetByIdNoTracking(request.InboxElementId);
            if (inbox == null)
            {
                return AddToInboxCommandResult.Fail(AddToInboxOutcome.InboxDeleted, "INBOX_DELETED", $"Target inbox {request.InboxElementId} was not found.");
            }

            var ownership = _taskUnitOfWork.TaskRepository.CheckOwnership(inbox.ElementId, userEmail);
            if (!ownership.IsOwned)
            {
                return AddToInboxCommandResult.Fail(AddToInboxOutcome.Forbidden, "FORBIDDEN", "User does not have access to the specified inbox.");
            }

            if (inbox.Status == Status.Deleted || ownership.HasDeletedAncestor)
            {
                return AddToInboxCommandResult.Fail(AddToInboxOutcome.InboxDeleted, "INBOX_DELETED", $"Target inbox {request.InboxElementId} has been deleted.");
            }

            var trimmedInboxName = inbox.InboxName?.Trim();
            if (string.IsNullOrEmpty(trimmedInboxName))
            {
                return AddToInboxCommandResult.Fail(AddToInboxOutcome.InboxCleared, "INBOX_CLEARED", $"Element {request.InboxElementId} is no longer configured as an inbox.");
            }

            // (c)-(d) Insert new Task element under inbox
            var detailsType = string.IsNullOrWhiteSpace(request.DetailsType) ? "Slate" : request.DetailsType.Trim();
            if (detailsType.Length > MaxDetailsTypeLength)
            {
                detailsType = detailsType.Substring(0, MaxDetailsTypeLength);
            }

            var details = string.IsNullOrWhiteSpace(request.Details)
                ? BuildDefaultPlateDetails(safeName)
                : request.Details;

            var domainElement = new Domain.Element(safeName, details, detailsType, CoreObjects.ElementType.Task, inbox.ElementId);
            domainElement.SetExternalSource(externalId, sourceUrl);

            var entity = _mapper.Map<Infrastructure.Element>(domainElement);
            _taskUnitOfWork.TaskRepository.AddDirect(entity);

            try
            {
                _taskUnitOfWork.Commit();
            }
            catch (DbUpdateException) when (externalId != null)
            {
                // Handle concurrent unique index violation on ExternalId gracefully
                _taskUnitOfWork.RejectChanges();
                var racedResult = TryBuildExistingExternalIdResult(externalId, request.InboxElementId, userEmail);
                if (racedResult != null)
                {
                    return racedResult;
                }
                throw;
            }

            return AddToInboxCommandResult.Ok(new AddToInboxResponse
            {
                ElementId = entity.ElementId,
                ParentId = inbox.ElementId,
                InboxName = trimmedInboxName,
                Status = (int)entity.Status,
                AlreadyExisted = false
            });
        }

        private AddToInboxCommandResult TryBuildExistingExternalIdResult(string externalId, int requestedInboxElementId, string userEmail)
        {
            var existing = _taskUnitOfWork.TaskRepository.GetByExternalIdNoTracking(externalId);
            if (existing == null)
            {
                return null;
            }

            var existingOwnership = _taskUnitOfWork.TaskRepository.CheckOwnership(existing.ElementId, userEmail);
            if (!existingOwnership.IsOwned)
            {
                return AddToInboxCommandResult.Fail(AddToInboxOutcome.ExternalIdConflict, "EXTERNAL_ID_CONFLICT", "An element with the provided ExternalId already exists.");
            }

            var parent = existing.ParentId.HasValue
                ? _taskUnitOfWork.TaskRepository.GetByIdNoTracking(existing.ParentId.Value)
                : null;

            return AddToInboxCommandResult.Ok(new AddToInboxResponse
            {
                ElementId = existing.ElementId,
                ParentId = existing.ParentId ?? requestedInboxElementId,
                InboxName = parent?.InboxName?.Trim(),
                Status = (int)existing.Status,
                AlreadyExisted = true
            });
        }

        private static string TruncateSafely(string value, int maxLength)
        {
            if (value.Length <= maxLength)
            {
                return value;
            }

            int cut = char.IsHighSurrogate(value[maxLength - 1]) ? maxLength - 1 : maxLength;
            return value.Substring(0, cut);
        }

        private static string BuildDefaultPlateDetails(string title)
        {
            return JsonSerializer.Serialize(new object[]
            {
                new { type = "title", children = new[] { new { text = title } } },
                new { type = "p", children = new[] { new { text = "" } } }
            });
        }

        public void AddBag(string bagName, string detailsType, string details, int? bagId)
        {
            AddElement(bagName, details, detailsType, CoreObjects.ElementType.TaskBag, bagId, false);
        }

        private int AddElement(string name, string details, string detailsType, CoreObjects.ElementType type, int? parentId, bool finished)
        {

            Domain.Element e = new Domain.Element(name, details, detailsType, type, parentId);

            if (finished)
            {
                e.Finish(_dateTime.Now);
            }

            Infrastructure.Element d = _mapper.Map<Infrastructure.Element>(e);
            _taskUnitOfWork.TaskRepository.Add(d);
            _taskUnitOfWork.Commit();
            return d.ElementId;
        }

        public void Finish(int elementId)
        {
            var element = _taskUnitOfWork.TaskRepository.Get(elementId);
            var domain = _mapper.Map<Domain.Element>(element);
            domain.Finish(_dateTime.Now);
            element = _mapper.Map<Infrastructure.Element>(domain);
            _taskUnitOfWork.TaskRepository.Update(element);
            _taskUnitOfWork.Commit();
        }

        public void Start(int elementId)
        {
            var element = _taskUnitOfWork.TaskRepository.Get(elementId);
            Domain.Element d = _mapper.Map<Domain.Element>(element);

            d.Start(_dateTime.Now);
            element = _mapper.Map<Infrastructure.Element>(d);

            _taskUnitOfWork.TaskRepository.Update(element);
            _taskUnitOfWork.Commit();
        }

        public void ChangeType(int elementId, CoreObjects.ElementType elementType)
        {
            var element = _taskUnitOfWork.TaskRepository.Get(elementId);
            Domain.Element d = _mapper.Map<Domain.Element>(element);
            d.ChangeType(elementType);
            element = _mapper.Map<Infrastructure.Element>(d);

            _taskUnitOfWork.TaskRepository.Update(element);
            _taskUnitOfWork.Commit();
        }

        public void SetInboxName(int elementId, string inboxName)
        {
            var element = _taskUnitOfWork.TaskRepository.Get(elementId);
            Domain.Element d = _mapper.Map<Domain.Element>(element);
            d.SetInboxName(inboxName);
            element = _mapper.Map<Infrastructure.Element>(d);

            _taskUnitOfWork.TaskRepository.Update(element);
            _taskUnitOfWork.Commit();
        }

        public void ClearInboxName(int elementId)
        {
            var element = _taskUnitOfWork.TaskRepository.Get(elementId);
            Domain.Element d = _mapper.Map<Domain.Element>(element);
            d.ClearInboxName();
            element = _mapper.Map<Infrastructure.Element>(d);

            _taskUnitOfWork.TaskRepository.Update(element);
            _taskUnitOfWork.Commit();
        }

        public void Undone(int elementId)
        {
            var element = _taskUnitOfWork.TaskRepository.Get(elementId);
            Domain.Element d = _mapper.Map<Domain.Element>(element);
            d.Undone();
            element = _mapper.Map<Infrastructure.Element>(d);
            _taskUnitOfWork.TaskRepository.Update(element);
            _taskUnitOfWork.Commit();
        }

        public void Delay(int elementId, DateTime initializationDate)
        {
            var element = _taskUnitOfWork.TaskRepository.Get(elementId);
            Domain.Element d = _mapper.Map<Domain.Element>(element);

            d.Delay(initializationDate);
            element = _mapper.Map<Infrastructure.Element>(d);

            _taskUnitOfWork.TaskRepository.Update(element);
            _taskUnitOfWork.Commit();
        }

        public void Remove(int elementId)
        {
            var element = _taskUnitOfWork.TaskRepository.Get(elementId);
            Domain.Element d = _mapper.Map<Domain.Element>(element);

            d.Delete();
            element = _mapper.Map<Infrastructure.Element>(d);

            _taskUnitOfWork.TaskRepository.Update(element);
            _taskUnitOfWork.Commit();
        }

        public void AddToTomato(List<int> elementIds, string userName)
        {
            Infrastructure.Tomato curentTomato = _taskUnitOfWork.TomatoRepository.GetCurrent();
            if (curentTomato == null)
            {
                curentTomato = new Infrastructure.Tomato();
                curentTomato.Status = Status.New;
            }

            List<Infrastructure.Element> elements = _taskUnitOfWork.TaskRepository.GetElements(elementIds,userName);
            elements.ForEach(x =>
            {
                //I removed this functionality for now
                //x.AddToTomato(curentTomato);
                //Infrastructure.Element d = _mapper.Map<Infrastructure.Element>(x);
                //_taskUnitOfWork.TaskRepository.Update(d);
            });
            _taskUnitOfWork.Commit();


            //pw: move to repository
            //var tomatoItems = elementIds.ToList().Select(x => new Infrastructure.TomatoElement() { ElementId = x }).ToList();
            //var tomato = new Infrastructure.Tomato() { Status = CoreObjects.Tomato.Status.New, Items = tomatoItems };
            //_taskUnitOfWork.TomatoRepository.Add(tomato);
            //_taskUnitOfWork.Commit();
        }

        public void AddToTomato(string name, string details, int parentId)
        {
            Infrastructure.Tomato infrastructure = _taskUnitOfWork.TomatoRepository.GetCurrent();
            var curentTomato = _mapper.Map<Domain.Tomato>(infrastructure);

            if (curentTomato == null)
            {
                curentTomato = new Domain.Tomato();
                curentTomato.Status = Status.New;
            }

            var element = new Domain.Element(name, details, "", CoreObjects.ElementType.Task, parentId);
            element.AddToTomato(curentTomato);
            Infrastructure.Element d = _mapper.Map<Infrastructure.Element>(element);

            _taskUnitOfWork.TaskRepository.Add(d);
            // _taskUnitOfWork.TomatoRepository.Update(curentTomato);
            _taskUnitOfWork.Commit();
        }

        public void FinishTomato(bool finishAlsoTask, string userName)
        {
            Infrastructure.Tomato itomato = _taskUnitOfWork.TomatoRepository.GetCurrent();
            var tomato = _mapper.Map<Domain.Tomato>(itomato);

            tomato.Finish();
            Infrastructure.Tomato d = _mapper.Map<Infrastructure.Tomato>(tomato);
            _taskUnitOfWork.TomatoRepository.Update(d);

            if (finishAlsoTask)
            {
                List<Infrastructure.Element> ielements = _taskUnitOfWork.TaskRepository.GetElements(tomato.Elements.Select(x => x.ElementId).ToList(), userName);
                List<Domain.Element> elements = _mapper.Map<List<Domain.Element>>(ielements);
                //pw: chage it
                elements.ForEach(x =>
                {
                    x.Finish(DateTime.Now);
                    Infrastructure.Element d = _mapper.Map<Infrastructure.Element>(x);
                    _taskUnitOfWork.TaskRepository.Update(d);
                });
            }

            _taskUnitOfWork.Commit();
        }

        public void Move(int[] elementIds, int target, string userName)
        {
            var elements = _taskUnitOfWork.TaskRepository.GetElements(elementIds.ToList(), userName);
            foreach (Infrastructure.Element element in elements)
            {
                var domain = _mapper.Map<Domain.Element>(element);
                domain.ChangeParent(target);
                var dbupdate = _mapper.Map<Infrastructure.Element>(domain);
                _taskUnitOfWork.TaskRepository.Update(dbupdate);
            }

            _taskUnitOfWork.Commit();

        }

        public void Save(int parentId, int elementId, string name, string details, string detailsType, string userName)
        {

            Infrastructure.Element element = _taskUnitOfWork.TaskRepository.GetElements(new List<int> { elementId }, userName).Single(); ;
            Domain.Element el = _mapper.Map<Domain.Element>(element);
            el.Update(parentId, name, details, detailsType);
            element = _mapper.Map<Infrastructure.Element>(el);
            Infrastructure.Element d = _mapper.Map<Infrastructure.Element>(element);
            _taskUnitOfWork.TaskRepository.Update(d);
            _taskUnitOfWork.Commit();
        }
    }
}
