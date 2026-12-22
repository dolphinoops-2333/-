using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace ServerS1.Controllers;

[ApiController]
public sealed class IngredientRequestsController : ApiControllerBase
{
    private static readonly Dictionary<string, int> StatusNameToId = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Submitted"] = 2,
        ["Approved"] = 3,
        ["Rejected"] = 4,
        ["Completed"] = 5
    };

    /// <summary>1.5.1 Create an ingredient request: POST /api/v1/ingredient-requests</summary>
    [HttpPost("api/v1/ingredient-requests")]
    public async Task<IActionResult> Create()
    {
        var idemKey = Idempotency.RequireKey(Request);
        var body = await Validate.ReadJsonObjectAsync(Request);

        // Role check BEFORE store/ingredient lookup so unauthorized roles get 403, not 404
        if (!User.IsGlobalOrRole("STORE_MANAGER", "INVENTORY_CLERK"))
            return Error(403, "Only STORE_MANAGER or INVENTORY_CLERK may create ingredient requests.");

        var storeCode = Validate.GetRequiredString(body, "storeCode");
        var requiredDateRaw = Validate.GetOptionalString(body, "requiredDate");
        var note = Validate.GetOptionalString(body, "note");
        if (note != null && note.Length > 200)
            return Error(400, "note must not exceed 200 characters.");

        var requiredDate = Validate.ParseDate(requiredDateRaw, "requiredDate");

        if (!body.TryGetProperty("lines", out var linesEl) || linesEl.ValueKind != JsonValueKind.Array)
            return Error(400, "lines is required and must be an array.");

        var parsedLines = new List<(string IngredientCode, decimal Quantity)>();
        foreach (var item in linesEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                return Error(400, "Each line must be a JSON object.");

            var ingCode = Validate.GetRequiredString(item, "ingredientCode");
            if (!item.TryGetProperty("quantity", out var qtyEl) || qtyEl.ValueKind != JsonValueKind.Number || !qtyEl.TryGetDecimal(out var qty))
                return Error(422, $"quantity for '{ingCode}' must be a valid number.");

            parsedLines.Add((ingCode, qty));
        }

        if (parsedLines.Count == 0)
            return Error(400, "lines must contain between 1 and 20 items.");
        if (parsedLines.Count > 20)
            return Error(422, "lines must contain between 1 and 20 items.");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in parsedLines)
        {
            if (!seen.Add(line.IngredientCode))
                return Error(422, $"Duplicate ingredientCode '{line.IngredientCode}' in request.");
            if (line.Quantity <= 0m || !Validate.HasAtMostThreeDecimals(line.Quantity))
                return Error(422, $"Invalid quantity for '{line.IngredientCode}': must be > 0 with at most 3 decimal places.");
        }

        var canonical = Idempotency.CanonicalizeJson(body);

        return Idempotency.Run("ingredient-requests:create", User.UserId, idemKey, canonical, 201, () =>
        {
            return Db.Transaction((conn, tx) =>
            {
                var now = DateTime.Now;
                var businessDate = now.Date;

                if (requiredDate.HasValue && requiredDate.Value.Date < businessDate)
                    throw new ApiException(422, "requiredDate cannot be earlier than the business date.");

                var store = Db.First(conn, tx,
                    "SELECT id, store_code FROM org_store_main WHERE LOWER(store_code) = LOWER(@1)", storeCode);
                if (store == null)
                    throw new ApiException(404, $"Store '{storeCode}' does not exist.");

                var storeId = store.Int("id");
                var actualStoreCode = store.Str("store_code");

                if (!User.CanAccessStore(storeId))
                    throw new ApiException(403, "You can only create requests for your own store.");

                Db.AppLock(conn, tx, $"REQ_CREATE:STORE:{storeId}");

                var whIds = Db.Rows(conn, tx,
                    "SELECT id FROM inv_warehouse_main WHERE store_id = @1 AND is_active = 1", storeId)
                    .Select(r => r.Int("id")).ToList();

                var resolvedLines = new List<(int IngId, string IngCode, int UnitId, decimal Qty, decimal MaxStock)>();
                foreach (var line in parsedLines)
                {
                    var ing = Db.First(conn, tx, @"
SELECT m.id, m.ingredient_code, m.unit_detail_id, d.max_stock
FROM md_ingredient_main m
JOIN md_ingredient_detail d ON d.ingredient_id = m.id
WHERE LOWER(m.ingredient_code) = LOWER(@1) AND m.is_active = 1", line.IngredientCode);
                    if (ing == null)
                        throw new ApiException(404, $"Ingredient '{line.IngredientCode}' does not exist or is deactivated.");

                    resolvedLines.Add((
                        ing.Int("id"),
                        ing.Str("ingredient_code"),
                        ing.Int("unit_detail_id"),
                        line.Quantity,
                        ing.Dec("max_stock")));
                }

                // Ceiling check: requested + open (Submitted/Approved) + current usable available <= maxStock
                var violations = new List<object>();
                foreach (var line in resolvedLines)
                {
                    decimal currentAvail = 0m;
                    foreach (var whId in whIds)
                    {
                        var lots = FefoHelper.EvaluateWarehouseLots(conn, tx, whId, line.IngId, businessDate);
                        currentAvail += lots.Where(l => l.Usable).Sum(l => l.AvailableQty);
                    }

                    var openQty = Convert.ToDecimal(Db.Scalar(conn, tx, @"
SELECT ISNULL(SUM(rl.qty), 0)
FROM pur_requisition r
JOIN pur_requisition_line rl ON rl.requisition_id = r.id
WHERE r.store_id = @1 AND r.status_detail_id IN (2, 3) AND rl.ingredient_id = @2",
                        storeId, line.IngId) ?? 0m);

                    if (line.Qty + openQty + currentAvail > line.MaxStock)
                    {
                        var maxRequestable = Math.Max(0m, line.MaxStock - openQty - currentAvail);
                        violations.Add(new
                        {
                            ingredientCode = line.IngCode,
                            requestedQty = line.Qty,
                            maxRequestable
                        });
                    }
                }

                if (violations.Count > 0)
                    throw new ApiException(422, "Requested quantity exceeds maximum stock ceiling.", new { lines = violations });

                var reqNo = Db.NextDailyNo(conn, tx, "pur_requisition", "req_no", "IR", businessDate, 4);
                var reqId = Convert.ToInt32(Db.Scalar(conn, tx, @"
INSERT INTO pur_requisition (req_no, store_id, requested_by, status_detail_id, required_date, reason, created_at)
OUTPUT INSERTED.id
VALUES (@1, @2, @3, 2, @4, @5, @6)",
                    reqNo, storeId, User.EmployeeId, (requiredDate ?? businessDate).Date, note?.Trim() ?? "", now));

                foreach (var line in resolvedLines)
                {
                    Db.NonQuery(conn, tx, @"
INSERT INTO pur_requisition_line (requisition_id, ingredient_id, qty, unit_detail_id, suggested_supplier_id, est_price)
VALUES (@1, @2, @3, @4, NULL, 0)",
                        reqId, line.IngId, line.Qty, line.UnitId);
                }

                return new
                {
                    requestId = reqId,
                    requestNo = reqNo,
                    storeCode = actualStoreCode,
                    status = "Submitted",
                    requiredDate = requiredDate.HasValue ? Validate.FormatDate(requiredDate.Value) : null,
                    lines = resolvedLines.Select(l => new
                    {
                        ingredientCode = l.IngCode,
                        quantity = l.Qty
                    }).ToList()
                };
            });
        });
    }

    /// <summary>1.5.2 List requests: GET /api/v1/ingredient-requests</summary>
    [HttpGet("api/v1/ingredient-requests")]
    public IActionResult List(
        [FromQuery] string? status,
        [FromQuery] string? storeCode,
        [FromQuery] string? keyword,
        [FromQuery] string? page,
        [FromQuery] string? pageSize)
    {
        var pageNum = Validate.ParsePage(page);
        var sizeNum = Validate.ParsePageSize(pageSize);

        int? statusId = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!StatusNameToId.TryGetValue(status.Trim(), out var sid))
                return Error(400, "Invalid status filter.");
            statusId = sid;
        }

        using var conn = new SqlConnection(Db.ConnectionString);
        conn.Open();

        int? filterStoreId = null;
        if (!string.IsNullOrWhiteSpace(storeCode))
        {
            var st = Db.First(conn, null,
                "SELECT id FROM org_store_main WHERE LOWER(store_code) = LOWER(@1)", storeCode.Trim());
            if (st == null)
            {
                if (!User.IsGlobal)
                    return Error(403, "Store filter is outside your data scope.");
                return Ok(new { page = pageNum, pageSize = sizeNum, total = 0, items = Array.Empty<object>() });
            }
            if (!User.CanAccessStore(st.Int("id")))
                return Error(403, "Store filter is outside your data scope.");
            filterStoreId = st.Int("id");
        }

        var where = new List<string> { User.StoreScopeSql("r") };
        var args = new List<object?>();

        if (statusId.HasValue)
        {
            args.Add(statusId.Value);
            where.Add($"r.status_detail_id = @{args.Count}");
        }
        if (filterStoreId.HasValue)
        {
            args.Add(filterStoreId.Value);
            where.Add($"r.store_id = @{args.Count}");
        }
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            args.Add($"%{keyword.Trim()}%");
            where.Add($"r.req_no LIKE @{args.Count}");
        }

        var whereClause = string.Join(" AND ", where);
        var total = Convert.ToInt32(Db.Scalar(conn, null,
            $"SELECT COUNT(*) FROM pur_requisition r WHERE {whereClause}", args.ToArray()) ?? 0);

        args.Add((pageNum - 1) * sizeNum);
        var offsetParam = args.Count;
        args.Add(sizeNum);
        var fetchParam = args.Count;

        var rows = Db.Rows(conn, null, $@"
SELECT r.id AS request_id, r.req_no, s.store_code, s.store_name, st.name AS status_name,
       (SELECT COUNT(*) FROM pur_requisition_line rl WHERE rl.requisition_id = r.id) AS line_count,
       (SELECT ISNULL(SUM(rl.qty), 0) FROM pur_requisition_line rl WHERE rl.requisition_id = r.id) AS requested_qty_total,
       ISNULL((
           SELECT SUM(il.issued_qty)
           FROM inv_issue_order io
           JOIN inv_issue_line il ON il.issue_id = io.id
           WHERE io.issue_no = r.req_no
       ), 0) AS issued_qty_total
FROM pur_requisition r
JOIN org_store_main s     ON s.id = r.store_id
JOIN dim_status_detail st ON st.id = r.status_detail_id
WHERE {whereClause}
ORDER BY r.id DESC
OFFSET @{offsetParam} ROWS FETCH NEXT @{fetchParam} ROWS ONLY", args.ToArray());

        var items = rows.Select(r => new
        {
            requestId = r.Int("request_id"),
            requestNo = r.Str("req_no"),
            storeCode = r.Str("store_code"),
            storeName = r.Str("store_name"),
            status = r.Str("status_name"),
            lineCount = r.Int("line_count"),
            requestedQtyTotal = r.Dec("requested_qty_total"),
            issuedQtyTotal = r.Dec("issued_qty_total")
        }).ToList();

        return Ok(new { page = pageNum, pageSize = sizeNum, total, items });
    }

    /// <summary>1.5.3 Get request detail: GET /api/v1/ingredient-requests/{id}</summary>
    [HttpGet("api/v1/ingredient-requests/{id:int}")]
    public IActionResult Detail(int id)
    {
        using var conn = new SqlConnection(Db.ConnectionString);
        conn.Open();

        var req = Db.First(conn, null, @"
SELECT r.id, r.req_no, r.store_id, s.store_code, s.store_name,
       st.name AS status_name, r.required_date, r.reason
FROM pur_requisition r
JOIN org_store_main s     ON s.id = r.store_id
JOIN dim_status_detail st ON st.id = r.status_detail_id
WHERE r.id = @1", id);

        if (req == null)
            return Error(404, $"Ingredient request {id} does not exist.");

        if (!User.CanAccessStore(req.Int("store_id")))
            return Error(403, "Ingredient request is outside your data scope.");

        var reqNo = req.Str("req_no");
        var lineRows = Db.Rows(conn, null, @"
SELECT rl.id, rl.ingredient_id, i.ingredient_code, rl.qty
FROM pur_requisition_line rl
JOIN md_ingredient_main i ON i.id = rl.ingredient_id
WHERE rl.requisition_id = @1
ORDER BY rl.id ASC", id);

        var allocRows = Db.Rows(conn, null, @"
SELECT il.ingredient_id, l.lot_no, il.issued_qty, io.issued_at
FROM inv_issue_order io
JOIN inv_issue_line il ON il.issue_id = io.id
JOIN inv_lot l         ON l.id = il.lot_id
WHERE io.issue_no = @1
ORDER BY il.id ASC", reqNo);

        var allocsByIng = allocRows
            .GroupBy(r => r.Int("ingredient_id"))
            .ToDictionary(g => g.Key, g => g.ToList());

        var lines = lineRows.Select(l =>
        {
            var ingId = l.Int("ingredient_id");
            var requestedQty = l.Dec("qty");
            var allocs = allocsByIng.TryGetValue(ingId, out var list) ? list : new List<Row>();
            var issuedQty = allocs.Sum(a => a.Dec("issued_qty"));
            var remainingQty = Math.Max(0m, requestedQty - issuedQty);

            return new
            {
                ingredientCode = l.Str("ingredient_code"),
                requestedQty,
                issuedQty,
                remainingQty,
                allocations = allocs.Select(a => new
                {
                    lotNo = a.Str("lot_no"),
                    quantity = a.Dec("issued_qty"),
                    issuedAt = a.DateTimeText("issued_at")
                }).ToList()
            };
        }).ToList();

        var reason = req.Str("reason");

        return Ok(new
        {
            requestId = req.Int("id"),
            requestNo = reqNo,
            storeCode = req.Str("store_code"),
            storeName = req.Str("store_name"),
            status = req.Str("status_name"),
            requiredDate = req.DateText("required_date"),
            note = string.IsNullOrWhiteSpace(reason) ? null : reason,
            lines
        });
    }

    /// <summary>1.5.4 Approve or reject a request: POST /api/v1/ingredient-requests/{id}/decision</summary>
    [HttpPost("api/v1/ingredient-requests/{id:int}/decision")]
    public async Task<IActionResult> Decision(int id)
    {
        // Role check BEFORE existence lookup so unauthorized roles get 403, not 404
        if (!User.IsGlobal && !User.IsCentralKitchenManager)
            return Error(403, "Only the central kitchen manager or a global role may decide requests.");

        var body = await Validate.ReadJsonObjectAsync(Request);
        var action = Validate.GetRequiredString(body, "action").ToUpperInvariant();
        if (action is not ("APPROVE" or "REJECT"))
            return Error(400, "action must be APPROVE or REJECT.");

        var reason = Validate.GetOptionalString(body, "reason")?.Trim();
        if (action == "REJECT")
        {
            if (string.IsNullOrWhiteSpace(reason) || reason.Length < 5 || reason.Length > 200)
                return Error(400, "reason is required when rejecting and must be 5 to 200 characters.");
        }
        else if (reason != null && reason.Length > 200)
        {
            return Error(400, "reason must not exceed 200 characters.");
        }

        var result = Db.Transaction((conn, tx) =>
        {
            Db.AppLock(conn, tx, $"REQ:{id}");

            var req = Db.First(conn, tx, @"
SELECT r.id, r.req_no, r.status_detail_id, st.name AS status_name
FROM pur_requisition r WITH (UPDLOCK, HOLDLOCK)
JOIN dim_status_detail st ON st.id = r.status_detail_id
WHERE r.id = @1", id);

            if (req == null)
                throw new ApiException(404, $"Ingredient request {id} does not exist.");

            if (req.Int("status_detail_id") != 2)
                throw new ApiException(409, "Ingredient request is not in Submitted status.");

            var now = DateTime.Now;
            var newStatusId = action == "APPROVE" ? 3 : 4;
            var newStatusName = action == "APPROVE" ? "Approved" : "Rejected";
            var auditAction = action == "APPROVE" ? "REQUEST_APPROVE" : "REQUEST_REJECT";

            Db.NonQuery(conn, tx,
                "UPDATE pur_requisition SET status_detail_id = @1 WHERE id = @2",
                newStatusId, id);

            Db.WriteAudit(
                conn, tx,
                User.EmployeeId,
                auditAction,
                "pur_requisition",
                id,
                new { status = "Submitted" },
                new { status = newStatusName },
                reason,
                now);

            return new
            {
                requestId = id,
                requestNo = req.Str("req_no"),
                status = newStatusName,
                decidedAt = Validate.FormatDateTime(now),
                decidedBy = User.EmployeeNo,
                reason
            };
        });

        return Ok(result);
    }

    /// <summary>1.5.5 Issue an approved request: POST /api/v1/ingredient-requests/{id}/issue</summary>
    [HttpPost("api/v1/ingredient-requests/{id:int}/issue")]
    public async Task<IActionResult> Issue(int id)
    {
        var idemKey = Idempotency.RequireKey(Request);
        var body = await Validate.ReadJsonObjectAsync(Request);

        // Role check BEFORE existence lookup
        if (!User.IsGlobal && !User.IsCentralKitchenManager)
            return Error(403, "Only the central kitchen manager or a global role may issue requests.");

        var canonical = Idempotency.CanonicalizeJson(body);

        return Idempotency.Run($"ingredient-requests:issue:{id}", User.UserId, idemKey, canonical, 200, () =>
        {
            return Db.Transaction((conn, tx) =>
            {
                Db.AppLock(conn, tx, "ISSUE:CENTRAL_WH");
                Db.AppLock(conn, tx, $"REQ:{id}");

                var req = Db.First(conn, tx, @"
SELECT r.id, r.req_no, r.store_id, r.requested_by, r.status_detail_id
FROM pur_requisition r WITH (UPDLOCK, HOLDLOCK)
WHERE r.id = @1", id);

                if (req == null)
                    throw new ApiException(404, $"Ingredient request {id} does not exist.");

                if (req.Int("status_detail_id") != 3)
                    throw new ApiException(409, "Ingredient request must be in Approved status to issue.");

                var centralWh = Db.First(conn, tx, @"
SELECT TOP 1 w.id
FROM inv_warehouse_main w
JOIN dim_type_detail t ON t.id = w.warehouse_type_detail_id
WHERE t.code = 'TYPE_WAREHOUSE_CENTRAL' AND w.is_active = 1
ORDER BY w.id ASC");

                if (centralWh == null)
                    throw new ApiException(500, "Central kitchen warehouse is not configured.");

                var centralWhId = centralWh.Int("id");
                var now = DateTime.Now;
                var businessDate = now.Date;

                var lines = Db.Rows(conn, tx, @"
SELECT rl.id, rl.ingredient_id, i.ingredient_code, rl.qty, rl.unit_detail_id
FROM pur_requisition_line rl
JOIN md_ingredient_main i ON i.id = rl.ingredient_id
WHERE rl.requisition_id = @1
ORDER BY rl.id ASC", id);

                var allLots = FefoHelper.EvaluateWarehouseLots(conn, tx, centralWhId, null, businessDate, lockBalances: true);
                var usableByIng = allLots
                    .Where(l => l.Usable)
                    .GroupBy(l => l.IngredientId)
                    .ToDictionary(g => g.Key, g => g.ToList());

                var remainingByLot = allLots.ToDictionary(l => l.LotId, l => l.AvailableQty);
                var onHandByLot = allLots.ToDictionary(l => l.LotId, l => l.OnHandQty);
                var reservedByLot = allLots.ToDictionary(l => l.LotId, l => l.ReservedQty);

                var shortages = new List<object>();
                var plannedAllocs = new List<(int IngId, string IngCode, int UnitId, int LotId, string LotNo, decimal Qty)>();

                foreach (var line in lines)
                {
                    var ingId = line.Int("ingredient_id");
                    var ingCode = line.Str("ingredient_code");
                    var unitId = line.Int("unit_detail_id");
                    var needed = line.Dec("qty");

                    var lots = usableByIng.TryGetValue(ingId, out var found) ? found : new List<FefoHelper.EvaluatedLot>();
                    var totalIssuable = lots.Sum(l => remainingByLot[l.LotId]);

                    if (totalIssuable < needed)
                    {
                        shortages.Add(new
                        {
                            ingredientCode = ingCode,
                            requestedQty = needed,
                            issuableQty = totalIssuable
                        });
                        continue;
                    }

                    var rem = needed;
                    foreach (var lot in lots)
                    {
                        if (rem <= 0m) break;
                        var canTake = remainingByLot[lot.LotId];
                        if (canTake <= 0m) continue;

                        var take = Math.Min(rem, canTake);
                        remainingByLot[lot.LotId] -= take;
                        rem -= take;
                        plannedAllocs.Add((ingId, ingCode, unitId, lot.LotId, lot.LotNo, take));
                    }
                }

                if (shortages.Count > 0)
                    throw new ApiException(422, "Insufficient usable stock in central kitchen warehouse.", new { shortages });

                var reqNo = req.Str("req_no");
                var issueOrderId = Convert.ToInt32(Db.Scalar(conn, tx, @"
INSERT INTO inv_issue_order (issue_no, store_id, requested_by, status_detail_id, issued_by, issued_at)
OUTPUT INSERTED.id
VALUES (@1, @2, @3, 5, @4, @5)",
                    reqNo, req.Int("store_id"), req.Int("requested_by"), User.EmployeeId, now));

                foreach (var alloc in plannedAllocs)
                {
                    Db.NonQuery(conn, tx, @"
INSERT INTO inv_issue_line (issue_id, ingredient_id, lot_id, requested_qty, issued_qty, unit_detail_id)
VALUES (@1, @2, @3, @4, @5, @6)",
                        issueOrderId, alloc.IngId, alloc.LotId, alloc.Qty, alloc.Qty, alloc.UnitId);

                    var newOnHand = onHandByLot[alloc.LotId] - alloc.Qty;
                    var newAvail = Math.Max(0m, newOnHand - reservedByLot[alloc.LotId]);
                    onHandByLot[alloc.LotId] = newOnHand;

                    Db.NonQuery(conn, tx, @"
UPDATE inv_stock_balance
SET on_hand_qty = @1, available_qty = @2, updated_at = @3
WHERE lot_id = @4 AND warehouse_id = @5",
                        newOnHand, newAvail, now, alloc.LotId, centralWhId);

                    var trxNo = Db.NextTransactionNo(conn, tx);
                    Db.NonQuery(conn, tx, @"
INSERT INTO inv_transaction (transaction_no, lot_id, warehouse_id, transaction_type_detail_id, qty_delta, balance_after, reference_type, reference_id, employee_id, created_at)
VALUES (@1, @2, @3, 11, @4, @5, 'ISSUE_ORDER', @6, @7, @8)",
                        trxNo, alloc.LotId, centralWhId, -alloc.Qty, newOnHand, issueOrderId, User.EmployeeId, now);
                }

                Db.NonQuery(conn, tx, "UPDATE pur_requisition SET status_detail_id = 5 WHERE id = @1", id);

                return new
                {
                    requestId = id,
                    requestNo = reqNo,
                    status = "Completed",
                    issuedAt = Validate.FormatDateTime(now),
                    allocations = plannedAllocs.Select(a => new
                    {
                        ingredientCode = a.IngCode,
                        lotNo = a.LotNo,
                        quantity = a.Qty,
                        remainingQty = 0m
                    }).ToList()
                };
            });
        });
    }
}
