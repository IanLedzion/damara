// <copyright file="UnitOfWorkChangeLogger.cs" company="Ian Ledzion.">
// Copyright © Ian Ledzion. All rights reserved.
// </copyright>

using Serilog;

namespace Damara;

/// <summary>
/// Logs the entities affected by every save and cancel performed on a unit of work.
/// The unit of work events are weak, so the subscriber must keep a strong reference to
/// this instance (for example in a field) for the lifetime of the unit of work.
/// </summary>
public sealed class UnitOfWorkChangeLogger
{
    /// <summary>
    /// Upper bound on the entity descriptions attached to one log event per kind of change.
    /// Serilog's Seq sink drops any event whose JSON exceeds its body size limit (256 KB by default)
    /// and writes a placeholder in its place, so a save that touches thousands of rows must not list
    /// every one of them. The counts in the message stay exact; the list ends with a per-type summary
    /// of what was left out.
    /// </summary>
    public const int MaxDescribedEntities = 100;

    private readonly IUnitOfWork unitOfWork;
    private readonly Func<ILogger> loggerAccessor;

    private EntityBase[] pendingAdded = [];
    private EntityBase[] pendingModified = [];
    private EntityBase[] pendingDeleted = [];

    private EntityDescriptions cancelledAdded = EntityDescriptions.None;
    private EntityDescriptions cancelledModified = EntityDescriptions.None;
    private EntityDescriptions cancelledDeleted = EntityDescriptions.None;

    /// <summary>
    /// Initializes a new instance of the <see cref="UnitOfWorkChangeLogger"/> class.
    /// </summary>
    /// <param name="unitOfWork">The unit of work to observe.</param>
    /// <param name="loggerAccessor">Accessor returning the logger to write to, evaluated at the time of each save or cancel.</param>
    public UnitOfWorkChangeLogger(IUnitOfWork unitOfWork, Func<ILogger> loggerAccessor)
    {
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(loggerAccessor);

        this.unitOfWork = unitOfWork;
        this.loggerAccessor = loggerAccessor;

        this.unitOfWork.BeforeSaveChanges += this.HandleBeforeSaveChanges;
        this.unitOfWork.AfterSaveChanges += this.HandleAfterSaveChanges;
        this.unitOfWork.BeforeCancelChanges += this.HandleBeforeCancelChanges;
        this.unitOfWork.AfterCancelChanges += this.HandleAfterCancelChanges;
    }

    /// <summary>
    /// Describes the entities as "Type: ToString" strings, listing at most
    /// <see cref="MaxDescribedEntities"/> of them. When more were changed, a final entry
    /// states how many were left out and how they split by entity type.
    /// </summary>
    /// <param name="entities">The entities.</param>
    /// <returns>One description per listed entity, plus the summary entry when truncated.</returns>
    public static string[] Describe(EntityBase[] entities)
    {
        var described = entities
            .Take(MaxDescribedEntities)
            .Select(entity => string.Format("{0}: {1}", GetEntityTypeName(entity), entity));

        if (entities.Length <= MaxDescribedEntities)
        {
            return described.ToArray();
        }

        var leftOutByType = entities
            .Skip(MaxDescribedEntities)
            .GroupBy(GetEntityTypeName)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key)
            .Select(group => string.Format("{0} x{1}", group.Key, group.Count()));

        var summary = string.Format(
            "... and {0} more ({1})",
            entities.Length - MaxDescribedEntities,
            string.Join(", ", leftOutByType));

        return described.Append(summary).ToArray();
    }

    /// <summary>
    /// Gets the name of the entity's model type. Entities loaded through EF Core lazy-loading
    /// proxies are instances of a generated subclass in the <c>Castle.Proxies</c> namespace,
    /// so the proxy's base type is reported instead.
    /// </summary>
    /// <param name="entity">The entity.</param>
    /// <returns>The entity type name.</returns>
    private static string GetEntityTypeName(EntityBase entity)
    {
        var type = entity.GetType();
        return type.Namespace == "Castle.Proxies" && type.BaseType != null ? type.BaseType.Name : type.Name;
    }

    /// <summary>
    /// Captures the pending changes so they can be reported once the save completes.
    /// </summary>
    /// <param name="sender">The sender.</param>
    /// <param name="args">The event arguments.</param>
    private void HandleBeforeSaveChanges(object sender, BeforeSaveChangesArgs args)
    {
        this.pendingAdded = this.unitOfWork.GetAddedEntities().ToArray();
        this.pendingModified = this.unitOfWork.GetModifiedEntities().ToArray();
        this.pendingDeleted = this.unitOfWork.GetDeletedEntities().ToArray();
    }

    /// <summary>
    /// Logs the changes captured before the save.
    /// </summary>
    /// <param name="sender">The sender.</param>
    /// <param name="args">The event arguments.</param>
    private void HandleAfterSaveChanges(object sender, AfterSaveChangesArgs args)
    {
        this.LogChanges(
            operation: "saved",
            added: EntityDescriptions.Of(this.pendingAdded),
            modified: EntityDescriptions.Of(this.pendingModified),
            deleted: EntityDescriptions.Of(this.pendingDeleted));

        this.pendingAdded = [];
        this.pendingModified = [];
        this.pendingDeleted = [];
    }

    /// <summary>
    /// Captures and describes the pending changes before they are discarded. They are described
    /// now, not once the cancel is done: EF Core detaches the added entities, which clears their
    /// navigations, so a ToString that reads one (a change log naming its guarantee) would throw.
    /// </summary>
    /// <param name="sender">The sender.</param>
    /// <param name="args">The event arguments.</param>
    private void HandleBeforeCancelChanges(object sender, BeforeCancelChangesArgs args)
    {
        this.cancelledAdded = EntityDescriptions.Of(this.unitOfWork.GetAddedEntities().ToArray());
        this.cancelledModified = EntityDescriptions.Of(this.unitOfWork.GetModifiedEntities().ToArray());
        this.cancelledDeleted = EntityDescriptions.Of(this.unitOfWork.GetDeletedEntities().ToArray());
    }

    /// <summary>
    /// Logs the changes described before the cancel.
    /// </summary>
    /// <param name="sender">The sender.</param>
    /// <param name="args">The event arguments.</param>
    private void HandleAfterCancelChanges(object sender, AfterCancelChangesArgs args)
    {
        this.LogChanges(
            operation: "cancelled",
            added: this.cancelledAdded,
            modified: this.cancelledModified,
            deleted: this.cancelledDeleted);

        this.cancelledAdded = EntityDescriptions.None;
        this.cancelledModified = EntityDescriptions.None;
        this.cancelledDeleted = EntityDescriptions.None;
    }

    /// <summary>
    /// Logs the supplied changes: exact counts in the message, and a capped description list
    /// per kind of change as event properties.
    /// </summary>
    /// <param name="operation">The operation performed, e.g. "saved" or "cancelled".</param>
    /// <param name="added">The added entities, described.</param>
    /// <param name="modified">The modified entities, described.</param>
    /// <param name="deleted">The deleted entities, described.</param>
    private void LogChanges(string operation, EntityDescriptions added, EntityDescriptions modified, EntityDescriptions deleted)
    {
        var logger = this.loggerAccessor();
        if (logger == null)
        {
            return;
        }

        if (added.Count == 0 && modified.Count == 0 && deleted.Count == 0)
        {
            logger.Debug("Changes {Operation} with no pending changes", operation);
            return;
        }

        if (added.Count > 0)
        {
            logger = logger.ForContext("AddedEntities", added.Descriptions);
        }

        if (modified.Count > 0)
        {
            logger = logger.ForContext("ModifiedEntities", modified.Descriptions);
        }

        if (deleted.Count > 0)
        {
            logger = logger.ForContext("DeletedEntities", deleted.Descriptions);
        }

        logger.Information(
            "Changes {Operation}: {AddedCount} added, {ModifiedCount} modified, {DeletedCount} deleted",
            operation,
            added.Count,
            modified.Count,
            deleted.Count);
    }

    /// <summary>
    /// One kind of change (added, modified or deleted), described: the exact number of entities
    /// and their capped descriptions.
    /// </summary>
    private sealed class EntityDescriptions
    {
        /// <summary>
        /// Gets the descriptions of no entities.
        /// </summary>
        public static EntityDescriptions None { get; } = new() { Count = 0, Descriptions = [] };

        /// <summary>
        /// Gets the number of entities.
        /// </summary>
        public required int Count { get; init; }

        /// <summary>
        /// Gets the entity descriptions, as <see cref="Describe"/> lists them.
        /// </summary>
        public required string[] Descriptions { get; init; }

        /// <summary>
        /// Describes the entities now.
        /// </summary>
        /// <param name="entities">The entities.</param>
        /// <returns>Their count and descriptions.</returns>
        public static EntityDescriptions Of(EntityBase[] entities) =>
            new() { Count = entities.Length, Descriptions = Describe(entities) };
    }
}
