using System;
using System.Collections.Generic;
using GoldenCrust.Session4.Contracts;
using GoldenCrust.Session4.Services;
using Xunit;

namespace GoldenCrust.Session4.Tests;

public sealed class ShelfLifeStandardResolverTests
{
    private readonly ShelfLifeStandardResolver _sut = new();

    private static ShelfLifeResolveInput Query(
        string product = "P-CROISSANT",
        string category = "BREAD",
        string zone = "AMBIENT",
        DateTime? date = null)
        => new()
        {
            ProductCode = product,
            CategoryCode = category,
            StorageZone = zone,
            EffectiveDate = date ?? new DateTime(2026, 12, 21)
        };

    [Fact]
    public void EffectiveWindow_IsHalfOpen_InclusiveStartAndExclusiveEnd()
    {
        var standards = new List<ShelfLifeStandardRecord>
        {
            new()
            {
                ProductCode = "P-CROISSANT",
                CategoryCode = "BREAD",
                StorageZone = "AMBIENT",
                EffectiveFrom = new DateTime(2026, 6, 1),
                EffectiveTo = new DateTime(2026, 12, 31),
                VersionNumber = 1,
                IsActive = true,
                CreatedBy = "E0101",
                ApprovedBy = "E0001",
                SellableHours = 12m,
                MarkdownAfterHours = 6m,
                DisplayText = "12h / 6h"
            }
        };

        var beforeStart = _sut.Resolve(Query(date: new DateTime(2026, 5, 31)), standards);
        var onStart = _sut.Resolve(Query(date: new DateTime(2026, 6, 1)), standards);
        var dayBeforeEnd = _sut.Resolve(Query(date: new DateTime(2026, 12, 30)), standards);
        var onEnd = _sut.Resolve(Query(date: new DateTime(2026, 12, 31)), standards);

        Assert.Equal(ResultCode.StandardNotFound, beforeStart.Code);
        Assert.Equal(ResultCode.Ok, onStart.Code);
        Assert.Equal(ResultCode.Ok, dayBeforeEnd.Code);
        Assert.Equal(ResultCode.StandardNotFound, onEnd.Code);
    }

    [Fact]
    public void HigherVersionAndLaterEffectiveFrom_WinRegardlessOfInputOrder()
    {
        var v1 = new ShelfLifeStandardRecord
        {
            ProductCode = "P-CAKE", CategoryCode = "CAKE", StorageZone = "CHILLED",
            EffectiveFrom = new DateTime(2026, 1, 1), VersionNumber = 2, IsActive = true,
            SellableHours = 48m, MarkdownAfterHours = 24m, DisplayText = "v2 early"
        };
        var v2 = new ShelfLifeStandardRecord
        {
            ProductCode = "P-CAKE", CategoryCode = "CAKE", StorageZone = "CHILLED",
            EffectiveFrom = new DateTime(2026, 6, 1), VersionNumber = 2, IsActive = true,
            SellableHours = 36m, MarkdownAfterHours = 18m, DisplayText = "v2 later"
        };
        var v3 = new ShelfLifeStandardRecord
        {
            ProductCode = "P-CAKE", CategoryCode = "CAKE", StorageZone = "CHILLED",
            EffectiveFrom = new DateTime(2026, 3, 1), VersionNumber = 3, IsActive = true,
            SellableHours = 30m, MarkdownAfterHours = 15m, DisplayText = "v3"
        };

        var forward = _sut.Resolve(Query("P-CAKE", "CAKE", "CHILLED"), new[] { v1, v2, v3 });
        var reversed = _sut.Resolve(Query("P-CAKE", "CAKE", "CHILLED"), new[] { v3, v2, v1 });
        var equalVersion = _sut.Resolve(Query("P-CAKE", "CAKE", "CHILLED"), new[] { v1, v2 });

        Assert.Equal(ResultCode.Ok, forward.Code);
        Assert.Equal(3, forward.VersionNumber);
        Assert.Equal(forward.SellableHours, reversed.SellableHours);
        Assert.Equal(forward.DisplayText, reversed.DisplayText);

        Assert.Equal(ResultCode.Ok, equalVersion.Code);
        Assert.Equal(36m, equalVersion.SellableHours);
        Assert.Equal("v2 later", equalVersion.DisplayText);
    }

    [Fact]
    public void CategoryDefaultFallback_UsedWhenExactProductInactiveOrWrongZone()
    {
        var standards = new List<ShelfLifeStandardRecord>
        {
            new()
            {
                ProductCode = "P-CROISSANT", CategoryCode = "BREAD", StorageZone = "AMBIENT",
                EffectiveFrom = new DateTime(2026, 1, 1), VersionNumber = 5, IsActive = false,
                SellableHours = 20m, MarkdownAfterHours = 10m
            },
            new()
            {
                ProductCode = "", CategoryCode = "BREAD", StorageZone = "AMBIENT",
                EffectiveFrom = new DateTime(2026, 1, 1), VersionNumber = 1, IsActive = true,
                CreatedBy = "E0101", ApprovedBy = "",
                SellableHours = 8m, MarkdownAfterHours = 4m, DisplayText = "BREAD default"
            }
        };

        var result = _sut.Resolve(Query(), standards);

        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Equal(1, result.VersionNumber);
        Assert.Equal(8m, result.SellableHours);
        Assert.Equal("BREAD default", result.DisplayText);
    }

    [Fact]
    public void NullInputsAndNullElements_ReturnInvalidInput_AndEmptyListReturnsNotFound()
    {
        var validRecord = new ShelfLifeStandardRecord
        {
            ProductCode = "P-CROISSANT", CategoryCode = "BREAD", StorageZone = "AMBIENT",
            EffectiveFrom = new DateTime(2026, 1, 1), VersionNumber = 1, IsActive = true,
            SellableHours = 10m, MarkdownAfterHours = 5m
        };

        Assert.Equal(ResultCode.InvalidInput, _sut.Resolve(null, new[] { validRecord }).Code);
        Assert.Equal(ResultCode.InvalidInput, _sut.Resolve(Query(), null).Code);
        Assert.Equal(ResultCode.InvalidInput, _sut.Resolve(Query(product: null!), new[] { validRecord }).Code);
        Assert.Equal(ResultCode.InvalidInput, _sut.Resolve(Query(category: null!), new[] { validRecord }).Code);
        Assert.Equal(ResultCode.InvalidInput, _sut.Resolve(Query(zone: null!), new[] { validRecord }).Code);
        Assert.Equal(ResultCode.InvalidInput, _sut.Resolve(Query(), new ShelfLifeStandardRecord[] { validRecord, null! }).Code);
        Assert.Equal(ResultCode.StandardNotFound, _sut.Resolve(Query(), Array.Empty<ShelfLifeStandardRecord>()).Code);
    }

    [Fact]
    public void SelectedRecordWithInvalidHours_ReturnsInvalidInput()
    {
        var zeroSellable = new ShelfLifeStandardRecord
        {
            ProductCode = "P-CROISSANT", CategoryCode = "BREAD", StorageZone = "AMBIENT",
            EffectiveFrom = new DateTime(2026, 1, 1), VersionNumber = 1, IsActive = true,
            SellableHours = 0m, MarkdownAfterHours = 0m
        };
        var markdownExceedsSellable = new ShelfLifeStandardRecord
        {
            ProductCode = "P-CROISSANT", CategoryCode = "BREAD", StorageZone = "AMBIENT",
            EffectiveFrom = new DateTime(2026, 1, 1), VersionNumber = 1, IsActive = true,
            SellableHours = 8m, MarkdownAfterHours = 9m
        };

        Assert.Equal(ResultCode.InvalidInput, _sut.Resolve(Query(), new[] { zeroSellable }).Code);
        Assert.Equal(ResultCode.InvalidInput, _sut.Resolve(Query(), new[] { markdownExceedsSellable }).Code);
    }

    [Fact]
    public void CaseSensitiveOrdinalComparison_RejectsMismatchedCase()
    {
        var standards = new[]
        {
            new ShelfLifeStandardRecord
            {
                ProductCode = "P-CROISSANT", CategoryCode = "BREAD", StorageZone = "AMBIENT",
                EffectiveFrom = new DateTime(2026, 1, 1), VersionNumber = 1, IsActive = true,
                SellableHours = 10m, MarkdownAfterHours = 5m
            }
        };

        var result = _sut.Resolve(Query(category: "bread"), standards);
        Assert.Equal(ResultCode.StandardNotFound, result.Code);
    }
}
