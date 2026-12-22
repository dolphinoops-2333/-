using SuiMei.Session4.Contracts;

namespace SuiMei.Session4.Services;

public sealed class SparePartAllocator : ISparePartAllocator
{
    public SpareAllocationResult Allocate(
        IReadOnlyList<SparePartRequestLine>? requests,
        IReadOnlyList<SparePartLot>? lots,
        DateTime businessDate)
    {
        if (requests is null)
        {
            return Invalid();
        }

        if (requests.Count == 0)
        {
            return new SpareAllocationResult
            {
                Code = ResultCode.Ok,
                Lines = Array.Empty<SpareAllocationLine>(),
                AllocatedQty = 0m,
                ShortageQty = 0m
            };
        }

        var seenParts = new HashSet<string>(StringComparer.Ordinal);
        var validRequests = new List<SparePartRequestLine>(requests.Count);
        decimal totalRequired = 0m;

        for (int i = 0; i < requests.Count; i++)
        {
            SparePartRequestLine? req = requests[i];
            if (req is null ||
                string.IsNullOrWhiteSpace(req.PartId) ||
                req.RequiredQty < 0m ||
                !seenParts.Add(req.PartId))
            {
                return Invalid();
            }

            validRequests.Add(req);
            totalRequired += req.RequiredQty;
        }

        if (lots is null)
        {
            return Invalid();
        }

        var seenLots = new HashSet<string>(StringComparer.Ordinal);
        var eligibleByPart = new Dictionary<string, List<(SparePartLot Lot, decimal Available)>>(StringComparer.Ordinal);

        for (int i = 0; i < lots.Count; i++)
        {
            SparePartLot? lot = lots[i];
            if (lot is null ||
                string.IsNullOrWhiteSpace(lot.LotId) ||
                string.IsNullOrWhiteSpace(lot.PartId) ||
                lot.OnHandQty < 0m ||
                lot.ReservedQty < 0m ||
                !seenLots.Add(lot.LotId))
            {
                return Invalid();
            }

            if (lot.IsDeleted ||
                !string.Equals(lot.QualityStatus, "PASS", StringComparison.Ordinal) ||
                !string.Equals(lot.LotStatus, "NORMAL", StringComparison.Ordinal) ||
                lot.ExpiryDate < businessDate)
            {
                continue;
            }

            decimal available = lot.OnHandQty - lot.ReservedQty;
            if (available <= 0m)
            {
                continue;
            }

            if (!eligibleByPart.TryGetValue(lot.PartId, out var partLots))
            {
                partLots = new List<(SparePartLot Lot, decimal Available)>();
                eligibleByPart[lot.PartId] = partLots;
            }

            partLots.Add((lot, available));
        }

        validRequests.Sort((a, b) => StringComparer.Ordinal.Compare(a.PartId, b.PartId));

        var allocationLines = new List<SpareAllocationLine>();

        for (int i = 0; i < validRequests.Count; i++)
        {
            SparePartRequestLine req = validRequests[i];
            decimal remaining = req.RequiredQty;
            if (remaining <= 0m)
            {
                continue;
            }

            if (!eligibleByPart.TryGetValue(req.PartId, out var partLots))
            {
                continue;
            }

            partLots.Sort((a, b) =>
            {
                int cmp = DateTime.Compare(a.Lot.ExpiryDate, b.Lot.ExpiryDate);
                return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Lot.LotId, b.Lot.LotId);
            });

            for (int j = 0; j < partLots.Count && remaining > 0m; j++)
            {
                (SparePartLot lot, decimal available) = partLots[j];
                decimal take = remaining <= available ? remaining : available;
                decimal roundedTake = Round4(take);
                if (roundedTake > 0m)
                {
                    allocationLines.Add(new SpareAllocationLine
                    {
                        PartId = req.PartId,
                        LotId = lot.LotId,
                        Qty = roundedTake,
                        ExpiryDate = lot.ExpiryDate
                    });
                }

                remaining -= take;
            }
        }

        decimal allocatedSum = 0m;
        for (int i = 0; i < allocationLines.Count; i++)
        {
            allocatedSum += allocationLines[i].Qty;
        }

        decimal allocatedQty = Round4(allocatedSum);
        decimal shortageRaw = totalRequired - allocatedQty;
        decimal shortageQty = shortageRaw > 0m ? Round4(shortageRaw) : 0m;

        return new SpareAllocationResult
        {
            Code = shortageQty > 0m ? ResultCode.InsufficientStock : ResultCode.Ok,
            Lines = allocationLines,
            AllocatedQty = allocatedQty,
            ShortageQty = shortageQty
        };
    }

    private static decimal Round4(decimal value)
        => Math.Round(value, 4, MidpointRounding.AwayFromZero);

    private static SpareAllocationResult Invalid()
        => new()
        {
            Code = ResultCode.InvalidInput,
            Lines = Array.Empty<SpareAllocationLine>(),
            AllocatedQty = 0m,
            ShortageQty = 0m
        };
}
