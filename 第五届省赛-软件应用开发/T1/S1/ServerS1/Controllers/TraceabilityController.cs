using Microsoft.AspNetCore.Mvc;

namespace ServerS1.Controllers;

[ApiController]
public sealed class TraceabilityController : ApiControllerBase
{
    private const int MaxDepth = 5;

    /// <summary>1.8.1 正反向多级追溯查询（跨车间只读，不受数据范围限制）：GET /api/v1/traceability/{code}</summary>
    [HttpGet("api/v1/traceability/{code?}")]
    public IActionResult Trace(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return Error(404, "Code is empty.");

        var trimmed = code.Trim();

        var prodBatch = Db.QueryFirst(@"
SELECT b.id, b.batch_no, b.good_qty, b.rework_qty, b.scrap_qty, b.produced_at, b.expiry_date,
       bs.code AS status_code, bs.name AS status_name,
       wo.id AS wo_id, wo.order_no,
       p.code AS product_code, p.name AS product_name,
       l.code AS line_code, w.code AS workshop_code
FROM wo_work_order_batch b
JOIN dim_batch_status bs ON bs.id = b.status_id
JOIN wo_work_order wo    ON wo.id = b.work_order_id
JOIN md_product p        ON p.id = wo.product_id
JOIN org_line l          ON l.id = wo.line_id
JOIN org_workshop w      ON w.id = wo.workshop_id
WHERE b.batch_no = @1 AND b.is_deleted = 0", trimmed);

        var matLot = Db.QueryFirst(@"
SELECT l.id, l.lot_no, l.production_date, l.expiry_date, l.production_batch_id,
       m.code AS material_code, m.name AS material_name,
       s.name AS supplier_name,
       qr.code AS qc_status, ls.code AS lot_status,
       ISNULL(sb.on_hand_qty, 0) AS on_hand_qty,
       ISNULL(sb.reserved_qty, 0) AS reserved_qty
FROM inv_material_lot l
JOIN md_material m    ON m.id = l.material_id
JOIN dim_qc_result qr ON qr.id = l.qc_status_id
JOIN dim_lot_status ls ON ls.id = l.status_id
LEFT JOIN md_supplier s ON s.id = l.supplier_id
LEFT JOIN (
    SELECT lot_id, SUM(on_hand_qty) AS on_hand_qty, SUM(reserved_qty) AS reserved_qty
    FROM inv_stock_balance GROUP BY lot_id
) sb ON sb.lot_id = l.id
WHERE l.lot_no = @1 AND l.is_deleted = 0", trimmed);

        if (prodBatch != null && matLot != null)
            return Error(409, $"Ambiguous code '{trimmed}': matches both a production batch and a material lot.");
        if (prodBatch == null && matLot == null)
            return Error(404, $"Code '{trimmed}' not found in production batches or material lots.");

        var now = DateTime.Now;
        var bd = User.BusinessDate(now);

        if (prodBatch != null)
        {
            var batchId = prodBatch.Int("id");
            var node = new
            {
                batchId,
                batchNo = prodBatch.Str("batch_no"),
                batchStatus = new { code = prodBatch.Str("status_code"), name = prodBatch.Str("status_name") },
                goodQty = prodBatch.Dec("good_qty"),
                reworkQty = prodBatch.Dec("rework_qty"),
                scrapQty = prodBatch.Dec("scrap_qty"),
                producedAt = prodBatch.Date("produced_at"),
                expiryDate = prodBatch.DateText("expiry_date"),
                workOrder = new
                {
                    id = prodBatch.Int("wo_id"),
                    orderNo = prodBatch.Str("order_no"),
                    productCode = prodBatch.Str("product_code"),
                    productName = prodBatch.Str("product_name"),
                    lineCode = prodBatch.Str("line_code"),
                    workshopCode = prodBatch.Str("workshop_code")
                }
            };

            var (upLots, upBatches) = TraceUpstreamFromBatch(batchId);
            var upReports = LoadBatchReports(batchId);
            var upInspections = LoadBatchInspections(batchId);
            var downBatches = TraceDownstreamFromBatch(batchId);

            return Ok(new
            {
                code = trimmed,
                codeType = "PRODUCTION_BATCH",
                businessDate = bd.ToString("yyyy-MM-dd"),
                generatedAt = now,
                node,
                upstream = new
                {
                    materialLots = upLots,
                    reports = upReports,
                    inspections = upInspections,
                    batches = upBatches
                },
                downstream = new
                {
                    batches = downBatches
                }
            });
        }
        else
        {
            var lotId = matLot!.Int("id");
            var onHand = matLot.Dec("on_hand_qty");
            var reserved = matLot.Dec("reserved_qty");

            var node = new
            {
                lotId,
                lotNo = matLot.Str("lot_no"),
                materialCode = matLot.Str("material_code"),
                materialName = matLot.Str("material_name"),
                supplierName = matLot.StrOrNull("supplier_name"),
                productionDate = matLot.DateText("production_date"),
                expiryDate = matLot.DateText("expiry_date"),
                qcStatus = matLot.Str("qc_status"),
                lotStatus = matLot.Str("lot_status"),
                onHandQty = onHand,
                reservedQty = reserved,
                availableQty = Math.Max(0m, onHand - reserved)
            };

            List<object> upLots = new();
            List<object> upReports = new();
            List<object> upBatches = new();
            var upInspections = LoadLotInspections(lotId);

            if (matLot.IntOrNull("production_batch_id") is int srcBatchId)
            {
                (upLots, upBatches) = TraceUpstreamFromBatch(srcBatchId);
                upReports = LoadBatchReports(srcBatchId);
                upInspections.AddRange(LoadBatchInspections(srcBatchId));
            }

            var downBatches = TraceDownstreamFromLot(lotId);

            return Ok(new
            {
                code = trimmed,
                codeType = "MATERIAL_LOT",
                businessDate = bd.ToString("yyyy-MM-dd"),
                generatedAt = now,
                node,
                upstream = new
                {
                    materialLots = upLots,
                    reports = upReports,
                    inspections = upInspections,
                    batches = upBatches
                },
                downstream = new
                {
                    batches = downBatches
                }
            });
        }
    }

    private static (List<object> MaterialLots, List<object> ParentBatches) TraceUpstreamFromBatch(int startBatchId)
    {
        var lotItems = new List<(int Level, string LotNo, object Payload)>();
        var seenLots = new HashSet<string>(StringComparer.Ordinal);
        var visitedBatches = new HashSet<int> { startBatchId };
        var queue = new Queue<(int BatchId, int Level, string? SourceBatchNo)>();
        queue.Enqueue((startBatchId, 1, null));

        while (queue.Count > 0)
        {
            var (curBatchId, level, sourceBatchNo) = queue.Dequeue();
            if (level > MaxDepth) continue;

            var consumptions = Db.Query(@"
SELECT l.id AS lot_id, l.lot_no, l.production_batch_id,
       m.code AS material_code, m.name AS material_name,
       mc.qty, u.code AS unit_code, mc.consumed_at,
       pb.batch_no AS semi_batch_no
FROM wo_material_consumption mc
JOIN inv_material_lot l ON l.id = mc.material_lot_id
JOIN md_material m      ON m.id = l.material_id
JOIN dim_unit u         ON u.id = mc.unit_id
LEFT JOIN wo_work_order_batch pb ON pb.id = l.production_batch_id
WHERE mc.batch_id = @1 AND l.is_deleted = 0
ORDER BY l.lot_no ASC, mc.consumed_at ASC", curBatchId);

            foreach (var c in consumptions)
            {
                var lotNo = c.Str("lot_no");
                var dedupKey = $"{lotNo}|{sourceBatchNo ?? ""}";
                if (seenLots.Add(dedupKey))
                {
                    lotItems.Add((level, lotNo, new
                    {
                        traceLevel = level,
                        lotNo,
                        materialCode = c.Str("material_code"),
                        materialName = c.Str("material_name"),
                        qty = c.Dec("qty"),
                        unitCode = c.Str("unit_code"),
                        consumedAt = c.Date("consumed_at"),
                        sourceBatchNo
                    }));
                }

                // 若耗用的是半成品物料批次，则继续向上展开该半成品批次自身的用料
                if (level < MaxDepth && c.IntOrNull("production_batch_id") is int semiBatchId && visitedBatches.Add(semiBatchId))
                {
                    queue.Enqueue((semiBatchId, level + 1, c.Str("semi_batch_no")));
                }
            }
        }

        // 父批次关系（wo_batch_relation，最多 5 层，去重保留最小层级）
        var parentItems = new List<(int Level, string BatchNo, object Payload)>();
        var seenParents = new HashSet<int> { startBatchId };
        var pQueue = new Queue<(int ChildId, int Level)>();
        pQueue.Enqueue((startBatchId, 1));

        while (pQueue.Count > 0)
        {
            var (childId, level) = pQueue.Dequeue();
            if (level > MaxDepth) continue;

            var rels = Db.Query(@"
SELECT r.parent_batch_id, pb.batch_no, rt.code AS relation_type, r.qty
FROM wo_batch_relation r
JOIN wo_work_order_batch pb      ON pb.id = r.parent_batch_id
JOIN dim_batch_relation_type rt  ON rt.id = r.relation_type_id
WHERE r.child_batch_id = @1 AND pb.is_deleted = 0
ORDER BY pb.batch_no ASC", childId);

            foreach (var rel in rels)
            {
                var pid = rel.Int("parent_batch_id");
                if (seenParents.Add(pid))
                {
                    var bno = rel.Str("batch_no");
                    parentItems.Add((level, bno, new
                    {
                        batchNo = bno,
                        relationType = rel.Str("relation_type"),
                        qty = rel.Dec("qty"),
                        traceLevel = level
                    }));
                    if (level < MaxDepth) pQueue.Enqueue((pid, level + 1));
                }
            }
        }

        var orderedLots = lotItems.OrderBy(x => x.Level).ThenBy(x => x.LotNo, StringComparer.Ordinal).Select(x => x.Payload).ToList();
        var orderedParents = parentItems.OrderBy(x => x.Level).ThenBy(x => x.BatchNo, StringComparer.Ordinal).Select(x => x.Payload).ToList();
        return (orderedLots, orderedParents);
    }

    private static List<object> TraceDownstreamFromLot(int lotId)
    {
        var results = new List<(int Level, string BatchNo, object Payload)>();
        var seenBatchIds = new HashSet<int>();
        var queue = new Queue<(int BatchId, string BatchNo, int Level)>();

        // 第 1 层：直接消耗该物料批次的生产批次
        var direct = Db.Query(@"
SELECT b.id AS batch_id, b.batch_no, wo.order_no, p.code AS product_code,
       mc.qty, u.code AS unit_code, mc.consumed_at
FROM wo_material_consumption mc
JOIN wo_work_order_batch b ON b.id = mc.batch_id
JOIN wo_work_order wo      ON wo.id = b.work_order_id
JOIN md_product p          ON p.id = wo.product_id
JOIN dim_unit u            ON u.id = mc.unit_id
WHERE mc.material_lot_id = @1 AND b.is_deleted = 0
ORDER BY b.batch_no ASC", lotId);

        foreach (var d in direct)
        {
            var bid = d.Int("batch_id");
            if (seenBatchIds.Add(bid))
            {
                var bno = d.Str("batch_no");
                results.Add((1, bno, new
                {
                    traceLevel = 1,
                    batchNo = bno,
                    workOrderNo = d.Str("order_no"),
                    productCode = d.Str("product_code"),
                    consumedQty = d.Dec("qty"),
                    unitCode = d.Str("unit_code"),
                    consumedAt = d.Date("consumed_at"),
                    viaBatchNo = (string?)null
                }));
                queue.Enqueue((bid, bno, 2));
            }
        }

        ExpandDownstreamQueue(queue, seenBatchIds, results);
        return results.OrderBy(x => x.Level).ThenBy(x => x.BatchNo, StringComparer.Ordinal).Select(x => x.Payload).ToList();
    }

    private static List<object> TraceDownstreamFromBatch(int startBatchId)
    {
        var results = new List<(int Level, string BatchNo, object Payload)>();
        var seenBatchIds = new HashSet<int> { startBatchId };
        var queue = new Queue<(int BatchId, string BatchNo, int Level)>();

        var startNo = Convert.ToString(Db.Value("SELECT batch_no FROM wo_work_order_batch WHERE id = @1", startBatchId)) ?? "";
        queue.Enqueue((startBatchId, startNo, 1));

        ExpandDownstreamQueue(queue, seenBatchIds, results, firstHopDirect: true);
        return results.OrderBy(x => x.Level).ThenBy(x => x.BatchNo, StringComparer.Ordinal).Select(x => x.Payload).ToList();
    }

    private static void ExpandDownstreamQueue(
        Queue<(int BatchId, string BatchNo, int Level)> queue,
        HashSet<int> seenBatchIds,
        List<(int Level, string BatchNo, object Payload)> results,
        bool firstHopDirect = false)
    {
        while (queue.Count > 0)
        {
            var (curBatchId, curBatchNo, nextLevel) = queue.Dequeue();
            if (nextLevel > MaxDepth) continue;
            string? via = (firstHopDirect && nextLevel == 1) ? null : curBatchNo;

            // 1) 通过半成品入库形成的物料批次被下游消耗
            var viaSemiLots = Db.Query(@"
SELECT b.id AS batch_id, b.batch_no, wo.order_no, p.code AS product_code,
       mc.qty, u.code AS unit_code, mc.consumed_at
FROM inv_material_lot ml
JOIN wo_material_consumption mc ON mc.material_lot_id = ml.id
JOIN wo_work_order_batch b      ON b.id = mc.batch_id
JOIN wo_work_order wo           ON wo.id = b.work_order_id
JOIN md_product p               ON p.id = wo.product_id
JOIN dim_unit u                 ON u.id = mc.unit_id
WHERE ml.production_batch_id = @1 AND ml.is_deleted = 0 AND b.is_deleted = 0
ORDER BY b.batch_no ASC", curBatchId);

            foreach (var row in viaSemiLots)
            {
                var bid = row.Int("batch_id");
                if (seenBatchIds.Add(bid))
                {
                    var bno = row.Str("batch_no");
                    results.Add((nextLevel, bno, new
                    {
                        traceLevel = nextLevel,
                        batchNo = bno,
                        workOrderNo = row.Str("order_no"),
                        productCode = row.Str("product_code"),
                        consumedQty = row.Dec("qty"),
                        unitCode = row.Str("unit_code"),
                        consumedAt = row.Date("consumed_at"),
                        viaBatchNo = via
                    }));
                    if (nextLevel < MaxDepth) queue.Enqueue((bid, bno, nextLevel + 1));
                }
            }

            // 2) 通过 wo_batch_relation (parent -> child)
            var relChildren = Db.Query(@"
SELECT b.id AS batch_id, b.batch_no, wo.order_no, p.code AS product_code,
       r.qty, u.code AS unit_code, b.produced_at AS consumed_at
FROM wo_batch_relation r
JOIN wo_work_order_batch b ON b.id = r.child_batch_id
JOIN wo_work_order wo      ON wo.id = b.work_order_id
JOIN md_product p          ON p.id = wo.product_id
JOIN dim_unit u            ON u.id = r.unit_id
WHERE r.parent_batch_id = @1 AND b.is_deleted = 0
ORDER BY b.batch_no ASC", curBatchId);

            foreach (var row in relChildren)
            {
                var bid = row.Int("batch_id");
                if (seenBatchIds.Add(bid))
                {
                    var bno = row.Str("batch_no");
                    results.Add((nextLevel, bno, new
                    {
                        traceLevel = nextLevel,
                        batchNo = bno,
                        workOrderNo = row.Str("order_no"),
                        productCode = row.Str("product_code"),
                        consumedQty = row.Dec("qty"),
                        unitCode = row.Str("unit_code"),
                        consumedAt = row.Date("consumed_at"),
                        viaBatchNo = via
                    }));
                    if (nextLevel < MaxDepth) queue.Enqueue((bid, bno, nextLevel + 1));
                }
            }
        }
    }

    private static List<object> LoadBatchReports(int batchId)
    {
        var rows = Db.Query(@"
SELECT r.report_no, r.report_time, r.business_date, s.code AS shift_code,
       e.employee_no, e.name AS employee_name, ws.code AS workstation_code,
       ISNULL(q.good_qty, 0) AS good_qty,
       ISNULL(q.rework_qty, 0) AS rework_qty,
       ISNULL(q.scrap_qty, 0) AS scrap_qty
FROM pr_report r
JOIN dim_shift s       ON s.id = r.shift_id
JOIN org_employee e    ON e.id = r.employee_id
JOIN org_workstation ws ON ws.id = r.workstation_id
OUTER APPLY (
    SELECT SUM(CASE WHEN t.code = 'GOOD'   THEN l.qty ELSE 0 END) AS good_qty,
           SUM(CASE WHEN t.code = 'REWORK' THEN l.qty ELSE 0 END) AS rework_qty,
           SUM(CASE WHEN t.code = 'SCRAP'  THEN l.qty ELSE 0 END) AS scrap_qty
    FROM pr_report_line l
    JOIN dim_report_qty_type t ON t.id = l.qty_type_id
    WHERE l.report_id = r.id
) q
WHERE r.batch_id = @1
ORDER BY r.report_time ASC, r.id ASC", batchId);

        return rows.Select(r => (object)new
        {
            reportNo = r.Str("report_no"),
            reportTime = r.Date("report_time"),
            businessDate = r.DateText("business_date"),
            shiftCode = r.Str("shift_code"),
            employeeNo = r.Str("employee_no"),
            employeeName = r.Str("employee_name"),
            workstationCode = r.Str("workstation_code"),
            quantities = new { good = r.Dec("good_qty"), rework = r.Dec("rework_qty"), scrap = r.Dec("scrap_qty") }
        }).ToList();
    }

    private static List<object> LoadBatchInspections(int batchId)
    {
        var rows = Db.Query(@"
SELECT qi.inspection_no, it.code AS inspection_type, qi.version_no, qi.is_final,
       r.code AS result, qi.sample_size, qi.defect_qty, qi.inspected_at, e.employee_no AS inspected_by
FROM qc_inspection qi
JOIN dim_inspection_type it ON it.id = qi.inspection_type_id
JOIN dim_qc_result r        ON r.id = qi.result_id
JOIN org_employee e         ON e.id = qi.inspected_by
WHERE qi.batch_id = @1
ORDER BY qi.inspected_at ASC, qi.version_no ASC, qi.id ASC", batchId);

        return rows.Select(r => (object)new
        {
            inspectionNo = r.Str("inspection_no"),
            inspectionType = r.Str("inspection_type"),
            versionNo = r.Int("version_no"),
            isFinal = r.Bool("is_final"),
            result = r.Str("result"),
            sampleSize = r.Int("sample_size"),
            defectQty = r.Int("defect_qty"),
            inspectedAt = r.Date("inspected_at"),
            inspectedBy = r.Str("inspected_by")
        }).ToList();
    }

    private static List<object> LoadLotInspections(int lotId)
    {
        var rows = Db.Query(@"
SELECT qi.inspection_no, it.code AS inspection_type, qi.version_no, qi.is_final,
       r.code AS result, qi.sample_size, qi.defect_qty, qi.inspected_at, e.employee_no AS inspected_by
FROM qc_inspection qi
JOIN dim_inspection_type it ON it.id = qi.inspection_type_id
JOIN dim_qc_result r        ON r.id = qi.result_id
JOIN org_employee e         ON e.id = qi.inspected_by
WHERE qi.material_lot_id = @1
ORDER BY qi.inspected_at ASC, qi.version_no ASC, qi.id ASC", lotId);

        return rows.Select(r => (object)new
        {
            inspectionNo = r.Str("inspection_no"),
            inspectionType = r.Str("inspection_type"),
            versionNo = r.Int("version_no"),
            isFinal = r.Bool("is_final"),
            result = r.Str("result"),
            sampleSize = r.Int("sample_size"),
            defectQty = r.Int("defect_qty"),
            inspectedAt = r.Date("inspected_at"),
            inspectedBy = r.Str("inspected_by")
        }).ToList();
    }
}
