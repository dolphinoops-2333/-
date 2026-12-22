using System;
using System.Collections.Generic;
using GoldenCrust.Session4.Contracts;

namespace GoldenCrust.Session4.Services;

public sealed class ExceptionResponseCalculator : IExceptionResponseCalculator
{
    private const string SeverityLow = "LOW";
    private const string SeverityMedium = "MEDIUM";
    private const string SeverityHigh = "HIGH";
    private const string SeverityCritical = "CRITICAL";

    public ExceptionResponseResult Calculate(ExceptionResponseInput? input)
    {
        if (input is null || input.Exceptions is null)
        {
            return Empty(ResultCode.InvalidInput);
        }

        if (input.WindowEnd <= input.WindowStart)
        {
            return Empty(ResultCode.InvalidWindow);
        }

        if (input.TargetAcknowledgeMinutes < 0m || input.TargetCloseMinutes < 0m)
        {
            return Empty(ResultCode.InvalidInput);
        }

        var seenExceptionNos = new HashSet<string>(StringComparer.Ordinal);
        var inWindow = new List<ExceptionRecord>();

        for (var i = 0; i < input.Exceptions.Count; i++)
        {
            var rec = input.Exceptions[i];
            if (rec is null)
            {
                return Empty(ResultCode.InvalidInput);
            }

            if (string.IsNullOrWhiteSpace(rec.ExceptionNo))
            {
                return Empty(ResultCode.InvalidInput);
            }

            if (!seenExceptionNos.Add(rec.ExceptionNo))
            {
                return Empty(ResultCode.InvalidInput);
            }

            if (!IsValidSeverity(rec.Severity))
            {
                return Empty(ResultCode.InvalidInput);
            }

            if (rec.AcknowledgedAt.HasValue && rec.AcknowledgedAt.Value < rec.CreatedAt)
            {
                return Empty(ResultCode.InvalidInput);
            }

            if (rec.ClosedAt.HasValue && rec.ClosedAt.Value < rec.CreatedAt)
            {
                return Empty(ResultCode.InvalidInput);
            }

            if (rec.ClosedAt.HasValue && rec.AcknowledgedAt.HasValue
                && rec.ClosedAt.Value < rec.AcknowledgedAt.Value)
            {
                return Empty(ResultCode.InvalidInput);
            }

            if (rec.ClosedAt.HasValue && IsUnauthorizedSelfClose(rec))
            {
                return Empty(ResultCode.InvalidInput);
            }

            if (rec.CreatedAt >= input.WindowStart && rec.CreatedAt < input.WindowEnd)
            {
                inWindow.Add(rec);
            }
        }

        var exceptionCount = inWindow.Count;
        var acknowledgedCount = 0;
        var closedCount = 0;
        var withinTargetAckCount = 0;
        var closedWithinTargetCount = 0;
        var escalatedCount = 0;

        var ackMinutesList = new List<decimal>();
        var ackMinutesSum = 0m;

        for (var i = 0; i < inWindow.Count; i++)
        {
            var rec = inWindow[i];
            var isHighOrCritical = string.Equals(rec.Severity, SeverityHigh, StringComparison.Ordinal)
                || string.Equals(rec.Severity, SeverityCritical, StringComparison.Ordinal);

            if (rec.AcknowledgedAt.HasValue)
            {
                acknowledgedCount++;
                var ackMinutes = RoundMinutes(rec.AcknowledgedAt.Value - rec.CreatedAt);
                ackMinutesList.Add(ackMinutes);
                ackMinutesSum += ackMinutes;

                if (ackMinutes <= input.TargetAcknowledgeMinutes)
                {
                    withinTargetAckCount++;
                }
                else if (isHighOrCritical)
                {
                    escalatedCount++;
                }
            }
            else if (isHighOrCritical)
            {
                escalatedCount++;
            }

            if (rec.ClosedAt.HasValue)
            {
                closedCount++;
                var closeMinutes = RoundMinutes(rec.ClosedAt.Value - rec.CreatedAt);
                if (closeMinutes <= input.TargetCloseMinutes)
                {
                    closedWithinTargetCount++;
                }
            }
        }

        var openCount = exceptionCount - closedCount;
        var averageAckMinutes = 0m;
        var p90AckMinutes = 0m;

        if (ackMinutesList.Count > 0)
        {
            averageAckMinutes = Math.Round(
                ackMinutesSum / ackMinutesList.Count,
                4,
                MidpointRounding.AwayFromZero);

            ackMinutesList.Sort();
            var rank = (int)Math.Ceiling(0.9m * ackMinutesList.Count);
            if (rank < 1)
            {
                rank = 1;
            }
            else if (rank > ackMinutesList.Count)
            {
                rank = ackMinutesList.Count;
            }
            p90AckMinutes = ackMinutesList[rank - 1];
        }

        var complianceRate = exceptionCount == 0
            ? 0m
            : Math.Round((decimal)withinTargetAckCount / exceptionCount, 6, MidpointRounding.AwayFromZero);

        return new ExceptionResponseResult
        {
            Code = ResultCode.Ok,
            ExceptionCount = exceptionCount,
            AcknowledgedCount = acknowledgedCount,
            ClosedCount = closedCount,
            OpenCount = openCount,
            WithinTargetAckCount = withinTargetAckCount,
            ClosedWithinTargetCount = closedWithinTargetCount,
            EscalatedCount = escalatedCount,
            AverageAckMinutes = averageAckMinutes,
            P90AckMinutes = p90AckMinutes,
            ComplianceRate = complianceRate
        };
    }

    private static bool IsValidSeverity(string? severity)
        => string.Equals(severity, SeverityLow, StringComparison.Ordinal)
        || string.Equals(severity, SeverityMedium, StringComparison.Ordinal)
        || string.Equals(severity, SeverityHigh, StringComparison.Ordinal)
        || string.Equals(severity, SeverityCritical, StringComparison.Ordinal);

    private static bool IsUnauthorizedSelfClose(ExceptionRecord rec)
    {
        var reportedBy = (rec.ReportedBy ?? "").Trim();
        var closedBy = (rec.ClosedBy ?? "").Trim();
        if (reportedBy.Length == 0 || closedBy.Length == 0)
        {
            return false;
        }

        if (!string.Equals(reportedBy, closedBy, StringComparison.Ordinal))
        {
            return false;
        }

        var approvedBy = (rec.CloseApprovedBy ?? "").Trim();
        return approvedBy.Length == 0
            || string.Equals(approvedBy, reportedBy, StringComparison.Ordinal);
    }

    private static decimal RoundMinutes(TimeSpan duration)
    {
        var rawMinutes = (decimal)duration.Ticks / TimeSpan.TicksPerMinute;
        return Math.Round(rawMinutes, 4, MidpointRounding.AwayFromZero);
    }

    private static ExceptionResponseResult Empty(ResultCode code)
        => new()
        {
            Code = code,
            ExceptionCount = 0,
            AcknowledgedCount = 0,
            ClosedCount = 0,
            OpenCount = 0,
            WithinTargetAckCount = 0,
            ClosedWithinTargetCount = 0,
            EscalatedCount = 0,
            AverageAckMinutes = 0m,
            P90AckMinutes = 0m,
            ComplianceRate = 0m
        };
}
