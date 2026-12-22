using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace ServerS1.Controllers;

[ApiController]
public sealed class WorkOrdersController : ApiControllerBase
{
    /// <summary>1.4.1 查询工单列表：GET /api/v1/work-orders</summary>
    [HttpGet("api/v1/work-orders")]
    public IActionResult List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? status = null,
        [FromQuery] string? statusGroup = null,
        [FromQuery] int? lineId = null,
        [FromQuery] int? workshopId = null,
        [FromQuery] int? productId = null,
        [FromQuery] string? priorityCode = null,
        [FromQuery] string? keyword = null,
        [FromQuery] string? plannedStartFrom = null,
        [FromQuery] string? plannedStartTo = null,
        [FromQuery] string? sort = null,
        [FromQuery] string? order = null)
    {
        Validate.Paging(page, pageSize);
        var fromDate = Validate.ParseDate(plannedStartFrom, "plannedStartFrom");
        var toDate = Validate.ParseDate(plannedStartTo, "plannedStartTo");

        var conditions = new List<string> { "wo.is_deleted = 0", User.WorkOrderScope("wo") };
        var args = new List<object?>();

        void Add(string condition, object value)
        {
            args.Add(value);
            conditions.Add(condition.Replace("@p", "@" + args.Count));
        }

        if (!string.IsNullOrWhiteSpace(status)) Add("st.code = @p", status.Trim());
        if (!string.IsNullOrWhiteSpace(statusGroup)) Add("st.status_group = @p", statusGroup.Trim());
        if (lineId.HasValue) Add("wo.line_id = @p", lineId.Value);
        if (workshopId.HasValue) Add("wo.workshop_id = @p", workshopId.Value);
        if (productId.HasValue) Add("wo.product_id = @p", productId.Value);
        if (!string.IsNullOrWhiteSpace(priorityCode)) Add("pr.code = @p", priorityCode.Trim());
        if (fromDate.HasValue) Add("wo.planned_start >= @p", fromDate.Value.Date);
        if (toDate.HasValue) Add("wo.planned_start < @p", toDate.Value.Date.AddDays(1));

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            args.Add("%" + keyword.Trim() + "%");
            var p = "@" + args.Count;
            conditions.Add($"(wo.order_no LIKE {p} OR wo.source_order_no LIKE {p})");
        }

        var where = string.Join(" AND ", conditions);

        var descending = string.Equals(order, "desc", StringComparison.OrdinalIgnoreCase);
        var direction = descending ? "DESC" : "ASC";
        var orderBy = (sort ?? "plannedStart").ToLowerInvariant() switch
        {
            "plannedend" => $"wo.planned_end {direction}, wo.id ASC",
            "orderno" => $"wo.order_no {direction}, wo.id ASC",
            // weight 越大越紧急：asc 让 URGENT 排在最前
            "priority" => $"pr.weight {(descending ? "ASC" : "DESC")}, wo.id ASC",
            "id" => $"wo.id {direction}",
            "plannedstart" => $"wo.planned_start {direction}, wo.id ASC",
            _ => "wo.planned_start ASC, wo.id ASC"
        };

        const string from = @"
FROM wo_work_order wo
JOIN md_product p             ON p.id = wo.product_id
JOIN org_workshop ws          ON ws.id = wo.workshop_id
JOIN org_line l               ON l.id = wo.line_id
JOIN dim_unit u               ON u.id = wo.unit_id
JOIN dim_work_order_status st ON st.id = wo.status_id
JOIN dim_priority pr          ON pr.id = wo.priority_id
JOIN dim_customer_level cl    ON cl.id = wo.customer_level_id
LEFT JOIN (
    SELECT work_order_id,
           SUM(good_qty)   AS good_qty,
           SUM(rework_qty) AS rework_qty,
           SUM(scrap_qty)  AS scrap_qty,
           COUNT(*)        AS batch_count
    FROM wo_work_order_batch
    WHERE is_deleted = 0
    GROUP BY work_order_id
) bq ON bq.work_order_id = wo.id";

        var total = Convert.ToInt32(Db.Value($"SELECT COUNT(*) {from} WHERE {where}", args.ToArray()) ?? 0);
        var offset = (page - 1) * pageSize;

        var rows = Db.Query($@"
SELECT wo.id, wo.order_no, wo.planned_qty, wo.planned_start, wo.planned_end,
       wo.actual_start, wo.actual_end, wo.source_order_no,
       p.id AS product_id, p.code AS product_code, p.name AS product_name, p.image_url,
       ws.id AS workshop_id, ws.code AS workshop_code, ws.name AS workshop_name,
       l.id AS line_id, l.code AS line_code, l.name AS line_name,
       u.id AS unit_id, u.code AS unit_code, u.name AS unit_name,
       st.id AS status_id, st.code AS status_code, st.name AS status_name, st.status_group,
       pr.id AS priority_id, pr.code AS priority_code, pr.name AS priority_name,
       cl.id AS customer_id, cl.code AS customer_code, cl.name AS customer_name,
       ISNULL(bq.good_qty, 0)    AS good_qty,
       ISNULL(bq.rework_qty, 0)  AS rework_qty,
       ISNULL(bq.scrap_qty, 0)   AS scrap_qty,
       ISNULL(bq.batch_count, 0) AS batch_count
{from}
WHERE {where}
ORDER BY {orderBy}
OFFSET {offset} ROWS FETCH NEXT {pageSize} ROWS ONLY", args.ToArray());

        var items = rows.Select(row =>
        {
            decimal planned = row.Dec("planned_qty");
            decimal good = row.Dec("good_qty");
            decimal rework = row.Dec("rework_qty");
            decimal scrap = row.Dec("scrap_qty");

            return new
            {
                id = row.Int("id"),
                orderNo = row.Str("order_no"),
                product = new
                {
                    id = row.Int("product_id"),
                    code = row.Str("product_code"),
                    name = row.Str("product_name"),
                    imageUrl = row.Raw("image_url")
                },
                workshop = new
                {
                    id = row.Int("workshop_id"),
                    code = row.Str("workshop_code"),
                    name = row.Str("workshop_name")
                },
                line = new
                {
                    id = row.Int("line_id"),
                    code = row.Str("line_code"),
                    name = row.Str("line_name")
                },
                plannedQty = planned,
                unit = new
                {
                    id = row.Int("unit_id"),
                    code = row.Str("unit_code"),
                    name = row.Str("unit_name")
                },
                plannedStart = row.Date("planned_start"),
                plannedEnd = row.Date("planned_end"),
                actualStart = row.Date("actual_start"),
                actualEnd = row.Date("actual_end"),
                status = new
                {
                    id = row.Int("status_id"),
                    code = row.Str("status_code"),
                    name = row.Str("status_name"),
                    statusGroup = row.Str("status_group")
                },
                priority = new
                {
                    id = row.Int("priority_id"),
                    code = row.Str("priority_code"),
                    name = row.Str("priority_name")
                },
                customerLevel = new
                {
                    id = row.Int("customer_id"),
                    code = row.Str("customer_code"),
                    name = row.Str("customer_name")
                },
                sourceOrderNo = row.Raw("source_order_no"),
                quantities = new
                {
                    planned,
                    good,
                    rework,
                    scrap,
                    remaining = Math.Max(0m, planned - good - rework - scrap)
                },
                batchCount = row.Int("batch_count")
            };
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

    /// <summary>1.4.2 查询工单详情：GET /api/v1/work-orders/{id}</summary>
    [HttpGet("api/v1/work-orders/{id:int}")]
    public IActionResult Detail(int id)
    {
        var wo = Db.QueryFirst("SELECT * FROM wo_work_order WHERE id = @1 AND is_deleted = 0", id);
        if (wo == null) return Error(404, "Work order not found.");
        EnsureWorkOrderInScope(wo);

        var bom = Db.QueryFirst(
            "SELECT id, version AS version_no, effective_from, effective_to FROM md_bom WHERE id = @1",
            wo.Int("snapshot_bom_id"));

        var routing = Db.QueryFirst(
            "SELECT id, version AS version_no FROM md_routing WHERE id = @1",
            wo.Int("snapshot_routing_id"));

        var operations = Db.Query(@"
SELECT o.id, o.seq_no, o.planned_qty, o.reported_good_qty, o.reported_rework_qty, o.reported_scrap_qty,
       o.process_id, p.code AS process_code, p.name AS process_name,
       s.code AS status_code, s.name AS status_name
FROM wo_work_order_operation o
JOIN md_process p           ON p.id = o.process_id
JOIN dim_operation_status s ON s.id = o.status_id
WHERE o.work_order_id = @1
ORDER BY o.seq_no", id);

        List<FefoHelper.SnapshotMaterial> materials;
        using (var conn = new SqlConnection(Db.ConnectionString))
        {
            conn.Open();
            materials = FefoHelper.GetSnapshotMaterials(conn, null, id, wo.Int("snapshot_bom_id"), wo.Dec("planned_qty"));
        }

        var batches = Db.Query(@"
SELECT b.id, b.batch_no, b.planned_qty, b.good_qty, b.rework_qty, b.scrap_qty,
       b.produced_at, b.expiry_date, s.code AS status_code, s.name AS status_name
FROM wo_work_order_batch b
JOIN dim_batch_status s ON s.id = b.status_id
WHERE b.work_order_id = @1 AND b.is_deleted = 0
ORDER BY b.batch_no", id);

        // 最近 5 条报工记录（含已冲销）
        var reports = Db.Query(@"
SELECT TOP 5 r.report_no, r.report_time, r.business_date, r.is_reversed,
       e.employee_no, e.name AS employee_name,
       ISNULL(q.good_qty, 0)   AS good_qty,
       ISNULL(q.rework_qty, 0) AS rework_qty,
       ISNULL(q.scrap_qty, 0)  AS scrap_qty
FROM pr_report r
JOIN org_employee e ON e.id = r.employee_id
OUTER APPLY (
    SELECT SUM(CASE WHEN t.code = 'GOOD'   THEN l.qty ELSE 0 END) AS good_qty,
           SUM(CASE WHEN t.code = 'REWORK' THEN l.qty ELSE 0 END) AS rework_qty,
           SUM(CASE WHEN t.code = 'SCRAP'  THEN l.qty ELSE 0 END) AS scrap_qty
    FROM pr_report_line l
    JOIN dim_report_qty_type t ON t.id = l.qty_type_id
    WHERE l.report_id = r.id
) q
WHERE r.work_order_id = @1
ORDER BY r.report_time DESC, r.id DESC", id);

        return Ok(new
        {
            snapshot = new
            {
                bomId = bom?.Int("id") ?? 0,
                bomVersion = bom?.Int("version_no") ?? 0,
                bomEffectiveFrom = bom?.DateText("effective_from"),
                bomEffectiveTo = bom?.DateText("effective_to"),
                routingId = routing?.Int("id") ?? 0,
                routingVersion = routing?.Int("version_no") ?? 0
            },
            operations = operations.Select(o =>
            {
                decimal opPlanned = o.Dec("planned_qty");
                decimal opGood = o.Dec("reported_good_qty");
                decimal opRework = o.Dec("reported_rework_qty");
                decimal opScrap = o.Dec("reported_scrap_qty");
                return new
                {
                    id = o.Int("id"),
                    seqNo = o.Int("seq_no"),
                    process = new { id = o.Int("process_id"), code = o.Str("process_code"), name = o.Str("process_name") },
                    plannedQty = opPlanned,
                    reportedGoodQty = opGood,
                    reportedReworkQty = opRework,
                    reportedScrapQty = opScrap,
                    remainingQty = Math.Max(0m, opPlanned - opGood - opRework - opScrap),
                    status = new { code = o.Str("status_code"), name = o.Str("status_name") }
                };
            }),
            materials = materials.Select(m => new
            {
                materialId = m.MaterialId,
                materialCode = m.MaterialCode,
                materialName = m.MaterialName,
                unit = new { id = m.UnitId, code = m.UnitCode, name = m.UnitName },
                requiredQty = m.RequiredQty,
                issuedQty = m.IssuedQty,
                remainingToIssueQty = m.RemainingToIssueQty,
                isSubstitute = m.IsSubstitute
            }),
            batches = batches.Select(b => new
            {
                id = b.Int("id"),
                batchNo = b.Str("batch_no"),
                plannedQty = b.Dec("planned_qty"),
                goodQty = b.Dec("good_qty"),
                reworkQty = b.Dec("rework_qty"),
                scrapQty = b.Dec("scrap_qty"),
                status = new { code = b.Str("status_code"), name = b.Str("status_name") },
                producedAt = b.Date("produced_at"),
                expiryDate = b.DateText("expiry_date")
            }),
            recentReports = reports.Select(r => new
            {
                reportNo = r.Str("report_no"),
                reportTime = r.Date("report_time"),
                businessDate = r.DateText("business_date"),
                employeeNo = r.Str("employee_no"),
                employeeName = r.Str("employee_name"),
                quantities = new
                {
                    good = r.Dec("good_qty"),
                    rework = r.Dec("rework_qty"),
                    scrap = r.Dec("scrap_qty")
                }
            })
        });
    }

    /// <summary>1.4.3 工单开工：POST /api/v1/work-orders/{id}/start</summary>
    [HttpPost("api/v1/work-orders/{id:int}/start")]
    public IActionResult Start(int id) =>
        Transition(id, "START", "RELEASED", "STARTED", requireSupervisor: false, requireOperator: true, reason: null);

    /// <summary>1.4.4 工单暂停：POST /api/v1/work-orders/{id}/pause</summary>
    [HttpPost("api/v1/work-orders/{id:int}/pause")]
    public IActionResult Pause(int id, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] PauseRequest? req) =>
        Transition(id, "PAUSE", "STARTED", "PAUSED", requireSupervisor: true, requireOperator: false, reason: req?.Reason);

    /// <summary>1.4.5 工单恢复：POST /api/v1/work-orders/{id}/resume</summary>
    [HttpPost("api/v1/work-orders/{id:int}/resume")]
    public IActionResult Resume(int id) =>
        Transition(id, "RESUME", "PAUSED", "STARTED", requireSupervisor: true, requireOperator: false, reason: null);

    /// <summary>1.6.1 查询领料进度与 FEFO 批次建议：GET /api/v1/work-orders/{id}/materials</summary>
    [HttpGet("api/v1/work-orders/{id:int}/materials")]
    public IActionResult Materials(int id, [FromQuery] bool includeIneligible = true)
    {
        var wo = Db.QueryFirst(
            "SELECT id, order_no, workshop_id, line_id, snapshot_bom_id, planned_qty FROM wo_work_order WHERE id = @1 AND is_deleted = 0", id);
        if (wo == null) return Error(404, "Work order not found.");
        EnsureWorkOrderInScope(wo);

        var businessDate = User.BusinessDate(DateTime.Now);
        using var conn = new SqlConnection(Db.ConnectionString);
        conn.Open();

        var mats = FefoHelper.GetSnapshotMaterials(conn, null, id, wo.Int("snapshot_bom_id"), wo.Dec("planned_qty"));
        var items = new List<object>();

        foreach (var m in mats)
        {
            var allLots = FefoHelper.EvaluateLots(conn, null, m.MaterialId, businessDate);
            var recommendedLotNo = allLots.FirstOrDefault(l => l.Recommended)?.LotNo;
            var filtered = includeIneligible ? allLots : allLots.Where(l => l.Eligible).ToList();

            items.Add(new
            {
                materialId = m.MaterialId,
                materialCode = m.MaterialCode,
                materialName = m.MaterialName,
                unit = new { code = m.UnitCode, name = m.UnitName },
                requiredQty = m.RequiredQty,
                issuedQty = m.IssuedQty,
                remainingToIssueQty = m.RemainingToIssueQty,
                recommendedLotNo,
                lots = filtered.Select(l => new
                {
                    lotNo = l.LotNo,
                    productionDate = l.ProductionDate,
                    expiryDate = l.ExpiryDate,
                    onHandQty = l.OnHandQty,
                    reservedQty = l.ReservedQty,
                    availableQty = l.AvailableQty,
                    statusCode = l.StatusCode,
                    qcStatusCode = l.QcStatusCode,
                    eligible = l.Eligible,
                    ineligibleReason = l.IneligibleReason,
                    recommended = l.Recommended
                })
            });
        }

        return Ok(new
        {
            workOrderId = wo.Int("id"),
            orderNo = wo.Str("order_no"),
            businessDate = businessDate.ToString("yyyy-MM-dd"),
            items
        });
    }

    private IActionResult Transition(int id, string action, string requiredStatus, string targetStatus,
        bool requireSupervisor, bool requireOperator, string? reason)
    {
        var (status, body) = Db.Transaction((conn, tx) =>
        {
            // UPDLOCK + HOLDLOCK：并发下同一工单串行化，至多一个成功，其余 409
            var wo = Db.First(conn, tx, @"
SELECT wo.id, wo.order_no, wo.status_id, wo.workshop_id, wo.line_id, wo.actual_start,
       st.code AS status_code, st.name AS status_name
FROM wo_work_order wo WITH (UPDLOCK, HOLDLOCK)
JOIN dim_work_order_status st ON st.id = wo.status_id
WHERE wo.id = @1 AND wo.is_deleted = 0", id);

            if (wo == null) throw new ApiException(404, "Work order not found.");
            EnsureWorkOrderInScope(wo);

            if (requireOperator && (!User.InRole("OPERATOR") || (!User.IsAdmin && wo.Int("line_id") != (User.LineId ?? 0))))
                throw new ApiException(403, "Only the operator of this line or an administrator may start production.");
            if (requireSupervisor && (!User.InRole("SUPERVISOR") || (!User.IsAdmin && wo.Int("workshop_id") != User.WorkshopId)))
                throw new ApiException(403, "Only the workshop supervisor or an administrator may do this.");

            if (wo.Str("status_code") != requiredStatus)
                throw new ApiException(409, $"Work order status is {wo.Str("status_code")}, expected {requiredStatus}.");

            // 不按 is_active 过滤（PAUSED 在字典中 is_active = 0）
            var targetId = Convert.ToInt32(Db.Scalar(conn, tx,
                "SELECT id FROM dim_work_order_status WHERE code = @1", targetStatus));
            var fromId = wo.Int("status_id");

            var affected = Db.NonQuery(conn, tx,
                "UPDATE wo_work_order SET status_id = @1 WHERE id = @2 AND status_id = @3",
                targetId, id, fromId);
            if (affected != 1)
                throw new ApiException(409, "Work order status was modified concurrently.");

            if (action == "START" && wo.Raw("actual_start") == null)
                Db.NonQuery(conn, tx, "UPDATE wo_work_order SET actual_start = SYSDATETIME() WHERE id = @1", id);

            var seq = Convert.ToInt32(Db.Scalar(conn, tx,
                "SELECT ISNULL(MAX(seq_no), 0) + 1 FROM wo_work_order_status_history WITH (UPDLOCK, HOLDLOCK) WHERE work_order_id = @1", id));

            var now = DateTime.Now;
            Db.NonQuery(conn, tx, @"
INSERT INTO wo_work_order_status_history
    (work_order_id, from_status_id, to_status_id, action_code, operator_id, action_time, reason, seq_no)
VALUES (@1, @2, @3, @4, @5, @6, @7, @8)",
                id, fromId, targetId, action, User.EmployeeId, now, string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(), seq);

            var newStatus = Db.First(conn, tx,
                "SELECT id, code, name, status_group FROM dim_work_order_status WHERE id = @1", targetId)!;
            var actualStart = Db.Scalar(conn, tx, "SELECT actual_start FROM wo_work_order WHERE id = @1", id);

            var payload = new Dictionary<string, object?>
            {
                ["id"] = id,
                ["orderNo"] = wo.Str("order_no"),
                ["status"] = new
                {
                    id = newStatus.Int("id"),
                    code = newStatus.Str("code"),
                    name = newStatus.Str("name"),
                    statusGroup = newStatus.Str("status_group")
                },
                ["actualStart"] = actualStart
            };

            if (action != "START")
            {
                payload["history"] = new
                {
                    actionCode = action,
                    fromStatus = new { code = wo.Str("status_code"), name = wo.Str("status_name") },
                    toStatus = new { code = newStatus.Str("code"), name = newStatus.Str("name") },
                    seqNo = seq,
                    @operator = new { employeeNo = User.EmployeeNo, name = User.Name },
                    actionTime = now
                };
            }

            return (200, (object)payload);
        });

        return new ObjectResult(body) { StatusCode = status };
    }
}
