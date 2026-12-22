using Microsoft.AspNetCore.Mvc;

namespace ServerS1.Controllers;

[ApiController]
public sealed class MaterialIssuesController : ApiControllerBase
{
    /// <summary>1.6.2 创建领料申请：POST /api/v1/material-issues</summary>
    [HttpPost("api/v1/material-issues")]
    public IActionResult Create([FromBody] CreateMaterialIssueRequest? req)
    {
        if (req == null || !req.WorkOrderId.HasValue || req.Lines == null || req.Lines.Count == 0)
            return Error(400, "workOrderId and non-empty lines are required.");

        var parsedLines = new List<(int MaterialId, string LotNo, decimal Qty)>();
        var dupCheck = new HashSet<string>(StringComparer.Ordinal);
        foreach (var l in req.Lines)
        {
            if (!l.MaterialId.HasValue || string.IsNullOrWhiteSpace(l.LotNo) || !l.Qty.HasValue)
                return Error(400, "Each line requires materialId, lotNo and qty.");
            if (l.Qty.Value <= 0 || !Validate.HasAtMostFourDecimals(l.Qty.Value))
                return Error(400, "Line qty must be > 0 with at most 4 decimal places.");

            var lotNo = l.LotNo.Trim();
            if (!dupCheck.Add($"{l.MaterialId.Value}|{lotNo}"))
                return Error(422, $"Duplicate material {l.MaterialId.Value} and lot {lotNo}.");

            parsedLines.Add((l.MaterialId.Value, lotNo, l.Qty.Value));
        }

        var body = Db.Transaction((conn, tx) =>
        {
            var woId = req.WorkOrderId!.Value;
            var wo = Db.First(conn, tx, @"
SELECT wo.id, wo.order_no, wo.workshop_id, wo.line_id, wo.snapshot_bom_id, wo.planned_qty, st.code AS status_code
FROM wo_work_order wo WITH (UPDLOCK, HOLDLOCK)
JOIN dim_work_order_status st ON st.id = wo.status_id
WHERE wo.id = @1 AND wo.is_deleted = 0", woId);
            if (wo == null) throw new ApiException(404, "Work order not found.");
            EnsureWorkOrderInScope(wo);

            bool roleOk = User.IsAdmin
                || (User.RoleCode == "OPERATOR" && wo.Int("line_id") == (User.LineId ?? 0))
                || ((User.RoleCode == "SUPERVISOR" || User.RoleCode == "WAREHOUSE") && wo.Int("workshop_id") == User.WorkshopId);
            if (!roleOk)
                throw new ApiException(403, "Role is not permitted to create material requisitions for this work order.");

            if (wo.Str("status_code") != "STARTED")
                throw new ApiException(409, $"Work order must be STARTED (current: {wo.Str("status_code")}).");

            var bd = User.BusinessDate(DateTime.Now);
            var snapshotMats = FefoHelper.GetSnapshotMaterials(conn, tx, woId, wo.Int("snapshot_bom_id"), wo.Dec("planned_qty"))
                .ToDictionary(m => m.MaterialId);

            // 其他未完成领料单的未发申请量
            var openPending = Db.Rows(conn, tx, @"
SELECT il.material_id,
       SUM(CASE WHEN il.requested_qty > il.issued_qty THEN il.requested_qty - il.issued_qty ELSE 0 END) AS pending_qty
FROM inv_issue_line il
JOIN inv_issue_order io ON io.id = il.issue_order_id
JOIN dim_issue_status st ON st.id = io.status_id
WHERE io.work_order_id = @1 AND st.code IN ('DRAFT', 'REQUESTED', 'PARTIAL')
GROUP BY il.material_id", woId).ToDictionary(r => r.Int("material_id"), r => r.Dec("pending_qty"));

            var reqSumByMat = new Dictionary<int, decimal>();
            var resolved = new List<(FefoHelper.SnapshotMaterial Mat, int LotId, string LotNo, decimal Qty)>();

            foreach (var (matId, lotNo, qty) in parsedLines)
            {
                if (!snapshotMats.TryGetValue(matId, out var mat))
                    throw new ApiException(422, $"Material {matId} is not in the work order's snapshot BOM.");

                var lotRow = Db.First(conn, tx,
                    "SELECT id, material_id FROM inv_material_lot WHERE lot_no = @1 AND is_deleted = 0", lotNo);
                if (lotRow == null) throw new ApiException(404, $"Material lot '{lotNo}' not found.");
                if (lotRow.Int("material_id") != matId)
                    throw new ApiException(422, $"Material lot '{lotNo}' does not belong to material {matId}.");

                var eval = FefoHelper.EvaluateSingleLot(conn, tx, lotRow.Int("id"), bd);
                if (eval == null) throw new ApiException(404, $"Material lot '{lotNo}' not found.");
                if (!eval.Eligible)
                    throw new ApiException(422, $"Material lot '{lotNo}' is unavailable ({eval.IneligibleReason}).");

                reqSumByMat[matId] = reqSumByMat.GetValueOrDefault(matId) + qty;
                resolved.Add((mat, lotRow.Int("id"), lotNo, qty));
            }

            foreach (var (matId, added) in reqSumByMat)
            {
                var mat = snapshotMats[matId];
                var availReq = Math.Max(0m, mat.RequiredQty - mat.IssuedQty - openPending.GetValueOrDefault(matId));
                if (added > availReq)
                    throw new ApiException(422,
                        $"Requested quantity ({added}) for {mat.MaterialCode} exceeds remaining requirement ({availReq}).",
                        new { remainingQty = availReq });
            }

            var reqStatus = Db.First(conn, tx, "SELECT id, code, name FROM dim_issue_status WHERE code = 'REQUESTED'")!;
            var issueNo = Db.NextDailyNo(conn, tx, "inv_issue_order", "issue_no", "IO", bd);

            var issueId = Convert.ToInt32(Db.Scalar(conn, tx, @"
INSERT INTO inv_issue_order (issue_no, work_order_id, status_id, requested_by, issued_by, issued_at)
OUTPUT INSERTED.id
VALUES (@1, @2, @3, @4, NULL, NULL)",
                issueNo, woId, reqStatus.Int("id"), User.EmployeeId));

            var respLines = new List<object>();
            foreach (var r in resolved)
            {
                var lineId = Convert.ToInt32(Db.Scalar(conn, tx, @"
INSERT INTO inv_issue_line (issue_order_id, material_id, lot_id, requested_qty, issued_qty, unit_id, unit_price, amount)
OUTPUT INSERTED.id
VALUES (@1, @2, @3, @4, 0, @5, NULL, NULL)",
                    issueId, r.Mat.MaterialId, r.LotId, r.Qty, r.Mat.UnitId));

                respLines.Add(new
                {
                    lineId,
                    materialId = r.Mat.MaterialId,
                    materialCode = r.Mat.MaterialCode,
                    lotNo = r.LotNo,
                    requestedQty = r.Qty,
                    issuedQty = 0m,
                    unit = new { code = r.Mat.UnitCode, name = r.Mat.UnitName }
                });
            }

            return (object)new
            {
                issueId,
                issueNo,
                workOrderId = woId,
                status = new { code = reqStatus.Str("code"), name = reqStatus.Str("name") },
                requestedBy = new { employeeId = User.EmployeeId, employeeNo = User.EmployeeNo, name = User.Name },
                lines = respLines
            };
        });

        return new ObjectResult(body) { StatusCode = 201 };
    }

    /// <summary>1.6.3 仓库发料：POST /api/v1/material-issues/{id}/issue</summary>
    [HttpPost("api/v1/material-issues/{id:int}/issue")]
    public IActionResult Issue(int id, [FromBody] WarehouseIssueRequest? req)
    {
        var idemKey = Idempotency.RequireKey(Request);

        if (req == null || req.Lines == null || req.Lines.Count == 0)
            return Error(400, "lines must be a non-empty array.");

        foreach (var l in req.Lines)
        {
            if (!l.LineId.HasValue || !l.IssuedQty.HasValue)
                return Error(400, "Each line requires lineId and issuedQty.");
            if (l.IssuedQty.Value <= 0 || !Validate.HasAtMostFourDecimals(l.IssuedQty.Value))
                return Error(422, "issuedQty must be > 0 with at most 4 decimal places.");
        }

        return Idempotency.Run($"ISSUE:{id}", User.UserId, idemKey, req, 200, () =>
        {
            return Db.Transaction((conn, tx) =>
            {
                var order = Db.First(conn, tx, @"
SELECT io.id, io.issue_no, io.work_order_id, st.code AS status_code, wo.workshop_id
FROM inv_issue_order io WITH (UPDLOCK, HOLDLOCK)
JOIN dim_issue_status st ON st.id = io.status_id
JOIN wo_work_order wo    ON wo.id = io.work_order_id
WHERE io.id = @1 AND wo.is_deleted = 0", id);
                if (order == null) throw new ApiException(404, "Material issue order not found.");

                if (!User.InRole("WAREHOUSE") || (!User.IsAdmin && order.Int("workshop_id") != User.WorkshopId))
                    throw new ApiException(403, "Only the workshop warehouse keeper or an administrator may issue materials.");

                var curStatus = order.Str("status_code");
                if (curStatus != "REQUESTED" && curStatus != "PARTIAL")
                    throw new ApiException(409, $"Requisition status is {curStatus}, issuing is not allowed.");

                var orderLines = Db.Rows(conn, tx, @"
SELECT il.id, il.material_id, il.lot_id, il.requested_qty, il.issued_qty, il.unit_id, l.lot_no
FROM inv_issue_line il WITH (UPDLOCK, HOLDLOCK)
JOIN inv_material_lot l ON l.id = il.lot_id
WHERE il.issue_order_id = @1", id).ToDictionary(r => r.Int("id"));

                var outTypeId = Convert.ToInt32(Db.Scalar(conn, tx, "SELECT id FROM dim_transaction_type WHERE code = 'OUT'"));
                var now = DateTime.Now;
                var bd = User.BusinessDate(now);
                var woId = order.Int("work_order_id");

                var issuedByLine = orderLines.ToDictionary(kv => kv.Key, kv => kv.Value.Dec("issued_qty"));
                var respLines = new List<object>();

                foreach (var item in req.Lines!)
                {
                    var lineId = item.LineId!.Value;
                    var qty = item.IssuedQty!.Value;

                    if (!orderLines.TryGetValue(lineId, out var ol))
                        throw new ApiException(422, $"Issue line {lineId} does not belong to requisition {id}.");

                    var remainIssuable = ol.Dec("requested_qty") - issuedByLine[lineId];
                    if (qty > remainIssuable)
                        throw new ApiException(422, $"Issued quantity ({qty}) exceeds remaining issuable ({remainIssuable}).");

                    var lotId = ol.Int("lot_id");
                    var matId = ol.Int("material_id");
                    var unitId = ol.Int("unit_id");
                    var lotNo = ol.Str("lot_no");

                    // 发料时重新校验批次可用性
                    var eval = FefoHelper.EvaluateSingleLot(conn, tx, lotId, bd);
                    if (eval == null) throw new ApiException(404, $"Material lot '{lotNo}' not found.");
                    if (!eval.Eligible)
                        throw new ApiException(422, $"Material lot '{lotNo}' is unavailable ({eval.IneligibleReason}).");

                    var balances = Db.Rows(conn, tx, @"
SELECT id, warehouse_id, location_id, on_hand_qty, reserved_qty, version
FROM inv_stock_balance WITH (UPDLOCK, ROWLOCK)
WHERE lot_id = @1 ORDER BY id ASC", lotId);

                    var totalAvail = balances.Sum(b => Math.Max(0m, b.Dec("on_hand_qty") - b.Dec("reserved_qty")));
                    if (qty > totalAvail)
                        throw new ApiException(422, $"Insufficient stock for lot '{lotNo}' (available: {totalAvail}).");

                    decimal toDeduct = qty;
                    var txItems = new List<object>();
                    foreach (var b in balances)
                    {
                        if (toDeduct <= 0) break;
                        var onHand = b.Dec("on_hand_qty");
                        var avail = Math.Max(0m, onHand - b.Dec("reserved_qty"));
                        if (avail <= 0) continue;

                        var take = Math.Min(toDeduct, avail);
                        var newOnHand = onHand - take;
                        var updated = Db.NonQuery(conn, tx, @"
UPDATE inv_stock_balance SET on_hand_qty = @1, version = version + 1
WHERE id = @2 AND version = @3 AND on_hand_qty >= @4",
                            newOnHand, b.Int("id"), b.Int("version"), take);
                        if (updated != 1)
                            throw new ApiException(409, "Stock was concurrently modified.");

                        var txNo = Db.NextDailyNo(conn, tx, "inv_transaction", "transaction_no", "TX", bd);
                        Db.NonQuery(conn, tx, @"
INSERT INTO inv_transaction
    (transaction_no, transaction_type_id, material_id, lot_id, warehouse_id, location_id,
     qty_delta, unit_id, business_type, business_id, transaction_time, operator_id, reversal_of_id, is_reversed)
VALUES (@1, @2, @3, @4, @5, @6, @7, @8, 'ISSUE', @9, @10, @11, NULL, 0)",
                            txNo, outTypeId, matId, lotId, b.Int("warehouse_id"), b.Int("location_id"),
                            -take, unitId, id, now, User.EmployeeId);

                        toDeduct -= take;
                        txItems.Add(new { transactionNo = txNo, qtyDelta = -take, balanceAfter = newOnHand });
                    }

                    issuedByLine[lineId] += qty;
                    Db.NonQuery(conn, tx, "UPDATE inv_issue_line SET issued_qty = @1 WHERE id = @2", issuedByLine[lineId], lineId);
                    Db.NonQuery(conn, tx,
                        "UPDATE wo_work_order_material SET issued_qty = issued_qty + @1 WHERE work_order_id = @2 AND material_id = @3",
                        qty, woId, matId);

                    respLines.Add(new
                    {
                        lineId,
                        lotNo,
                        issuedQty = issuedByLine[lineId],
                        transactions = txItems
                    });
                }

                bool allIssued = orderLines.Values.All(l => issuedByLine[l.Int("id")] >= l.Dec("requested_qty"));
                var newSt = Db.First(conn, tx, "SELECT id, code, name FROM dim_issue_status WHERE code = @1",
                    allIssued ? "ISSUED" : "PARTIAL")!;

                Db.NonQuery(conn, tx,
                    "UPDATE inv_issue_order SET status_id = @1, issued_by = @2, issued_at = @3 WHERE id = @4",
                    newSt.Int("id"), User.EmployeeId, now, id);

                return (object)new
                {
                    issueId = id,
                    issueNo = order.Str("issue_no"),
                    status = new { code = newSt.Str("code"), name = newSt.Str("name") },
                    issuedAt = now,
                    lines = respLines
                };
            });
        });
    }
}
