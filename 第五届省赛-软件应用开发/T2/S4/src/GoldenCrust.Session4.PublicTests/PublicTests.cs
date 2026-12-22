using System;
using System.Collections.Generic;
using GoldenCrust.Session4.Contracts;
using GoldenCrust.Session4.Services;
using Xunit;

namespace GoldenCrust.Session4.PublicTests;

public sealed class BatchHoldStateMachineTests
{
    private static BatchHoldContext Ctx(string status, string action, string role,
        string reason = "", string approvedBy = "", string placedBy = "",
        string approvalReference = "", string closingNote = "")
        => new()
        {
            CurrentStatus = status,
            Action = action,
            RoleCode = role,
            Reason = reason,
            ApprovedBy = approvedBy,
            PlacedBy = placedBy,
            ApprovalReference = approvalReference,
            ClosingNote = closingNote
        };

    [Fact]
    public void PlaceHold_FromNormalByChecker_IsAllowed()
    {
        var result = new BatchHoldStateMachine().TryTransition(
            Ctx("NORMAL", "PLACE_HOLD", "QC_CHECKER", reason: "Mould spots on top leaves"));
        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal("NORMAL", result.FromStatus);
        Assert.Equal("HELD", result.ToStatus);
    }

    [Fact]
    public void ShortReason_FailsTheGuard()
    {
        var result = new BatchHoldStateMachine().TryTransition(
            Ctx("NORMAL", "PLACE_HOLD", "STORE_MANAGER", reason: "Too short"));
        Assert.Equal(ResultCode.GuardFailed, result.Code);
        Assert.Equal("NORMAL", result.FromStatus);
        Assert.Equal("", result.ToStatus);
    }

    [Fact]
    public void DiscardFromDiscarded_IsStateInvalid()
    {
        var result = new BatchHoldStateMachine().TryTransition(
            Ctx("DISCARDED", "DISCARD", "STORE_MANAGER", closingNote: "Waste bin 3"));
        Assert.Equal(ResultCode.StateInvalid, result.Code);
    }

    [Fact]
    public void ReleaseWithIndependentApproval_IsAllowed()
    {
        var result = new BatchHoldStateMachine().TryTransition(
            Ctx("HELD", "RELEASE", "STORE_MANAGER", approvedBy: "E0009",
                placedBy: "E0042", approvalReference: "QA-2026-0042"));
        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal("HELD", result.FromStatus);
        Assert.Equal("RELEASED", result.ToStatus);
    }

    [Fact]
    public void ReleaseWithoutApprovalReference_FailsTheGuard()
    {
        var result = new BatchHoldStateMachine().TryTransition(
            Ctx("HELD", "RELEASE", "STORE_MANAGER", approvedBy: "E0009", placedBy: "E0042"));
        Assert.Equal(ResultCode.GuardFailed, result.Code);
        Assert.Equal("", result.ToStatus);
    }

    [Fact]
    public void AdminIsAllowedButDoesNotBypassGuards()
    {
        var result = new BatchHoldStateMachine().TryTransition(
            Ctx("NORMAL", "PLACE_HOLD", "ADMIN", reason: "Short"));
        Assert.Equal(ResultCode.GuardFailed, result.Code);
    }

    [Fact]
    public void NullContext_IsInvalidInput()
    {
        var result = new BatchHoldStateMachine().TryTransition(null);
        Assert.Equal(ResultCode.InvalidInput, result.Code);
    }
}

public sealed class ShelfLifeStandardResolverTests
{
    private static readonly DateTime D = new(2026, 12, 21);

    private static List<ShelfLifeStandardRecord> Standards() => new()
    {
        new ShelfLifeStandardRecord
        {
            ProductCode = "P-CROISSANT", CategoryCode = "BREAD", StorageZone = "AMBIENT",
            EffectiveFrom = new DateTime(2026, 1, 1), EffectiveTo = new DateTime(2026, 7, 1),
            VersionNumber = 1, IsActive = true, SellableHours = 12, MarkdownAfterHours = 6,
            DisplayText = "12 h / markdown from 6 h"
        },
        new ShelfLifeStandardRecord
        {
            ProductCode = "P-CROISSANT", CategoryCode = "BREAD", StorageZone = "AMBIENT",
            EffectiveFrom = new DateTime(2026, 7, 1), EffectiveTo = null,
            VersionNumber = 2, IsActive = true, SellableHours = 10, MarkdownAfterHours = 5,
            DisplayText = "10 h / markdown from 5 h"
        },
        new ShelfLifeStandardRecord
        {
            ProductCode = "", CategoryCode = "BREAD", StorageZone = "AMBIENT",
            EffectiveFrom = new DateTime(2026, 7, 1), EffectiveTo = null,
            VersionNumber = 3, IsActive = true, SellableHours = 8, MarkdownAfterHours = 4,
            DisplayText = "Category default"
        }
    };

    [Fact]
    public void ExactProductStandardWinsOverCategoryDefault()
    {
        var input = new ShelfLifeResolveInput
        {
            ProductCode = "P-CROISSANT", CategoryCode = "BREAD",
            StorageZone = "AMBIENT", EffectiveDate = D
        };
        var result = new ShelfLifeStandardResolver().Resolve(input, Standards());
        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal(2, result.VersionNumber);
        Assert.Equal(10m, result.SellableHours);
        Assert.Equal(5m, result.MarkdownAfterHours);
    }

    [Fact]
    public void NoApplicableStandard_ReturnsStandardNotFound()
    {
        var input = new ShelfLifeResolveInput
        {
            ProductCode = "P-BAGUETTE", CategoryCode = "BREAD",
            StorageZone = "CHILLED", EffectiveDate = D
        };
        var result = new ShelfLifeStandardResolver().Resolve(input, Standards());
        Assert.Equal(ResultCode.StandardNotFound, result.Code);
        Assert.Equal(0m, result.SellableHours);
        Assert.Equal(0, result.VersionNumber);
    }

    [Fact]
    public void SelfApprovedRecordIsNotApplicable()
    {
        var standards = new List<ShelfLifeStandardRecord>
        {
            new ShelfLifeStandardRecord
            {
                ProductCode = "P-CROISSANT", CategoryCode = "BREAD", StorageZone = "AMBIENT",
                EffectiveFrom = new DateTime(2026, 1, 1), VersionNumber = 9, IsActive = true,
                CreatedBy = "E0009", ApprovedBy = "E0009",
                SellableHours = 24, MarkdownAfterHours = 12, DisplayText = "Self approved"
            },
            new ShelfLifeStandardRecord
            {
                ProductCode = "", CategoryCode = "BREAD", StorageZone = "AMBIENT",
                EffectiveFrom = new DateTime(2026, 7, 1), VersionNumber = 3, IsActive = true,
                SellableHours = 8, MarkdownAfterHours = 4, DisplayText = "Category default"
            }
        };
        var input = new ShelfLifeResolveInput
        {
            ProductCode = "P-CROISSANT", CategoryCode = "BREAD",
            StorageZone = "AMBIENT", EffectiveDate = D
        };
        var result = new ShelfLifeStandardResolver().Resolve(input, standards);
        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal(3, result.VersionNumber);
        Assert.Equal(8m, result.SellableHours);
        Assert.Equal(4m, result.MarkdownAfterHours);
    }

    [Fact]
    public void AmbiguousVersionAndEffectiveFrom_IsInvalidInput()
    {
        var standards = new List<ShelfLifeStandardRecord>
        {
            new ShelfLifeStandardRecord
            {
                ProductCode = "P-CROISSANT", CategoryCode = "BREAD", StorageZone = "AMBIENT",
                EffectiveFrom = new DateTime(2026, 1, 1), VersionNumber = 4, IsActive = true,
                SellableHours = 10, MarkdownAfterHours = 5
            },
            new ShelfLifeStandardRecord
            {
                ProductCode = "P-CROISSANT", CategoryCode = "BREAD", StorageZone = "AMBIENT",
                EffectiveFrom = new DateTime(2026, 1, 1), VersionNumber = 4, IsActive = true,
                SellableHours = 12, MarkdownAfterHours = 6
            }
        };
        var input = new ShelfLifeResolveInput
        {
            ProductCode = "P-CROISSANT", CategoryCode = "BREAD",
            StorageZone = "AMBIENT", EffectiveDate = D
        };
        var result = new ShelfLifeStandardResolver().Resolve(input, standards);
        Assert.Equal(ResultCode.InvalidInput, result.Code);
    }
}

public sealed class FreshnessMarkdownEvaluatorTests
{
    [Fact]
    public void LateShelfLife_AppliesFortyPercentMarkdown()
    {
        var input = new FreshnessMarkdownInput
        {
            BakedAt = new DateTime(2026, 12, 20, 6, 0, 0),
            ReferenceAt = new DateTime(2026, 12, 20, 15, 30, 0),
            SellableHours = 10m,
            MarkdownAfterHours = 5m
        };
        var result = new FreshnessMarkdownEvaluator().Evaluate(input);
        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal("MARKDOWN", result.Verdict);
        Assert.Equal(40, result.MarkdownPercent);
        Assert.Equal(9.5m, result.ElapsedHours);
        Assert.Equal(0.5m, result.RemainingHours);
    }

    [Fact]
    public void AtSellableHours_IsDiscarded()
    {
        var input = new FreshnessMarkdownInput
        {
            BakedAt = new DateTime(2026, 12, 20, 6, 0, 0),
            ReferenceAt = new DateTime(2026, 12, 20, 16, 0, 0),
            SellableHours = 10m,
            MarkdownAfterHours = 5m
        };
        var result = new FreshnessMarkdownEvaluator().Evaluate(input);
        Assert.Equal(ResultCode.ShelfLifeExpired, result.Code);
        Assert.Equal("DISCARD", result.Verdict);
        Assert.Equal(100, result.MarkdownPercent);
        Assert.Equal(0m, result.RemainingHours);
    }

    [Fact]
    public void EarlyMarkdown_AppliesTwentyPercent()
    {
        var input = new FreshnessMarkdownInput
        {
            BakedAt = new DateTime(2026, 12, 20, 6, 0, 0),
            ReferenceAt = new DateTime(2026, 12, 20, 12, 0, 0),
            SellableHours = 10m,
            MarkdownAfterHours = 5m
        };
        var result = new FreshnessMarkdownEvaluator().Evaluate(input);
        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal("MARKDOWN", result.Verdict);
        Assert.Equal(20, result.MarkdownPercent);
        Assert.Equal(6m, result.ElapsedHours);
        Assert.Equal(4m, result.RemainingHours);
    }

    [Fact]
    public void NullInput_IsInvalidInput()
    {
        var result = new FreshnessMarkdownEvaluator().Evaluate(null);
        Assert.Equal(ResultCode.InvalidInput, result.Code);
    }
}

public sealed class ExceptionResponseCalculatorTests
{
    private static ExceptionResponseInput Input() => new()
    {
        WindowStart = new DateTime(2026, 12, 21, 0, 0, 0),
        WindowEnd = new DateTime(2026, 12, 22, 0, 0, 0),
        TargetAcknowledgeMinutes = 30m,
        TargetCloseMinutes = 240m,
        Exceptions = new List<ExceptionRecord>
        {
            new ExceptionRecord
            {
                ExceptionNo = "EX-20261221-0001", Severity = "CRITICAL",
                CreatedAt = new DateTime(2026, 12, 21, 8, 0, 0),
                AcknowledgedAt = new DateTime(2026, 12, 21, 8, 20, 0),
                ClosedAt = new DateTime(2026, 12, 21, 10, 0, 0)
            },
            new ExceptionRecord
            {
                ExceptionNo = "EX-20261221-0002", Severity = "HIGH",
                CreatedAt = new DateTime(2026, 12, 21, 9, 0, 0)
            }
        }
    };

    [Fact]
    public void MixedResponses_AreMeasuredAgainstTargets()
    {
        var result = new ExceptionResponseCalculator().Calculate(Input());
        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal(2, result.ExceptionCount);
        Assert.Equal(1, result.AcknowledgedCount);
        Assert.Equal(1, result.ClosedCount);
        Assert.Equal(1, result.OpenCount);
        Assert.Equal(1, result.WithinTargetAckCount);
        Assert.Equal(1, result.ClosedWithinTargetCount);
        Assert.Equal(1, result.EscalatedCount);
        Assert.Equal(20m, result.AverageAckMinutes);
        Assert.Equal(20m, result.P90AckMinutes);
        Assert.Equal(0.5m, result.ComplianceRate);
    }

    [Fact]
    public void InvertedWindow_IsInvalidWindow()
    {
        var input = Input();
        input.WindowEnd = input.WindowStart;
        var result = new ExceptionResponseCalculator().Calculate(input);
        Assert.Equal(ResultCode.InvalidWindow, result.Code);
    }

    [Fact]
    public void P90UsesNearestRank()
    {
        var exceptions = new List<ExceptionRecord>();
        for (var i = 1; i <= 10; i++)
        {
            exceptions.Add(new ExceptionRecord
            {
                ExceptionNo = $"EX-20261221-{i:0000}",
                Severity = "LOW",
                CreatedAt = new DateTime(2026, 12, 21, 8, 0, 0),
                AcknowledgedAt = new DateTime(2026, 12, 21, 8, i, 0)
            });
        }

        var input = new ExceptionResponseInput
        {
            WindowStart = new DateTime(2026, 12, 21, 0, 0, 0),
            WindowEnd = new DateTime(2026, 12, 22, 0, 0, 0),
            TargetAcknowledgeMinutes = 30m,
            TargetCloseMinutes = 240m,
            Exceptions = exceptions
        };
        var result = new ExceptionResponseCalculator().Calculate(input);
        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal(10, result.ExceptionCount);
        Assert.Equal(9m, result.P90AckMinutes);
        Assert.Equal(5.5m, result.AverageAckMinutes);
        Assert.Equal(10, result.WithinTargetAckCount);
        Assert.Equal(1m, result.ComplianceRate);
    }

    [Fact]
    public void SelfClosedWithoutIndependentApproval_IsInvalidInput()
    {
        var input = Input();
        input.Exceptions = new List<ExceptionRecord>
        {
            new ExceptionRecord
            {
                ExceptionNo = "EX-20261221-0003",
                Severity = "HIGH",
                CreatedAt = new DateTime(2026, 12, 21, 8, 0, 0),
                ClosedAt = new DateTime(2026, 12, 21, 9, 0, 0),
                ReportedBy = "E0042",
                ClosedBy = "E0042"
            }
        };
        var result = new ExceptionResponseCalculator().Calculate(input);
        Assert.Equal(ResultCode.InvalidInput, result.Code);
    }

    [Fact]
    public void NullInput_IsInvalidInput()
    {
        var result = new ExceptionResponseCalculator().Calculate(null);
        Assert.Equal(ResultCode.InvalidInput, result.Code);
    }
}
