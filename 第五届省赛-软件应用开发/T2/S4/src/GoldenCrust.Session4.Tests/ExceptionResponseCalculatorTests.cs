using System;
using System.Collections.Generic;
using GoldenCrust.Session4.Contracts;
using GoldenCrust.Session4.Services;
using Xunit;

namespace GoldenCrust.Session4.Tests;

public sealed class ExceptionResponseCalculatorTests
{
    private readonly ExceptionResponseCalculator _sut = new();

    private static readonly DateTime WinStart = new(2026, 12, 21, 0, 0, 0);
    private static readonly DateTime WinEnd = new(2026, 12, 22, 0, 0, 0);

    private static ExceptionResponseInput MakeInput(params ExceptionRecord[] records) => new()
    {
        WindowStart = WinStart,
        WindowEnd = WinEnd,
        TargetAcknowledgeMinutes = 30m,
        TargetCloseMinutes = 120m,
        Exceptions = new List<ExceptionRecord>(records)
    };

    [Fact]
    public void WindowFiltering_IsHalfOpen_AndEmptyCollectionReturnsZeros()
    {
        var emptyResult = _sut.Calculate(MakeInput());
        Assert.Equal(ResultCode.Ok, emptyResult.Code);
        Assert.Equal(0, emptyResult.ExceptionCount);
        Assert.Equal(0m, emptyResult.AverageAckMinutes);
        Assert.Equal(0m, emptyResult.P90AckMinutes);
        Assert.Equal(0m, emptyResult.ComplianceRate);

        var result = _sut.Calculate(MakeInput(
            new ExceptionRecord
            {
                ExceptionNo = "EX-BEFORE", Severity = "HIGH",
                CreatedAt = WinStart.AddSeconds(-1)
            },
            new ExceptionRecord
            {
                ExceptionNo = "EX-AT-START", Severity = "MEDIUM",
                CreatedAt = WinStart,
                AcknowledgedAt = WinStart.AddMinutes(10),
                ClosedAt = WinEnd.AddHours(1) // closed after window end still counted
            },
            new ExceptionRecord
            {
                ExceptionNo = "EX-AT-END", Severity = "CRITICAL",
                CreatedAt = WinEnd
            }));

        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal(1, result.ExceptionCount);
        Assert.Equal(1, result.AcknowledgedCount);
        Assert.Equal(1, result.ClosedCount);
        Assert.Equal(0, result.OpenCount);
        Assert.Equal(1, result.WithinTargetAckCount);
        Assert.Equal(0, result.ClosedWithinTargetCount);
        Assert.Equal(0, result.EscalatedCount);
        Assert.Equal(10m, result.AverageAckMinutes);
        Assert.Equal(10m, result.P90AckMinutes);
        Assert.Equal(1m, result.ComplianceRate);
    }

    [Fact]
    public void EscalationAndComplianceRate_FollowSeverityTargetsAndSixDecimalRounding()
    {
        var result = _sut.Calculate(MakeInput(
            // CRITICAL ack exactly at 30m target -> within target, NOT escalated
            new ExceptionRecord
            {
                ExceptionNo = "EX-1", Severity = "CRITICAL",
                CreatedAt = new DateTime(2026, 12, 21, 8, 0, 0),
                AcknowledgedAt = new DateTime(2026, 12, 21, 8, 30, 0)
            },
            // HIGH ack after target (31m) -> escalated
            new ExceptionRecord
            {
                ExceptionNo = "EX-2", Severity = "HIGH",
                CreatedAt = new DateTime(2026, 12, 21, 9, 0, 0),
                AcknowledgedAt = new DateTime(2026, 12, 21, 9, 31, 0)
            },
            // MEDIUM unacknowledged -> NOT escalated, counts in denominator
            new ExceptionRecord
            {
                ExceptionNo = "EX-3", Severity = "MEDIUM",
                CreatedAt = new DateTime(2026, 12, 21, 10, 0, 0)
            }));

        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal(3, result.ExceptionCount);
        Assert.Equal(2, result.AcknowledgedCount);
        Assert.Equal(1, result.WithinTargetAckCount);
        Assert.Equal(1, result.EscalatedCount);
        Assert.Equal(30.5m, result.AverageAckMinutes);
        Assert.Equal(31m, result.P90AckMinutes);
        Assert.Equal(0.333333m, result.ComplianceRate);
    }

    [Fact]
    public void SelfClosedWithIndependentApproval_IsAllowed_AndOrderIndependent()
    {
        var r1 = new ExceptionRecord
        {
            ExceptionNo = "EX-A", Severity = "LOW",
            CreatedAt = new DateTime(2026, 12, 21, 8, 0, 0),
            AcknowledgedAt = new DateTime(2026, 12, 21, 8, 5, 0),
            ClosedAt = new DateTime(2026, 12, 21, 9, 0, 0),
            ReportedBy = "E0042",
            ClosedBy = "E0042",
            CloseApprovedBy = "E0009"
        };
        var r2 = new ExceptionRecord
        {
            ExceptionNo = "EX-B", Severity = "HIGH",
            CreatedAt = new DateTime(2026, 12, 21, 8, 0, 0),
            AcknowledgedAt = new DateTime(2026, 12, 21, 8, 25, 0),
            ClosedAt = new DateTime(2026, 12, 21, 10, 0, 0),
            ReportedBy = "E0042",
            ClosedBy = "E0009"
        };

        var forward = _sut.Calculate(MakeInput(r1, r2));
        var reversed = _sut.Calculate(MakeInput(r2, r1));

        Assert.Equal(ResultCode.Ok, forward.Code);
        Assert.Equal(2, forward.ClosedWithinTargetCount);
        Assert.Equal(15m, forward.AverageAckMinutes);
        Assert.Equal(25m, forward.P90AckMinutes);
        Assert.Equal(forward.AverageAckMinutes, reversed.AverageAckMinutes);
        Assert.Equal(forward.P90AckMinutes, reversed.P90AckMinutes);
        Assert.Equal(forward.ComplianceRate, reversed.ComplianceRate);
    }

    [Fact]
    public void SelfClosedWithSelfApproval_ReturnsInvalidInput()
    {
        var result = _sut.Calculate(MakeInput(new ExceptionRecord
        {
            ExceptionNo = "EX-SELF", Severity = "LOW",
            CreatedAt = new DateTime(2026, 12, 21, 8, 0, 0),
            ClosedAt = new DateTime(2026, 12, 21, 9, 0, 0),
            ReportedBy = " E0042 ",
            ClosedBy = "E0042",
            CloseApprovedBy = "E0042"
        }));

        Assert.Equal(ResultCode.InvalidInput, result.Code);
    }

    [Fact]
    public void InvalidRecordsAndTargets_ReturnInvalidInput_AndInvertedWindowReturnsInvalidWindow()
    {
        var nullList = MakeInput();
        nullList.Exceptions = null;
        Assert.Equal(ResultCode.InvalidInput, _sut.Calculate(nullList).Code);

        var invertedWindow = MakeInput();
        invertedWindow.WindowEnd = WinStart.AddMinutes(-1);
        Assert.Equal(ResultCode.InvalidWindow, _sut.Calculate(invertedWindow).Code);

        var negAck = MakeInput();
        negAck.TargetAcknowledgeMinutes = -1m;
        Assert.Equal(ResultCode.InvalidInput, _sut.Calculate(negAck).Code);

        var negClose = MakeInput();
        negClose.TargetCloseMinutes = -0.1m;
        Assert.Equal(ResultCode.InvalidInput, _sut.Calculate(negClose).Code);

        Assert.Equal(ResultCode.InvalidInput, _sut.Calculate(MakeInput((ExceptionRecord)null!)).Code);

        Assert.Equal(ResultCode.InvalidInput, _sut.Calculate(MakeInput(
            new ExceptionRecord { ExceptionNo = "", Severity = "LOW", CreatedAt = WinStart })).Code);

        Assert.Equal(ResultCode.InvalidInput, _sut.Calculate(MakeInput(
            new ExceptionRecord { ExceptionNo = "EX-DUP", Severity = "LOW", CreatedAt = WinStart },
            new ExceptionRecord { ExceptionNo = "EX-DUP", Severity = "LOW", CreatedAt = WinStart.AddHours(1) })).Code);

        Assert.Equal(ResultCode.InvalidInput, _sut.Calculate(MakeInput(
            new ExceptionRecord { ExceptionNo = "EX-SEV", Severity = "high", CreatedAt = WinStart })).Code);

        Assert.Equal(ResultCode.InvalidInput, _sut.Calculate(MakeInput(
            new ExceptionRecord
            {
                ExceptionNo = "EX-ACK-BEFORE", Severity = "LOW",
                CreatedAt = new DateTime(2026, 12, 21, 8, 0, 0),
                AcknowledgedAt = new DateTime(2026, 12, 21, 7, 59, 0)
            })).Code);

        Assert.Equal(ResultCode.InvalidInput, _sut.Calculate(MakeInput(
            new ExceptionRecord
            {
                ExceptionNo = "EX-CLOSE-BEFORE-ACK", Severity = "LOW",
                CreatedAt = new DateTime(2026, 12, 21, 8, 0, 0),
                AcknowledgedAt = new DateTime(2026, 12, 21, 8, 30, 0),
                ClosedAt = new DateTime(2026, 12, 21, 8, 20, 0)
            })).Code);
    }

    [Fact]
    public void P90AndAverage_WithThreeNonIntegerDurations_UseNearestRankAndFourDecimalRounding()
    {
        // Durations: 10s (0.1667m), 20s (0.3333m), 100s (1.6667m) -> avg = 2.1667 / 3 = 0.722233... -> 0.7222m
        // P90 rank = ceil(0.9 * 3) = 3 -> 1.6667m
        var result = _sut.Calculate(MakeInput(
            new ExceptionRecord
            {
                ExceptionNo = "EX-1", Severity = "LOW",
                CreatedAt = new DateTime(2026, 12, 21, 8, 0, 0),
                AcknowledgedAt = new DateTime(2026, 12, 21, 8, 1, 40)
            },
            new ExceptionRecord
            {
                ExceptionNo = "EX-2", Severity = "LOW",
                CreatedAt = new DateTime(2026, 12, 21, 8, 0, 0),
                AcknowledgedAt = new DateTime(2026, 12, 21, 8, 0, 10)
            },
            new ExceptionRecord
            {
                ExceptionNo = "EX-3", Severity = "LOW",
                CreatedAt = new DateTime(2026, 12, 21, 8, 0, 0),
                AcknowledgedAt = new DateTime(2026, 12, 21, 8, 0, 20)
            }));

        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal(0.7222m, result.AverageAckMinutes);
        Assert.Equal(1.6667m, result.P90AckMinutes);
        Assert.Equal(1m, result.ComplianceRate);
    }
}
