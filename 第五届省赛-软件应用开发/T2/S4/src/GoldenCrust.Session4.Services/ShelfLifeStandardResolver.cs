using System;
using System.Collections.Generic;
using GoldenCrust.Session4.Contracts;

namespace GoldenCrust.Session4.Services;

public sealed class ShelfLifeStandardResolver : IShelfLifeStandardResolver
{
    public ShelfLifeResolveResult Resolve(
        ShelfLifeResolveInput? input,
        IReadOnlyList<ShelfLifeStandardRecord>? standards)
    {
        if (input is null
            || input.ProductCode is null
            || input.CategoryCode is null
            || input.StorageZone is null
            || standards is null)
        {
            return Empty(ResultCode.InvalidInput);
        }

        if (standards.Count == 0)
        {
            return Empty(ResultCode.StandardNotFound);
        }

        var exactMatches = new List<ShelfLifeStandardRecord>();
        var categoryDefaults = new List<ShelfLifeStandardRecord>();

        for (var i = 0; i < standards.Count; i++)
        {
            var record = standards[i];
            if (record is null)
            {
                return Empty(ResultCode.InvalidInput);
            }

            if (!IsApplicable(record, input))
            {
                continue;
            }

            if (!string.IsNullOrEmpty(record.ProductCode))
            {
                exactMatches.Add(record);
            }
            else
            {
                categoryDefaults.Add(record);
            }
        }

        var candidates = exactMatches.Count > 0 ? exactMatches : categoryDefaults;
        if (candidates.Count == 0)
        {
            return Empty(ResultCode.StandardNotFound);
        }

        ShelfLifeStandardRecord? best = null;
        var tied = false;

        for (var i = 0; i < candidates.Count; i++)
        {
            var current = candidates[i];
            if (best is null)
            {
                best = current;
                tied = false;
                continue;
            }

            var cmp = ComparePriority(current, best);
            if (cmp > 0)
            {
                best = current;
                tied = false;
            }
            else if (cmp == 0)
            {
                tied = true;
            }
        }

        if (best is null || tied)
        {
            return Empty(ResultCode.InvalidInput);
        }

        if (best.SellableHours <= 0m
            || best.MarkdownAfterHours < 0m
            || best.MarkdownAfterHours > best.SellableHours)
        {
            return Empty(ResultCode.InvalidInput);
        }

        return new ShelfLifeResolveResult
        {
            Code = ResultCode.Ok,
            SellableHours = best.SellableHours,
            MarkdownAfterHours = best.MarkdownAfterHours,
            DisplayText = best.DisplayText ?? "",
            VersionNumber = best.VersionNumber
        };
    }

    private static bool IsApplicable(ShelfLifeStandardRecord record, ShelfLifeResolveInput input)
    {
        if (!record.IsActive)
        {
            return false;
        }

        if (!string.Equals(record.StorageZone, input.StorageZone, StringComparison.Ordinal))
        {
            return false;
        }

        if (!string.Equals(record.CategoryCode, input.CategoryCode, StringComparison.Ordinal))
        {
            return false;
        }

        var recordProduct = record.ProductCode ?? "";
        var productMatches = string.Equals(recordProduct, input.ProductCode, StringComparison.Ordinal)
            || recordProduct.Length == 0;
        if (!productMatches)
        {
            return false;
        }

        if (record.EffectiveFrom > input.EffectiveDate)
        {
            return false;
        }

        if (record.EffectiveTo.HasValue && input.EffectiveDate >= record.EffectiveTo.Value)
        {
            return false;
        }

        var createdBy = (record.CreatedBy ?? "").Trim();
        var approvedBy = (record.ApprovedBy ?? "").Trim();
        if (createdBy.Length > 0
            && approvedBy.Length > 0
            && string.Equals(createdBy, approvedBy, StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    private static int ComparePriority(ShelfLifeStandardRecord a, ShelfLifeStandardRecord b)
    {
        var versionCmp = a.VersionNumber.CompareTo(b.VersionNumber);
        if (versionCmp != 0)
        {
            return versionCmp;
        }

        return a.EffectiveFrom.CompareTo(b.EffectiveFrom);
    }

    private static ShelfLifeResolveResult Empty(ResultCode code)
        => new()
        {
            Code = code,
            SellableHours = 0m,
            MarkdownAfterHours = 0m,
            DisplayText = "",
            VersionNumber = 0
        };
}
