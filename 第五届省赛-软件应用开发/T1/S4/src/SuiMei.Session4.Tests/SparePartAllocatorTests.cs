using SuiMei.Session4.Contracts;
using SuiMei.Session4.Services;
using Xunit;

namespace SuiMei.Session4.Tests;

public class SparePartAllocatorTests
{
    private readonly SparePartAllocator _allocator = new();
    private static readonly DateTime BizDate = new(2026, 12, 8);

    [Fact]
    public void EmptyRequests_ReturnsOkEvenWhenLotsIsNull_WhileNullRequestsIsInvalid()
    {
        var emptyResult = _allocator.Allocate(Array.Empty<SparePartRequestLine>(), null, BizDate);
        Assert.Equal(ResultCode.Ok, emptyResult.Code);
        Assert.Empty(emptyResult.Lines);
        Assert.Equal(0m, emptyResult.AllocatedQty);
        Assert.Equal(0m, emptyResult.ShortageQty);

        var nullResult = _allocator.Allocate(null, Array.Empty<SparePartLot>(), BizDate);
        Assert.Equal(ResultCode.InvalidInput, nullResult.Code);
    }

    [Fact]
    public void InvalidRequests_NullElementEmptyPartNegativeQtyOrDuplicatePart_ReturnsInvalidInput()
    {
        var lots = Array.Empty<SparePartLot>();

        Assert.Equal(ResultCode.InvalidInput,
            _allocator.Allocate(new SparePartRequestLine[] { null! }, lots, BizDate).Code);

        Assert.Equal(ResultCode.InvalidInput,
            _allocator.Allocate(new[] { new SparePartRequestLine { PartId = "", RequiredQty = 1m } }, lots, BizDate).Code);

        Assert.Equal(ResultCode.InvalidInput,
            _allocator.Allocate(new[] { new SparePartRequestLine { PartId = "SP-1", RequiredQty = -0.1m } }, lots, BizDate).Code);

        Assert.Equal(ResultCode.InvalidInput,
            _allocator.Allocate(new[]
            {
                new SparePartRequestLine { PartId = "SP-1", RequiredQty = 1m },
                new SparePartRequestLine { PartId = "SP-1", RequiredQty = 2m }
            }, lots, BizDate).Code);
    }

    [Fact]
    public void InvalidLots_WhenRequestsNonEmpty_ReturnsInvalidInput()
    {
        var req = new[] { new SparePartRequestLine { PartId = "SP-1", RequiredQty = 1m } };

        Assert.Equal(ResultCode.InvalidInput, _allocator.Allocate(req, null, BizDate).Code);

        Assert.Equal(ResultCode.InvalidInput,
            _allocator.Allocate(req, new SparePartLot[] { null! }, BizDate).Code);

        Assert.Equal(ResultCode.InvalidInput,
            _allocator.Allocate(req, new[]
            {
                new SparePartLot { LotId = "", PartId = "SP-1", OnHandQty = 5m, ReservedQty = 0m, ExpiryDate = BizDate, QualityStatus = "PASS", LotStatus = "NORMAL" }
            }, BizDate).Code);

        Assert.Equal(ResultCode.InvalidInput,
            _allocator.Allocate(req, new[]
            {
                new SparePartLot { LotId = "L1", PartId = "SP-1", OnHandQty = -1m, ReservedQty = 0m, ExpiryDate = BizDate, QualityStatus = "PASS", LotStatus = "NORMAL" }
            }, BizDate).Code);

        Assert.Equal(ResultCode.InvalidInput,
            _allocator.Allocate(req, new[]
            {
                new SparePartLot { LotId = "L1", PartId = "SP-1", OnHandQty = 5m, ReservedQty = -1m, ExpiryDate = BizDate, QualityStatus = "PASS", LotStatus = "NORMAL" }
            }, BizDate).Code);

        Assert.Equal(ResultCode.InvalidInput,
            _allocator.Allocate(req, new[]
            {
                new SparePartLot { LotId = "L1", PartId = "SP-1", OnHandQty = 5m, ReservedQty = 0m, ExpiryDate = BizDate, QualityStatus = "PASS", LotStatus = "NORMAL" },
                new SparePartLot { LotId = "L1", PartId = "SP-2", OnHandQty = 5m, ReservedQty = 0m, ExpiryDate = BizDate, QualityStatus = "PASS", LotStatus = "NORMAL" }
            }, BizDate).Code);
    }

    [Fact]
    public void EligibilityFilters_ExcludesDeletedNonPassNonNormalExpiredAndOverReserved_IncludesSameDayExpiry()
    {
        var req = new[] { new SparePartRequestLine { PartId = "SP-1", RequiredQty = 10m } };
        var lots = new[]
        {
            new SparePartLot { LotId = "L-DEL", PartId = "SP-1", OnHandQty = 10m, ReservedQty = 0m, ExpiryDate = BizDate.AddDays(10), QualityStatus = "PASS", LotStatus = "NORMAL", IsDeleted = true },
            new SparePartLot { LotId = "L-QUAL", PartId = "SP-1", OnHandQty = 10m, ReservedQty = 0m, ExpiryDate = BizDate.AddDays(10), QualityStatus = "pass", LotStatus = "NORMAL" },
            new SparePartLot { LotId = "L-STAT", PartId = "SP-1", OnHandQty = 10m, ReservedQty = 0m, ExpiryDate = BizDate.AddDays(10), QualityStatus = "PASS", LotStatus = "FROZEN" },
            new SparePartLot { LotId = "L-EXP", PartId = "SP-1", OnHandQty = 10m, ReservedQty = 0m, ExpiryDate = BizDate.AddDays(-1), QualityStatus = "PASS", LotStatus = "NORMAL" },
            new SparePartLot { LotId = "L-OVER", PartId = "SP-1", OnHandQty = 3m, ReservedQty = 5m, ExpiryDate = BizDate.AddDays(1), QualityStatus = "PASS", LotStatus = "NORMAL" },
            new SparePartLot { LotId = "L-SAME", PartId = "SP-1", OnHandQty = 6m, ReservedQty = 2m, ExpiryDate = BizDate, QualityStatus = "PASS", LotStatus = "NORMAL" }
        };

        var result = _allocator.Allocate(req, lots, BizDate);

        Assert.Equal(ResultCode.InsufficientStock, result.Code);
        Assert.Single(result.Lines);
        Assert.Equal("L-SAME", result.Lines[0].LotId);
        Assert.Equal(4m, result.Lines[0].Qty);
        Assert.Equal(4m, result.AllocatedQty);
        Assert.Equal(6m, result.ShortageQty);
    }

    [Fact]
    public void AllocationOrder_IsDeterministicAndIndependentOfInputOrder()
    {
        var reqA = new[]
        {
            new SparePartRequestLine { PartId = "SP-B", RequiredQty = 5m },
            new SparePartRequestLine { PartId = "SP-A", RequiredQty = 4m }
        };
        var reqB = reqA.Reverse().ToArray();

        var lotsA = new[]
        {
            new SparePartLot { LotId = "LOT-2", PartId = "SP-A", OnHandQty = 3m, ReservedQty = 0m, ExpiryDate = new DateTime(2027, 1, 1), QualityStatus = "PASS", LotStatus = "NORMAL" },
            new SparePartLot { LotId = "LOT-1", PartId = "SP-A", OnHandQty = 3m, ReservedQty = 0m, ExpiryDate = new DateTime(2027, 1, 1), QualityStatus = "PASS", LotStatus = "NORMAL" },
            new SparePartLot { LotId = "LOT-9", PartId = "SP-B", OnHandQty = 5m, ReservedQty = 0m, ExpiryDate = new DateTime(2027, 2, 1), QualityStatus = "PASS", LotStatus = "NORMAL" }
        };
        var lotsB = lotsA.Reverse().ToArray();

        var r1 = _allocator.Allocate(reqA, lotsA, BizDate);
        var r2 = _allocator.Allocate(reqB, lotsB, BizDate);

        Assert.Equal(ResultCode.Ok, r1.Code);
        Assert.Equal(r1.Code, r2.Code);
        Assert.Equal(r1.AllocatedQty, r2.AllocatedQty);
        Assert.Equal(r1.ShortageQty, r2.ShortageQty);
        Assert.Equal(3, r1.Lines.Count);
        Assert.Equal("SP-A", r1.Lines[0].PartId);
        Assert.Equal("LOT-1", r1.Lines[0].LotId);
        Assert.Equal(3m, r1.Lines[0].Qty);
        Assert.Equal("LOT-2", r1.Lines[1].LotId);
        Assert.Equal(1m, r1.Lines[1].Qty);
        Assert.Equal("SP-B", r1.Lines[2].PartId);
        Assert.Equal("LOT-9", r1.Lines[2].LotId);

        for (int i = 0; i < r1.Lines.Count; i++)
        {
            Assert.Equal(r1.Lines[i].PartId, r2.Lines[i].PartId);
            Assert.Equal(r1.Lines[i].LotId, r2.Lines[i].LotId);
            Assert.Equal(r1.Lines[i].Qty, r2.Lines[i].Qty);
        }
    }

    [Fact]
    public void DecimalQuantities_RoundToFourDecimalsAwayFromZero_AndShortageNeverNegative()
    {
        var req = new[] { new SparePartRequestLine { PartId = "SP-DEC", RequiredQty = 0.25005m } };
        var lots = new[]
        {
            new SparePartLot { LotId = "L1", PartId = "SP-DEC", OnHandQty = 1m, ReservedQty = 0m, ExpiryDate = BizDate.AddDays(30), QualityStatus = "PASS", LotStatus = "NORMAL" }
        };

        var result = _allocator.Allocate(req, lots, BizDate);

        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Single(result.Lines);
        Assert.Equal(0.2501m, result.Lines[0].Qty);
        Assert.Equal(0.2501m, result.AllocatedQty);
        Assert.Equal(0m, result.ShortageQty);
    }

    [Fact]
    public void ZeroRequiredQty_IsValidAndProducesNoAllocationLines()
    {
        var req = new[] { new SparePartRequestLine { PartId = "SP-0", RequiredQty = 0m } };
        var lots = Array.Empty<SparePartLot>();

        var result = _allocator.Allocate(req, lots, BizDate);

        Assert.Equal(ResultCode.Ok, result.Code);
        Assert.Empty(result.Lines);
        Assert.Equal(0m, result.AllocatedQty);
        Assert.Equal(0m, result.ShortageQty);
    }
}
