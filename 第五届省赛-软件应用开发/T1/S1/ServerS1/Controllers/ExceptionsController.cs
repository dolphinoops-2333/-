using Microsoft.AspNetCore.Mvc;

namespace ServerS1.Controllers;

[ApiController]
public sealed class ExceptionsController : ApiControllerBase
{
    private static readonly string[] AllowedAttachmentExts = { ".jpg", ".jpeg", ".png", ".webp" };

    /// <summary>1.9.1 异常上报：POST /api/v1/exceptions</summary>
    [HttpPost("api/v1/exceptions")]
    public IActionResult Create([FromBody] CreateExceptionRequest? req)
    {
        var idemKey = Idempotency.RequireKey(Request);

        if (req == null || !req.ExceptionTypeId.HasValue || !req.WorkOrderId.HasValue || string.IsNullOrWhiteSpace(req.Description))
            return Error(400, "exceptionTypeId, workOrderId and description are required.");

        return Idempotency.Run("EXCEPTION", User.UserId, idemKey, req, 201, () =>
        {
            return Db.Transaction((conn, tx) =>
            {
                var woId = req.WorkOrderId!.Value;
                var wo = Db.First(conn, tx, @"
SELECT wo.id, wo.order_no, wo.workshop_id, wo.line_id, st.code AS status_code
FROM wo_work_order wo
JOIN dim_work_order_status st ON st.id = wo.status_id
WHERE wo.id = @1 AND wo.is_deleted = 0", woId);
                if (wo == null) throw new ApiException(404, "Work order not found.");
                EnsureWorkOrderInScope(wo);

                if (wo.Str("status_code") is "CLOSED" or "CANCELLED")
                    throw new ApiException(422, $"Cannot report exception against a {wo.Str("status_code")} work order.");

                var desc = req.Description!.Trim();
                if (desc.Length < 5 || desc.Length > 200)
                    throw new ApiException(422, "Description must be between 5 and 200 characters.");

                // 异常类型必须是启用中的叶子节点（非根节点且无子节点）
                var exTypeId = req.ExceptionTypeId!.Value;
                var exType = Db.First(conn, tx, @"
SELECT t.id, t.parent_id, t.is_active,
       (SELECT COUNT(*) FROM dim_exception_type c WHERE c.parent_id = t.id) AS child_count
FROM dim_exception_type t WHERE t.id = @1", exTypeId);
                if (exType == null || !exType.Bool("is_active") || exType.Raw("parent_id") == null || exType.Int("child_count") > 0)
                    throw new ApiException(422, "exceptionTypeId must be an active leaf node in the exception type dictionary.");

                int? batchId = null;
                string? batchNo = null;
                if (!string.IsNullOrWhiteSpace(req.BatchNo))
                {
                    var batch = Db.First(conn, tx,
                        "SELECT id, work_order_id, batch_no FROM wo_work_order_batch WHERE batch_no = @1 AND is_deleted = 0",
                        req.BatchNo.Trim());
                    if (batch == null || batch.Int("work_order_id") != woId)
                        throw new ApiException(422, "Batch does not belong to this work order.");
                    batchId = batch.Int("id");
                    batchNo = batch.Str("batch_no");
                }

                int? wsId = req.WorkstationId;
                if (wsId.HasValue)
                {
                    var ws = Db.First(conn, tx, "SELECT id, line_id FROM org_workstation WHERE id = @1", wsId.Value);
                    if (ws == null || ws.Int("line_id") != wo.Int("line_id"))
                        throw new ApiException(422, "Workstation does not belong to this work order's production line.");
                }

                var attachments = req.Attachments ?? new List<string>();
                if (attachments.Count > 3)
                    throw new ApiException(422, "At most 3 attachments are allowed.");
                foreach (var url in attachments)
                {
                    if (string.IsNullOrWhiteSpace(url))
                        throw new ApiException(422, "Attachment URL cannot be empty.");
                    var cleanUrl = url.Split('?')[0].Trim();
                    var ext = Path.GetExtension(cleanUrl).ToLowerInvariant();
                    if (Array.IndexOf(AllowedAttachmentExts, ext) < 0)
                        throw new ApiException(422, $"Attachment '{url}' has unsupported file type (allowed: jpg, jpeg, png, webp).");
                }

                var openSt = Db.First(conn, tx, "SELECT id, code, name, is_resolved FROM dim_exception_status WHERE code = 'OPEN'")!;
                var now = DateTime.Now;
                var bd = User.BusinessDate(now);
                var exNo = Db.NextDailyNo(conn, tx, "pr_exception", "exception_no", "EX", bd);

                var exId = Convert.ToInt32(Db.Scalar(conn, tx, @"
INSERT INTO pr_exception
    (exception_no, exception_type_id, work_order_id, batch_id, line_id, workstation_id,
     description, reporter_id, status_id, created_at, is_deleted)
OUTPUT INSERTED.id
VALUES (@1, @2, @3, @4, @5, @6, @7, @8, @9, @10, 0)",
                    exNo, exTypeId, woId, batchId, wo.Int("line_id"), wsId,
                    desc, User.EmployeeId, openSt.Int("id"), now));

                Db.NonQuery(conn, tx, @"
INSERT INTO pr_exception_history (exception_id, from_status_id, to_status_id, action_code, operator_id, action_time, seq_no)
VALUES (@1, NULL, @2, 'SUBMIT', @3, @4, 1)",
                    exId, openSt.Int("id"), User.EmployeeId, now);

                foreach (var url in attachments)
                {
                    Db.NonQuery(conn, tx,
                        "INSERT INTO pr_exception_attachment (exception_id, file_url, file_type) VALUES (@1, @2, 'IMAGE')",
                        exId, url.Trim());
                }

                return (object)new
                {
                    id = exId,
                    exceptionNo = exNo,
                    status = new
                    {
                        id = openSt.Int("id"),
                        code = openSt.Str("code"),
                        name = openSt.Str("name"),
                        isResolved = openSt.Bool("is_resolved")
                    },
                    workOrder = new { id = woId, orderNo = wo.Str("order_no") },
                    batch = batchId.HasValue ? new { id = batchId.Value, batchNo } : null,
                    reporter = new { employeeNo = User.EmployeeNo, name = User.Name },
                    createdAt = now,
                    attachments = attachments.Select(a => a.Trim()).ToList(),
                    history = new[]
                    {
                        new { seqNo = 1, actionCode = "SUBMIT", toStatus = "OPEN", actionTime = now }
                    }
                };
            });
        });
    }

    /// <summary>1.9.2 异常状态流转：POST /api/v1/exceptions/{id}/transitions</summary>
    [HttpPost("api/v1/exceptions/{id:int}/transitions")]
    public IActionResult Transition(int id, [FromBody] ExceptionTransitionRequest? req)
    {
        if (req == null || string.IsNullOrWhiteSpace(req.Action))
            return Error(400, "action is required.");

        var action = req.Action.Trim().ToUpperInvariant();
        if (action is not ("ACK" or "ASSIGN" or "PROCESS" or "CLOSE" or "CANCEL"))
            return Error(409, $"Invalid transition action '{action}'.");

        var body = Db.Transaction((conn, tx) =>
        {
            var ex = Db.First(conn, tx, @"
SELECT e.id, e.exception_no, e.work_order_id, e.status_id, st.code AS status_code,
       l.workshop_id
FROM pr_exception e WITH (UPDLOCK, HOLDLOCK)
JOIN dim_exception_status st ON st.id = e.status_id
JOIN org_line l              ON l.id = e.line_id
WHERE e.id = @1 AND e.is_deleted = 0", id);
            if (ex == null) throw new ApiException(404, "Exception not found.");

            if (ex.IntOrNull("work_order_id") is int woId)
            {
                var woExists = Db.Scalar(conn, tx, "SELECT id FROM wo_work_order WHERE id = @1 AND is_deleted = 0", woId);
                if (woExists == null) throw new ApiException(404, "Associated work order not found.");
            }

            // 仅本车间主管或管理员
            var wsId = ex.Int("workshop_id");
            if (!User.InRole("SUPERVISOR") || (!User.IsAdmin && User.WorkshopId != wsId))
                throw new ApiException(403, "Only the supervisor of this workshop or an administrator may transition this exception.");

            // 严格状态机：OPEN -> ACK -> ACKNOWLEDGED -> ASSIGN -> ASSIGNED -> PROCESS -> PROCESSING -> CLOSE -> CLOSED；仅 OPEN 可 CANCEL
            var cur = ex.Str("status_code");
            var targetCode = (cur, action) switch
            {
                ("OPEN", "ACK") => "ACKNOWLEDGED",
                ("OPEN", "CANCEL") => "CANCELLED",
                ("ACKNOWLEDGED", "ASSIGN") => "ASSIGNED",
                ("ASSIGNED", "PROCESS") => "PROCESSING",
                ("PROCESSING", "CLOSE") => "CLOSED",
                _ => throw new ApiException(409, $"Action '{action}' is not allowed from status '{cur}'.")
            };

            int? assigneeId = null;
            if (action == "ASSIGN")
            {
                if (!req.AssigneeEmployeeId.HasValue)
                    throw new ApiException(422, "assigneeEmployeeId is required for ASSIGN.");
                var emp = Db.First(conn, tx,
                    "SELECT id, workshop_id, is_active FROM org_employee WHERE id = @1", req.AssigneeEmployeeId.Value);
                if (emp == null || !emp.Bool("is_active") || emp.Int("workshop_id") != wsId)
                    throw new ApiException(422, "Assignee must be an active employee in the same workshop.");
                assigneeId = emp.Int("id");
            }

            var targetSt = Db.First(conn, tx,
                "SELECT id, code, name, is_resolved FROM dim_exception_status WHERE code = @1", targetCode)!;
            var now = DateTime.Now;

            switch (action)
            {
                case "ACK":
                    Db.NonQuery(conn, tx,
                        "UPDATE pr_exception SET status_id = @1, acknowledged_by = @2, acknowledged_at = @3 WHERE id = @4",
                        targetSt.Int("id"), User.EmployeeId, now, id);
                    break;
                case "ASSIGN":
                    Db.NonQuery(conn, tx,
                        "UPDATE pr_exception SET status_id = @1, assigned_to = @2, assigned_at = @3 WHERE id = @4",
                        targetSt.Int("id"), assigneeId!.Value, now, id);
                    break;
                case "PROCESS":
                    Db.NonQuery(conn, tx,
                        "UPDATE pr_exception SET status_id = @1 WHERE id = @2",
                        targetSt.Int("id"), id);
                    break;
                case "CLOSE":
                case "CANCEL":
                    Db.NonQuery(conn, tx,
                        "UPDATE pr_exception SET status_id = @1, closed_by = @2, closed_at = @3 WHERE id = @4",
                        targetSt.Int("id"), User.EmployeeId, now, id);
                    break;
            }

            var seq = Convert.ToInt32(Db.Scalar(conn, tx,
                "SELECT ISNULL(MAX(seq_no), 0) + 1 FROM pr_exception_history WITH (UPDLOCK, HOLDLOCK) WHERE exception_id = @1", id));

            Db.NonQuery(conn, tx, @"
INSERT INTO pr_exception_history (exception_id, from_status_id, to_status_id, action_code, operator_id, action_time, seq_no)
VALUES (@1, @2, @3, @4, @5, @6, @7)",
                id, ex.Int("status_id"), targetSt.Int("id"), action, User.EmployeeId, now, seq);

            var historyRows = Db.Rows(conn, tx, @"
SELECT h.seq_no, h.action_code, st.code AS to_status
FROM pr_exception_history h
JOIN dim_exception_status st ON st.id = h.to_status_id
WHERE h.exception_id = @1
ORDER BY h.seq_no ASC", id);

            return (object)new
            {
                id,
                exceptionNo = ex.Str("exception_no"),
                status = new
                {
                    code = targetSt.Str("code"),
                    name = targetSt.Str("name"),
                    isResolved = targetSt.Bool("is_resolved")
                },
                transition = new { actionCode = action, seqNo = seq, actionTime = now },
                history = historyRows.Select(h => new
                {
                    seqNo = h.Int("seq_no"),
                    actionCode = h.Str("action_code"),
                    toStatus = h.Str("to_status")
                }).ToList()
            };
        });

        return Ok(body);
    }

    /// <summary>1.9.3 异常查询：GET /api/v1/exceptions</summary>
    [HttpGet("api/v1/exceptions")]
    public IActionResult List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? statusGroup = null,
        [FromQuery] int? exceptionTypeId = null,
        [FromQuery] int? lineId = null,
        [FromQuery] int? workOrderId = null,
        [FromQuery] string? businessDate = null)
    {
        if (!User.InRole("SUPERVISOR", "PLANNER"))
            return Error(403, "Only supervisors, planners or administrators may query exceptions.");

        Validate.Paging(page, pageSize, maxSize: 100);
        var bd = Validate.ParseDate(businessDate, "businessDate");

        var conditions = new List<string> { "e.is_deleted = 0" };
        var args = new List<object?>();

        void Add(string cond, object val)
        {
            args.Add(val);
            conditions.Add(cond.Replace("@p", "@" + args.Count));
        }

        if (User.DataScope != "ALL")
            conditions.Add($"l.workshop_id = {User.WorkshopId}");

        if (!string.IsNullOrWhiteSpace(statusGroup))
        {
            // IN_PROGRESS -> PROCESSING; RESOLVED -> CLOSED
            var mapped = statusGroup.Trim().ToUpperInvariant() switch
            {
                "IN_PROGRESS" => "PROCESSING",
                "RESOLVED" => "CLOSED",
                var s => s
            };
            Add("st.status_group = @p", mapped);
        }
        if (exceptionTypeId.HasValue) Add("e.exception_type_id = @p", exceptionTypeId.Value);
        if (lineId.HasValue) Add("e.line_id = @p", lineId.Value);
        if (workOrderId.HasValue) Add("e.work_order_id = @p", workOrderId.Value);
        if (bd.HasValue) Add("CAST(e.created_at AS DATE) = @p", bd.Value.Date);

        var where = string.Join(" AND ", conditions);
        const string from = @"
FROM pr_exception e
JOIN dim_exception_type et   ON et.id = e.exception_type_id
JOIN dim_exception_status st ON st.id = e.status_id
JOIN org_line l              ON l.id = e.line_id
JOIN org_employee rep        ON rep.id = e.reporter_id
LEFT JOIN wo_work_order wo       ON wo.id = e.work_order_id
LEFT JOIN wo_work_order_batch b  ON b.id = e.batch_id
LEFT JOIN org_employee asg       ON asg.id = e.assigned_to";

        var total = Convert.ToInt32(Db.Value($"SELECT COUNT(*) {from} WHERE {where}", args.ToArray()) ?? 0);
        var offset = (page - 1) * pageSize;

        var rows = Db.Query($@"
SELECT e.id, e.exception_no, e.created_at,
       et.code AS type_code, et.name AS type_name,
       st.code AS status_code, st.name AS status_name, st.is_resolved,
       wo.id AS wo_id, wo.order_no,
       b.id AS batch_id, b.batch_no,
       rep.employee_no AS rep_no, rep.name AS rep_name,
       asg.employee_no AS asg_no, asg.name AS asg_name,
       ISNULL((SELECT MAX(seq_no) FROM pr_exception_history h WHERE h.exception_id = e.id), 0) AS latest_seq_no
{from}
WHERE {where}
ORDER BY e.created_at DESC, e.id DESC
OFFSET {offset} ROWS FETCH NEXT {pageSize} ROWS ONLY", args.ToArray());

        var items = rows.Select(r => new
        {
            exceptionNo = r.Str("exception_no"),
            type = new { code = r.Str("type_code"), name = r.Str("type_name") },
            status = new { code = r.Str("status_code"), name = r.Str("status_name"), isResolved = r.Bool("is_resolved") },
            workOrder = r.IntOrNull("wo_id") is int wid ? new { id = wid, orderNo = r.Str("order_no") } : null,
            batch = r.IntOrNull("batch_id") is int bid ? new { id = bid, batchNo = r.Str("batch_no") } : null,
            reporter = new { employeeNo = r.Str("rep_no"), name = r.Str("rep_name") },
            assignedTo = r.Raw("asg_no") != null ? new { employeeNo = r.Str("asg_no"), name = r.Str("asg_name") } : null,
            createdAt = r.Date("created_at"),
            latestSeqNo = r.Int("latest_seq_no")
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
