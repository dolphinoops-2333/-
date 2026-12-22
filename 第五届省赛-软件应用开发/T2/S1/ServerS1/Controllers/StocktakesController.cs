using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

namespace ServerS1.Controllers;

[ApiController]
public sealed class StocktakesController : ApiControllerBase
{
    /// <summary>1.7.1 Create a stocktake: POST /api/v1/stocktakes</summary>
    [HttpPost("api/v1/stocktakes")]
    public async Task<IActionResult> Create()
    {
        var idemKey = Idempotency.RequireKey(Request);
        var body = await Validate.ReadJsonObjectAsync(Request);

        if (!User.IsGlobalOrRole("STORE_MANAGER", "INVENTORY_CLERK"))
            return Error(403, "Only STORE_MANAGER, INVENTORY_CLERK or global roles may create a stocktake.");

        var storeCode = Validate.GetRequiredString(body, "storeCode");
        var warehouseCode = Validate.GetOptionalString(body, "warehouseCode")?.Trim();
        var note = Validate.GetOptionalString(body, "note");
        if (note != null && note.Length > 200)
            return Error(400, "note must not exceed 200 characters.");

        var canonical = Idempotency.CanonicalizeJson(body);

        return Idempotency.Run("stocktakes:create", User.UserId, idemKey, canonical, 201, () =>
        {
            return Db.Transaction((conn, tx) =>
            {
                var store = Db.First(conn, tx,
                    "SELECT id, store_code FROM org_store_main WHERE LOWER(store_code) = LOWER(@1)", storeCode);
                if (store == null)
                    throw new ApiException(404, $"Store '{storeCode}' does not exist.");

                var storeId = store.Int("id");
                var actualStoreCode = store.Str("store_code");

                if (!User.CanAccessStore(storeId))
                    throw new ApiException(403, "Store is outside your data scope.");

                Row? wh;
                if (!string.IsNullOrWhiteSpace(warehouseCode))
                {
                    wh = Db.First(conn, tx,
                        "SELECT id, warehouse_code, store_id FROM inv_warehouse_main WHERE LOWER(warehouse_code) = LOWER(@1) AND is_active = 1",
                        warehouseCode);
                    if (wh == null)
                        throw new ApiException(404, $"Warehouse '{warehouseCode}' does not exist.");

                    if (wh.Int("store_id") != storeId)
                    {
                        if (!User.CanAccessStore(wh.Int("store_id")))
                            throw new ApiException(403, "Warehouse does not belong to your store.");
                        throw new ApiException(404, $"Warehouse '{warehouseCode}' does not belong to store '{actualStoreCode}'.");
                    }
                }
                else
                {
                    wh = Db.First(conn, tx,
                        "SELECT TOP 1 id, warehouse_code, store_id FROM inv_warehouse_main WHERE store_id = @1 AND is_active = 1 ORDER BY id ASC",
                        storeId);
                    if (wh == null)
                        throw new ApiException(404, $"No active warehouse found for store '{actualStoreCode}'.");
                }

                var whId = wh.Int("id");
                var actualWhCode = wh.Str("warehouse_code");

                Db.AppLock(conn, tx, $"STOCKTAKE:WH:{whId}");

                // Check for an already-open Submitted stocktake on the same warehouse
                var openCount = Convert.ToInt32(Db.Scalar(conn, tx,
                    "SELECT COUNT(*) FROM inv_stocktake WITH (UPDLOCK, HOLDLOCK) WHERE warehouse_id = @1 AND status_detail_id = 2",
                    whId) ?? 0);
                if (openCount > 0)
                    throw new ApiException(409, $"Warehouse '{actualWhCode}' already has an open Submitted stocktake.");

                var now = DateTime.Now;
                var businessDate = now.Date;
                var countNo = Db.NextDailyNo(conn, tx, "inv_stocktake", "count_no", "ST", businessDate, 4);

                var stocktakeId = Convert.ToInt32(Db.Scalar(conn, tx, @"
INSERT INTO inv_stocktake (count_no, store_id, warehouse_id, count_date, status_detail_id, counted_by, approved_by, approved_at)
OUTPUT INSERTED.id
VALUES (@1, @2, @3, @4, 2, @5, NULL, NULL)",
                    countNo, storeId, whId, businessDate, User.EmployeeId));

                // Snapshot every non-deleted lot in this warehouse that has non-zero on-hand or reserved quantity
                var snapLots = Db.Rows(conn, tx, @"
SELECT l.id AS lot_id, b.on_hand_qty, b.reserved_qty, b.available_qty
FROM inv_lot l
JOIN inv_stock_balance b WITH (UPDLOCK, HOLDLOCK) ON b.lot_id = l.id AND b.warehouse_id = @1
WHERE l.warehouse_id = @1 AND l.is_deleted = 0
  AND (b.on_hand_qty <> 0 OR b.reserved_qty <> 0)
ORDER BY l.lot_no ASC", whId);

                // Use counted_qty = -1 as sentinel for uncounted lines (countedQty >= 0 once recorded via PUT /lines)
                foreach (var lot in snapLots)
                {
                    Db.NonQuery(conn, tx, @"
INSERT INTO inv_stocktake_line (count_id, lot_id, system_qty, counted_qty, variance_qty, reason)
VALUES (@1, @2, @3, -1, 0, @4)",
                        stocktakeId, lot.Int("lot_id"), lot.Dec("on_hand_qty"),
                        string.IsNullOrWhiteSpace(note) ? null : note.Trim());
                }

                return new
                {
                    stocktakeId,
                    countNo,
                    storeCode = actualStoreCode,
                    warehouseCode = actualWhCode,
                    countDate = Validate.FormatDate(businessDate),
                    status = "Submitted",
                    lineCount = snapLots.Count
                };
            });
        });
    }

    /// <summary>1.7.2 Record counted quantities: PUT /api/v1/stocktakes/{id}/lines</summary>
    [HttpPut("api/v1/stocktakes/{id:int}/lines")]
    public async Task<IActionResult> RecordLines(int id)
    {
        if (!User.IsGlobalOrRole("STORE_MANAGER", "INVENTORY_CLERK"))
            return Error(403, "Only STORE_MANAGER, INVENTORY_CLERK or global roles may record stocktake counts.");

        var body = await Validate.ReadJsonObjectAsync(Request);

        if (!body.TryGetProperty("lines", out var linesEl) || linesEl.ValueKind != JsonValueKind.Array)
            return Error(400, "lines is required and must be an array.");

        var submitted = new List<(string LotNo, decimal CountedQty)>();
        foreach (var item in linesEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                return Error(400, "Each line must be a JSON object.");

            var lotNo = Validate.GetRequiredString(item, "lotNo");
            if (!item.TryGetProperty("countedQty", out var qtyEl)
                || qtyEl.ValueKind != JsonValueKind.Number
                || !qtyEl.TryGetDecimal(out var qty))
                return Error(422, $"countedQty for lot '{lotNo}' must be a valid number.");

            if (qty < 0m || !Validate.HasAtMostThreeDecimals(qty))
                return Error(422, $"countedQty for lot '{lotNo}' must be >= 0 with at most 3 decimal places.");

            submitted.Add((lotNo, qty));
        }

        var result = Db.Transaction((conn, tx) =>
        {
            Db.AppLock(conn, tx, $"STOCKTAKE:{id}");

            var st = Db.First(conn, tx,
                "SELECT id, store_id, status_detail_id FROM inv_stocktake WITH (UPDLOCK, HOLDLOCK) WHERE id = @1",
                id);
            if (st == null)
                throw new ApiException(404, $"Stocktake {id} does not exist.");

            if (!User.CanAccessStore(st.Int("store_id")))
                throw new ApiException(403, "Stocktake is outside your data scope.");

            if (st.Int("status_detail_id") != 2)
                throw new ApiException(409, "Stocktake must be in Submitted status to record counts.");

            var dbLines = Db.Rows(conn, tx, @"
SELECT sl.id, sl.lot_id, sl.system_qty, l.lot_no
FROM inv_stocktake_line sl
JOIN inv_lot l ON l.id = sl.lot_id
WHERE sl.count_id = @1
ORDER BY l.lot_no ASC", id);

            var expectedByLot = dbLines.ToDictionary(r => r.Str("lot_no"), r => r, StringComparer.OrdinalIgnoreCase);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dupLots = new List<string>();
            var unknownLots = new List<string>();

            foreach (var s in submitted)
            {
                if (!seen.Add(s.LotNo))
                    dupLots.Add(s.LotNo);
                else if (!expectedByLot.ContainsKey(s.LotNo))
                    unknownLots.Add(s.LotNo);
            }

            if (dupLots.Count > 0)
                throw new ApiException(422, "Duplicate lot numbers in counted lines.", new { duplicateLotNos = dupLots });

            if (unknownLots.Count > 0)
                throw new ApiException(422, "Unknown lot numbers not belonging to this stocktake.", new { unknownLotNos = unknownLots });

            var missing = dbLines
                .Select(r => r.Str("lot_no"))
                .Where(ln => !seen.Contains(ln))
                .OrderBy(ln => ln, StringComparer.Ordinal)
                .ToList();

            if (missing.Count > 0)
                throw new ApiException(422, "One or more stocktake lines are missing.", new { missingLotNos = missing });

            var submittedMap = submitted.ToDictionary(s => s.LotNo, s => s.CountedQty, StringComparer.OrdinalIgnoreCase);
            var outLines = new List<object>();
            var varianceLines = 0;
            decimal netVariance = 0m;

            foreach (var row in dbLines)
            {
                var lotNo = row.Str("lot_no");
                var sysQty = row.Dec("system_qty");
                var countedQty = submittedMap[lotNo];
                var variance = countedQty - sysQty;

                if (variance != 0m) varianceLines++;
                netVariance += variance;

                Db.NonQuery(conn, tx, @"
UPDATE inv_stocktake_line
SET counted_qty = @1, variance_qty = @2
WHERE id = @3",
                    countedQty, variance, row.Int("id"));

                outLines.Add(new
                {
                    lotNo,
                    systemQty = sysQty,
                    countedQty,
                    varianceQty = variance
                });
            }

            return new
            {
                stocktakeId = id,
                countedLines = outLines.Count,
                varianceLines,
                netVarianceQty = netVariance,
                lines = outLines
            };
        });

        return Ok(result);
    }

    /// <summary>1.7.3 Approve and post the adjustment: POST /api/v1/stocktakes/{id}/approval</summary>
    [HttpPost("api/v1/stocktakes/{id:int}/approval")]
    public async Task<IActionResult> Approve(int id)
    {
        var idemKey = Idempotency.RequireKey(Request);
        var body = await Validate.ReadJsonObjectAsync(Request);

        if (!User.IsGlobalOrRole("STORE_MANAGER", "INVENTORY_CLERK"))
            return Error(403, "Only STORE_MANAGER, INVENTORY_CLERK or global roles may approve a stocktake.");

        var defaultReasonCode = Validate.GetRequiredString(body, "defaultReasonCode");

        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (body.TryGetProperty("overrides", out var ovEl) && ovEl.ValueKind != JsonValueKind.Null)
        {
            if (ovEl.ValueKind != JsonValueKind.Array)
                return Error(400, "overrides must be an array.");

            foreach (var item in ovEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    return Error(400, "Each override must be a JSON object.");
                var lotNo = Validate.GetRequiredString(item, "lotNo");
                var rCode = Validate.GetRequiredString(item, "reasonCode");
                if (!overrides.TryAdd(lotNo, rCode))
                    return Error(422, $"Duplicate override for lot '{lotNo}'.");
            }
        }

        var canonical = Idempotency.CanonicalizeJson(body);

        return Idempotency.Run($"stocktakes:approve:{id}", User.UserId, idemKey, canonical, 200, () =>
        {
            return Db.Transaction((conn, tx) =>
            {
                Db.AppLock(conn, tx, $"STOCKTAKE:{id}");

                var st = Db.First(conn, tx,
                    "SELECT id, count_no, store_id, warehouse_id, status_detail_id FROM inv_stocktake WITH (UPDLOCK, HOLDLOCK) WHERE id = @1",
                    id);
                if (st == null)
                    throw new ApiException(404, $"Stocktake {id} does not exist.");

                if (!User.CanAccessStore(st.Int("store_id")))
                    throw new ApiException(403, "Stocktake is outside your data scope.");

                if (st.Int("status_detail_id") != 2)
                    throw new ApiException(409, "Stocktake is not in Submitted status or is already completed.");

                var whId = st.Int("warehouse_id");
                Db.AppLock(conn, tx, $"WH_STOCK:{whId}");

                var dbLines = Db.Rows(conn, tx, @"
SELECT sl.id, sl.lot_id, sl.system_qty, sl.counted_qty, sl.variance_qty,
       l.lot_no, l.unit_cost,
       b.reserved_qty
FROM inv_stocktake_line sl
JOIN inv_lot l ON l.id = sl.lot_id
JOIN inv_stock_balance b WITH (UPDLOCK, HOLDLOCK) ON b.lot_id = sl.lot_id AND b.warehouse_id = @2
WHERE sl.count_id = @1
ORDER BY l.lot_no ASC", id, whId);

                // All lines must have been counted (counted_qty >= 0)
                if (dbLines.Any(l => l.Dec("counted_qty") < 0m))
                    throw new ApiException(422, "All stocktake lines must be counted before approval.");

                // Validate default reason and all override reasons
                var reasonIdCache = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                int ResolveReasonId(string code)
                {
                    if (reasonIdCache.TryGetValue(code, out var cached)) return cached;
                    var row = Db.First(conn, tx,
                        "SELECT id, is_active FROM dim_reason_detail WHERE LOWER(code) = LOWER(@1)", code);
                    if (row == null)
                        throw new ApiException(404, $"Adjustment reason '{code}' does not exist.");
                    if (!row.Bool("is_active"))
                        throw new ApiException(422, $"Adjustment reason '{code}' is inactive.");
                    var rid = row.Int("id");
                    reasonIdCache[code] = rid;
                    return rid;
                }

                var defaultReasonId = ResolveReasonId(defaultReasonCode);
                var knownLots = new HashSet<string>(dbLines.Select(l => l.Str("lot_no")), StringComparer.OrdinalIgnoreCase);
                var resolvedOverrides = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in overrides)
                {
                    if (!knownLots.Contains(kv.Key))
                        throw new ApiException(422, $"Override lot '{kv.Key}' does not belong to this stocktake.");
                    resolvedOverrides[kv.Key] = ResolveReasonId(kv.Value);
                }

                var now = DateTime.Now;
                var businessDate = now.Date;
                var adjustmentNo = Db.NextDailyNo(conn, tx, "inv_adjustment", "adjustment_no", "ADJ", businessDate, 4);

                var adjId = Convert.ToInt32(Db.Scalar(conn, tx, @"
INSERT INTO inv_adjustment (adjustment_no, stocktake_id, store_id, status_detail_id, approved_by, approved_at, note)
OUTPUT INSERTED.id
VALUES (@1, @2, @3, 3, @4, @5, @6)",
                    adjustmentNo, id, st.Int("store_id"), User.EmployeeId, now,
                    $"Adjustment created from stocktake {st.Str("count_no")}"));

                var adjustedLines = 0;
                decimal totalVariance = 0m;

                foreach (var line in dbLines)
                {
                    var lotId = line.Int("lot_id");
                    var lotNo = line.Str("lot_no");
                    var sysQty = line.Dec("system_qty");
                    var countedQty = line.Dec("counted_qty");
                    var variance = countedQty - sysQty;
                    var reservedQty = line.Dec("reserved_qty");
                    var newAvail = Math.Max(0m, countedQty - reservedQty);

                    // Update stock balance: replace on_hand with countedQty, keep reserved_qty, available = max(0, counted - reserved)
                    Db.NonQuery(conn, tx, @"
UPDATE inv_stock_balance
SET on_hand_qty = @1, available_qty = @2, last_counted_at = @3, updated_at = @3
WHERE lot_id = @4 AND warehouse_id = @5",
                        countedQty, newAvail, now, lotId, whId);

                    totalVariance += variance;

                    if (variance != 0m)
                    {
                        adjustedLines++;
                        var reasonId = resolvedOverrides.TryGetValue(lotNo, out var ovId) ? ovId : defaultReasonId;

                        Db.NonQuery(conn, tx, @"
INSERT INTO inv_adjustment_line (adjustment_id, lot_id, qty_delta, reason_detail_id, unit_cost)
VALUES (@1, @2, @3, @4, @5)",
                            adjId, lotId, variance, reasonId, line.Dec("unit_cost"));

                        var trxNo = Db.NextTransactionNo(conn, tx);
                        Db.NonQuery(conn, tx, @"
INSERT INTO inv_transaction (transaction_no, lot_id, warehouse_id, transaction_type_detail_id, qty_delta, balance_after, reference_type, reference_id, employee_id, created_at)
VALUES (@1, @2, @3, 13, @4, @5, 'STOCK_ADJUSTMENT', @6, @7, @8)",
                            trxNo, lotId, whId, variance, countedQty, adjId, User.EmployeeId, now);
                    }
                }

                Db.NonQuery(conn, tx, @"
UPDATE inv_stocktake
SET status_detail_id = 5, approved_by = @1, approved_at = @2
WHERE id = @3",
                    User.EmployeeId, now, id);

                return new
                {
                    stocktakeId = id,
                    status = "Completed",
                    adjustmentNo,
                    adjustedLines,
                    totalVarianceQty = totalVariance,
                    approvedAt = Validate.FormatDateTime(now)
                };
            });
        });
    }
}
