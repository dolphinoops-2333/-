using System;
using GoldenCrust.Session4.Contracts;
using GoldenCrust.Session4.Services;
using Xunit;

namespace GoldenCrust.Session4.Tests;

public sealed class FreshnessMarkdownEvaluatorTests
{
    private readonly FreshnessMarkdownEvaluator _sut = new();

    [Fact]
    public void BeforeMarkdownThreshold_ReturnsFreshWithZeroMarkdown()
    {
        var input = new FreshnessMarkdownInput
        {
            BakedAt = new DateTime(2026, 12, 20, 6, 0, 0),
            ReferenceAt = new DateTime(2026, 12, 20, 10, 59, 0),
            SellableHours = 10m,
            MarkdownAfterHours = 5m
        };

        var result = _sut.Evaluate(input);

        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal("FRESH", result.Verdict);
        Assert.Equal(0, result.MarkdownPercent);
        Assert.Equal(4.9833m, result.ElapsedHours);
        Assert.Equal(5.0167m, result.RemainingHours);
    }

    [Fact]
    public void QuarterSellableBoundary_ExactQuarterIs40_SlightlyAboveIs20()
    {
        var atQuarter = _sut.Evaluate(new FreshnessMarkdownInput
        {
            BakedAt = new DateTime(2026, 12, 20, 6, 0, 0),
            ReferenceAt = new DateTime(2026, 12, 20, 13, 30, 0),
            SellableHours = 10m,
            MarkdownAfterHours = 5m
        });

        var aboveQuarter = _sut.Evaluate(new FreshnessMarkdownInput
        {
            BakedAt = new DateTime(2026, 12, 20, 6, 0, 0),
            ReferenceAt = new DateTime(2026, 12, 20, 13, 29, 0),
            SellableHours = 10m,
            MarkdownAfterHours = 5m
        });

        Assert.Equal(ResultCode.Ok, atQuarter.Code);
        Assert.Equal("MARKDOWN", atQuarter.Verdict);
        Assert.Equal(40, atQuarter.MarkdownPercent);
        Assert.Equal(2.5m, atQuarter.RemainingHours);

        Assert.Equal(ResultCode.Ok, aboveQuarter.Code);
        Assert.Equal("MARKDOWN", aboveQuarter.Verdict);
        Assert.Equal(20, aboveQuarter.MarkdownPercent);
        Assert.True(aboveQuarter.RemainingHours > 2.5m);
    }

    [Fact]
    public void RoundedElapsedHours_DrivesThresholdBoundary_AwayFromZero()
    {
        // 4 hours + 59 minutes + 59.82 seconds = 4.99995 hours -> rounds AwayFromZero to 5.0000h
        var bakedAt = new DateTime(2026, 12, 20, 6, 0, 0);
        var referenceAt = bakedAt.AddTicks((long)(4.99995m * TimeSpan.TicksPerHour));

        var result = _sut.Evaluate(new FreshnessMarkdownInput
        {
            BakedAt = bakedAt,
            ReferenceAt = referenceAt,
            SellableHours = 10m,
            MarkdownAfterHours = 5m
        });

        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal(5.0000m, result.ElapsedHours);
        Assert.Equal("MARKDOWN", result.Verdict);
        Assert.Equal(20, result.MarkdownPercent);
    }

    [Fact]
    public void PastSellableHours_ReturnsShelfLifeExpiredAndClampsRemainingToZero()
    {
        var result = _sut.Evaluate(new FreshnessMarkdownInput
        {
            BakedAt = new DateTime(2026, 12, 20, 6, 0, 0),
            ReferenceAt = new DateTime(2026, 12, 21, 6, 0, 0),
            SellableHours = 10m,
            MarkdownAfterHours = 5m
        });

        Assert.Equal(ResultCode.ShelfLifeExpired, result.Code);
        Assert.Equal("DISCARD", result.Verdict);
        Assert.Equal(100, result.MarkdownPercent);
        Assert.Equal(24m, result.ElapsedHours);
        Assert.Equal(0m, result.RemainingHours);
    }

    [Fact]
    public void ZeroMarkdownStart_AndEqualMarkdownAndSellable_HandledCorrectly()
    {
        var immediateMarkdown = _sut.Evaluate(new FreshnessMarkdownInput
        {
            BakedAt = new DateTime(2026, 12, 20, 6, 0, 0),
            ReferenceAt = new DateTime(2026, 12, 20, 6, 0, 0),
            SellableHours = 8m,
            MarkdownAfterHours = 0m
        });

        var noMarkdownWindow = _sut.Evaluate(new FreshnessMarkdownInput
        {
            BakedAt = new DateTime(2026, 12, 20, 6, 0, 0),
            ReferenceAt = new DateTime(2026, 12, 20, 13, 0, 0),
            SellableHours = 8m,
            MarkdownAfterHours = 8m
        });

        Assert.Equal(ResultCode.Ok, immediateMarkdown.Code);
        Assert.Equal("MARKDOWN", immediateMarkdown.Verdict);
        Assert.Equal(20, immediateMarkdown.MarkdownPercent);

        Assert.Equal(ResultCode.Ok, noMarkdownWindow.Code);
        Assert.Equal("FRESH", noMarkdownWindow.Verdict);
        Assert.Equal(0, noMarkdownWindow.MarkdownPercent);
    }

    [Fact]
    public void InvalidInputs_ReferenceBeforeBakedOrInvalidHours_ReturnInvalidInput()
    {
        var earlierRef = _sut.Evaluate(new FreshnessMarkdownInput
        {
            BakedAt = new DateTime(2026, 12, 20, 10, 0, 0),
            ReferenceAt = new DateTime(2026, 12, 20, 9, 59, 59),
            SellableHours = 10m,
            MarkdownAfterHours = 5m
        });

        var nonPositiveSellable = _sut.Evaluate(new FreshnessMarkdownInput
        {
            BakedAt = new DateTime(2026, 12, 20, 6, 0, 0),
            ReferenceAt = new DateTime(2026, 12, 20, 7, 0, 0),
            SellableHours = 0m,
            MarkdownAfterHours = 0m
        });

        var negativeMarkdown = _sut.Evaluate(new FreshnessMarkdownInput
        {
            BakedAt = new DateTime(2026, 12, 20, 6, 0, 0),
            ReferenceAt = new DateTime(2026, 12, 20, 7, 0, 0),
            SellableHours = 10m,
            MarkdownAfterHours = -1m
        });

        var markdownAboveSellable = _sut.Evaluate(new FreshnessMarkdownInput
        {
            BakedAt = new DateTime(2026, 12, 20, 6, 0, 0),
            ReferenceAt = new DateTime(2026, 12, 20, 7, 0, 0),
            SellableHours = 10m,
            MarkdownAfterHours = 10.5m
        });

        Assert.Equal(ResultCode.InvalidInput, earlierRef.Code);
        Assert.Equal(ResultCode.InvalidInput, nonPositiveSellable.Code);
        Assert.Equal(ResultCode.InvalidInput, negativeMarkdown.Code);
        Assert.Equal(ResultCode.InvalidInput, markdownAboveSellable.Code);
    }
}
