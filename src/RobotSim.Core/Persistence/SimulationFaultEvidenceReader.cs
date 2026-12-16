using System.Text.Json;
using System.Text.Json.Serialization;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Persistence;

/// <summary>读取并独立校验故障证据文件的结果。</summary>
public sealed record SimulationFaultEvidenceReadResult(
    bool Success,
    SimulationFaultEvidenceDocument? Document,
    IReadOnlyList<string> Errors);

/// <summary>
/// 独立读取并校验版本化故障证据，不依赖生成方内存状态。
/// </summary>
public static class SimulationFaultEvidenceReader
{
    internal const long MaxFileBytes = 8L * 1024L * 1024L;
    private const int MaxIdentifierCharacters = 128;
    private const int MaxMessageCharacters = 4_096;
    private const int MaxFaultRobots = 10_000;
    private const int MaxInvariantViolations = 1_024;
    private const int MaxSnapshotRobots = 10_000;
    private const int MaxSnapshotPathCells = 1_000_000;
    private const int MaxReplayRobots = 10_000;
    private const int MaxReplayTasks = 200_000;
    private const int MaxTaskBindings = 200_000;
    private const int MaxTaskEvents = 4_096;
    private const int MaxReplayTaskEvents = TaskEventTrace.DefaultCapacity;
    private const int MaxHostTraceEntries =
        SimulationHostInputTrace.Capacity;
    private const int MaxCollectionElements = 500_000;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static async Task<SimulationFaultEvidenceReadResult> ReadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);

        try
        {
            string json = await BoundedTextFileReader.ReadAllTextAsync(
                fullPath,
                MaxFileBytes,
                "故障证据文件",
                cancellationToken);
            using JsonDocument presenceDocument = JsonDocument.Parse(json);
            JsonElement root = presenceDocument.RootElement;
            List<string> collectionErrors =
                ValidateJsonCollectionBudgets(root);
            collectionErrors.AddRange(
                ValidateJsonReplayFleetTuningShape(root));
            if (collectionErrors.Count > 0)
            {
                return Invalid(collectionErrors);
            }

            var presence = new FaultEvidenceFieldPresence(
                HasProperty(root, "taskBindings"),
                HasProperty(root, "taskEvents"),
                HasProperty(root, "snapshotCapturedLive"),
                HasProperty(root, "snapshotCaptureError"));
            SimulationFaultEvidenceDocument? document =
                JsonSerializer.Deserialize<SimulationFaultEvidenceDocument>(
                    json,
                    Options);
            return Validate(document, presence);
        }
        catch (JsonException ex)
        {
            return Invalid($"JSON 解析失败：{ex.Message}");
        }
        catch (FileNotFoundException)
        {
            return Invalid($"文件不存在：{fullPath}");
        }
        catch (InvalidDataException ex)
        {
            return Invalid(ex.Message);
        }
        catch (IOException ex)
        {
            return Invalid($"读取失败：{ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            return Invalid($"无读取权限：{ex.Message}");
        }
    }

    public static SimulationFaultEvidenceReadResult Validate(
        SimulationFaultEvidenceDocument? document)
        => Validate(document, presence: null);

    private static SimulationFaultEvidenceReadResult Validate(
        SimulationFaultEvidenceDocument? document,
        FaultEvidenceFieldPresence? presence)
    {
        if (document is null)
        {
            return Invalid("文档为空。");
        }

        var errors = new List<string>();
        if (!string.Equals(
                document.SchemaVersion,
                SimulationFaultEvidenceFormat.CurrentVersion,
                StringComparison.Ordinal))
        {
            errors.Add(
                $"不支持的 schemaVersion：{document.SchemaVersion ?? "<null>"}。");
        }

        if (document.Source is not (
            nameof(SimulationFaultSource.InvariantViolation) or
            nameof(SimulationFaultSource.HostException)))
        {
            errors.Add($"未知故障来源：{document.Source ?? "<null>"}。");
        }

        RequireIdentifier(errors, document.Code, "code");
        RequireMessage(errors, document.Message, "message");
        if (presence is { } fields)
        {
            if (document.TaskBindingsIncluded && !fields.TaskBindings)
            {
                errors.Add(
                    "taskBindingsIncluded=true 时 taskBindings 字段必须存在。");
            }

            if (document.TaskEventsIncluded && !fields.TaskEvents)
            {
                errors.Add(
                    "taskEventsIncluded=true 时 taskEvents 字段必须存在。");
            }
        }
        if (document.TickCount < 0)
        {
            errors.Add("tickCount 不能为负数。");
        }

        if (!IsNonNegativeFinite(document.SimulatedSeconds))
        {
            errors.Add("simulatedSeconds 必须是非负有限数。");
        }

        List<string> collectionErrors =
            ValidateCollectionBudgets(document);
        if (collectionErrors.Count > 0)
        {
            errors.AddRange(collectionErrors);
            return new SimulationFaultEvidenceReadResult(
                false,
                document,
                Array.AsReadOnly(errors.ToArray()));
        }

        ValidateRobotIds(errors, document.RobotIds, "robotIds");
        if (document.FaultTransitionSequence <= 0)
        {
            errors.Add("faultTransitionSequence 必须为正数。");
        }

        if (document.ResetTransitionSequence is { } resetSequence)
        {
            if (resetSequence <= document.FaultTransitionSequence)
            {
                errors.Add("resetTransitionSequence 必须晚于故障迁移。");
            }
        }

        if (document.IsManuallyReset !=
            document.ResetTransitionSequence.HasValue)
        {
            errors.Add(
                "isManuallyReset 与 resetTransitionSequence 不一致。");
        }

        if (document.Source ==
                nameof(SimulationFaultSource.InvariantViolation) &&
            document.Snapshot is null &&
            (document.SnapshotCapturedLive is not false ||
             document.SnapshotCaptureError is null))
        {
            errors.Add(
                "不变量故障缺少触发快照时必须明确标记快照采集失败并给出原因。");
        }

        if (document.Snapshot is null &&
            document.SnapshotCapturedLive is true)
        {
            errors.Add(
                "snapshotCapturedLive=true 时必须提供 snapshot。");
        }

        if (document.Snapshot is { } snapshot)
        {
            HashSet<string> reportedViolationCodes =
                (document.InvariantViolations ??
                 Array.Empty<SimulationFaultInvariantViolationDocument>())
                .OfType<SimulationFaultInvariantViolationDocument>()
                .Where(violation => !string.IsNullOrWhiteSpace(violation.Code))
                .Select(violation => violation.Code)
                .ToHashSet(StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(document.Code))
            {
                reportedViolationCodes.Add(document.Code);
            }

            ValidateSnapshot(
                errors,
                snapshot,
                document.TickCount,
                document.SimulatedSeconds,
                reportedViolationCodes);
            if (snapshot.Robots is { } robots)
            {
                var snapshotIds = new HashSet<string>(
                    robots
                        .OfType<SimulationFaultRobotDocument>()
                        .Select(robot => robot.RobotId),
                    StringComparer.Ordinal);
                foreach (string robotId in document.RobotIds ?? Array.Empty<string>())
                {
                    if (!snapshotIds.Contains(robotId))
                    {
                        errors.Add(
                            $"证据机器人 {robotId} 不在触发快照中。");
                    }
                }
            }
        }

        if (document.ReplayContext is { } replayContext)
        {
            ValidateReplayContext(
                errors,
                replayContext,
                document.TickCount,
                document.SimulatedSeconds,
                document.Snapshot,
                document.SnapshotCapturedLive is true);
        }

        if (document.ReplayAuditReference is { } replayAudit)
        {
            ValidateReplayAuditReference(errors, document, replayAudit);
        }

        if (document.ReplayContextError is not null)
        {
            RequireMessage(
                errors,
                document.ReplayContextError,
                "replayContextError");
        }

        if (document.EvidenceCaptureError is not null)
        {
            RequireMessage(
                errors,
                document.EvidenceCaptureError,
                "evidenceCaptureError");
        }

        if (document.SnapshotCapturedLive is false &&
            document.SnapshotCaptureError is null)
        {
            errors.Add(
                "snapshotCapturedLive=false 时必须提供 snapshotCaptureError。");
        }

        if (document.SnapshotCapturedLive is true &&
            document.SnapshotCaptureError is not null)
        {
            errors.Add(
                "snapshotCapturedLive=true 时不得提供 snapshotCaptureError。");
        }

        if (document.SnapshotCaptureError is not null)
        {
            RequireMessage(
                errors,
                document.SnapshotCaptureError,
                "snapshotCaptureError");
            if (document.EvidenceCaptureError is null)
            {
                errors.Add(
                    "snapshotCaptureError 必须同时汇总到 evidenceCaptureError。");
            }
            else if (!document.EvidenceCaptureError.Contains(
                         document.SnapshotCaptureError,
                         StringComparison.Ordinal))
            {
                errors.Add(
                    "evidenceCaptureError 必须包含完整 snapshotCaptureError。");
            }
        }

        if (!document.TaskBindingsIncluded &&
            document.TaskBindings is { Count: > 0 })
        {
            errors.Add(
                "taskBindingsIncluded=false 时 taskBindings 必须为空。");
        }

        if (!document.TaskEventsIncluded &&
            document.TaskEvents is { Count: > 0 })
        {
            errors.Add(
                "taskEventsIncluded=false 时 taskEvents 必须为空。");
        }

        ValidateTaskBindings(errors, document.TaskBindings);
        ValidateTaskEvents(errors, document.TaskEvents, document);
        ValidateInvariantViolations(errors, document);
        ValidateHostInputTrace(errors, document);

        return errors.Count == 0
            ? new SimulationFaultEvidenceReadResult(
                true,
                document,
                Array.Empty<string>())
            : new SimulationFaultEvidenceReadResult(
                false,
                document,
                Array.AsReadOnly(errors.ToArray()));
    }

    private static void ValidateReplayAuditReference(
        List<string> errors,
        SimulationFaultEvidenceDocument document,
        SimulationFaultReplayAuditReferenceDocument reference)
    {
        if (!Guid.TryParseExact(reference.AuditId, "N", out Guid auditId)
            || !string.Equals(
                reference.AuditId,
                auditId.ToString("N"),
                StringComparison.Ordinal))
        {
            errors.Add(
                "replayAuditReference.auditId 必须是规范 32 位小写十六进制 GUID。");
        }

        if (!string.Equals(
                reference.SchemaVersion,
                SimulationFaultReplayAuditFormat.CurrentVersion,
                StringComparison.Ordinal))
        {
            errors.Add(
                "replayAuditReference.schemaVersion 不受支持。");
        }

        if (!Enum.TryParse(
                reference.Status,
                ignoreCase: false,
                out SimulationFaultReplayExecutionStatus status)
            || !Enum.IsDefined(status)
            || status is not (
                SimulationFaultReplayExecutionStatus.Succeeded
                or SimulationFaultReplayExecutionStatus.DifferentFault)
            || !string.Equals(
                reference.Status,
                status.ToString(),
                StringComparison.Ordinal))
        {
            errors.Add(
                "replayAuditReference.status 必须是成功或不同故障终态。");
        }

        if (reference.SavedAtUtcTicks < DateTime.MinValue.Ticks
            || reference.SavedAtUtcTicks > DateTime.MaxValue.Ticks)
        {
            errors.Add(
                "replayAuditReference.savedAtUtcTicks 超出 DateTime 范围。");
        }

        RequireIdentifier(
            errors,
            reference.ObservedSource,
            "replayAuditReference.observedSource");
        RequireIdentifier(
            errors,
            reference.ObservedCode,
            "replayAuditReference.observedCode");
        if (!string.Equals(
                reference.ObservedSource,
                document.Source,
                StringComparison.Ordinal)
            || !string.Equals(
                reference.ObservedCode,
                document.Code,
                StringComparison.Ordinal)
            || reference.ObservedTick != document.TickCount
            || reference.ObservedFaultTransitionSequence
                != document.FaultTransitionSequence)
        {
            errors.Add(
                "replayAuditReference 的观察故障与当前证据不一致。");
        }
    }

    private static List<string> ValidateJsonCollectionBudgets(
        JsonElement root)
    {
        var budget = new CollectionBudget();
        AddJsonCollection(
            root,
            "robotIds",
            "robotIds",
            MaxFaultRobots,
            budget);

        foreach (JsonElement violations in EnumeratePropertyValues(
                     root,
                     "invariantViolations"))
        {
            if (violations.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            budget.Add(
                "invariantViolations",
                violations.GetArrayLength(),
                MaxInvariantViolations);
            foreach (JsonElement violation in violations.EnumerateArray())
            {
                AddJsonCollection(
                    violation,
                    "robotIds",
                    "invariantViolations[].robotIds",
                    MaxFaultRobots,
                    budget);
            }
        }

        foreach (JsonElement snapshot in EnumeratePropertyValues(
                     root,
                     "snapshot"))
        {
            AddJsonCollection(
                snapshot,
                "deadlockCycle",
                "snapshot.deadlockCycle",
                MaxSnapshotRobots,
                budget);
            foreach (JsonElement snapshotRobots in EnumeratePropertyValues(
                         snapshot,
                         "robots"))
            {
                if (snapshotRobots.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                budget.Add(
                    "snapshot.robots",
                    snapshotRobots.GetArrayLength(),
                    MaxSnapshotRobots);
                foreach (JsonElement robot in snapshotRobots.EnumerateArray())
                {
                    AddJsonCollection(
                        robot,
                        "remainingPath",
                        "snapshot.robots[].remainingPath",
                        MaxSnapshotPathCells,
                        budget);
                    AddJsonCollection(
                        robot,
                        "reservedPath",
                        "snapshot.robots[].reservedPath",
                        MaxSnapshotPathCells,
                        budget);
                }
            }
        }

        foreach (JsonElement replayContext in EnumeratePropertyValues(
                     root,
                     "replayContext"))
        {
            AddJsonCollection(
                replayContext,
                "activeTaskIds",
                "replayContext.activeTaskIds",
                MaxReplayTasks,
                budget);
            AddJsonCollection(
                replayContext,
                "externalTasks",
                "replayContext.externalTasks",
                MaxReplayTasks,
                budget);
            AddJsonCollection(
                replayContext,
                "robots",
                "replayContext.robots",
                MaxReplayRobots,
                budget);
            AddJsonCollection(
                replayContext,
                "activeTasks",
                "replayContext.activeTasks",
                MaxReplayTasks,
                budget);
            AddJsonCollection(
                replayContext,
                "taskEvents",
                "replayContext.taskEvents",
                MaxReplayTaskEvents,
                budget);
            foreach (JsonElement executionCheckpoint in
                     EnumeratePropertyValues(
                         replayContext,
                         "executionCheckpoint"))
            {
                JsonElement traffic = executionCheckpoint;
                foreach (JsonElement trafficValue in
                         EnumeratePropertyValues(
                             executionCheckpoint,
                             "traffic"))
                {
                    traffic = trafficValue;
                }

                AddJsonCollection(
                    traffic,
                    "holds",
                    "replayContext.executionCheckpoint.traffic.holds",
                    TaskRepositoryExecutionCheckpoint.MaxRobots,
                    budget);
                AddJsonCollection(
                    traffic,
                    "waitFor",
                    "replayContext.executionCheckpoint.traffic.waitFor",
                    TaskRepositoryExecutionCheckpoint.MaxRobots,
                    budget);
                foreach (JsonElement hold in EnumerateArrayElements(
                             traffic,
                             "holds"))
                {
                    AddJsonCollection(
                        hold,
                        "cells",
                        "replayContext.executionCheckpoint.traffic.holds[].cells",
                        TaskRepositoryExecutionCheckpoint.MaxPathCells,
                        budget);
                }

                foreach (JsonElement wait in EnumerateArrayElements(
                             traffic,
                             "waitFor"))
                {
                    AddJsonCollection(
                        wait,
                        "blockingRobotIds",
                        "replayContext.executionCheckpoint.traffic.waitFor[].blockingRobotIds",
                        TaskRepositoryExecutionCheckpoint.MaxRobots,
                        budget);
                }

                AddJsonCollection(
                    executionCheckpoint,
                    "robots",
                    "replayContext.executionCheckpoint.robots",
                    TaskRepositoryExecutionCheckpoint.MaxRobots,
                    budget);
                foreach (JsonElement robot in EnumerateArrayElements(
                             executionCheckpoint,
                             "robots"))
                {
                    AddJsonCollection(
                        robot,
                        "activePath",
                        "replayContext.executionCheckpoint.robots[].activePath",
                        TaskRepositoryExecutionCheckpoint.MaxPathCells,
                        budget);
                }
            }

            foreach (JsonElement taskState in EnumeratePropertyValues(
                         replayContext,
                         "taskRepositoryState"))
            {
                AddJsonCollection(
                    taskState,
                    "tasks",
                    "replayContext.taskRepositoryState.tasks",
                    TaskRepositoryDocument.MaxTasks,
                    budget);
                AddJsonCollection(
                    taskState,
                    "robotToTask",
                    "replayContext.taskRepositoryState.robotToTask",
                    TaskRepositoryDocument.MaxRobots,
                    budget);
                AddJsonCollection(
                    taskState,
                    "robotPreemptionCounts",
                    "replayContext.taskRepositoryState.robotPreemptionCounts",
                    TaskRepositoryDocument.MaxRobots,
                    budget);
                AddJsonCollection(
                    taskState,
                    "robotLastPreemptionTimes",
                    "replayContext.taskRepositoryState.robotLastPreemptionTimes",
                    TaskRepositoryDocument.MaxRobots,
                    budget);
                AddJsonCollection(
                    taskState,
                    "emergencyHeldRobotIds",
                    "replayContext.taskRepositoryState.emergencyHeldRobotIds",
                    TaskRepositoryDocument.MaxRobots,
                    budget);
                foreach (JsonElement taskEvents in
                         EnumeratePropertyValues(
                             taskState,
                             "taskEvents"))
                {
                    AddJsonCollection(
                        taskEvents,
                        "events",
                        "replayContext.taskRepositoryState.taskEvents.events",
                        TaskEventTrace.DefaultCapacity,
                        budget);
                }

                foreach (JsonElement throughput in
                         EnumeratePropertyValues(
                             taskState,
                             "throughput"))
                {
                    AddJsonCollection(
                        throughput,
                        "countedTaskIds",
                        "replayContext.taskRepositoryState.throughput.countedTaskIds",
                        TaskRepositoryDocument.MaxTasks,
                        budget);
                }
            }
        }

        AddJsonCollection(
            root,
            "taskBindings",
            "taskBindings",
            MaxTaskBindings,
            budget);
        AddJsonCollection(
            root,
            "taskEvents",
            "taskEvents",
            MaxTaskEvents,
            budget);
        foreach (JsonElement hostInputTrace in EnumeratePropertyValues(
                     root,
                     "hostInputTrace"))
        {
            AddJsonCollection(
                hostInputTrace,
                "entries",
                "hostInputTrace.entries",
                MaxHostTraceEntries,
                budget);
        }
        return budget.ToErrors();
    }

    private static List<string> ValidateCollectionBudgets(
        SimulationFaultEvidenceDocument document)
    {
        var budget = new CollectionBudget();
        budget.Add(
            "robotIds",
            document.RobotIds?.Count ?? 0,
            MaxFaultRobots);

        if (document.InvariantViolations is { } violations)
        {
            budget.Add(
                "invariantViolations",
                violations.Count,
                MaxInvariantViolations);
            foreach (SimulationFaultInvariantViolationDocument? violation
                     in violations)
            {
                budget.Add(
                    "invariantViolations[].robotIds",
                    violation?.RobotIds?.Count ?? 0,
                    MaxFaultRobots);
            }
        }

        if (document.Snapshot is { } snapshot)
        {
            budget.Add(
                "snapshot.deadlockCycle",
                snapshot.DeadlockCycle?.Count ?? 0,
                MaxSnapshotRobots);
            if (snapshot.Robots is { } robots)
            {
                budget.Add(
                    "snapshot.robots",
                    robots.Count,
                    MaxSnapshotRobots);
                foreach (SimulationFaultRobotDocument? robot in robots)
                {
                    budget.Add(
                        "snapshot.robots[].remainingPath",
                        robot?.RemainingPath?.Count ?? 0,
                        MaxSnapshotPathCells);
                    budget.Add(
                        "snapshot.robots[].reservedPath",
                        robot?.ReservedPath?.Count ?? 0,
                        MaxSnapshotPathCells);
                }
            }
        }

        if (document.ReplayContext is { } replayContext)
        {
            budget.Add(
                "replayContext.activeTaskIds",
                replayContext.ActiveTaskIds?.Count ?? 0,
                MaxReplayTasks);
            budget.Add(
                "replayContext.externalTasks",
                replayContext.ExternalTasks?.Count ?? 0,
                MaxReplayTasks);
            budget.Add(
                "replayContext.robots",
                replayContext.Robots?.Count ?? 0,
                MaxReplayRobots);
            budget.Add(
                "replayContext.activeTasks",
                replayContext.ActiveTasks?.Count ?? 0,
                MaxReplayTasks);
            budget.Add(
                "replayContext.taskEvents",
                replayContext.TaskEvents?.Count ?? 0,
                MaxReplayTaskEvents);
            if (replayContext.ExecutionCheckpoint is { } executionCheckpoint)
            {
                budget.Add(
                    "executionCheckpoint.traffic.holds",
                    executionCheckpoint.Traffic?.Holds?.Count ?? 0,
                    TaskRepositoryExecutionCheckpoint.MaxRobots);
                budget.Add(
                    "executionCheckpoint.traffic.waitFor",
                    executionCheckpoint.Traffic?.WaitFor?.Count ?? 0,
                    TaskRepositoryExecutionCheckpoint.MaxRobots);
                if (executionCheckpoint.Traffic is { } traffic)
                {
                    foreach (TaskRepositoryTrafficHold? hold in
                             traffic.Holds ?? Array.Empty<TaskRepositoryTrafficHold>())
                    {
                        budget.Add(
                            "executionCheckpoint.traffic.holds[].cells",
                            hold?.Cells?.Count ?? 0,
                            TaskRepositoryExecutionCheckpoint.MaxPathCells);
                    }

                    foreach (TaskRepositoryTrafficWait? wait in
                             traffic.WaitFor ?? Array.Empty<TaskRepositoryTrafficWait>())
                    {
                        budget.Add(
                            "executionCheckpoint.traffic.waitFor[].blockingRobotIds",
                            wait?.BlockingRobotIds?.Count ?? 0,
                            TaskRepositoryExecutionCheckpoint.MaxRobots);
                    }
                }

                budget.Add(
                    "executionCheckpoint.robots",
                    executionCheckpoint.Robots?.Count ?? 0,
                    TaskRepositoryExecutionCheckpoint.MaxRobots);
                foreach (TaskRepositoryRobotExecutionCheckpoint? robot in
                         executionCheckpoint.Robots ??
                         Array.Empty<TaskRepositoryRobotExecutionCheckpoint>())
                {
                    budget.Add(
                        "executionCheckpoint.robots[].activePath",
                        robot?.ActivePath?.Count ?? 0,
                        TaskRepositoryExecutionCheckpoint.MaxPathCells);
                }
            }

            if (replayContext.TaskRepositoryState is { } taskState)
            {
                budget.Add(
                    "taskRepositoryState.tasks",
                    taskState.Tasks?.Count ?? 0,
                    TaskRepositoryDocument.MaxTasks);
                budget.Add(
                    "taskRepositoryState.robotToTask",
                    taskState.RobotToTask?.Count ?? 0,
                    TaskRepositoryDocument.MaxRobots);
                budget.Add(
                    "taskRepositoryState.robotPreemptionCounts",
                    taskState.RobotPreemptionCounts?.Count ?? 0,
                    TaskRepositoryDocument.MaxRobots);
                budget.Add(
                    "taskRepositoryState.robotLastPreemptionTimes",
                    taskState.RobotLastPreemptionTimes?.Count ?? 0,
                    TaskRepositoryDocument.MaxRobots);
                budget.Add(
                    "taskRepositoryState.emergencyHeldRobotIds",
                    taskState.EmergencyHeldRobotIds?.Count ?? 0,
                    TaskRepositoryDocument.MaxRobots);
                budget.Add(
                    "taskRepositoryState.taskEvents.events",
                    taskState.TaskEvents?.Events?.Length ?? 0,
                    TaskEventTrace.DefaultCapacity);
                budget.Add(
                    "taskRepositoryState.throughput.countedTaskIds",
                    taskState.Throughput?.CountedTaskIds?.Length ?? 0,
                    TaskRepositoryDocument.MaxTasks);
            }
        }

        budget.Add(
            "taskBindings",
            document.TaskBindings?.Count ?? 0,
            MaxTaskBindings);
        budget.Add(
            "taskEvents",
            document.TaskEvents?.Count ?? 0,
            MaxTaskEvents);
        budget.Add(
            "hostInputTrace.entries",
            document.HostInputTrace?.Entries?.Count ?? 0,
            MaxHostTraceEntries);
        return budget.ToErrors();
    }

    private static List<string> ValidateJsonReplayFleetTuningShape(
        JsonElement root)
    {
        string[] requiredProperties =
        {
            "maxRecoveryAttempts",
            "retreatCooldownTicks",
            "deadlockStallTicks",
            "blockedStallTicks",
            "segmentReservationCells",
            "blockedSegmentFallbackCells",
            "blockedSegmentFallbackMinDistanceCells",
            "retreatIntoPeersPath",
            "failedRetryCooldownTicks",
            "trafficAwarePlanning",
            "plannedRouteCellPenalty",
            "maxExecutionRetryAttempts",
        };
        string[] optionalProperties =
        {
            "postRetreatBarrierTicks",
            "avoidDeadlockReentry",
            "useHardTrafficBlockers",
            "maxHardTrafficBlockerCells",
            "eventDrivenReplanning",
            "eventReplanCooldownTicks",
            "maxEventReplansPerGoal",
            "eventReplanTrigger",
            "eventReplanReplacementPolicy",
            "eventReplanBlockedTicks",
            "eventReplanQualityPolicy",
            "allowBoundedEventReplanDetour",
            "waitForShortBlockerBeforeDetour",
            "waitBeforeDetourMarginTicks",
            "cooperativeEvacuation",
            "resetRecoveryBudgetAfterFailure",
            "plannedRoutePenaltyHorizonCells",
            "maxReservationCells",
            "enableRoutePlanningCache",
            "routePlanningCacheCapacity",
            "adaptiveReservationWindow",
            "adaptiveReservationMaxCells",
            "adaptiveReservationBufferCells",
            "demandAwareReservationWindow",
            "reclaimableReservationWindow",
            "postPhysicalHandoff",
            "postPhysicalPrefixRelease",
            "observedPrefixReclaim",
            "blockerFirstTrafficDispatch",
            "prioritizeEntryDirectionClaims",
            "shrinkBlockedRequesterTail",
        };

        var errors = new List<string>();
        foreach (JsonElement replayContext in EnumeratePropertyValues(
                     root,
                     "replayContext"))
        {
            JsonElement[] tuningValues = EnumeratePropertyValues(
                    replayContext,
                    "fleetTuning")
                .ToArray();
            if (tuningValues.Length == 0)
            {
                continue;
            }

            if (tuningValues.Length > 1)
            {
                errors.Add(
                    "replayContext.fleetTuning 不得重复声明。");
                continue;
            }

            JsonElement tuning = tuningValues[0];
            if (tuning.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            if (tuning.ValueKind != JsonValueKind.Object)
            {
                errors.Add(
                    "replayContext.fleetTuning 必须为对象或 null。");
                continue;
            }

            var present = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            var unknown = new List<string>();
            foreach (JsonProperty property in tuning.EnumerateObject())
            {
                if (!present.Add(property.Name))
                {
                    errors.Add(
                        $"replayContext.fleetTuning.{property.Name} 重复声明。");
                }

                if (!requiredProperties.Contains(
                        property.Name,
                        StringComparer.OrdinalIgnoreCase) &&
                    !optionalProperties.Contains(
                        property.Name,
                        StringComparer.OrdinalIgnoreCase))
                {
                    unknown.Add(property.Name);
                }
            }

            string[] missing = requiredProperties
                .Where(property => !present.Contains(property))
                .ToArray();
            if (missing.Length > 0)
            {
                errors.Add(
                    "replayContext.fleetTuning 缺少字段：" +
                    string.Join(", ", missing));
            }

            if (unknown.Count > 0)
            {
                errors.Add(
                    "replayContext.fleetTuning 包含未知字段：" +
                    string.Join(", ", unknown));
            }
        }

        return errors;
    }

    private static void AddJsonCollection(
        JsonElement parent,
        string propertyName,
        string field,
        int maximum,
        CollectionBudget budget)
    {
        foreach (JsonElement value in EnumeratePropertyValues(
                     parent,
                     propertyName))
        {
            if (value.ValueKind == JsonValueKind.Array)
            {
                budget.Add(field, value.GetArrayLength(), maximum);
            }
        }
    }

    private static IEnumerable<JsonElement> EnumeratePropertyValues(
        JsonElement element,
        string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            yield break;
        }

        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (string.Equals(
                    property.Name,
                    propertyName,
                    StringComparison.OrdinalIgnoreCase))
            {
                yield return property.Value;
            }
        }
    }

    private static IEnumerable<JsonElement> EnumerateArrayElements(
        JsonElement element,
        string propertyName)
    {
        foreach (JsonElement value in EnumeratePropertyValues(
                     element,
                     propertyName))
        {
            if (value.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (JsonElement item in value.EnumerateArray())
            {
                yield return item;
            }
        }
    }

    private static void ValidateInvariantViolations(
        List<string> errors,
        SimulationFaultEvidenceDocument document)
    {
        if (document.InvariantViolations is not { Count: > 0 } violations)
        {
            return;
        }

        if (violations[0] is { } primaryViolation
            && !string.Equals(
                primaryViolation.Code,
                document.Code,
                StringComparison.Ordinal))
        {
            errors.Add(
                "invariantViolations[0].code 必须与主故障 code 一致。");
        }

        for (int i = 0; i < violations.Count; i++)
        {
            if (violations[i] is not { } violation)
            {
                errors.Add($"invariantViolations[{i}] 不得为 null。");
                continue;
            }
            RequireIdentifier(errors, violation.Code, $"invariantViolations[{i}].code");
            RequireMessage(
                errors,
                violation.Message,
                $"invariantViolations[{i}].message");
            if (violation.TickCount < 0 ||
                violation.TickCount > document.TickCount ||
                !IsNonNegativeFinite(violation.SimulatedSeconds) ||
                violation.SimulatedSeconds >
                    document.SimulatedSeconds + 1e-9)
            {
                errors.Add(
                    $"invariantViolations[{i}] 的 tick/时间晚于主故障证据或非法。");
            }

            ValidateRobotIds(
                errors,
                violation.RobotIds,
                $"invariantViolations[{i}].robotIds");
        }
    }

    private static void ValidateHostInputTrace(
        List<string> errors,
        SimulationFaultEvidenceDocument document)
    {
        bool isHostException = string.Equals(
            document.Source,
            nameof(SimulationFaultSource.HostException),
            StringComparison.Ordinal);
        if (document.HostInputTrace is null)
        {
            if (document.HostInputTraceError is not null)
            {
                if (!isHostException)
                {
                    errors.Add(
                        "hostInputTraceError 只允许出现在 HostException 证据中。");
                }

                RequireMessage(
                    errors,
                    document.HostInputTraceError,
                    "hostInputTraceError");
                if (document.EvidenceCaptureError is null
                    || !document.EvidenceCaptureError.Contains(
                        document.HostInputTraceError,
                        StringComparison.Ordinal))
                {
                    errors.Add(
                        "hostInputTraceError 必须汇总到 evidenceCaptureError。");
                }
            }

            return;
        }

        if (!isHostException)
        {
            errors.Add(
                "hostInputTrace 只允许出现在 HostException 证据中。");
        }

        if (document.HostInputTraceError is not null)
        {
            errors.Add(
                "hostInputTrace 与 hostInputTraceError 不能同时存在。");
        }

        SimulationHostInputTraceDocument trace =
            document.HostInputTrace;
        if (!TryParseDefinedEnum(
                trace.FailurePhase,
                out SimulationHostFailurePhase _)
            || !TryParseDefinedEnum(
                trace.RunStateAtFailure,
                out SimulationRunState _)
            || trace.FaultTickCount < 0
            || trace.FaultTickCount > document.TickCount
            || !IsNonNegativeFinite(trace.FaultSimulatedSeconds)
            || trace.FaultSimulatedSeconds >
                document.SimulatedSeconds + 1e-9
            || trace.DroppedEntryCount < 0
            || trace.Entries is null)
        {
            errors.Add(
                "hostInputTrace 的失败阶段、运行状态、时间或淘汰计数非法。");
            return;
        }

        if (trace.Entries.Count > MaxHostTraceEntries)
        {
            errors.Add(
                $"hostInputTrace.entries 不能超过 {MaxHostTraceEntries} 条。");
            return;
        }

        long previousSequence = 0;
        for (int index = 0; index < trace.Entries.Count; index++)
        {
            SimulationHostTraceEntryDocument? entry =
                trace.Entries[index];
            if (entry is null)
            {
                errors.Add(
                    $"hostInputTrace.entries[{index}] 不能为 null。");
                continue;
            }

            RequireMessage(
                errors,
                entry.Detail,
                $"hostInputTrace.entries[{index}].detail");
            if (!TryParseDefinedEnum(
                    entry.Kind,
                    out SimulationHostTraceEntryKind _)
                || entry.Sequence <= 0
                || previousSequence > 0
                    && entry.Sequence != previousSequence + 1
                || entry.TickCount < 0
                || entry.TickCount > document.TickCount
                || !IsNonNegativeFinite(entry.SimulatedSeconds)
                || entry.SimulatedSeconds >
                    document.SimulatedSeconds + 1e-9
                || entry.CommandId is < 0)
            {
                errors.Add(
                    $"hostInputTrace.entries[{index}] 的类别、序号、命令号或时间非法。");
            }

            previousSequence = entry.Sequence;
        }
    }

    private static void ValidateTaskBindings(
        List<string> errors,
        IReadOnlyList<SimulationFaultTaskBindingDocument>? bindings)
    {
        if (bindings is null)
        {
            errors.Add("taskBindings 不能为 null。");
            return;
        }

        if (bindings.Count > MaxTaskBindings)
        {
            errors.Add(
                $"taskBindings 不能超过 {MaxTaskBindings} 条。");
            return;
        }

        var taskIds = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < bindings.Count; index++)
        {
            SimulationFaultTaskBindingDocument? binding = bindings[index];
            if (binding is null)
            {
                errors.Add($"taskBindings[{index}] 不能为 null。");
                continue;
            }

            RequireIdentifier(
                errors,
                binding.TaskId,
                $"taskBindings[{index}].taskId");
            if (!string.IsNullOrWhiteSpace(binding.TaskId) &&
                !taskIds.Add(binding.TaskId))
            {
                errors.Add(
                    $"taskBindings[{index}].taskId 重复：{binding.TaskId}。");
            }

            bool hasKnownState =
                Enum.TryParse(
                    binding.State,
                    ignoreCase: false,
                    out TaskState state)
                && Enum.IsDefined(state)
                && string.Equals(
                    binding.State,
                    state.ToString(),
                    StringComparison.Ordinal);
            bool isTerminal =
                hasKnownState &&
                state is
                    TaskState.Completed or
                    TaskState.Failed or
                    TaskState.Cancelled;
            bool requiresRobot =
                hasKnownState &&
                state is
                    TaskState.Assigned or
                    TaskState.ToPickup or
                    TaskState.Picking or
                    TaskState.ToDrop or
                    TaskState.Dropping or
                    TaskState.Returning;
            bool forbidsRobot =
                hasKnownState &&
                (state is
                    TaskState.Created or
                    TaskState.AwaitingReassignment ||
                 isTerminal);
            if (!hasKnownState ||
                binding.IsTerminal != isTerminal ||
                binding.AssignedRobotId is { } robotId &&
                    !IsProtocolIdentifier(robotId) ||
                binding.ExpectedGoalCell is { } expectedGoal &&
                    (expectedGoal.Row < 0 || expectedGoal.Column < 0) ||
                forbidsRobot && binding.ExpectedGoalCell is not null ||
                requiresRobot && binding.AssignedRobotId is null ||
                forbidsRobot && binding.AssignedRobotId is not null)
            {
                errors.Add(
                    $"taskBindings[{index}] 的状态、终态标记或绑定无效。");
            }
        }
    }

    private static void ValidateTaskEvents(
        List<string> errors,
        IReadOnlyList<SimulationFaultTaskRuntimeEventDocument>? events,
        SimulationFaultEvidenceDocument document)
    {
        if (events is null)
        {
            errors.Add("taskEvents 不能为 null。");
            return;
        }

        if (events.Count > MaxTaskEvents)
        {
            errors.Add($"taskEvents 不能超过 {MaxTaskEvents} 条。");
            return;
        }

        long previousSequence = 0;
        bool hasEvents = false;
        for (int index = 0; index < events.Count; index++)
        {
            SimulationFaultTaskRuntimeEventDocument? taskEvent = events[index];
            if (taskEvent is null)
            {
                errors.Add($"taskEvents[{index}] 不能为 null。");
                continue;
            }

            bool hasKnownState = taskEvent.ToState is null ||
                Enum.TryParse(
                    taskEvent.ToState,
                    ignoreCase: false,
                    out TaskState state) &&
                Enum.IsDefined(state) &&
                string.Equals(
                    taskEvent.ToState,
                    state.ToString(),
                    StringComparison.Ordinal);
            bool terminalState = taskEvent.ToState is
                nameof(TaskState.Completed) or
                nameof(TaskState.Failed) or
                nameof(TaskState.Cancelled);
            if (taskEvent.Sequence <= 0 ||
                hasEvents &&
                    (previousSequence == long.MaxValue ||
                     taskEvent.Sequence != previousSequence + 1) ||
                taskEvent.TickCount < 0 ||
                taskEvent.TickCount > document.TickCount ||
                !IsNonNegativeFinite(taskEvent.SimulatedSeconds) ||
                taskEvent.SimulatedSeconds >
                    document.SimulatedSeconds + 1e-9 ||
                !IsProtocolIdentifier(taskEvent.TaskId) ||
                !hasKnownState ||
                taskEvent.IsTerminalState != terminalState ||
                !TaskEventTrace.IsValidCode(taskEvent.Code) ||
                !TaskEventTrace.IsValidDetail(taskEvent.Detail) ||
                taskEvent.DropCompletedSeconds is { } dropCompleted &&
                    (!IsNonNegativeFinite(dropCompleted) ||
                     dropCompleted >
                        taskEvent.SimulatedSeconds + 1e-9))
            {
                errors.Add(
                    $"taskEvents[{index}] 包含非法序号、时间、状态或任务引用。");
            }

            previousSequence = taskEvent.Sequence;
            hasEvents = true;
        }
    }

    private static void ValidateSnapshot(
        List<string> errors,
        SimulationFaultSnapshotDocument snapshot,
        long documentTickCount,
        double documentSimulatedSeconds,
        IReadOnlySet<string> reportedViolationCodes)
    {
        bool snapshotNumericReported = reportedViolationCodes.Contains(
            InvariantSupervisor.SnapshotNumericStateCode);
        if (!snapshotNumericReported && snapshot.TickCount < 0)
        {
            errors.Add("snapshot.tickCount 不能为负数。");
        }

        if (!snapshotNumericReported
            && !IsNonNegativeFinite(snapshot.SimulatedSeconds))
        {
            errors.Add(
                "snapshot.simulatedSeconds 必须是非负有限数。");
        }

        if (!snapshotNumericReported
            && (snapshot.TickCount > documentTickCount ||
                snapshot.SimulatedSeconds >
                    documentSimulatedSeconds + 1e-9))
        {
            errors.Add(
                "snapshot.tickCount/simulatedSeconds 晚于主故障证据。");
        }

        if (snapshot.DeadlockCycle is null)
        {
            errors.Add("snapshot.deadlockCycle 不得缺失。");
        }
        else
        {
            ValidateRobotIds(
                errors,
                snapshot.DeadlockCycle,
                "snapshot.deadlockCycle");
        }

        if (snapshot.Robots is null)
        {
            errors.Add("snapshot.robots 不得缺失。");
            return;
        }

        SimulationFaultRobotDocument[] robots = WithoutNullElements(
            errors,
            snapshot.Robots,
            "snapshot.robots");
        ValidateRobotIds(
            errors,
            robots.Select(robot => robot.RobotId).ToArray(),
            "snapshot.robots",
            allowDuplicates: reportedViolationCodes.Contains(
                InvariantSupervisor.DuplicateRobotIdCode));
        var snapshotRobotIds = new HashSet<string>(
            robots
                .Select(robot => robot.RobotId)
                .Where(id => !string.IsNullOrWhiteSpace(id)),
            StringComparer.Ordinal);
        if (snapshot.DeadlockCycle is { } deadlockCycle)
        {
            foreach (string robotId in deadlockCycle)
            {
                if (!string.IsNullOrWhiteSpace(robotId)
                    && !snapshotRobotIds.Contains(robotId))
                {
                    errors.Add(
                        $"snapshot.deadlockCycle 引用了不存在的机器人 {robotId}。");
                }
            }
        }

        foreach (SimulationFaultRobotDocument robot in robots)
        {
            bool numericStateReported = reportedViolationCodes.Contains(
                InvariantSupervisor.RobotNumericStateCode);
            RequireIdentifier(
                errors,
                robot.RobotId,
                "snapshot.robots[].robotId");
            if (!numericStateReported)
            {
                RequireIdentifier(
                    errors,
                    robot.State,
                    $"snapshot.robots[{robot.RobotId}].state");
                if (robot.Row < 0 || robot.Column < 0)
                {
                    errors.Add(
                        $"snapshot.robots[{robot.RobotId}] 的格坐标不能为负。");
                }

                if (robot.HasValidCell is false
                    && (robot.Row != 0 || robot.Column != 0))
                {
                    errors.Add(
                        $"snapshot.robots[{robot.RobotId}] 标记位姿无效时，兼容格必须为 (0,0)。");
                }
            }

            if (!numericStateReported
                && (!double.IsFinite(robot.XMeters)
                    || !double.IsFinite(robot.YMeters)
                    || !double.IsFinite(robot.HeadingRadians)
                    || !double.IsFinite(robot.SpeedMps)))
            {
                errors.Add(
                    $"snapshot.robots[{robot.RobotId}] 含非有限数值。");
            }

            if (!numericStateReported && robot.SpeedMps < 0.0)
            {
                errors.Add(
                    $"snapshot.robots[{robot.RobotId}] 的速度不能为负数。");
            }

            bool hasValidState = TryParseDefinedEnum(
                robot.State,
                out DispatchState parsedState);
            if (!numericStateReported && !hasValidState)
            {
                errors.Add(
                    $"snapshot.robots[{robot.RobotId}] 的调度状态无效。");
            }

            if (!numericStateReported
                && hasValidState
                && robot.HasValidCell is false
                && parsedState is not (
                    DispatchState.ExecutionFailed or
                    DispatchState.DeadlockRecoveryFailed))
            {
                errors.Add(
                    $"snapshot.robots[{robot.RobotId}] 标记位姿无效时必须处于局部失败态。");
            }

            if (!numericStateReported
                && (robot.RecoveryAttempts < 0
                    || robot.ExecutionRetryCount < 0))
            {
                errors.Add(
                    $"snapshot.robots[{robot.RobotId}] 的恢复/重试计数不能为负数。");
            }

            if (!numericStateReported
                && hasValidState
                && robot.ExecutionRetryExhausted
                && parsedState != DispatchState.ExecutionFailed)
            {
                errors.Add(
                    $"snapshot.robots[{robot.RobotId}] 标记执行重试耗尽时" +
                    "必须处于 ExecutionFailed。");
            }

            if (!numericStateReported
                && robot.GoalCell is { } goal
                && (goal.Row < 0 || goal.Column < 0))
            {
                errors.Add(
                    $"snapshot.robots[{robot.RobotId}] 的目标格不能为负。");
            }

            if (!numericStateReported
                && (robot.DeadlockRetreatTarget is { } retreatTarget
                    && (retreatTarget.Row < 0 || retreatTarget.Column < 0)
                    || robot.DeadlockRetreatStep is { } retreatStep
                    && (retreatStep.Row < 0 || retreatStep.Column < 0)
                    || robot.DeadlockRetreatTarget is null
                    && (robot.DeadlockRetreatStep is not null ||
                        robot.DeadlockRetreatRequiresReplan)
                    || robot.DeadlockRetreatTarget is not null
                    && hasValidState
                    && parsedState != DispatchState.Recovering
                    || robot.DeadlockVictimReason is { } victimReason
                    && (string.IsNullOrWhiteSpace(victimReason)
                        || victimReason.Length > 512
                        || victimReason.Any(char.IsControl)
                        || !string.Equals(
                            victimReason,
                            victimReason.Trim(),
                            StringComparison.Ordinal))
                    || robot.DeadlockVictimReason is not null
                    && robot.DeadlockRetreatTarget is null))
            {
                errors.Add(
                    $"snapshot.robots[{robot.RobotId}] 的死锁退让目标、下一步、" +
                    "重规划标志、选择原因或调度状态不一致。");
            }

            if (robot.RemainingPath is null ||
                robot.ReservedPath is null)
            {
                errors.Add(
                    $"snapshot.robots[{robot.RobotId}] 路径字段缺失。");
            }
            else
            {
                if (!numericStateReported)
                {
                    ValidateCellPath(
                        errors,
                        robot.RemainingPath,
                        $"snapshot.robots[{robot.RobotId}].remainingPath");
                    ValidateCellPath(
                        errors,
                        robot.ReservedPath,
                        $"snapshot.robots[{robot.RobotId}].reservedPath");
                }
            }

            if (!reportedViolationCodes.Contains(
                    InvariantSupervisor.WaitingRobotReferenceCode)
                && robot.WaitingForRobotId is { } waitingFor)
            {
                if (string.IsNullOrWhiteSpace(waitingFor)
                    || waitingFor.Length > 128
                    || waitingFor.Any(char.IsControl)
                    || string.Equals(
                        waitingFor,
                        robot.RobotId,
                        StringComparison.Ordinal))
                {
                    errors.Add(
                        $"snapshot.robots[{robot.RobotId}] 的等待归因无效。");
                }
                else if (!snapshotRobotIds.Contains(waitingFor))
                {
                    errors.Add(
                        $"snapshot.robots[{robot.RobotId}] 等待不存在的机器人 {waitingFor}。");
                }
            }

            bool hasWaitingMetadata =
                robot.WaitingSinceTick is not null ||
                robot.BlockedCell is not null ||
                robot.BlockedSinceTick is not null;
            if (!reportedViolationCodes.Contains(
                    InvariantSupervisor.WaitingMetadataCode)
                && hasWaitingMetadata)
            {
                long? waitingSince = robot.WaitingSinceTick;
                long? blockedSince = robot.BlockedSinceTick;
                bool arrivedWithWaiting =
                    string.Equals(
                        robot.State,
                        nameof(DispatchState.Arrived),
                        StringComparison.Ordinal)
                    && (robot.WaitingForRobotId is not null ||
                        hasWaitingMetadata);
                if (arrivedWithWaiting ||
                    waitingSince is < 0 ||
                    blockedSince is < 0 ||
                    waitingSince > snapshot.TickCount ||
                    blockedSince > snapshot.TickCount ||
                    robot.BlockedCell is { } blocked &&
                    (blocked.Row < 0 || blocked.Column < 0) ||
                    (robot.BlockedCell is null) !=
                    (blockedSince is null) ||
                    waitingSince is >= 0 &&
                    (robot.BlockedCell is null ||
                     blockedSince is not { } blockedTick ||
                     blockedTick < waitingSince))
                {
                    errors.Add(
                        $"snapshot.robots[{robot.RobotId}] 的等待/阻塞 tick " +
                        "或阻塞格配对关系非法。");
                }
            }
            else if (!reportedViolationCodes.Contains(
                         InvariantSupervisor.WaitingMetadataCode)
                     && string.Equals(
                         robot.State,
                         nameof(DispatchState.Arrived),
                         StringComparison.Ordinal)
                     && robot.WaitingForRobotId is not null)
            {
                errors.Add(
                    $"snapshot.robots[{robot.RobotId}] 已到达但仍携带等待归因。");
            }

            bool hasOutcomeMetadata =
                robot.ExecutionOutcomeKind is not null
                || robot.ExecutionOutcomeCode is not null
                || robot.ExecutionOutcomeSequence is not null
                || robot.ExecutionOutcomeReason is not null
                || robot.ExecutionOutcomeCell is not null;
            if (!hasOutcomeMetadata)
            {
                continue;
            }

            if (reportedViolationCodes.Contains(
                    InvariantSupervisor.ExecutionOutcomeMetadataCode))
            {
                continue;
            }

            if (!TryParseDefinedEnum(
                    robot.ExecutionOutcomeKind,
                    out PathExecutionOutcomeKind outcomeKind)
                || robot.ExecutionOutcomeSequence is not > 0)
            {
                errors.Add(
                    $"snapshot.robots[{robot.RobotId}] 的执行结果元数据无效。");
                continue;
            }

            bool dispatchConsistencyReported =
                reportedViolationCodes.Contains(
                    InvariantSupervisor.DispatchExecutionConsistencyCode);
            if (!dispatchConsistencyReported && hasValidState)
            {
                bool dispatchOutcomeMatches = parsedState switch
                {
                    DispatchState.Arrived =>
                        outcomeKind == PathExecutionOutcomeKind.Arrived,
                    DispatchState.ExecutionFailed or
                    DispatchState.DeadlockRecoveryFailed =>
                        outcomeKind == PathExecutionOutcomeKind.Failed,
                    DispatchState.Idle =>
                        outcomeKind is
                            PathExecutionOutcomeKind.Arrived
                            or PathExecutionOutcomeKind.Cancelled
                            or PathExecutionOutcomeKind.Rejected,
                    _ => false,
                };
                if (!dispatchOutcomeMatches)
                {
                    errors.Add(
                        $"snapshot.robots[{robot.RobotId}] 的调度状态 " +
                        $"{parsedState} 与执行结果 {outcomeKind} 不一致。");
                }
            }

            if (outcomeKind is
                    PathExecutionOutcomeKind.Failed
                    or PathExecutionOutcomeKind.Rejected)
            {
                RequireIdentifier(
                    errors,
                    robot.ExecutionOutcomeCode,
                    $"snapshot.robots[{robot.RobotId}].executionOutcomeCode");
            }

            if (robot.ExecutionOutcomeReason is not null)
            {
                RequireMessage(
                    errors,
                    robot.ExecutionOutcomeReason,
                    $"snapshot.robots[{robot.RobotId}].executionOutcomeReason");
            }

            if (robot.ExecutionOutcomeCell is { } outcomeCell)
            {
                if (outcomeCell.Row < 0 || outcomeCell.Column < 0)
                {
                    errors.Add(
                        $"snapshot.robots[{robot.RobotId}]." +
                        "executionOutcomeCell 的格坐标不能为负。");
                }
                else if (robot.HasValidCell is false)
                {
                    errors.Add(
                        $"snapshot.robots[{robot.RobotId}] 标记位姿无效时，" +
                        "executionOutcomeCell 必须省略。");
                }
                else if (robot.HasValidCell is true
                         && (outcomeCell.Row != robot.Row
                             || outcomeCell.Column != robot.Column))
                {
                    errors.Add(
                        $"snapshot.robots[{robot.RobotId}] 的 " +
                        "executionOutcomeCell 与当前格不一致。");
                }
            }

            if (robot.HasValidCell is false
                && (outcomeKind != PathExecutionOutcomeKind.Failed
                    || !string.Equals(
                        robot.ExecutionOutcomeCode,
                        PathExecutionController.InvalidPoseFailureCode,
                        StringComparison.Ordinal)))
            {
                errors.Add(
                    $"snapshot.robots[{robot.RobotId}] 标记位姿无效时，执行结果必须为 " +
                    $"{PathExecutionController.InvalidPoseFailureCode} 失败。");
            }
        }
    }

    private static void ValidateCellPath(
        List<string> errors,
        IReadOnlyList<SimulationFaultCellDocument> cells,
        string field)
    {
        for (int index = 0; index < cells.Count; index++)
        {
            SimulationFaultCellDocument cell = cells[index];
            if (cell.Row < 0 || cell.Column < 0)
            {
                errors.Add($"{field}[{index}] 的格坐标不能为负。");
            }
        }
    }

    private static void ValidateReplayContext(
        List<string> errors,
        SimulationFaultReplayContextDocument context,
        long documentTickCount,
        double documentSimulatedSeconds,
        SimulationFaultSnapshotDocument? snapshot,
        bool snapshotIsLive)
    {
        RequireIdentifier(errors, context.ScenarioId, "replayContext.scenarioId");
        RequireMessage(errors, context.ScenarioName, "replayContext.scenarioName");
        if (!string.Equals(
                context.MapFingerprintAlgorithm,
                "SHA-256",
                StringComparison.Ordinal))
        {
            errors.Add(
                "replayContext.mapFingerprintAlgorithm 必须为 SHA-256。");
        }

        if (context.MapFingerprint is not { Length: 64 } ||
            !context.MapFingerprint.All(character =>
                char.IsAsciiHexDigit(character)))
        {
            errors.Add(
                "replayContext.mapFingerprint 必须是 64 位十六进制 SHA-256。");
        }

        if (context.MapRows <= 0 || context.MapColumns <= 0)
        {
            errors.Add("replayContext 地图行列必须为正数。");
        }

        if (!IsPositiveFinite(context.CellSizeMeters))
        {
            errors.Add("replayContext.cellSizeMeters 必须为正有限数。");
        }

        if (context.ObstacleCount < 0)
        {
            errors.Add("replayContext.obstacleCount 不能为负数。");
        }

        long totalCells =
            (long)context.MapRows * context.MapColumns;
        if (context.ObstacleCount > totalCells)
        {
            errors.Add(
                "replayContext.obstacleCount 不能超过地图总格数。");
        }

        long expectedWalkable = totalCells - context.ObstacleCount;
        if (context.WalkableCellCount < 0)
        {
            errors.Add(
                "replayContext.walkableCellCount 不能为负数。");
        }

        if (context.WalkableCellCount != expectedWalkable)
        {
            errors.Add(
                "replayContext.walkableCellCount 与地图行列/障碍数不一致。");
        }

        if (context.RobotCount <= 0)
        {
            errors.Add("replayContext.robotCount 必须为正数。");
        }

        if (!IsPositiveFinite(context.StepSeconds))
        {
            errors.Add("replayContext.stepSeconds 必须为正有限数。");
        }

        RequirePolicyIdentity(
            errors,
            context.PathPlanner,
            "replayContext.pathPlanner");
        RequirePolicyIdentity(
            errors,
            context.TrafficPolicy,
            "replayContext.trafficPolicy");
        RequireOptionalPolicyIdentity(
            errors,
            context.TrafficSchedulerPolicy,
            "replayContext.trafficSchedulerPolicy");
        RequirePolicyIdentity(
            errors,
            context.AlgorithmProfileId,
            "replayContext.algorithmProfileId");
        RequireOptionalPolicyIdentity(
            errors,
            context.ExecutionPlanner,
            "replayContext.executionPlanner");
        RequireOptionalPolicyIdentity(
            errors,
            context.DeadlockVictimPolicy,
            "replayContext.deadlockVictimPolicy");
        RequireOptionalPolicyIdentity(
            errors,
            context.ExecutionPreparationFrontierPolicy,
            "replayContext.executionPreparationFrontierPolicy");
        if (context.FleetTuning is { } tuning)
        {
            try
            {
                tuning.Validate();
            }
            catch (ArgumentException exception)
            {
                errors.Add(
                    $"replayContext.fleetTuning 无效：{exception.Message}");
            }
        }
        ValidateTaskPolicies(errors, context.TaskPolicies);
        if (context.NoProgressTimeoutSeconds is { } timeout &&
            !IsPositiveFinite(timeout))
        {
            errors.Add(
                "replayContext.noProgressTimeoutSeconds 必须为正有限数或 null。");
        }
        if (context.IdleEvacuationDelayTicks is < 0 or > 600)
        {
            errors.Add(
                "replayContext.idleEvacuationDelayTicks 必须在 0..600 内。");
        }
        if (context.IdleEvacuationBufferRadiusCells is < 1 or > 100)
        {
            errors.Add(
                "replayContext.idleEvacuationBufferRadiusCells 必须在 1..100 内。");
        }
        if (context.TimeWindowLeaseEnabled !=
            (context.TimeWindowLease is not null))
        {
            errors.Add(
                "replayContext 时间窗租约开关与配置必须同时存在或同时省略。");
        }
        if (context.TimeWindowLease is { } leaseOptions)
        {
            try
            {
                leaseOptions.Validate();
            }
            catch (ArgumentException exception)
            {
                errors.Add(
                    $"replayContext.timeWindowLease 无效：{exception.Message}");
            }
        }

        ValidateRobotIds(
            errors,
            context.ActiveTaskIds,
            "replayContext.activeTaskIds");
        ValidateExternalTasks(errors, context.ExternalTasks);
        HashSet<string> robotIds = ValidateRobotConfigurations(
            errors,
            context.Robots);
        if (context.RobotCount != robotIds.Count)
        {
            errors.Add(
                "replayContext.robotCount 与机器人配置数量不一致。");
        }

        ValidateReplayExecutionCheckpoint(
            errors,
            context,
            robotIds,
            documentTickCount,
            documentSimulatedSeconds,
            snapshot,
            snapshotIsLive);
        ValidateReplayTaskRepositoryState(
            errors,
            context,
            snapshot,
            documentTickCount,
            documentSimulatedSeconds,
            snapshotIsLive);

        ValidateFaultTasks(
            errors,
            context.ActiveTasks,
            context.ActiveTaskIds,
            robotIds,
            documentSimulatedSeconds);
        if (context.DroppedTaskEventCount is { } droppedTaskEvents)
        {
            if (droppedTaskEvents < 0)
            {
                errors.Add(
                    "replayContext.droppedTaskEventCount 不得为负。");
            }
            else if (droppedTaskEvents > 0
                     && context.TaskEvents?.Count
                         != TaskEventTrace.DefaultCapacity)
            {
                errors.Add(
                    "存在事件淘汰时，任务事件轨迹必须保留满容量。");
            }
        }

        ValidateTaskEvents(
            errors,
            context.TaskEvents,
            robotIds,
            documentTickCount,
            documentSimulatedSeconds,
            context.DroppedTaskEventCount);
    }

    private static void ValidateReplayExecutionCheckpoint(
        List<string> errors,
        SimulationFaultReplayContextDocument context,
        HashSet<string> robotIds,
        long documentTickCount,
        double documentSimulatedSeconds,
        SimulationFaultSnapshotDocument? snapshot,
        bool snapshotIsLive)
    {
        if (context.ExecutionCheckpointError is { } checkpointError)
        {
            RequireMessage(
                errors,
                checkpointError,
                "replayContext.executionCheckpointError");
        }

        if (context.ExecutionCheckpoint is null)
        {
            return;
        }

        if (context.ExecutionCheckpointError is not null)
        {
            errors.Add(
                "replayContext 不得同时包含执行检查点和排除原因。");
        }

        FleetExecutionCheckpoint runtime;
        try
        {
            runtime =
                context.ExecutionCheckpoint.RestoreRuntime();
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidDataException)
        {
            errors.Add(
                $"replayContext.executionCheckpoint 无效：{exception.Message}");
            return;
        }

        if (runtime.TickCount > documentTickCount
            || runtime.SimulatedSeconds
                > documentSimulatedSeconds + 1e-9)
        {
            errors.Add(
                "replayContext.executionCheckpoint 时间晚于故障证据。");
        }

        string[] checkpointRobotIds = runtime.Robots
            .Select(robot => robot.RobotId)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (checkpointRobotIds.Length != context.RobotCount
            || !checkpointRobotIds.SequenceEqual(
                robotIds.Order(StringComparer.Ordinal),
                StringComparer.Ordinal))
        {
            errors.Add(
                "replayContext.executionCheckpoint 机器人集合与重放配置不一致。");
        }

        if (runtime.Traffic.Holds.Any(hold =>
                hold.Cells.Any(cell =>
                    cell.Row >= context.MapRows
                    || cell.Column >= context.MapColumns))
            || runtime.Robots.Any(robot =>
            {
                PathExecutionCheckpoint execution = robot.Execution;
                return robot.CurrentCell.Row >= context.MapRows
                    || robot.CurrentCell.Column >= context.MapColumns
                    || execution.ActivePath.Any(cell =>
                           cell.Row >= context.MapRows
                           || cell.Column >= context.MapColumns)
                    || execution.ActivePath
                        .Zip(execution.ActivePath.Skip(1))
                        .Any(pair =>
                            Math.Abs(
                                (long)pair.First.Row -
                                pair.Second.Row)
                            + Math.Abs(
                                (long)pair.First.Column -
                                pair.Second.Column) != 1)
                    || execution.GoalCell is { } goal
                        && (goal.Row >= context.MapRows
                            || goal.Column >= context.MapColumns)
                    || execution.BlockedCell is { } blocked
                        && (blocked.Row >= context.MapRows
                            || blocked.Column >= context.MapColumns)
                    || execution.LastOutcome?.Cell is { } outcomeCell
                        && (outcomeCell.Row >= context.MapRows
                            || outcomeCell.Column >= context.MapColumns);
            }))
        {
            errors.Add(
                "replayContext.executionCheckpoint 包含超出地图的格。");
        }

        if (snapshotIsLive
            && snapshot?.Robots is { } snapshotRobots)
        {
            var robotById = new Dictionary<string, SimulationFaultRobotDocument>(
                StringComparer.Ordinal);
            foreach (SimulationFaultRobotDocument robot in snapshotRobots
                         .OfType<SimulationFaultRobotDocument>())
            {
                robotById.TryAdd(robot.RobotId, robot);
            }
            foreach (RobotExecutionCheckpoint robot in runtime.Robots)
            {
                if (!robotById.TryGetValue(
                        robot.RobotId,
                        out SimulationFaultRobotDocument? snapshotRobot))
                {
                    continue;
                }

                if (robot.Execution.ActivePath.Count > 0
                    && !IsCheckpointCursorCell(
                        robot.Execution,
                        snapshotRobot.Row,
                        snapshotRobot.Column))
                {
                    errors.Add(
                        $"replayContext.executionCheckpoint 中 {robot.RobotId} " +
                        "的路径游标与故障快照当前格不一致。");
                }

                if (robot.CurrentCell.Row != snapshotRobot.Row
                    || robot.CurrentCell.Column != snapshotRobot.Column
                    || !string.Equals(
                        snapshotRobot.State,
                        robot.DispatchState.ToString(),
                        StringComparison.Ordinal)
                    || robot.Physical is null
                        && snapshotRobot.SpeedMps > 1e-9
                    || robot.Physical is { } physical
                        && (!PhysicalMatchesSnapshot(
                                physical,
                                snapshotRobot))
                    || snapshotRobot.GoalCell is { } snapshotGoal
                        && robot.Execution.GoalCell is { } checkpointGoal
                        && (snapshotGoal.Row != checkpointGoal.Row
                            || snapshotGoal.Column !=
                                checkpointGoal.Column)
                    || (snapshotRobot.GoalCell is null)
                        != (robot.Execution.GoalCell is null)
                    || !string.Equals(
                        snapshotRobot.WaitingForRobotId,
                        robot.Execution.WaitingForRobotId,
                        StringComparison.Ordinal)
                    || snapshotRobot.WaitingSinceTick !=
                        (robot.Execution.WaitingSinceTick >= 0
                            ? robot.Execution.WaitingSinceTick
                            : null)
                    || snapshotRobot.BlockedCell is { } snapshotBlocked
                        && robot.Execution.BlockedCell is { } checkpointBlocked
                        && (snapshotBlocked.Row != checkpointBlocked.Row
                            || snapshotBlocked.Column !=
                                checkpointBlocked.Column)
                    || (snapshotRobot.BlockedCell is null)
                        != (robot.Execution.BlockedCell is null)
                    || snapshotRobot.BlockedSinceTick !=
                        (robot.Execution.BlockedSinceTick >= 0
                            ? robot.Execution.BlockedSinceTick
                            : null)
                    || !ManualDirectMatches(
                        robot.Execution.ManualDirectTarget,
                        snapshotRobot)
                    || !ManualForwardMatches(
                        robot.Execution.ManualForwardRun,
                        snapshotRobot)
                    || !DeadlockRetreatMatches(
                        robot.Execution.DeadlockRetreat,
                        snapshotRobot)
                    || snapshotRobot.ExecutionRetryCount !=
                        robot.Execution.ExecutionRetryCount
                    || snapshotRobot.RecoveryAttempts !=
                        robot.DeadlockRecovery.RecoveryAttempts
                    || !OutcomeMatches(
                        snapshotRobot,
                        robot.Execution.LastOutcome))
                {
                    errors.Add(
                        $"replayContext.executionCheckpoint 中 {robot.RobotId} " +
                        "的调度状态、目标、速度或等待/阻塞元数据与故障快照不一致。");
                }

                TrafficReservationHold? trafficHold =
                    runtime.Traffic.Holds.FirstOrDefault(hold =>
                        string.Equals(
                            hold.RobotId,
                            robot.RobotId,
                            StringComparison.Ordinal));
                if (trafficHold is null
                    || !trafficHold.Cells.Any(cell =>
                        cell.Row == snapshotRobot.Row
                        && cell.Column == snapshotRobot.Column))
                {
                    errors.Add(
                        $"replayContext.executionCheckpoint 中 {robot.RobotId} " +
                        "的交通持有格未包含故障快照当前格。");
                }
            }
        }
    }

    private static bool IsCheckpointCursorCell(
        PathExecutionCheckpoint execution,
        int row,
        int column)
    {
        IReadOnlyList<GridPosition> path = execution.ActivePath;
        if (execution.PathIndex < 0
            || execution.PathIndex >= path.Count)
        {
            return false;
        }

        if (path[execution.PathIndex].Row == row
            && path[execution.PathIndex].Column == column)
        {
            return true;
        }

        if (execution.SegmentPhase !=
                PathExecutionSegmentPhase.Moving
            || execution.SegmentEndIndex
                <= execution.PathIndex
            || execution.SegmentEndIndex >= path.Count)
        {
            return false;
        }

        for (int index = execution.PathIndex + 1;
             index <= execution.SegmentEndIndex;
             index++)
        {
            if (path[index].Row == row
                && path[index].Column == column)
            {
                return true;
            }
        }

        return false;
    }

    private static bool PhysicalMatchesSnapshot(
        RobotPhysicalCheckpoint physical,
        SimulationFaultRobotDocument snapshot) =>
        Math.Abs(
            physical.Pose.XMeters -
            snapshot.XMeters) <= 1e-9
        && Math.Abs(
            physical.Pose.YMeters -
            snapshot.YMeters) <= 1e-9
        && Math.Abs(
            Pose2D.ShortestDeltaRadians(
                physical.Pose.ThetaRadians,
                snapshot.HeadingRadians)) <= 1e-9
        && Math.Abs(
            physical.LinearMotion.SpeedMps -
            snapshot.SpeedMps) <= 1e-9;

    private static bool ManualDirectMatches(
        WorldPosition? target,
        SimulationFaultRobotDocument snapshot)
    {
        if (target is not { } actual)
        {
            return snapshot.ManualDirectTarget is null;
        }

        return snapshot.ManualDirectTarget is { } observed
            && Math.Abs(actual.XMeters - observed.XMeters) <= 1e-9
            && Math.Abs(actual.YMeters - observed.YMeters) <= 1e-9;
    }

    private static bool ManualForwardMatches(
        ManualForwardRunState? run,
        SimulationFaultRobotDocument snapshot) =>
        snapshot.HasManualForwardLookahead ==
        (run is { LookaheadMeters: > 0.0 });

    private static bool DeadlockRetreatMatches(
        DeadlockRetreatState? retreat,
        SimulationFaultRobotDocument snapshot)
    {
        if (retreat is not { } actual)
        {
            return snapshot.DeadlockRetreatTarget is null
                && snapshot.DeadlockRetreatStep is null
                && !snapshot.DeadlockRetreatRequiresReplan
                && snapshot.DeadlockVictimReason is null;
        }

        if (snapshot.DeadlockRetreatTarget is not { } target
            || target.Row != actual.Target.Row
            || target.Column != actual.Target.Column
            || snapshot.DeadlockRetreatRequiresReplan !=
                actual.RequiresReplan
            || !string.Equals(
                snapshot.DeadlockVictimReason,
                actual.SelectionReason,
                StringComparison.Ordinal))
        {
            return false;
        }

        return actual.Step is { } step
            ? snapshot.DeadlockRetreatStep is { } observedStep
                && observedStep.Row == step.Row
                && observedStep.Column == step.Column
            : snapshot.DeadlockRetreatStep is null;
    }

    private static bool OutcomeMatches(
        SimulationFaultRobotDocument snapshotRobot,
        PathExecutionOutcome? outcome)
    {
        if (outcome is null)
        {
            return snapshotRobot.ExecutionOutcomeKind is null
                && snapshotRobot.ExecutionOutcomeCode is null
                && snapshotRobot.ExecutionOutcomeSequence is null;
        }

        return string.Equals(
                snapshotRobot.ExecutionOutcomeKind,
                outcome.Kind.ToString(),
                StringComparison.Ordinal)
            && string.Equals(
                snapshotRobot.ExecutionOutcomeCode,
                outcome.Code,
                StringComparison.Ordinal)
            && snapshotRobot.ExecutionOutcomeSequence ==
                outcome.Sequence
            && (outcome.Cell is not { } outcomeCell
                ? snapshotRobot.ExecutionOutcomeCell is null
                : snapshotRobot.ExecutionOutcomeCell is { } snapshotCell
                    && snapshotCell.Row == outcomeCell.Row
                    && snapshotCell.Column == outcomeCell.Column);
    }

    private static void ValidateReplayTaskRepositoryState(
        List<string> errors,
        SimulationFaultReplayContextDocument context,
        SimulationFaultSnapshotDocument? snapshot,
        long documentTickCount,
        double documentSimulatedSeconds,
        bool snapshotIsLive)
    {
        if (context.TaskRepositoryStateError is { } repositoryError)
        {
            RequireMessage(
                errors,
                repositoryError,
                "replayContext.taskRepositoryStateError");
        }

        if (context.TaskRepositoryState is null)
        {
            return;
        }

        if (context.TaskRepositoryStateError is not null)
        {
            errors.Add(
                "replayContext 不得同时包含任务仓库状态和排除原因。");
            return;
        }

        if (!snapshotIsLive || snapshot is null)
        {
            errors.Add(
                "replayContext.taskRepositoryState 需要实时故障快照支持。");
            return;
        }

        try
        {
            _ = SimulationFaultReplayTaskRepositoryFactory.CreateDocument(
                context,
                snapshot);
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidDataException)
        {
            errors.Add(
                $"replayContext.taskRepositoryState 无效：{exception.Message}");
        }
    }

    private static void ValidateTaskPolicies(
        List<string> errors,
        SimulationFaultTaskPolicyProfileDocument? policies)
    {
        if (policies is null)
        {
            errors.Add("replayContext.taskPolicies 不得缺失。");
            return;
        }

        RequirePolicyIdentity(
            errors,
            policies.AssignmentPolicy,
            "replayContext.taskPolicies.assignmentPolicy");
        RequirePolicyIdentity(
            errors,
            policies.ReturnPolicy,
            "replayContext.taskPolicies.returnPolicy");
        RequirePolicyIdentity(
            errors,
            policies.PriorityPolicy,
            "replayContext.taskPolicies.priorityPolicy");
        RequirePolicyIdentity(
            errors,
            policies.PreemptionPolicy,
            "replayContext.taskPolicies.preemptionPolicy");
        RequirePolicyIdentity(
            errors,
            policies.ExecutionFailurePolicy,
            "replayContext.taskPolicies.executionFailurePolicy");
    }

    private static void RequirePolicyIdentity(
        List<string> errors,
        string? value,
        string field)
    {
        try
        {
            PolicyIdentityText.Normalize(value, field);
        }
        catch (ArgumentException ex)
        {
            errors.Add(ex.Message);
        }
    }

    private static void RequireOptionalPolicyIdentity(
        List<string> errors,
        string? value,
        string field)
    {
        if (value is null)
        {
            return;
        }

        RequirePolicyIdentity(errors, value, field);
    }

    private static void ValidateExternalTasks(
        List<string> errors,
        IReadOnlyList<SimulationFaultExternalTaskReferenceDocument>? tasks)
    {
        if (tasks is null)
        {
            errors.Add("replayContext.externalTasks 不得缺失。");
            return;
        }

        SimulationFaultExternalTaskReferenceDocument[] validTasks =
            WithoutNullElements(
                errors,
                tasks,
                "replayContext.externalTasks");
        foreach (SimulationFaultExternalTaskReferenceDocument task in validTasks)
        {
            RequireIdentifier(
                errors,
                task.RcsTaskId,
                "replayContext.externalTasks[].rcsTaskId");
            RequireIdentifier(
                errors,
                task.ExternalTaskId,
                "replayContext.externalTasks[].externalTaskId");
        }

        var rcsIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (SimulationFaultExternalTaskReferenceDocument task in validTasks)
        {
            if (!string.IsNullOrWhiteSpace(task.RcsTaskId) &&
                !rcsIds.Add(task.RcsTaskId))
            {
                errors.Add(
                    $"replayContext.externalTasks 重复 RCS 任务 {task.RcsTaskId}。");
            }
        }

        if (!validTasks.SequenceEqual(validTasks
                .OrderBy(task => task.RcsTaskId, StringComparer.Ordinal)
                .ThenBy(task => task.ExternalTaskId, StringComparer.Ordinal)))
        {
            errors.Add(
                "replayContext.externalTasks 必须按 RCS 任务号、外部任务号升序排列。");
        }
    }

    private static HashSet<string> ValidateRobotConfigurations(
        List<string> errors,
        IReadOnlyList<SimulationFaultRobotConfigurationDocument>? robots)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (robots is null)
        {
            errors.Add("replayContext.robots 不得缺失。");
            return ids;
        }

        SimulationFaultRobotConfigurationDocument[] validRobots =
            WithoutNullElements(
                errors,
                robots,
                "replayContext.robots");
        foreach (SimulationFaultRobotConfigurationDocument robot in validRobots)
        {
            RequireIdentifier(
                errors,
                robot.RobotId,
                "replayContext.robots[].robotId");
            if (!string.IsNullOrWhiteSpace(robot.RobotId) &&
                !ids.Add(robot.RobotId))
            {
                errors.Add(
                    $"replayContext.robots 重复机器人 {robot.RobotId}。");
            }

            if (!IsPositiveFinite(robot.MaxSpeedMps) ||
                !IsPositiveFinite(robot.AccelerationMps2) ||
                !IsPositiveFinite(robot.AngularSpeedDegPerSec))
            {
                errors.Add(
                    $"replayContext.robots[{robot.RobotId}] 运动参数必须为正有限数。");
            }
        }

        if (!validRobots.Select(robot => robot.RobotId).SequenceEqual(
                validRobots.Select(robot => robot.RobotId)
                    .OrderBy(id => id, StringComparer.Ordinal),
                StringComparer.Ordinal))
        {
            errors.Add(
                "replayContext.robots 必须按机器人编号升序排列。");
        }

        return ids;
    }

    private static void ValidateFaultTasks(
        List<string> errors,
        IReadOnlyList<SimulationFaultTaskStateDocument>? tasks,
        IReadOnlyList<string>? activeTaskIds,
        HashSet<string> robotIds,
        double documentSimulatedSeconds)
    {
        if (tasks is null)
        {
            errors.Add("replayContext.activeTasks 不得缺失。");
            return;
        }

        SimulationFaultTaskStateDocument[] validTasks = WithoutNullElements(
            errors,
            tasks,
            "replayContext.activeTasks");
        var taskIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (SimulationFaultTaskStateDocument task in validTasks)
        {
            RequireIdentifier(
                errors,
                task.TaskId,
                "replayContext.activeTasks[].taskId");
            RequireIdentifier(
                errors,
                task.PickupStationId,
                "replayContext.activeTasks[].pickupStationId");
            RequireIdentifier(
                errors,
                task.DropStationId,
                "replayContext.activeTasks[].dropStationId");
            if (task.AssignedRobotId is { } assignedRobotId)
            {
                RequireIdentifier(
                    errors,
                    assignedRobotId,
                    "replayContext.activeTasks[].assignedRobotId");
            }
            if (!TryParseDefinedEnum(task.State, out TaskState state) ||
                state is TaskState.Completed or TaskState.Failed or TaskState.Cancelled)
            {
                errors.Add(
                    $"replayContext.activeTasks[{task.TaskId}] 状态无效或已是终态。");
            }

            if (!string.IsNullOrWhiteSpace(task.TaskId) &&
                !taskIds.Add(task.TaskId))
            {
                errors.Add(
                    $"replayContext.activeTasks 重复任务 {task.TaskId}。");
            }

            if (task.AssignedRobotId is { } robotId &&
                !robotIds.Contains(robotId))
            {
                errors.Add(
                    $"任务 {task.TaskId} 绑定机器人 {robotId} 不在重放机器人清单中。");
            }

            ValidateTaskTime(
                errors,
                task.TaskId,
                "createdSeconds",
                task.CreatedSeconds);
            ValidateOptionalTaskTime(
                errors,
                task.TaskId,
                "startedSeconds",
                task.StartedSeconds);
            ValidateOptionalTaskTime(
                errors,
                task.TaskId,
                "finishedSeconds",
                task.FinishedSeconds);
            ValidateOptionalTaskTime(
                errors,
                task.TaskId,
                "dropCompletedSeconds",
                task.DropCompletedSeconds);
            if (task.StartedSeconds is { } started &&
                started < task.CreatedSeconds)
            {
                errors.Add(
                    $"任务 {task.TaskId} startedSeconds 早于 createdSeconds。");
            }

            if (task.FinishedSeconds is { } finished &&
                task.StartedSeconds is { } taskStarted &&
                finished < taskStarted)
            {
                errors.Add(
                    $"任务 {task.TaskId} finishedSeconds 早于 startedSeconds。");
            }

            if (task.DropCompletedSeconds is { } dropCompleted)
            {
                if (dropCompleted < task.CreatedSeconds
                    || task.StartedSeconds is { } dropStarted &&
                        dropCompleted < dropStarted
                    || task.FinishedSeconds is { } dropFinished &&
                        dropCompleted > dropFinished + 1e-9)
                {
                    errors.Add(
                        $"任务 {task.TaskId} dropCompletedSeconds 早于创建/开始或晚于完成。");
                }

                if (state != TaskState.Returning)
                {
                    errors.Add(
                        $"活动任务 {task.TaskId} 仅在 Returning 状态可携带卸货完成时刻。");
                }
            }

            if (task.CreatedSeconds > documentSimulatedSeconds + 1e-9
                || task.StartedSeconds is { } startedTime
                    && startedTime > documentSimulatedSeconds + 1e-9
                || task.FinishedSeconds is { } finishedTime
                    && finishedTime > documentSimulatedSeconds + 1e-9
                || task.DropCompletedSeconds is { } dropTime
                    && dropTime > documentSimulatedSeconds + 1e-9)
            {
                errors.Add(
                    $"任务 {task.TaskId} 的时间晚于故障证据。");
            }

            bool mustBeUnbound = state is
                TaskState.Created or
                TaskState.AwaitingReassignment;
            bool mustBeBound = !mustBeUnbound;
            if ((mustBeUnbound && task.AssignedRobotId is not null)
                || (mustBeBound
                    && string.IsNullOrWhiteSpace(task.AssignedRobotId)))
            {
                errors.Add(
                    $"任务 {task.TaskId} 状态 {state} 与机器人绑定不一致。");
            }

            if (task.FinishedSeconds is not null)
            {
                errors.Add(
                    $"活动任务 {task.TaskId} 不得已有完成时间。");
            }
        }

        if (!validTasks.Select(task => task.TaskId).SequenceEqual(
                validTasks.Select(task => task.TaskId)
                    .OrderBy(id => id, StringComparer.Ordinal),
                StringComparer.Ordinal))
        {
            errors.Add(
                "replayContext.activeTasks 必须按任务号升序排列。");
        }

        if (activeTaskIds is not null &&
            !taskIds.SetEquals(activeTaskIds))
        {
            errors.Add(
                "replayContext.activeTaskIds 与 activeTasks 不一致。");
        }
    }

    private static void ValidateTaskEvents(
        List<string> errors,
        IReadOnlyList<SimulationFaultTaskEventDocument>? events,
        HashSet<string> robotIds,
        long documentTickCount,
        double documentSimulatedSeconds,
        long? droppedTaskEventCount)
    {
        if (events is null)
        {
            errors.Add("replayContext.taskEvents 不得缺失。");
            return;
        }

        if (events.Count > TaskEventTrace.DefaultCapacity)
        {
            errors.Add(
                $"replayContext.taskEvents 超过容量 {TaskEventTrace.DefaultCapacity}。");
        }

        SimulationFaultTaskEventDocument[] validEvents = WithoutNullElements(
            errors,
            events,
            "replayContext.taskEvents");
        long previousSequence = 0;
        long previousTick = 0;
        double previousTime = 0.0;
        bool hasEvents = false;
        foreach (SimulationFaultTaskEventDocument taskEvent in validEvents)
        {
            if (taskEvent.Sequence <= 0 ||
                hasEvents &&
                    (previousSequence == long.MaxValue ||
                     taskEvent.Sequence != previousSequence + 1))
            {
                errors.Add(
                    "replayContext.taskEvents 的 sequence 必须严格递增，" +
                    "保留窗口必须从正数开始并保持连续。");
            }

            if (taskEvent.TickCount < previousTick ||
                taskEvent.SimulatedSeconds < previousTime)
            {
                errors.Add(
                    "replayContext.taskEvents 的 tick/仿真时间不得倒退。");
            }

            if (taskEvent.TickCount < 0 ||
                !IsNonNegativeFinite(taskEvent.SimulatedSeconds))
            {
                errors.Add(
                    "replayContext.taskEvents 含非法 tick 或仿真时间。");
            }

            if (taskEvent.TickCount > documentTickCount
                || taskEvent.SimulatedSeconds
                    > documentSimulatedSeconds + 1e-9)
            {
                errors.Add(
                    "replayContext.taskEvents 的时间晚于故障证据。");
            }

            RequireIdentifier(
                errors,
                taskEvent.TaskId,
                "replayContext.taskEvents[].taskId");
            if (taskEvent.Code is { } code)
            {
                if (!TaskEventTrace.IsValidCode(code))
                {
                    errors.Add(
                        $"任务事件 {taskEvent.Sequence} 的 code 不是规范有界文本。");
                }
            }

            if (!TaskEventTrace.IsValidDetail(taskEvent.Detail))
            {
                errors.Add(
                    $"任务事件 {taskEvent.Sequence} 的 detail 不是规范有界文本。");
            }

            bool kindValid = TryParseDefinedEnum(
                taskEvent.Kind,
                out TaskEventKind kind);
            if (!kindValid)
            {
                errors.Add(
                    $"replayContext.taskEvents[{taskEvent.Sequence}] 事件类型无效。");
            }
            else if (kind == TaskEventKind.ExecutionFailure)
            {
                RequireIdentifier(
                    errors,
                    taskEvent.Code,
                    "replayContext.taskEvents[].code");
            }

            if (taskEvent.RobotId is { } robotId)
            {
                RequireIdentifier(
                    errors,
                    robotId,
                    "replayContext.taskEvents[].robotId");
                if (!robotIds.Contains(robotId))
                {
                    errors.Add(
                        $"任务事件 {taskEvent.Sequence} 的机器人 {robotId} 不在重放机器人清单中。");
                }
            }

            bool fromStateValid =
                TryParseDefinedEnum(
                    taskEvent.FromState,
                    out TaskState _);
            if (taskEvent.FromState is not null && !fromStateValid)
            {
                errors.Add(
                    $"任务事件 {taskEvent.Sequence} 的 fromState 无效。");
            }

            bool toStateValid = TryParseDefinedEnum(
                taskEvent.ToState,
                out TaskState _);
            if (!toStateValid)
            {
                errors.Add(
                    $"任务事件 {taskEvent.Sequence} 的 toState 无效或缺失。");
            }

            if (kindValid &&
                (kind == TaskEventKind.Created
                    ? taskEvent.FromState is not null
                    : !fromStateValid))
            {
                errors.Add(
                    $"任务事件 {taskEvent.Sequence} 的 fromState 与事件类型不匹配。");
            }

            if (taskEvent.DropCompletedSeconds is { } dropCompleted &&
                (!IsNonNegativeFinite(dropCompleted)
                    || dropCompleted
                        > taskEvent.SimulatedSeconds + 1e-9))
            {
                errors.Add(
                    $"任务事件 {taskEvent.Sequence} 的 dropCompletedSeconds 无效。");
            }

            previousSequence = taskEvent.Sequence;
            previousTick = taskEvent.TickCount;
            previousTime = taskEvent.SimulatedSeconds;
            hasEvents = true;
        }

        if (droppedTaskEventCount is { } droppedCount)
        {
            if (validEvents.Length == 0)
            {
                if (droppedCount != 0)
                {
                    errors.Add(
                        "replayContext.droppedTaskEventCount 非零时必须有保留事件。");
                }
            }
            else if (validEvents[0].Sequence > 0 &&
                     validEvents[0].Sequence - 1 != droppedCount)
            {
                errors.Add(
                    "replayContext.droppedTaskEventCount 与首个保留事件序号不一致。");
            }
        }
    }

    private static T[] WithoutNullElements<T>(
        List<string> errors,
        IReadOnlyList<T> values,
        string field)
    {
        if (values.Any(value => value is null))
        {
            errors.Add($"{field} 不得包含 null 项。");
        }

        return values.OfType<T>().ToArray();
    }

    private static bool TryParseDefinedEnum<TEnum>(
        string? value,
        out TEnum parsed)
        where TEnum : struct, Enum
    {
        parsed = default;
        if (value is null
            || !Enum.TryParse(value, ignoreCase: false, out TEnum candidate)
            || !Enum.IsDefined(candidate)
            || !string.Equals(
                value,
                candidate.ToString(),
                StringComparison.Ordinal))
        {
            return false;
        }

        parsed = candidate;
        return true;
    }

    private static void ValidateTaskTime(
        List<string> errors,
        string taskId,
        string field,
        double value)
    {
        if (!IsNonNegativeFinite(value))
        {
            errors.Add(
                $"任务 {taskId} 的 {field} 必须是非负有限数。");
        }
    }

    private static void ValidateOptionalTaskTime(
        List<string> errors,
        string taskId,
        string field,
        double? value)
    {
        if (value is { } number)
        {
            ValidateTaskTime(errors, taskId, field, number);
        }
    }

    private static void ValidateRobotIds(
        List<string> errors,
        IReadOnlyList<string>? ids,
        string field,
        bool allowDuplicates = false)
    {
        if (ids is null)
        {
            errors.Add($"{field} 不得缺失。");
            return;
        }

        string[] nonEmpty = ids
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToArray();
        if (nonEmpty.Length != ids.Count)
        {
            errors.Add($"{field} 不得包含空白机器人编号。");
        }

        if (ids.Any(id =>
                !string.IsNullOrWhiteSpace(id) &&
                (id.Length > MaxIdentifierCharacters ||
                 id.Any(char.IsControl))))
        {
            errors.Add(
                $"{field} 的机器人编号不得超过 {MaxIdentifierCharacters} 字符或包含控制字符。");
        }

        if (!allowDuplicates
            && nonEmpty.Distinct(StringComparer.Ordinal).Count() != nonEmpty.Length)
        {
            errors.Add($"{field} 不得包含重复机器人编号。");
        }

        if (!nonEmpty.SequenceEqual(
                nonEmpty.OrderBy(id => id, StringComparer.Ordinal),
                StringComparer.Ordinal))
        {
            errors.Add($"{field} 必须按机器人编号升序排列。");
        }
    }

    private static bool IsProtocolIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= MaxIdentifierCharacters &&
        value.All(character => !char.IsControl(character));

    private static void RequireText(
        List<string> errors,
        string? value,
        string field)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            value.Length > MaxMessageCharacters ||
            value.Any(char.IsControl))
        {
            errors.Add(
                $"{field} 不得为空、超过 {MaxMessageCharacters} 字符或包含控制字符。");
        }
    }

    private static void RequireIdentifier(
        List<string> errors,
        string? value,
        string field)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            value.Length > MaxIdentifierCharacters ||
            value.Any(char.IsControl) ||
            !string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            errors.Add(
                $"{field} 不得为空、超过 {MaxIdentifierCharacters} 字符、包含控制字符或有首尾空白。");
        }
    }

    private static void RequireMessage(
        List<string> errors,
        string? value,
        string field) =>
        RequireText(errors, value, field);

    private static bool IsNonNegativeFinite(double value) =>
        double.IsFinite(value) && value >= 0.0;

    private static bool IsPositiveFinite(double value) =>
        double.IsFinite(value) && value > 0.0;

    private static SimulationFaultEvidenceReadResult Invalid(string error) =>
        new(
            false,
            null,
            Array.AsReadOnly(new[] { error }));

    private static SimulationFaultEvidenceReadResult Invalid(
        IReadOnlyList<string> errors) =>
        new(
            false,
            null,
            Array.AsReadOnly(errors.ToArray()));

    private static bool HasProperty(
        JsonElement root,
        string propertyName) =>
        JsonPropertyLookup.TryGetProperty(root, propertyName, out _);

    private readonly record struct FaultEvidenceFieldPresence(
        bool TaskBindings,
        bool TaskEvents,
        bool SnapshotCapturedLive,
        bool SnapshotCaptureError);

    private sealed class CollectionBudget
    {
        private readonly List<string> _errors = new();
        private long _totalElements;
        private bool _totalReported;

        public void Add(string field, int count, int maximum)
        {
            if (count > maximum)
            {
                _errors.Add(field == "replayContext.taskEvents"
                    ? $"{field} 超过容量 {maximum}。"
                    : $"{field} 不能超过 {maximum} 项。");
            }

            _totalElements = SaturatingAdd(_totalElements, count);
            if (_totalElements > MaxCollectionElements && !_totalReported)
            {
                _errors.Add(
                    "故障证据已知嵌套集合元素合计不能超过 " +
                    $"{MaxCollectionElements} 项。");
                _totalReported = true;
            }
        }

        public List<string> ToErrors() => _errors;

        private static long SaturatingAdd(long left, long right) =>
            right > long.MaxValue - left
                ? long.MaxValue
                : left + right;
    }
}
