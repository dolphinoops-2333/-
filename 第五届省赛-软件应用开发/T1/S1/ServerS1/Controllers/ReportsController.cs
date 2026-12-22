using Microsoft.AspNetCore.Mvc;

namespace ServerS1.Controllers;

[ApiController]
public sealed class ReportsController : ApiControllerBase
{
    /// <summary>1.5.1 提交报工：POST /api/v1/work-orders/{id}/reports</summary>
    [HttpPost("api/v1/work-orders/{id:int}/reports")]
    public IActionResult Submit(int id, [FromBody] SubmitReportRequest? req)
    {
        var idemKey = Idempotency.RequireKey(Request);

        if (req == null || !req.OperationId.HasValue || !req.BatchId.HasValue || !req.WorkstationId.HasValue
            || !req.GoodQty.HasValue || !req.ReworkQty.HasValue || !req.ScrapQty.HasValue)
            return Error(400, "operationId, batchId, workstationId, goodQty, reworkQty and scrapQty are required.");

        return Idempotency.Run($"REPORT:{id}", User.UserId, idemKey, req, 201, () =>
        {
            return Db.Transaction((conn, tx) =>
            {
                // 如果数据库已存在该幂等键（进程重启场景）返回 409
                if (Db.Scalar(conn, tx, "SELECT id FROM pr_report WHERE idempotency_key = @1", idemKey) != null)
                    throw new ApiException(409, "Idempotency-Key already exists with a different or prior request.");

                // 1. 锁定工单并校验权限与状态
                var wo = Db.First(conn, tx, @"
SELECT wo.id, wo.order_no, wo.planned_qty, wo.unit_id, wo.workshop_id, wo.line_id,
       wo.snapshot_bom_id, wo.status_id, st.code AS status_code, st.name AS status_name,
       p.shelf_life_days
FROM wo_work_order wo WITH (UPDLOCK, HOLDLOCK)
JOIN dim_work_order_status st ON st.id = wo.status_id
JOIN md_product p             ON p.id = wo.product_id
WHERE wo.id = @1 AND wo.is_deleted = 0", id);

                if (wo == null) throw new ApiException(404, "Work order not found.");
                EnsureWorkOrderInScope(wo);

                if (!User.InRole("OPERATOR") || (!User.IsAdmin && wo.Int("line_id") != (User.LineId ?? 0)))
                    throw new ApiException(403, "Only an operator of this line or an administrator may submit reports.");

                if (wo.Str("status_code") != "STARTED")
                    throw new ApiException(409, $"Work order status is {wo.Str("status_code")}, must be STARTED.");

                // 2. 校验数量合法性（不得静默四舍五入）
                decimal goodQty = req.GoodQty!.Value;
                decimal reworkQty = req.ReworkQty!.Value;
                decimal scrapQty = req.ScrapQty!.Value;

                if (goodQty < 0 || reworkQty < 0 || scrapQty < 0)
                    throw new ApiException(422, "Quantities must not be negative.");
                if (goodQty == 0 && reworkQty == 0 && scrapQty == 0)
                    throw new ApiException(422, "At least one quantity must be greater than 0.");
                if (!Validate.HasAtMostFourDecimals(goodQty) || !Validate.HasAtMostFourDecimals(reworkQty) || !Validate.HasAtMostFourDecimals(scrapQty))
                    throw new ApiException(422, "Quantities may keep at most 4 decimal places.");

                // 3. 锁定并校验批次
                var batchId = req.BatchId!.Value;
                var batch = Db.First(conn, tx, @"
SELECT b.id, b.work_order_id, b.batch_no, b.planned_qty, b.good_qty, b.rework_qty, b.scrap_qty,
       b.status_id, bs.code AS status_code, bs.is_open, bs.is_released, bs.is_frozen
FROM wo_work_order_batch b WITH (UPDLOCK, HOLDLOCK)
JOIN dim_batch_status bs ON bs.id = b.status_id
WHERE b.id = @1 AND b.is_deleted = 0", batchId);

                if (batch == null) throw new ApiException(404, "Batch not found.");
                if (batch.Int("work_order_id") != id)
                    throw new ApiException(422, "Batch does not belong to this work order.");
                if (!batch.Bool("is_open") || batch.Bool("is_released") || batch.Bool("is_frozen") || batch.Str("status_code") == "QC_PENDING")
                    throw new ApiException(422, $"Batch {batch.Str("batch_no")} is in status {batch.Str("status_code")} and not allowed for production.");

                // 4. 锁定并校验工序
                var opId = req.OperationId!.Value;
                var op = Db.First(conn, tx, @"
SELECT o.id, o.work_order_id, o.process_id, o.planned_qty,
       o.reported_good_qty, o.reported_rework_qty, o.reported_scrap_qty,
       os.code AS status_code, os.name AS status_name
FROM wo_work_order_operation o WITH (UPDLOCK, HOLDLOCK)
JOIN dim_operation_status os ON os.id = o.status_id
WHERE o.id = @1", opId);

                if (op == null) throw new ApiException(404, "Operation not found.");
                if (op.Int("work_order_id") != id)
                    throw new ApiException(422, "Operation does not belong to this work order.");
                if (op.Str("status_code") == "COMPLETED")
                    throw new ApiException(409, "Operation is already COMPLETED.");

                // 5. 校验工位属于工单产线且属于操作工产线
                var wsId = req.WorkstationId!.Value;
                var ws = Db.First(conn, tx, "SELECT id, line_id FROM org_workstation WHERE id = @1", wsId);
                if (ws == null || ws.Int("line_id") != wo.Int("line_id") || (!User.IsAdmin && User.LineId != ws.Int("line_id")))
                    throw new ApiException(422, "Workstation does not belong to the work order's and operator's production line.");

                // 6. 校验操作工技能认证：有记录但未认证拒绝 422；无记录不阻断
                var skill = Db.First(conn, tx,
                    "SELECT certified_flag FROM md_employee_skill WHERE employee_id = @1 AND process_id = @2",
                    User.EmployeeId, op.Int("process_id"));
                if (skill != null && !skill.Bool("certified_flag"))
                    throw new ApiException(422, "Operator is not certified for this operation.");

                // 7. 未闭环返工 FIFO 核销
                var openReworks = Db.Rows(conn, tx, @"
SELECT r.id, r.rework_qty
FROM pr_rework_record r WITH (UPDLOCK, HOLDLOCK)
JOIN dim_qc_result qr ON qr.id = r.result_status_id
WHERE r.source_batch_id = @1 AND r.process_id = @2 AND qr.code = 'REWORK'
ORDER BY r.id ASC", batchId, op.Int("process_id"));

                decimal opPlanned = op.Dec("planned_qty");
                decimal opGood = op.Dec("reported_good_qty");
                decimal opRework = op.Dec("reported_rework_qty");
                decimal opScrap = op.Dec("reported_scrap_qty");

                decimal batchGood = batch.Dec("good_qty");
                decimal batchRework = batch.Dec("rework_qty");
                decimal batchScrap = batch.Dec("scrap_qty");

                decimal openReworkTotal = openReworks.Sum(r => r.Dec("rework_qty"));
                decimal maxNettable = Math.Min(openReworkTotal, Math.Min(opRework, batchRework));

                decimal netGood = Math.Min(goodQty, maxNettable);
                decimal netScrap = Math.Min(scrapQty, maxNettable - netGood);
                decimal totalNetted = netGood + netScrap;

                decimal newPlanUsage = (goodQty - netGood) + reworkQty + (scrapQty - netScrap);

                // 8. 校验工序与工单剩余可报量
                decimal opRemainBefore = opPlanned - (opGood + opRework + opScrap);
                if (newPlanUsage > opRemainBefore)
                    throw new ApiException(422, "Reported quantity exceeds operation remaining quantity.",
                        new { remainingQty = Math.Max(0m, opRemainBefore) });

                var woSum = Db.First(conn, tx, @"
SELECT ISNULL(SUM(good_qty), 0) AS g, ISNULL(SUM(rework_qty), 0) AS r, ISNULL(SUM(scrap_qty), 0) AS s
FROM wo_work_order_batch WHERE work_order_id = @1 AND is_deleted = 0", id)!;
                decimal woPlanned = wo.Dec("planned_qty");
                decimal woRemainBefore = woPlanned - (woSum.Dec("g") + woSum.Dec("r") + woSum.Dec("s"));
                if (newPlanUsage > woRemainBefore)
                    throw new ApiException(422, "Reported quantity exceeds work order remaining quantity.",
                        new { remainingQty = Math.Max(0m, woRemainBefore) });

                // 9. 校验耗料批次（已发给该工单、未超过已发未耗、属于快照 BOM；不扣库存）
                var validatedLots = new List<(int LotId, int UnitId, decimal Qty)>();
                if (req.MaterialLots != null && req.MaterialLots.Count > 0)
                {
                    var bomMatIds = FefoHelper.GetSnapshotMaterials(conn, tx, id, wo.Int("snapshot_bom_id"), woPlanned)
                        .Select(m => m.MaterialId).ToHashSet();
                    var sumByLot = new Dictionary<int, decimal>();

                    foreach (var ml in req.MaterialLots)
                    {
                        if (string.IsNullOrWhiteSpace(ml.LotNo) || !ml.Qty.HasValue)
                            throw new ApiException(400, "materialLots items require lotNo and qty.");
                        var q = ml.Qty.Value;
                        if (q <= 0 || !Validate.HasAtMostFourDecimals(q))
                            throw new ApiException(422, $"Invalid material consumption qty for lot {ml.LotNo}.");

                        var lot = Db.First(conn, tx,
                            "SELECT id, material_id, unit_id FROM inv_material_lot WHERE lot_no = @1 AND is_deleted = 0",
                            ml.LotNo.Trim());
                        if (lot == null) throw new ApiException(404, $"Material lot '{ml.LotNo}' not found.");
                        if (!bomMatIds.Contains(lot.Int("material_id")))
                            throw new ApiException(422, $"Material lot '{ml.LotNo}' is not in the work order's snapshot BOM.");

                        var lid = lot.Int("id");
                        sumByLot[lid] = sumByLot.GetValueOrDefault(lid) + q;
                        validatedLots.Add((lid, lot.Int("unit_id"), q));
                    }

                    foreach (var (lid, reqConsume) in sumByLot)
                    {
                        var issued = Convert.ToDecimal(Db.Scalar(conn, tx, @"
SELECT ISNULL(SUM(il.issued_qty), 0)
FROM inv_issue_line il
JOIN inv_issue_order io ON io.id = il.issue_order_id
WHERE io.work_order_id = @1 AND il.lot_id = @2", id, lid) ?? 0m);
                        if (issued <= 0)
                            throw new ApiException(422, "Material lot was not issued to this work order.");

                        var consumed = Convert.ToDecimal(Db.Scalar(conn, tx, @"
SELECT ISNULL(SUM(mc.qty), 0)
FROM wo_material_consumption mc
JOIN wo_work_order_batch b ON b.id = mc.batch_id
WHERE b.work_order_id = @1 AND mc.material_lot_id = @2", id, lid) ?? 0m);
                        if (reqConsume > issued - consumed)
                            throw new ApiException(422, "Material consumption exceeds issued-but-unconsumed quantity.",
                                new { remainingQty = Math.Max(0m, issued - consumed) });
                    }
                }

                // 10. 写 pr_report 与 pr_report_line
                var reportTime = req.ReportTime ?? DateTime.Now;
                var businessDate = User.BusinessDate(reportTime);
                var reportNo = Db.NextDailyNo(conn, tx, "pr_report", "report_no", "R", businessDate);
                var postedStatusId = Convert.ToInt32(Db.Scalar(conn, tx, "SELECT id FROM dim_report_status WHERE code = 'POSTED'"));

                var reportId = Convert.ToInt32(Db.Scalar(conn, tx, @"
INSERT INTO pr_report
    (report_no, work_order_id, operation_id, batch_id, workstation_id, employee_id, shift_id,
     report_time, business_date, status_id, idempotency_key, is_reversed, reversal_of_id)
OUTPUT INSERTED.id
VALUES (@1, @2, @3, @4, @5, @6, @7, @8, @9, @10, @11, 0, NULL)",
                    reportNo, id, opId, batchId, wsId, User.EmployeeId, User.ShiftId,
                    reportTime, businessDate, postedStatusId, idemKey));

                var qtyTypes = Db.Rows(conn, tx, "SELECT code, id FROM dim_report_qty_type")
                    .ToDictionary(r => r.Str("code"), r => r.Int("id"));
                var unitId = wo.Int("unit_id");

                if (goodQty > 0)
                    Db.NonQuery(conn, tx,
                        "INSERT INTO pr_report_line (report_id, qty_type_id, qty, unit_id, defect_category_id, reason_code) VALUES (@1, @2, @3, @4, NULL, @5)",
                        reportId, qtyTypes["GOOD"], goodQty, unitId, netGood > 0 ? "REWORK_NET" : null);
                if (reworkQty > 0)
                    Db.NonQuery(conn, tx,
                        "INSERT INTO pr_report_line (report_id, qty_type_id, qty, unit_id, defect_category_id, reason_code) VALUES (@1, @2, @3, @4, NULL, NULL)",
                        reportId, qtyTypes["REWORK"], reworkQty, unitId);
                if (scrapQty > 0)
                    Db.NonQuery(conn, tx,
                        "INSERT INTO pr_report_line (report_id, qty_type_id, qty, unit_id, defect_category_id, reason_code) VALUES (@1, @2, @3, @4, NULL, @5)",
                        reportId, qtyTypes["SCRAP"], scrapQty, unitId, netScrap > 0 ? "REWORK_NET" : null);

                // 11. 更新返工记录（FIFO 核销 + 新返工写入）
                var qcResults = Db.Rows(conn, tx, "SELECT code, id FROM dim_qc_result")
                    .ToDictionary(r => r.Str("code"), r => r.Int("id"));
                decimal remGood = netGood, remScrap = netScrap;
                foreach (var rw in openReworks)
                {
                    if (remGood <= 0 && remScrap <= 0) break;
                    var rwId = rw.Int("id");
                    var rwQty = rw.Dec("rework_qty");

                    if (remGood > 0)
                    {
                        var take = Math.Min(rwQty, remGood);
                        remGood -= take;
                        rwQty -= take;
                        if (rwQty == 0)
                            Db.NonQuery(conn, tx, "UPDATE pr_rework_record SET result_status_id = @1 WHERE id = @2", qcResults["PASS"], rwId);
                        else
                        {
                            Db.NonQuery(conn, tx, "UPDATE pr_rework_record SET rework_qty = @1 WHERE id = @2", rwQty, rwId);
                            Db.NonQuery(conn, tx, @"
INSERT INTO pr_rework_record (source_report_id, source_batch_id, target_batch_id, rework_qty, unit_id, process_id, result_status_id)
SELECT source_report_id, source_batch_id, target_batch_id, @1, unit_id, process_id, @2 FROM pr_rework_record WHERE id = @3",
                                take, qcResults["PASS"], rwId);
                        }
                    }

                    if (rwQty > 0 && remScrap > 0)
                    {
                        var take = Math.Min(rwQty, remScrap);
                        remScrap -= take;
                        rwQty -= take;
                        if (rwQty == 0)
                            Db.NonQuery(conn, tx, "UPDATE pr_rework_record SET result_status_id = @1 WHERE id = @2", qcResults["SCRAP"], rwId);
                        else
                        {
                            Db.NonQuery(conn, tx, "UPDATE pr_rework_record SET rework_qty = @1 WHERE id = @2", rwQty, rwId);
                            Db.NonQuery(conn, tx, @"
INSERT INTO pr_rework_record (source_report_id, source_batch_id, target_batch_id, rework_qty, unit_id, process_id, result_status_id)
SELECT source_report_id, source_batch_id, target_batch_id, @1, unit_id, process_id, @2 FROM pr_rework_record WHERE id = @3",
                                take, qcResults["SCRAP"], rwId);
                        }
                    }
                }

                if (reworkQty > 0)
                {
                    Db.NonQuery(conn, tx, @"
INSERT INTO pr_rework_record (source_report_id, source_batch_id, target_batch_id, rework_qty, unit_id, process_id, result_status_id)
VALUES (@1, @2, @2, @3, @4, @5, @6)",
                        reportId, batchId, reworkQty, unitId, op.Int("process_id"), qcResults["REWORK"]);
                }

                // 12. 写耗料追溯（不再扣库存）
                foreach (var (lid, uId, qty) in validatedLots)
                {
                    Db.NonQuery(conn, tx,
                        "INSERT INTO pr_report_material (report_id, material_lot_id, consume_qty, unit_id) VALUES (@1, @2, @3, @4)",
                        reportId, lid, qty, uId);
                    Db.NonQuery(conn, tx,
                        "INSERT INTO wo_material_consumption (batch_id, material_lot_id, issue_line_id, qty, unit_id, consumed_at) VALUES (@1, @2, NULL, @3, @4, @5)",
                        batchId, lid, qty, uId, reportTime);
                }

                // 13. 更新工序与批次累计量
                decimal finalOpGood = opGood + goodQty;
                decimal finalOpRework = opRework - totalNetted + reworkQty;
                decimal finalOpScrap = opScrap + scrapQty;
                decimal finalOpRemain = Math.Max(0m, opPlanned - (finalOpGood + finalOpRework + finalOpScrap));

                bool opDone = (finalOpGood + finalOpRework + finalOpScrap) >= opPlanned && finalOpRework <= 0m;
                var opSt = Db.First(conn, tx, "SELECT id, code, name FROM dim_operation_status WHERE code = @1",
                    opDone ? "COMPLETED" : "IN_PROGRESS")!;

                Db.NonQuery(conn, tx, @"
UPDATE wo_work_order_operation
SET reported_good_qty = @1, reported_rework_qty = @2, reported_scrap_qty = @3, status_id = @4
WHERE id = @5", finalOpGood, finalOpRework, finalOpScrap, opSt.Int("id"), opId);

                decimal finalBatchGood = batchGood + goodQty;
                decimal finalBatchRework = batchRework - totalNetted + reworkQty;
                decimal finalBatchScrap = batchScrap + scrapQty;
                var inProcBatchId = Convert.ToInt32(Db.Scalar(conn, tx, "SELECT id FROM dim_batch_status WHERE code = 'IN_PROCESS'"));
                var newBatchStatusId = batch.Str("status_code") == "PLANNED" ? inProcBatchId : batch.Int("status_id");

                Db.NonQuery(conn, tx, @"
UPDATE wo_work_order_batch
SET good_qty = @1, rework_qty = @2, scrap_qty = @3, status_id = @4
WHERE id = @5", finalBatchGood, finalBatchRework, finalBatchScrap, newBatchStatusId, batchId);

                // 14. 若所有非质检工序均已完成 → 工单自动转 QC_PENDING，达标批次转 QC_PENDING 并写生产时间与到期日
                var remainNonQc = Convert.ToInt32(Db.Scalar(conn, tx, @"
SELECT COUNT(*)
FROM wo_work_order_operation o
JOIN md_routing_step rs     ON rs.id = o.routing_step_id
JOIN dim_operation_status s ON s.id = o.status_id
WHERE o.work_order_id = @1 AND rs.is_qc_point = 0 AND s.code <> 'COMPLETED'", id) ?? 0);

                string woStatusCode = wo.Str("status_code");
                string woStatusName = wo.Str("status_name");

                if (remainNonQc == 0)
                {
                    var qcSt = Db.First(conn, tx, "SELECT id, code, name FROM dim_work_order_status WHERE code = 'QC_PENDING'")!;
                    woStatusCode = qcSt.Str("code");
                    woStatusName = qcSt.Str("name");

                    Db.NonQuery(conn, tx, "UPDATE wo_work_order SET status_id = @1 WHERE id = @2", qcSt.Int("id"), id);
                    var seq = Convert.ToInt32(Db.Scalar(conn, tx,
                        "SELECT ISNULL(MAX(seq_no), 0) + 1 FROM wo_work_order_status_history WHERE work_order_id = @1", id));
                    Db.NonQuery(conn, tx, @"
INSERT INTO wo_work_order_status_history
    (work_order_id, from_status_id, to_status_id, action_code, operator_id, action_time, reason, seq_no)
VALUES (@1, @2, @3, 'SUBMIT_QC', @4, @5, NULL, @6)",
                        id, wo.Int("status_id"), qcSt.Int("id"), User.EmployeeId, reportTime, seq);

                    var qcBatchId = Convert.ToInt32(Db.Scalar(conn, tx, "SELECT id FROM dim_batch_status WHERE code = 'QC_PENDING'"));
                    DateTime? expiryDt = wo.IntOrNull("shelf_life_days") is int sl ? reportTime.Date.AddDays(sl) : null;
                    Db.NonQuery(conn, tx, @"
UPDATE wo_work_order_batch
SET status_id = @1, produced_at = COALESCE(produced_at, @2), expiry_date = COALESCE(expiry_date, @3)
WHERE work_order_id = @4 AND is_deleted = 0 AND good_qty >= planned_qty",
                        qcBatchId, reportTime, expiryDt, id);
                }

                var latestWo = Db.First(conn, tx, @"
SELECT ISNULL(SUM(good_qty), 0) AS g, ISNULL(SUM(rework_qty), 0) AS r, ISNULL(SUM(scrap_qty), 0) AS s
FROM wo_work_order_batch WHERE work_order_id = @1 AND is_deleted = 0", id)!;

                return (object)new
                {
                    reportId,
                    reportNo,
                    idempotencyKey = idemKey,
                    businessDate = businessDate.ToString("yyyy-MM-dd"),
                    reportTime,
                    workOrder = new
                    {
                        id,
                        status = new { code = woStatusCode, name = woStatusName },
                        quantities = new
                        {
                            planned = woPlanned,
                            good = latestWo.Dec("g"),
                            rework = latestWo.Dec("r"),
                            scrap = latestWo.Dec("s"),
                            remaining = Math.Max(0m, woPlanned - latestWo.Dec("g") - latestWo.Dec("r") - latestWo.Dec("s"))
                        }
                    },
                    operation = new
                    {
                        id = opId,
                        reportedGoodQty = finalOpGood,
                        reportedReworkQty = finalOpRework,
                        reportedScrapQty = finalOpScrap,
                        remainingQty = finalOpRemain,
                        status = new { code = opSt.Str("code"), name = opSt.Str("name") }
                    },
                    batch = new
                    {
                        id = batchId,
                        batchNo = batch.Str("batch_no"),
                        goodQty = finalBatchGood,
                        reworkQty = finalBatchRework,
                        scrapQty = finalBatchScrap
                    }
                };
            });
        });
    }

    /// <summary>1.5.2 报工冲销：POST /api/v1/reports/{reportId}/reverse</summary>
    [HttpPost("api/v1/reports/{reportId:int}/reverse")]
    public IActionResult Reverse(int reportId, [FromBody] ReverseReportRequest? req)
    {
        var idemKey = Idempotency.RequireKey(Request);

        if (req == null || string.IsNullOrWhiteSpace(req.Reason))
            return Error(400, "reason is required.");
        var reason = req.Reason.Trim();
        if (reason.Length < 5 || reason.Length > 100)
            return Error(400, "reason must be between 5 and 100 characters.");

        return Idempotency.Run($"REVERSE:{reportId}", User.UserId, idemKey, req, 201, () =>
        {
            return Db.Transaction((conn, tx) =>
            {
                var orig = Db.First(conn, tx, @"
SELECT r.id, r.report_no, r.work_order_id, r.operation_id, r.batch_id, r.workstation_id,
       r.business_date, r.is_reversed, r.reversal_of_id, rs.code AS status_code
FROM pr_report r WITH (UPDLOCK, HOLDLOCK)
JOIN dim_report_status rs ON rs.id = r.status_id
WHERE r.id = @1", reportId);
                if (orig == null) throw new ApiException(404, "Work report not found.");

                var woId = orig.Int("work_order_id");
                var wo = Db.First(conn, tx, @"
SELECT wo.id, wo.workshop_id, wo.line_id, st.code AS status_code, st.name AS status_name
FROM wo_work_order wo WITH (UPDLOCK, HOLDLOCK)
JOIN dim_work_order_status st ON st.id = wo.status_id
WHERE wo.id = @1 AND wo.is_deleted = 0", woId);
                if (wo == null) throw new ApiException(404, "Work order not found.");

                if (!User.InRole("SUPERVISOR") || (!User.IsAdmin && wo.Int("workshop_id") != User.WorkshopId))
                    throw new ApiException(403, "Only the workshop supervisor or an administrator may reverse reports.");

                var batchId = orig.Int("batch_id");
                var batch = Db.First(conn, tx, @"
SELECT b.id, b.good_qty, b.rework_qty, b.scrap_qty, bs.is_released, bs.is_frozen
FROM wo_work_order_batch b WITH (UPDLOCK, HOLDLOCK)
JOIN dim_batch_status bs ON bs.id = b.status_id
WHERE b.id = @1 AND b.is_deleted = 0", batchId);
                if (batch == null) throw new ApiException(404, "Batch not found.");

                // 409 状态/冲突检查
                if (orig.Raw("reversal_of_id") != null || orig.Bool("is_reversed") || orig.Str("status_code") == "REVERSED")
                    throw new ApiException(409, "Report has already been reversed or is itself a reversal entry.");

                if (wo.Str("status_code") != "STARTED")
                    throw new ApiException(409, $"Work order must be STARTED before reversal (current: {wo.Str("status_code")}).");

                if (Convert.ToInt32(Db.Scalar(conn, tx, "SELECT COUNT(*) FROM pr_rework_record WHERE source_report_id = @1", reportId)) > 0)
                    throw new ApiException(409, "Report is referenced by a rework record and cannot be reversed.");

                if (Convert.ToInt32(Db.Scalar(conn, tx, "SELECT COUNT(*) FROM pr_report_line WHERE report_id = @1 AND reason_code = 'REWORK_NET'", reportId)) > 0)
                    throw new ApiException(409, "A report that netted outstanding rework cannot be reversed.");

                if (batch.Bool("is_released") || batch.Bool("is_frozen"))
                    throw new ApiException(409, "Batch is released or frozen and cannot be reversed.");

                if (Convert.ToInt32(Db.Scalar(conn, tx, @"
SELECT COUNT(*) FROM qc_inspection qi
JOIN dim_inspection_type it ON it.id = qi.inspection_type_id
WHERE qi.batch_id = @1 AND it.code = 'FQC' AND qi.is_final = 1", batchId)) > 0)
                    throw new ApiException(409, "Batch already has a final FQC inspection and cannot be reversed.");

                // 422 跨日或存在耗料
                var now = DateTime.Now;
                var currentBd = User.BusinessDate(now);
                if (orig.Date("business_date")?.Date != currentBd.Date)
                    throw new ApiException(422, "Cross-day report reversal is not allowed.");

                if (Convert.ToInt32(Db.Scalar(conn, tx, "SELECT COUNT(*) FROM pr_report_material WHERE report_id = @1", reportId)) > 0)
                    throw new ApiException(422, "Report has material consumption records and cannot be reversed.");

                var lines = Db.Rows(conn, tx, @"
SELECT qt.code AS qty_type, rl.qty_type_id, SUM(rl.qty) AS qty, MAX(rl.unit_id) AS unit_id
FROM pr_report_line rl
JOIN dim_report_qty_type qt ON qt.id = rl.qty_type_id
WHERE rl.report_id = @1
GROUP BY qt.code, rl.qty_type_id", reportId);

                decimal origGood = lines.Where(l => l.Str("qty_type") == "GOOD").Sum(l => l.Dec("qty"));
                decimal origRework = lines.Where(l => l.Str("qty_type") == "REWORK").Sum(l => l.Dec("qty"));
                decimal origScrap = lines.Where(l => l.Str("qty_type") == "SCRAP").Sum(l => l.Dec("qty"));

                var opId = orig.Int("operation_id");
                var op = Db.First(conn, tx, @"
SELECT id, planned_qty, reported_good_qty, reported_rework_qty, reported_scrap_qty
FROM wo_work_order_operation WITH (UPDLOCK, HOLDLOCK) WHERE id = @1", opId)!;

                decimal opG = op.Dec("reported_good_qty") - origGood;
                decimal opR = op.Dec("reported_rework_qty") - origRework;
                decimal opS = op.Dec("reported_scrap_qty") - origScrap;

                decimal bG = batch.Dec("good_qty") - origGood;
                decimal bR = batch.Dec("rework_qty") - origRework;
                decimal bS = batch.Dec("scrap_qty") - origScrap;

                if (opG < 0 || opR < 0 || opS < 0 || bG < 0 || bR < 0 || bS < 0)
                    throw new ApiException(409, "Accumulated quantities are insufficient to roll back this report.");

                // 标记原单 REVERSED 并写入镜像冲销单（同样为 REVERSED）
                var revStatusId = Convert.ToInt32(Db.Scalar(conn, tx, "SELECT id FROM dim_report_status WHERE code = 'REVERSED'"));
                Db.NonQuery(conn, tx, "UPDATE pr_report SET is_reversed = 1, status_id = @1 WHERE id = @2", revStatusId, reportId);

                var revNo = Db.NextDailyNo(conn, tx, "pr_report", "report_no", "R", currentBd);
                var revId = Convert.ToInt32(Db.Scalar(conn, tx, @"
INSERT INTO pr_report
    (report_no, work_order_id, operation_id, batch_id, workstation_id, employee_id, shift_id,
     report_time, business_date, status_id, idempotency_key, is_reversed, reversal_of_id)
OUTPUT INSERTED.id
VALUES (@1, @2, @3, @4, @5, @6, @7, @8, @9, @10, @11, 1, @12)",
                    revNo, woId, opId, batchId, orig.Int("workstation_id"), User.EmployeeId, User.ShiftId,
                    now, currentBd, revStatusId, idemKey, reportId));

                foreach (var l in lines)
                {
                    Db.NonQuery(conn, tx,
                        "INSERT INTO pr_report_line (report_id, qty_type_id, qty, unit_id, defect_category_id, reason_code) VALUES (@1, @2, @3, @4, NULL, 'REVERSAL')",
                        revId, l.Int("qty_type_id"), l.Dec("qty"), l.Int("unit_id"));
                }

                decimal opRemain = Math.Max(0m, op.Dec("planned_qty") - (opG + opR + opS));
                var inProgOpId = Convert.ToInt32(Db.Scalar(conn, tx, "SELECT id FROM dim_operation_status WHERE code = 'IN_PROGRESS'"));
                Db.NonQuery(conn, tx, @"
UPDATE wo_work_order_operation
SET reported_good_qty = @1, reported_rework_qty = @2, reported_scrap_qty = @3,
    status_id = CASE WHEN @4 > 0 THEN @5 ELSE status_id END
WHERE id = @6", opG, opR, opS, opRemain, inProgOpId, opId);

                Db.NonQuery(conn, tx,
                    "UPDATE wo_work_order_batch SET good_qty = @1, rework_qty = @2, scrap_qty = @3 WHERE id = @4",
                    bG, bR, bS, batchId);

                Db.NonQuery(conn, tx, @"
INSERT INTO sys_audit_log (entity_type, entity_id, action_code, old_value, new_value, operator_id, operated_at)
VALUES ('PR_REPORT', @1, 'REVERSE', @2, @3, @4, @5)",
                    reportId, orig.Str("report_no"), reason, User.EmployeeId, now);

                return (object)new
                {
                    reversalReportId = revId,
                    reversalReportNo = revNo,
                    reversedReport = new { id = reportId, reportNo = orig.Str("report_no") },
                    workOrderId = woId,
                    operationId = opId,
                    quantities = new { good = origGood, rework = origRework, scrap = origScrap },
                    operation = new
                    {
                        reportedGoodQty = opG,
                        reportedReworkQty = opR,
                        reportedScrapQty = opS,
                        remainingQty = opRemain
                    },
                    batch = new
                    {
                        id = batchId,
                        goodQty = bG,
                        reworkQty = bR,
                        scrapQty = bS
                    },
                    workOrderStatus = new { code = wo.Str("status_code"), name = wo.Str("status_name") },
                    businessDate = currentBd.ToString("yyyy-MM-dd")
                };
            });
        });
    }
}
