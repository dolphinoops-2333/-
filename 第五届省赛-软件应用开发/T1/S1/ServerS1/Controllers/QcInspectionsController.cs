using Microsoft.AspNetCore.Mvc;

namespace ServerS1.Controllers;

[ApiController]
public sealed class QcInspectionsController : ApiControllerBase
{
    /// <summary>1.7.1 提交质检：POST /api/v1/qc-inspections</summary>
    [HttpPost("api/v1/qc-inspections")]
    public IActionResult Submit([FromBody] SubmitQcRequest? req)
    {
        if (!User.InRole("QC"))
            return Error(403, "Only QC inspectors or administrators may submit quality inspections.");

        if (req == null || string.IsNullOrWhiteSpace(req.InspectionType)
            || !req.SampleSize.HasValue || !req.DefectQty.HasValue)
            return Error(400, "inspectionType, sampleSize and defectQty are required.");

        var inspType = req.InspectionType.Trim().ToUpperInvariant();
        if (inspType is not ("IQC" or "IPQC" or "FQC" or "REQC"))
            return Error(422, $"Invalid inspectionType '{inspType}'.");

        var sampleSize = req.SampleSize.Value;
        var defectQty = req.DefectQty.Value;
        if (sampleSize <= 0 || defectQty < 0 || defectQty > sampleSize)
            return Error(422, "sampleSize must be > 0 and defectQty must be between 0 and sampleSize.");

        var defects = req.Defects ?? new List<QcDefectInput>();
        if (defectQty > 0 && defects.Count == 0)
            return Error(422, "Defect details are required when defectQty > 0.");

        var defectItems = new List<(int CatId, int Qty, int SevId)>();
        foreach (var d in defects)
        {
            if (!d.DefectCategoryId.HasValue || !d.Qty.HasValue || !d.SeverityId.HasValue)
                return Error(400, "Each defect requires defectCategoryId, qty and severityId.");
            if (d.Qty.Value <= 0)
                return Error(422, "Each defect qty must be > 0.");
            defectItems.Add((d.DefectCategoryId.Value, d.Qty.Value, d.SeverityId.Value));
        }
        if (defectItems.Sum(d => d.Qty) != defectQty)
            return Error(422, "Sum of defect detail quantities must equal defectQty.");

        var body = Db.Transaction((conn, tx) =>
        {
            var typeRow = Db.First(conn, tx, "SELECT id, code, name FROM dim_inspection_type WHERE code = @1", inspType);
            if (typeRow == null) throw new ApiException(422, "Unknown inspection type.");
            var inspTypeId = typeRow.Int("id");

            int? targetWoId = null;
            string? targetOrderNo = null;
            int? targetBatchId = null;
            string? targetBatchNo = null;
            int? targetLotId = null;
            decimal lotSize;

            if (inspType == "IQC")
            {
                if (string.IsNullOrWhiteSpace(req.LotNo))
                    throw new ApiException(400, "lotNo is required for IQC.");
                var lot = Db.First(conn, tx, @"
SELECT l.id, l.lot_no, wh.workshop_id,
       ISNULL((SELECT SUM(on_hand_qty) FROM inv_stock_balance WHERE lot_id = l.id), 0) AS total_on_hand
FROM inv_material_lot l
JOIN inv_warehouse wh ON wh.id = l.warehouse_id
WHERE l.lot_no = @1 AND l.is_deleted = 0", req.LotNo.Trim());
                if (lot == null) throw new ApiException(422, $"Material lot '{req.LotNo}' not found.");

                var wsId = lot.IntOrNull("workshop_id");
                if (!User.IsAdmin && wsId.HasValue && !User.CanAccessWorkshop(wsId.Value))
                    throw new ApiException(403, "Material lot is outside your workshop scope.");

                targetLotId = lot.Int("id");
                lotSize = lot.Dec("total_on_hand");
            }
            else
            {
                if (!req.WorkOrderId.HasValue)
                    throw new ApiException(400, $"workOrderId is required for {inspType}.");
                if ((inspType == "FQC" || inspType == "REQC") && string.IsNullOrWhiteSpace(req.BatchNo))
                    throw new ApiException(400, $"batchNo is required for {inspType}.");

                var wo = Db.First(conn, tx,
                    "SELECT id, order_no, planned_qty, workshop_id, line_id FROM wo_work_order WHERE id = @1 AND is_deleted = 0",
                    req.WorkOrderId.Value);
                if (wo == null) throw new ApiException(422, "Work order not found.");
                EnsureWorkOrderInScope(wo);

                targetWoId = wo.Int("id");
                targetOrderNo = wo.Str("order_no");
                lotSize = wo.Dec("planned_qty");

                if (!string.IsNullOrWhiteSpace(req.BatchNo))
                {
                    var batch = Db.First(conn, tx,
                        "SELECT id, work_order_id, batch_no FROM wo_work_order_batch WHERE batch_no = @1 AND is_deleted = 0",
                        req.BatchNo.Trim());
                    if (batch == null || batch.Int("work_order_id") != targetWoId.Value)
                        throw new ApiException(422, "Batch does not belong to the specified work order.");
                    targetBatchId = batch.Int("id");
                    targetBatchNo = batch.Str("batch_no");
                }

                if (inspType == "REQC" && targetBatchId.HasValue)
                {
                    var prev = Db.First(conn, tx, @"
SELECT TOP 1 qi.work_order_id, wo.planned_qty
FROM qc_inspection qi
LEFT JOIN wo_work_order wo ON wo.id = qi.work_order_id
WHERE qi.batch_id = @1 AND qi.is_final = 1
ORDER BY qi.inspected_at DESC, qi.version_no DESC, qi.id DESC", targetBatchId.Value);
                    if (prev != null)
                    {
                        if (prev.IntOrNull("work_order_id") is int pwo && pwo != targetWoId.Value)
                            throw new ApiException(422, "Re-inspection must target the same work order and batch as the original inspection.");
                        if (prev.Raw("planned_qty") != null)
                            lotSize = prev.Dec("planned_qty");
                    }
                }
            }

            // 查找生效抽样方案：[batch_size_from, batch_size_to)，仅最后一个区间含右端点；多版本取最高版本
            var inspectedAt = req.InspectedAt ?? DateTime.Now;
            var bd = User.BusinessDate(inspectedAt);

            var plans = Db.Rows(conn, tx, @"
SELECT id, batch_size_from, batch_size_to, sample_size, ac, re, version
FROM md_sampling_plan
WHERE inspection_type_id = @1 AND is_active = 1
  AND effective_from <= @2 AND (effective_to IS NULL OR effective_to >= @2)", inspTypeId, bd);

            var maxFromByVer = plans.GroupBy(p => p.Int("version"))
                .ToDictionary(g => g.Key, g => g.Max(x => x.Int("batch_size_from")));

            var matched = plans
                .Where(p =>
                {
                    int from = p.Int("batch_size_from");
                    int? to = p.IntOrNull("batch_size_to");
                    bool isLast = from == maxFromByVer[p.Int("version")];
                    if (lotSize < from) return false;
                    if (!to.HasValue) return true;
                    return isLast ? lotSize <= to.Value : lotSize < to.Value;
                })
                .OrderByDescending(p => p.Int("version"))
                .FirstOrDefault();

            if (matched == null)
                throw new ApiException(422, $"No active sampling plan matches {inspType} with lotSize={lotSize}.");

            int planSample = matched.Int("sample_size");
            int planAc = matched.Int("ac");
            int planRe = matched.Int("re");
            if (sampleSize != planSample)
                throw new ApiException(422, $"Submitted sampleSize ({sampleSize}) must equal plan sampleSize ({planSample}).");

            // 致命/关键缺陷判定（自身关键、上级分类关键、或严重度为 CRITICAL 一票否决）
            var cats = Db.Rows(conn, tx, "SELECT id, parent_id, is_critical FROM dim_defect_category")
                .ToDictionary(r => r.Int("id"));
            var sevs = Db.Rows(conn, tx, "SELECT id, code FROM dim_defect_severity")
                .ToDictionary(r => r.Int("id"));

            int criticalDefectQty = 0;
            foreach (var (catId, qty, sevId) in defectItems)
            {
                if (!cats.ContainsKey(catId)) throw new ApiException(422, $"Defect category {catId} does not exist.");
                if (!sevs.TryGetValue(sevId, out var sevRow)) throw new ApiException(422, $"Defect severity {sevId} does not exist.");

                bool isCrit = sevRow.Str("code") == "CRITICAL";
                int? cur = catId;
                int guard = 0;
                while (!isCrit && cur.HasValue && cats.TryGetValue(cur.Value, out var catRow) && guard++ < 10)
                {
                    if (catRow.Bool("is_critical")) { isCrit = true; break; }
                    cur = catRow.IntOrNull("parent_id");
                }
                if (isCrit) criticalDefectQty += qty;
            }

            // 结论：有关键缺陷一票否决 FAIL；否则 defectQty <= ac 为 PASS，其余为 FAIL
            var resultCode = (criticalDefectQty > 0 || defectQty > planAc) ? "FAIL" : "PASS";
            var resRow = Db.First(conn, tx, "SELECT id, code, name FROM dim_qc_result WHERE code = @1", resultCode)!;
            var judgedId = Convert.ToInt32(Db.Scalar(conn, tx, "SELECT id FROM dim_inspection_status WHERE code = 'JUDGED'"));

            // 版本控制：同检验类型 + 同检验对象沿用原检验单号，递增版本号，清除旧版 is_final
            Row? existing;
            if (inspType == "IQC")
                existing = Db.First(conn, tx, @"
SELECT TOP 1 inspection_no, version_no FROM qc_inspection WITH (UPDLOCK, HOLDLOCK)
WHERE inspection_type_id = @1 AND material_lot_id = @2 ORDER BY version_no DESC", inspTypeId, targetLotId);
            else if (targetBatchId.HasValue)
                existing = Db.First(conn, tx, @"
SELECT TOP 1 inspection_no, version_no FROM qc_inspection WITH (UPDLOCK, HOLDLOCK)
WHERE inspection_type_id = @1 AND work_order_id = @2 AND batch_id = @3 ORDER BY version_no DESC", inspTypeId, targetWoId, targetBatchId);
            else
                existing = Db.First(conn, tx, @"
SELECT TOP 1 inspection_no, version_no FROM qc_inspection WITH (UPDLOCK, HOLDLOCK)
WHERE inspection_type_id = @1 AND work_order_id = @2 AND batch_id IS NULL ORDER BY version_no DESC", inspTypeId, targetWoId);

            string inspectionNo;
            int versionNo;
            if (existing != null)
            {
                inspectionNo = existing.Str("inspection_no");
                versionNo = existing.Int("version_no") + 1;
                Db.NonQuery(conn, tx, "UPDATE qc_inspection SET is_final = 0 WHERE inspection_no = @1 AND is_final = 1", inspectionNo);
            }
            else
            {
                inspectionNo = Db.NextDailyNo(conn, tx, "qc_inspection", "inspection_no", "QC", bd);
                versionNo = 1;
            }

            var inspectionId = Convert.ToInt32(Db.Scalar(conn, tx, @"
INSERT INTO qc_inspection
    (inspection_no, inspection_type_id, work_order_id, batch_id, material_lot_id,
     sample_size, defect_qty, critical_defect_qty, result_id, inspected_by,
     inspected_at, version_no, is_final, status_id)
OUTPUT INSERTED.id
VALUES (@1, @2, @3, @4, @5, @6, @7, @8, @9, @10, @11, @12, 1, @13)",
                inspectionNo, inspTypeId, targetWoId, targetBatchId, targetLotId,
                sampleSize, defectQty, criticalDefectQty, resRow.Int("id"), User.EmployeeId,
                inspectedAt, versionNo, judgedId));

            foreach (var (catId, qty, sevId) in defectItems)
            {
                Db.NonQuery(conn, tx,
                    "INSERT INTO qc_inspection_defect (inspection_id, defect_category_id, defect_qty, severity_id) VALUES (@1, @2, @3, @4)",
                    inspectionId, catId, qty, sevId);
            }

            // 仅来料检验更新物料批次的质检结论（不改批次状态）；成品/过程/复检不改状态、不自动放行
            if (inspType == "IQC" && targetLotId.HasValue)
            {
                Db.NonQuery(conn, tx, "UPDATE inv_material_lot SET qc_status_id = @1 WHERE id = @2",
                    resRow.Int("id"), targetLotId.Value);
            }

            return (object)new
            {
                inspectionId,
                inspectionNo,
                versionNo,
                isFinal = true,
                inspectionType = new { code = typeRow.Str("code"), name = typeRow.Str("name") },
                target = new
                {
                    workOrderId = targetWoId,
                    orderNo = targetOrderNo,
                    batchId = targetBatchId,
                    batchNo = targetBatchNo
                },
                plan = new { batchSize = lotSize, sampleSize = planSample, ac = planAc, re = planRe },
                defectQty,
                criticalDefectQty,
                result = new { code = resRow.Str("code"), name = resRow.Str("name") },
                inspectedAt
            };
        });

        return new ObjectResult(body) { StatusCode = 201 };
    }

    /// <summary>1.7.2 查询质检记录：GET /api/v1/qc-inspections</summary>
    [HttpGet("api/v1/qc-inspections")]
    public IActionResult List(
        [FromQuery] int? workOrderId = null,
        [FromQuery] string? inspectionNo = null,
        [FromQuery] string? batchNo = null,
        [FromQuery] string? lotNo = null,
        [FromQuery] string? inspectionType = null,
        [FromQuery] string? resultCode = null,
        [FromQuery] bool? isFinal = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? sort = null,
        [FromQuery] string? order = null)
    {
        Validate.Paging(page, pageSize);
        if (!string.IsNullOrWhiteSpace(batchNo) && !string.IsNullOrWhiteSpace(lotNo))
            return Error(422, "batchNo and lotNo cannot be provided together.");

        var conditions = new List<string> { "1=1" };
        var args = new List<object?>();

        void Add(string cond, object val)
        {
            args.Add(val);
            conditions.Add(cond.Replace("@p", "@" + args.Count));
        }

        // 角色可见范围（静默过滤）
        switch (User.RoleCode)
        {
            case "OPERATOR":
                conditions.Add($"it.code IN ('FQC','IPQC') AND wo.line_id = {(User.LineId ?? 0)}");
                break;
            case "QC":
            case "SUPERVISOR":
                conditions.Add($"(wo.workshop_id = {User.WorkshopId} OR wh.workshop_id = {User.WorkshopId})");
                break;
            case "WAREHOUSE":
                conditions.Add($"it.code = 'IQC' AND wh.workshop_id = {User.WorkshopId}");
                break;
        }

        if (workOrderId.HasValue) Add("qi.work_order_id = @p", workOrderId.Value);
        if (!string.IsNullOrWhiteSpace(inspectionNo)) Add("qi.inspection_no = @p", inspectionNo.Trim());
        if (!string.IsNullOrWhiteSpace(batchNo)) Add("b.batch_no = @p", batchNo.Trim());
        if (!string.IsNullOrWhiteSpace(lotNo)) Add("l.lot_no = @p", lotNo.Trim());
        if (!string.IsNullOrWhiteSpace(inspectionType)) Add("it.code = @p", inspectionType.Trim().ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(resultCode)) Add("r.code = @p", resultCode.Trim().ToUpperInvariant());
        if (isFinal.HasValue) Add("qi.is_final = @p", isFinal.Value);

        var where = string.Join(" AND ", conditions);
        var dir = string.Equals(order, "asc", StringComparison.OrdinalIgnoreCase) ? "ASC" : "DESC";
        var orderBy = (sort ?? "inspectedAt").ToLowerInvariant() switch
        {
            "versionno" => $"qi.version_no {dir}, qi.inspected_at DESC, qi.id DESC",
            "id" => $"qi.id {dir}",
            _ => $"qi.inspected_at {dir}, qi.version_no DESC, qi.id DESC"
        };

        const string from = @"
FROM qc_inspection qi
JOIN dim_inspection_type it ON it.id = qi.inspection_type_id
JOIN dim_qc_result r        ON r.id = qi.result_id
JOIN org_employee e         ON e.id = qi.inspected_by
LEFT JOIN wo_work_order wo       ON wo.id = qi.work_order_id
LEFT JOIN wo_work_order_batch b  ON b.id = qi.batch_id
LEFT JOIN inv_material_lot l     ON l.id = qi.material_lot_id
LEFT JOIN inv_warehouse wh       ON wh.id = l.warehouse_id
LEFT JOIN md_material m          ON m.id = l.material_id";

        var total = Convert.ToInt32(Db.Value($"SELECT COUNT(*) {from} WHERE {where}", args.ToArray()) ?? 0);
        var offset = (page - 1) * pageSize;

        var rows = Db.Query($@"
SELECT qi.id, qi.inspection_no, qi.version_no, qi.is_final, qi.sample_size,
       qi.defect_qty, qi.critical_defect_qty, qi.inspected_at,
       it.code AS type_code, it.name AS type_name,
       wo.id AS wo_id, wo.order_no,
       b.id AS batch_id, b.batch_no,
       l.id AS lot_id, l.lot_no, m.code AS material_code, m.name AS material_name,
       r.code AS result_code, r.name AS result_name,
       e.employee_no, e.name AS employee_name
{from}
WHERE {where}
ORDER BY {orderBy}
OFFSET {offset} ROWS FETCH NEXT {pageSize} ROWS ONLY", args.ToArray());

        var defectsMap = new Dictionary<int, List<object>>();
        if (rows.Count > 0)
        {
            var idCsv = string.Join(",", rows.Select(r => r.Int("id")));
            var dRows = Db.Query($@"
SELECT d.inspection_id, d.defect_category_id, dc.code, dc.name, d.defect_qty,
       ds.code AS sev_code, ds.name AS sev_name
FROM qc_inspection_defect d
JOIN dim_defect_category dc ON dc.id = d.defect_category_id
JOIN dim_defect_severity ds ON ds.id = d.severity_id
WHERE d.inspection_id IN ({idCsv})
ORDER BY ds.weight DESC, d.id ASC");

            foreach (var d in dRows)
            {
                var iid = d.Int("inspection_id");
                if (!defectsMap.TryGetValue(iid, out var list))
                {
                    list = new List<object>();
                    defectsMap[iid] = list;
                }
                list.Add(new
                {
                    defectCategoryId = d.Int("defect_category_id"),
                    code = d.Str("code"),
                    name = d.Str("name"),
                    qty = d.Int("defect_qty"),
                    severity = new { code = d.Str("sev_code"), name = d.Str("sev_name") }
                });
            }
        }

        var items = rows.Select(r => new
        {
            id = r.Int("id"),
            inspectionNo = r.Str("inspection_no"),
            inspectionType = new { code = r.Str("type_code"), name = r.Str("type_name") },
            workOrder = r.IntOrNull("wo_id") is int wid ? new { id = wid, orderNo = r.Str("order_no") } : null,
            batch = r.IntOrNull("batch_id") is int bid ? new { id = bid, batchNo = r.Str("batch_no") } : null,
            lot = r.IntOrNull("lot_id") is int lid ? new { id = lid, lotNo = r.Str("lot_no"), materialCode = r.Str("material_code"), materialName = r.Str("material_name") } : null,
            versionNo = r.Int("version_no"),
            isFinal = r.Bool("is_final"),
            sampleSize = r.Int("sample_size"),
            defectQty = r.Int("defect_qty"),
            criticalDefectQty = r.Int("critical_defect_qty"),
            result = new { code = r.Str("result_code"), name = r.Str("result_name") },
            inspectedBy = new { employeeNo = r.Str("employee_no"), name = r.Str("employee_name") },
            inspectedAt = r.Date("inspected_at"),
            defects = defectsMap.GetValueOrDefault(r.Int("id"), new List<object>())
        }).ToList();

        return Ok(new
        {
            items,
            page,
            pageSize,
            total,
            totalPages = pageSize > 0 ? (int)Math.Ceiling(total / (double)pageSize) : 0
        });
    }
}
