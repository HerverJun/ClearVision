using System;
using System.Collections.Generic;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Events;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Desktop.Inspection;

public sealed record InspectionRealtimeMessage(string EventType, object Payload);

public static class InspectionRealtimeEventMapper
{
    public static IReadOnlyList<InspectionRealtimeMessage> CreateSnapshot(RuntimeState state)
    {
        var messages = new List<InspectionRealtimeMessage>
        {
            new(
                "stateChanged",
                BuildStatePayload(
                    state.ProjectId,
                    state.SessionId,
                    oldState: null,
                    newState: state.Status.ToString(),
                    errorMessage: state.ErrorMessage,
                    timestamp: DateTimeOffset.UtcNow,
                    isSnapshot: true,
                    startedAt: state.StartedAt,
                    stoppedAt: state.StoppedAt,
                    stopReasonCode: state.StopReasonCode,
                    stopReasonMessage: state.StopReasonMessage,
                    recoveryAction: state.RecoveryAction,
                    consecutiveNgCount: state.ConsecutiveNgCount,
                    missingMaterialElapsedSeconds: state.MissingMaterialElapsedSeconds,
                    protectionStopOutputStatus: state.ProtectionStopOutputStatus,
                    protectionStopOutputMessage: state.ProtectionStopOutputMessage,
                    autoRunLastMessage: state.AutoRunLastMessage))
        };

        if (state.Status == RuntimeStatus.Faulted)
        {
            messages.Add(new(
                "faulted",
                BuildFaultPayload(
                    state.ProjectId,
                    state.SessionId,
                    state.ErrorMessage,
                    DateTimeOffset.UtcNow,
                    state.StopReasonCode,
                    state.StopReasonMessage,
                    state.RecoveryAction,
                    state.ConsecutiveNgCount,
                    state.MissingMaterialElapsedSeconds,
                    state.ProtectionStopOutputStatus,
                    state.ProtectionStopOutputMessage)));
        }

        return messages;
    }

    public static IReadOnlyList<InspectionRealtimeMessage> Map(IInspectionEvent evt)
    {
        return evt switch
        {
            InspectionStateChangedEvent stateChanged => MapStateChanged(stateChanged),
            InspectionResultEvent result => new[]
            {
                new InspectionRealtimeMessage(
                    "resultProduced",
                    new
                    {
                        projectId = result.ProjectId,
                        sessionId = result.SessionId,
                        resultId = result.ResultId,
                        imageId = result.ImageId,
                        imageReference = InspectionResultImageReferenceBuilder.Build(
                            result.ProjectId,
                            result.ResultId,
                            result.ImageId),
                        status = result.Status,
                        executionOutcome = result.ExecutionOutcome,
                        decisionOutcome = result.DecisionOutcome,
                        decisionSource = result.DecisionSource,
                        reasonCode = result.ReasonCode,
                        hasJudgmentSignal = result.HasJudgmentSignal,
                        defectCount = result.DefectCount,
                        processingTimeMs = result.ProcessingTimeMs,
                        errorMessage = result.ErrorMessage,
                        outputImageBase64 = result.ImageId.HasValue ? null : result.OutputImageBase64,
                        outputData = result.OutputData,
                        analysisData = result.AnalysisData,
                        timestamp = result.Timestamp
                    })
            },
            InspectionProgressEvent progress => new[]
            {
                new InspectionRealtimeMessage(
                    "progressChanged",
                    new
                    {
                        projectId = progress.ProjectId,
                        sessionId = progress.SessionId,
                        processedCount = progress.ProcessedCount,
                        totalCount = progress.TotalCount,
                        progressPercentage = progress.ProgressPercentage,
                        currentOperator = progress.CurrentOperator,
                        timestamp = progress.Timestamp
                    })
            },
            HeartbeatEvent heartbeat => new[]
            {
                new InspectionRealtimeMessage(
                    "heartbeat",
                    new
                    {
                        projectId = heartbeat.ProjectId,
                        timestamp = heartbeat.Timestamp
                    })
            },
            _ => new[]
            {
                new InspectionRealtimeMessage(evt.GetType().Name, evt)
            }
        };
    }

    private static IReadOnlyList<InspectionRealtimeMessage> MapStateChanged(InspectionStateChangedEvent evt)
    {
        var messages = new List<InspectionRealtimeMessage>
        {
            new(
                "stateChanged",
                BuildStatePayload(
                    evt.ProjectId,
                    evt.SessionId,
                    evt.OldState,
                    evt.NewState,
                    evt.ErrorMessage,
                    evt.Timestamp,
                    isSnapshot: false,
                    startedAt: null,
                    stoppedAt: null,
                    stopReasonCode: evt.StopReasonCode,
                    stopReasonMessage: evt.StopReasonMessage,
                    recoveryAction: evt.RecoveryAction,
                    consecutiveNgCount: evt.ConsecutiveNgCount,
                    missingMaterialElapsedSeconds: evt.MissingMaterialElapsedSeconds,
                    protectionStopOutputStatus: evt.ProtectionStopOutputStatus,
                    protectionStopOutputMessage: evt.ProtectionStopOutputMessage,
                    autoRunLastMessage: null))
        };

        if (string.Equals(evt.NewState, "Faulted", StringComparison.OrdinalIgnoreCase))
        {
            messages.Add(new(
                "faulted",
                BuildFaultPayload(
                    evt.ProjectId,
                    evt.SessionId,
                    evt.ErrorMessage,
                    evt.Timestamp,
                    evt.StopReasonCode,
                    evt.StopReasonMessage,
                    evt.RecoveryAction,
                    evt.ConsecutiveNgCount,
                    evt.MissingMaterialElapsedSeconds,
                    evt.ProtectionStopOutputStatus,
                    evt.ProtectionStopOutputMessage)));
        }

        return messages;
    }

    private static object BuildStatePayload(
        Guid projectId,
        Guid sessionId,
        string? oldState,
        string newState,
        string? errorMessage,
        DateTimeOffset timestamp,
        bool isSnapshot,
        DateTime? startedAt,
        DateTime? stoppedAt,
        string? stopReasonCode,
        string? stopReasonMessage,
        string? recoveryAction,
        int consecutiveNgCount,
        double? missingMaterialElapsedSeconds,
        string? protectionStopOutputStatus,
        string? protectionStopOutputMessage,
        string? autoRunLastMessage)
    {
        return new
        {
            projectId,
            sessionId,
            oldState,
            newState,
            errorMessage,
            stopReasonCode,
            stopReasonMessage,
            recoveryAction,
            consecutiveNgCount,
            missingMaterialElapsedSeconds,
            protectionStopOutputStatus,
            protectionStopOutputMessage,
            autoRunLastMessage,
            timestamp,
            isSnapshot,
            startedAt,
            stoppedAt
        };
    }

    private static object BuildFaultPayload(
        Guid projectId,
        Guid sessionId,
        string? errorMessage,
        DateTimeOffset timestamp,
        string? stopReasonCode,
        string? stopReasonMessage,
        string? recoveryAction,
        int consecutiveNgCount,
        double? missingMaterialElapsedSeconds,
        string? protectionStopOutputStatus,
        string? protectionStopOutputMessage)
    {
        return new
        {
            projectId,
            sessionId,
            errorMessage,
            stopReasonCode,
            stopReasonMessage,
            recoveryAction,
            consecutiveNgCount,
            missingMaterialElapsedSeconds,
            protectionStopOutputStatus,
            protectionStopOutputMessage,
            timestamp
        };
    }
}
