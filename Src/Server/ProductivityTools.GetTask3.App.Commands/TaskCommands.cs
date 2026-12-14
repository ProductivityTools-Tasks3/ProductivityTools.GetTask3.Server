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
        CreateElementForUserResult CreateElement(CreateElementForUserRequest request, string userEmail);
        ElementMutationResult Update(int elementId, string name, Func<string, string, string> detailsBuilder, string userEmail);
        void AddBag(string bagName, string details, string detailsType, int? bagId);
        ElementMutationResult Finish(int elementId, string userEmail);
        ElementMutationResult Start(int elementId, string userEmail);
        ElementMutationResult ChangeType(int elementId, CoreObjects.ElementType type, string userEmail);
        ElementMutationResult SetInboxName(int elementId, string inboxName, string userEmail);
        ElementMutationResult ClearInboxName(int elementId, string userEmail);

        ElementMutationResult Undone(int elementId, string userEmail);
        ElementMutationResult Delay(int elementId, DateTime dateTime, string userEmail);
        ElementMutationResult Remove(int elementId, string userEmail);
        void AddToTomato(List<int> elementIds, string userName);
        void AddToTomato(string name, string details, int parentId);
        void FinishTomato(bool finishAlsoTasks, string userName);
        ElementMutationResult Move(int elementId, int targetParentId, string userEmail);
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
        private const int MaxInboxNameLength = 100;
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

        public CreateElementForUserResult CreateElement(CreateElementForUserRequest request, string userEmail)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            var trimmedName = request.Name?.Trim();
            if (string.IsNullOrEmpty(trimmedName))
            {
                throw new ArgumentException("Task name cannot be empty.", nameof(request));
            }

            var safeName = TruncateSafely(trimmedName, MaxTaskNameLength);
            var detailsType = string.IsNullOrWhiteSpace(request.DetailsType) ? "Slate" : request.DetailsType.Trim();
            if (detailsType.Length > MaxDetailsTypeLength)
            {
                detailsType = detailsType.Substring(0, MaxDetailsTypeLength);
            }

            var details = string.IsNullOrWhiteSpace(request.Details)
                ? BuildDefaultPlateDetails(safeName)
                : request.Details;

            if (request.InboxElementId.HasValue && !request.IsBag)
            {
                var cmdResult = AddToInbox(new AddToInboxRequest
                {
                    InboxElementId = request.InboxElementId.Value,
                    Name = safeName,
                    Details = details,
                    DetailsType = detailsType,
                    ExternalId = request.ExternalId,
                    SourceUrl = request.SourceUrl
                }, userEmail);

                if (cmdResult.Outcome != AddToInboxOutcome.Success)
                {
                    throw MapAddToInboxFailure(cmdResult);
                }

                return new CreateElementForUserResult
                {
                    ElementId = cmdResult.Response.ElementId,
                    ParentId = cmdResult.Response.ParentId,
                    InboxName = cmdResult.Response.InboxName,
                    Name = safeName,
                    Type = CoreObjects.ElementType.Task.ToString(),
                    Status = ((Status)cmdResult.Response.Status).ToString(),
                    AlreadyExisted = cmdResult.Response.AlreadyExisted
                };
            }

            var cleanExternalId = string.IsNullOrWhiteSpace(request.ExternalId) ? null : request.ExternalId.Trim();
            if (cleanExternalId != null && cleanExternalId.Length > MaxExternalIdLength)
            {
                throw new ArgumentException($"externalId must not exceed {MaxExternalIdLength} characters.", nameof(request));
            }

            var cleanSourceUrl = string.IsNullOrWhiteSpace(request.SourceUrl) ? null : request.SourceUrl.Trim();
            if (cleanSourceUrl != null && cleanSourceUrl.Length > MaxSourceUrlLength)
            {
                throw new ArgumentException($"sourceUrl must not exceed {MaxSourceUrlLength} characters.", nameof(request));
            }

            if (cleanExternalId != null)
            {
                var existing = _taskUnitOfWork.TaskRepository.GetByExternalIdNoTracking(cleanExternalId);
                if (existing != null)
                {
                    var existingOwnership = _taskUnitOfWork.TaskRepository.CheckOwnership(existing.ElementId, userEmail);
                    if (!existingOwnership.IsOwned)
                    {
                        throw new InvalidOperationException("EXTERNAL_ID_CONFLICT: An element with the provided externalId already exists.");
                    }

                    var existingParent = existing.ParentId.HasValue
                        ? _taskUnitOfWork.TaskRepository.GetByIdNoTracking(existing.ParentId.Value)
                        : null;

                    return new CreateElementForUserResult
                    {
                        ElementId = existing.ElementId,
                        ParentId = existing.ParentId,
                        InboxName = string.IsNullOrWhiteSpace(existingParent?.InboxName) ? null : existingParent.InboxName.Trim(),
                        Name = existing.Name,
                        Type = existing.Type.ToString(),
                        Status = existing.Status.ToString(),
                        AlreadyExisted = true
                    };
                }
            }

            Infrastructure.Element targetParent;
            int? requestedParentId = request.ParentId ?? request.InboxElementId;
            if (requestedParentId.HasValue)
            {
                if (requestedParentId.Value <= 0)
                {
                    throw new ArgumentException("Valid parentId is required.", nameof(request));
                }
                targetParent = RequireOwnedNonDeletedElement(requestedParentId.Value, userEmail, allowUserRoot: true);
            }
            else
            {
                targetParent = _taskUnitOfWork.TaskRepository.GetUserRootNoTracking(userEmail)
                    ?? throw new UnauthorizedAccessException($"User '{userEmail}' is not registered in GetTask3.");
            }

            var elementType = request.IsBag ? CoreObjects.ElementType.TaskBag : CoreObjects.ElementType.Task;
            var domain = new Domain.Element(safeName, details, detailsType, elementType, targetParent.ElementId);
            domain.SetExternalSource(cleanExternalId, cleanSourceUrl);

            var entity = _mapper.Map<Infrastructure.Element>(domain);
            _taskUnitOfWork.TaskRepository.AddDirect(entity);

            try
            {
                _taskUnitOfWork.Commit();
            }
            catch (DbUpdateException) when (cleanExternalId != null)
            {
                _taskUnitOfWork.RejectChanges();
                var raced = _taskUnitOfWork.TaskRepository.GetByExternalIdNoTracking(cleanExternalId);
                if (raced != null && _taskUnitOfWork.TaskRepository.CheckOwnership(raced.ElementId, userEmail).IsOwned)
                {
                    return new CreateElementForUserResult
                    {
                        ElementId = raced.ElementId,
                        ParentId = raced.ParentId,
                        Name = raced.Name,
                        Type = raced.Type.ToString(),
                        Status = raced.Status.ToString(),
                        AlreadyExisted = true
                    };
                }
                throw;
            }

            return new CreateElementForUserResult
            {
                ElementId = entity.ElementId,
                ParentId = targetParent.ElementId,
                InboxName = string.IsNullOrWhiteSpace(targetParent.InboxName) ? null : targetParent.InboxName.Trim(),
                Name = entity.Name,
                Type = entity.Type.ToString(),
                Status = entity.Status.ToString(),
                AlreadyExisted = false
            };
        }

        public ElementMutationResult Update(int elementId, string name, Func<string, string, string> detailsBuilder, string userEmail)
        {
            var existing = RequireOwnedNonDeletedElement(elementId, userEmail, allowUserRoot: false);
            var resolvedName = !string.IsNullOrWhiteSpace(name)
                ? TruncateSafely(name.Trim(), MaxTaskNameLength)
                : existing.Name;

            var updatedDetails = detailsBuilder != null
                ? detailsBuilder(resolvedName, existing.Details)
                : existing.Details;

            var domain = _mapper.Map<Domain.Element>(existing);
            domain.Update(existing.ParentId.Value, resolvedName, updatedDetails, "Slate");
            var updated = _mapper.Map<Infrastructure.Element>(domain);

            _taskUnitOfWork.TaskRepository.UpdateDirect(updated);
            _taskUnitOfWork.Commit();

            return MapMutationResult(updated);
        }

        public ElementMutationResult Start(int elementId, string userEmail)
        {
            var existing = RequireOwnedNonDeletedElement(elementId, userEmail, allowUserRoot: false);
            var domain = _mapper.Map<Domain.Element>(existing);
            domain.Start(_dateTime.Now);
            var updated = _mapper.Map<Infrastructure.Element>(domain);

            _taskUnitOfWork.TaskRepository.UpdateDirect(updated);
            _taskUnitOfWork.Commit();

            return MapMutationResult(updated);
        }

        public ElementMutationResult Finish(int elementId, string userEmail)
        {
            var existing = RequireOwnedNonDeletedElement(elementId, userEmail, allowUserRoot: false);
            var domain = _mapper.Map<Domain.Element>(existing);
            domain.Finish(_dateTime.Now);
            var updated = _mapper.Map<Infrastructure.Element>(domain);

            _taskUnitOfWork.TaskRepository.UpdateDirect(updated);
            _taskUnitOfWork.Commit();

            return MapMutationResult(updated);
        }

        public ElementMutationResult Undone(int elementId, string userEmail)
        {
            var existing = RequireOwnedNonDeletedElement(elementId, userEmail, allowUserRoot: false);
            var domain = _mapper.Map<Domain.Element>(existing);
            domain.Undone();
            var updated = _mapper.Map<Infrastructure.Element>(domain);

            _taskUnitOfWork.TaskRepository.UpdateDirect(updated);
            _taskUnitOfWork.Commit();

            return MapMutationResult(updated);
        }

        public ElementMutationResult Delay(int elementId, DateTime initializationDate, string userEmail)
        {
            var existing = RequireOwnedNonDeletedElement(elementId, userEmail, allowUserRoot: false);
            var domain = _mapper.Map<Domain.Element>(existing);
            domain.Delay(initializationDate);
            var updated = _mapper.Map<Infrastructure.Element>(domain);

            _taskUnitOfWork.TaskRepository.UpdateDirect(updated);
            _taskUnitOfWork.Commit();

            return MapMutationResult(updated);
        }

        public ElementMutationResult Move(int elementId, int targetParentId, string userEmail)
        {
            var targetParent = ValidateMoveTarget(targetParentId, userEmail);
            var (updated, previousParentId) = PrepareMove(elementId, targetParent, userEmail);

            _taskUnitOfWork.TaskRepository.UpdateDirect(updated);
            _taskUnitOfWork.Commit();

            var result = MapMutationResult(updated);
            result.PreviousParentId = previousParentId;
            return result;
        }

        public void Move(int[] elementIds, int target, string userName)
        {
            if (elementIds == null || elementIds.Length == 0)
            {
                return;
            }

            var targetParent = ValidateMoveTarget(target, userName);
            foreach (var elementId in elementIds.Distinct())
            {
                var (updated, _) = PrepareMove(elementId, targetParent, userName);
                _taskUnitOfWork.TaskRepository.UpdateDirect(updated);
            }

            _taskUnitOfWork.Commit();
        }

        private Infrastructure.Element ValidateMoveTarget(int targetParentId, string userEmail)
        {
            if (targetParentId <= 0)
            {
                throw new ArgumentException("Valid targetParentId is required.", nameof(targetParentId));
            }

            return RequireOwnedNonDeletedElement(targetParentId, userEmail, allowUserRoot: true);
        }

        private (Infrastructure.Element Updated, int? PreviousParentId) PrepareMove(int elementId, Infrastructure.Element targetParent, string userEmail)
        {
            var existing = RequireOwnedNonDeletedElement(elementId, userEmail, allowUserRoot: false);

            if (existing.ElementId == targetParent.ElementId ||
                _taskUnitOfWork.TaskRepository.IsSelfOrDescendant(targetParent.ElementId, existing.ElementId))
            {
                throw new InvalidOperationException("Cannot move an element onto itself or one of its descendants.");
            }

            var previousParentId = existing.ParentId;
            var domain = _mapper.Map<Domain.Element>(existing);
            domain.ChangeParent(targetParent.ElementId);
            var updated = _mapper.Map<Infrastructure.Element>(domain);
            return (updated, previousParentId);
        }

        public ElementMutationResult Remove(int elementId, string userEmail)
        {
            var existing = RequireOwnedNonDeletedElement(elementId, userEmail, allowUserRoot: false);
            var domain = _mapper.Map<Domain.Element>(existing);
            domain.Delete();
            var updated = _mapper.Map<Infrastructure.Element>(domain);

            _taskUnitOfWork.TaskRepository.UpdateDirect(updated);
            _taskUnitOfWork.Commit();

            return MapMutationResult(updated);
        }

        public ElementMutationResult ChangeType(int elementId, CoreObjects.ElementType type, string userEmail)
        {
            if (type == CoreObjects.ElementType.NotDefined || type == CoreObjects.ElementType.User)
            {
                throw new ArgumentException("Type must be one of: 'Task', 'TaskBag', 'TaskList'.", nameof(type));
            }

            var existing = RequireOwnedNonDeletedElement(elementId, userEmail, allowUserRoot: false);
            var domain = _mapper.Map<Domain.Element>(existing);
            domain.ChangeType(type);
            var updated = _mapper.Map<Infrastructure.Element>(domain);

            _taskUnitOfWork.TaskRepository.UpdateDirect(updated);
            _taskUnitOfWork.Commit();

            return MapMutationResult(updated);
        }

        public ElementMutationResult SetInboxName(int elementId, string inboxName, string userEmail)
        {
            var trimmed = inboxName?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                throw new ArgumentException("inboxName cannot be empty. Use ClearInboxName to remove an inbox name.", nameof(inboxName));
            }
            if (trimmed.Length > MaxInboxNameLength)
            {
                throw new ArgumentException($"inboxName must not exceed {MaxInboxNameLength} characters.", nameof(inboxName));
            }

            var existing = RequireOwnedNonDeletedElement(elementId, userEmail, allowUserRoot: true);
            var domain = _mapper.Map<Domain.Element>(existing);
            domain.SetInboxName(trimmed);
            var updated = _mapper.Map<Infrastructure.Element>(domain);

            _taskUnitOfWork.TaskRepository.UpdateDirect(updated);
            _taskUnitOfWork.Commit();

            return MapMutationResult(updated);
        }

        public ElementMutationResult ClearInboxName(int elementId, string userEmail)
        {
            var existing = RequireOwnedNonDeletedElement(elementId, userEmail, allowUserRoot: true);
            var domain = _mapper.Map<Domain.Element>(existing);
            domain.ClearInboxName();
            var updated = _mapper.Map<Infrastructure.Element>(domain);

            _taskUnitOfWork.TaskRepository.UpdateDirect(updated);
            _taskUnitOfWork.Commit();

            return MapMutationResult(updated);
        }

        private Infrastructure.Element RequireOwnedNonDeletedElement(int elementId, string userEmail, bool allowUserRoot)
        {
            if (elementId <= 0)
            {
                throw new ArgumentException("Valid elementId is required.", nameof(elementId));
            }

            var element = _taskUnitOfWork.TaskRepository.GetByIdNoTracking(elementId);
            if (element == null)
            {
                throw new KeyNotFoundException($"Element {elementId} was not found.");
            }

            var ownership = _taskUnitOfWork.TaskRepository.CheckOwnership(element.ElementId, userEmail);
            if (!ownership.IsOwned)
            {
                throw new UnauthorizedAccessException($"User does not have access to element {elementId}.");
            }

            if (element.Status == Status.Deleted || ownership.HasDeletedAncestor)
            {
                throw new KeyNotFoundException($"Element {elementId} has been deleted.");
            }

            if (!allowUserRoot && (element.Type == CoreObjects.ElementType.User || element.ParentId == null))
            {
                throw new InvalidOperationException("This operation cannot be performed on the root user node.");
            }

            return element;
        }

        private static Exception MapAddToInboxFailure(AddToInboxCommandResult result)
        {
            var msg = $"{result.ErrorCode}: {result.ErrorMessage}";
            return result.Outcome switch
            {
                AddToInboxOutcome.Forbidden => new UnauthorizedAccessException(msg),
                AddToInboxOutcome.InboxDeleted => new KeyNotFoundException(msg),
                AddToInboxOutcome.InboxCleared => new InvalidOperationException(msg),
                AddToInboxOutcome.ExternalIdConflict => new InvalidOperationException(msg),
                _ => new ArgumentException(msg)
            };
        }

        private static ElementMutationResult MapMutationResult(Infrastructure.Element entity) => new ElementMutationResult
        {
            ElementId = entity.ElementId,
            ParentId = entity.ParentId,
            Name = entity.Name,
            Type = entity.Type.ToString(),
            Status = entity.Status.ToString(),
            InboxName = string.IsNullOrWhiteSpace(entity.InboxName) ? null : entity.InboxName.Trim(),
            Initialization = entity.Initialization,
            Started = entity.Started,
            Finished = entity.Finished
        };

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

        public void Save(int parentId, int elementId, string name, string details, string detailsType, string userName)
        {
            var existing = RequireOwnedNonDeletedElement(elementId, userName, allowUserRoot: true);
            if (existing.ParentId.HasValue && parentId != existing.ParentId.Value)
            {
                if (existing.Type == CoreObjects.ElementType.User || existing.ParentId == null)
                {
                    throw new InvalidOperationException("Cannot move the root user node.");
                }
                var targetParent = ValidateMoveTarget(parentId, userName);
                if (existing.ElementId == targetParent.ElementId ||
                    _taskUnitOfWork.TaskRepository.IsSelfOrDescendant(targetParent.ElementId, existing.ElementId))
                {
                    throw new InvalidOperationException("Cannot move an element onto itself or one of its descendants.");
                }
            }

            var safeName = name != null ? TruncateSafely(name, MaxTaskNameLength) : existing.Name;
            Domain.Element el = _mapper.Map<Domain.Element>(existing);
            el.Update(parentId, safeName, details, detailsType);
            Infrastructure.Element updated = _mapper.Map<Infrastructure.Element>(el);
            _taskUnitOfWork.TaskRepository.UpdateDirect(updated);
            _taskUnitOfWork.Commit();
        }
    }
}
