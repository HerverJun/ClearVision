using ClearVision.Product.Infrastructure.Data;
using ClearVision.Product.Runtime.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ClearVision.Product.Desktop.Station;

internal static class StationAlarmAndGapStoreHelpers
{
    public const string ResultGapEventType = "ResultGap";
    public const string AlarmAckAuditAction = "AcknowledgeAlarm";
    public const string GapAckAuditAction = "AcknowledgeResultGap";

    public static StationAckDto UpsertAlarm(VisionDbContext db, StationAlarmDto dto, DateTimeOffset now)
    {
        var alarmId = string.IsNullOrWhiteSpace(dto.AlarmId)
            ? $"alarm-{Guid.NewGuid():N}"[..24]
            : dto.AlarmId.Trim();
        var existing = db.StationAlarmEvents.FirstOrDefault(item =>
            item.AlarmId == alarmId && item.StationId == dto.StationId);
        var createdAt = dto.CreatedAtUtc == default ? now : dto.CreatedAtUtc;
        var updatedAt = dto.UpdatedAtUtc == default ? now : dto.UpdatedAtUtc;

        if (existing == null)
        {
            existing = new StationAlarmEventEntity
            {
                AlarmId = alarmId,
                StationId = dto.StationId,
                Severity = dto.Severity.ToString(),
                Code = dto.Code ?? string.Empty,
                Message = dto.Message ?? string.Empty,
                IsActive = dto.IsActive,
                CreatedAtUtc = createdAt,
                UpdatedAtUtc = updatedAt
            };
            db.StationAlarmEvents.Add(existing);
        }
        else
        {
            existing.Severity = dto.Severity.ToString();
            existing.Code = dto.Code ?? existing.Code;
            existing.Message = dto.Message ?? existing.Message;
            existing.IsActive = dto.IsActive;
            existing.UpdatedAtUtc = updatedAt;
        }

        db.SaveChanges();
        return new StationAckDto
        {
            StationId = dto.StationId,
            AcceptedSequenceId = 0,
            LastPersistedSequenceId = 0,
            Duplicate = false,
            Message = "Alarm recorded.",
            ServerTimeUtc = now,
            CreatedAtUtc = now
        };
    }

    public static IReadOnlyList<StationAlarmDto> GetAlarms(
        VisionDbContext db,
        string? stationId,
        bool? activeOnly,
        int take)
    {
        var query = db.StationAlarmEvents.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(stationId))
        {
            var normalized = stationId.Trim();
            query = query.Where(item => item.StationId == normalized);
        }

        if (activeOnly.HasValue)
        {
            var active = activeOnly.Value;
            query = query.Where(item => item.IsActive == active);
        }

        var entities = query
            .AsEnumerable()
            .OrderByDescending(item => item.UpdatedAtUtc)
            .ThenByDescending(item => item.Id)
            .Take(Math.Clamp(take, 1, 500))
            .ToList();

        var alarmIds = entities.Select(e => e.AlarmId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var acks = db.StationAuditRecords.AsNoTracking()
            .Where(a => a.Action == AlarmAckAuditAction && a.CommandId != null)
            .AsEnumerable()
            .Where(a => alarmIds.Contains(a.CommandId!))
            .GroupBy(a => a.CommandId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.CreatedAtUtc).First(), StringComparer.OrdinalIgnoreCase);

        return entities.Select(entity =>
        {
            acks.TryGetValue(entity.AlarmId, out var ack);
            return ToAlarmDto(entity, ack);
        }).ToList();
    }

    public static StationAlarmDto? AcknowledgeAlarm(
        VisionDbContext db,
        string stationId,
        string alarmId,
        string acknowledgedBy,
        string? note,
        DateTimeOffset now)
    {
        var normalizedStation = stationId.Trim();
        var normalizedAlarm = alarmId.Trim();
        var entity = db.StationAlarmEvents.FirstOrDefault(item =>
            item.StationId == normalizedStation && item.AlarmId == normalizedAlarm);
        if (entity == null)
        {
            return null;
        }

        entity.IsActive = false;
        entity.UpdatedAtUtc = now;
        var audit = new StationAuditRecordEntity
        {
            AuditId = $"audit_{Guid.NewGuid():N}",
            Action = AlarmAckAuditAction,
            TargetStationId = normalizedStation,
            CommandId = normalizedAlarm,
            PayloadSummary = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            Result = "Acknowledged",
            UserName = string.IsNullOrWhiteSpace(acknowledgedBy) ? "Studio" : acknowledgedBy.Trim(),
            CreatedAtUtc = now
        };
        db.StationAuditRecords.Add(audit);
        db.SaveChanges();
        return ToAlarmDto(entity, audit);
    }

    public static string BuildResultGapEventMessage(string gapId, long droppedFrom, long droppedThrough, long previousCursor, string? reason)
    {
        var normalizedReason = string.IsNullOrWhiteSpace(reason) ? "station-spool-trim" : reason.Trim();
        return $"[gap:{gapId}][range:{droppedFrom}-{droppedThrough}][reason:{normalizedReason}] " +
               $"Station reported unavailable result sequence range {droppedFrom}-{droppedThrough}; Studio cursor advanced from {previousCursor} to {droppedThrough}.";
    }

    public static IReadOnlyList<StationResultGapDto> GetResultGaps(VisionDbContext db, string? stationId, int take)
    {
        var query = db.StationConnectionEvents.AsNoTracking()
            .Where(item => item.EventType == ResultGapEventType);
        if (!string.IsNullOrWhiteSpace(stationId))
        {
            var normalized = stationId.Trim();
            query = query.Where(item => item.StationId == normalized);
        }

        var events = query
            .AsEnumerable()
            .OrderByDescending(item => item.CreatedAtUtc)
            .ThenByDescending(item => item.Id)
            .Take(Math.Clamp(take, 1, 500))
            .ToList();

        var acks = db.StationAuditRecords.AsNoTracking()
            .Where(a => a.Action == GapAckAuditAction && a.CommandId != null)
            .AsEnumerable()
            .GroupBy(a => a.CommandId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.CreatedAtUtc).First(), StringComparer.OrdinalIgnoreCase);

        return events.Select(evt => ParseGapEvent(evt, acks)).ToList();
    }

    public static StationResultGapDto? AcknowledgeResultGap(
        VisionDbContext db,
        string stationId,
        string gapId,
        string acknowledgedBy,
        string? note,
        DateTimeOffset now)
    {
        var normalizedStation = stationId.Trim();
        var normalizedGapId = gapId.Trim();
        var gaps = GetResultGaps(db, normalizedStation, 500);
        var match = gaps.FirstOrDefault(item => string.Equals(item.GapId, normalizedGapId, StringComparison.OrdinalIgnoreCase));
        if (match == null)
        {
            return null;
        }

        var user = string.IsNullOrWhiteSpace(acknowledgedBy) ? "Studio" : acknowledgedBy.Trim();
        if (!match.IsAcknowledged)
        {
            db.StationAuditRecords.Add(new StationAuditRecordEntity
            {
                AuditId = $"audit_{Guid.NewGuid():N}",
                Action = GapAckAuditAction,
                TargetStationId = normalizedStation,
                CommandId = match.GapId,
                PayloadSummary = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
                Result = "Acknowledged",
                UserName = user,
                CreatedAtUtc = now
            });
            db.SaveChanges();
            match.IsAcknowledged = true;
            match.AcknowledgedAtUtc = now;
            match.AcknowledgedBy = user;
        }

        return match;
    }

    private static StationAlarmDto ToAlarmDto(StationAlarmEventEntity entity, StationAuditRecordEntity? ack) => new()
    {
        SchemaVersion = StationSyncContractDefaults.SchemaVersion,
        StationId = entity.StationId,
        AlarmId = entity.AlarmId,
        Severity = Enum.TryParse<StationOnlineState>(entity.Severity, true, out var severity) ? severity : StationOnlineState.Warning,
        Code = entity.Code,
        Message = entity.Message,
        IsActive = entity.IsActive,
        CreatedAtUtc = entity.CreatedAtUtc,
        UpdatedAtUtc = entity.UpdatedAtUtc,
        AcknowledgedAtUtc = ack?.CreatedAtUtc,
        AcknowledgedBy = ack?.UserName
    };

    private static StationResultGapDto ParseGapEvent(
        StationConnectionEventEntity evt,
        IReadOnlyDictionary<string, StationAuditRecordEntity> acks)
    {
        var msg = evt.Message ?? string.Empty;
        var gapId = ExtractTag(msg, "[gap:", "]") ?? $"gap-{evt.Id}";
        var rangeText = ExtractTag(msg, "[range:", "]");
        var reason = ExtractTag(msg, "[reason:", "]") ?? "station-spool-trim";
        long fromSeq = 0;
        long throughSeq = 0;
        if (!string.IsNullOrWhiteSpace(rangeText))
        {
            var parts = rangeText.Split('-', 2);
            if (parts.Length == 2)
            {
                long.TryParse(parts[0], out fromSeq);
                long.TryParse(parts[1], out throughSeq);
            }
        }

        acks.TryGetValue(gapId, out var ack);
        return new StationResultGapDto
        {
            SchemaVersion = StationSyncContractDefaults.SchemaVersion,
            GapId = gapId,
            StationId = evt.StationId,
            DroppedFromSequenceId = fromSeq,
            DroppedThroughSequenceId = throughSeq,
            Reason = reason,
            CreatedAtUtc = evt.CreatedAtUtc,
            IsAcknowledged = ack != null,
            AcknowledgedAtUtc = ack?.CreatedAtUtc,
            AcknowledgedBy = ack?.UserName
        };
    }

    private static string? ExtractTag(string text, string prefix, string suffix)
    {
        var start = text.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        start += prefix.Length;
        var end = text.IndexOf(suffix, start, StringComparison.OrdinalIgnoreCase);
        return end > start ? text[start..end] : null;
    }
}
