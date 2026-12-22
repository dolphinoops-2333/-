using System.Text.Json;

namespace DesktopS3.Core;

public sealed record ExceptionListItem(
    int Id,
    string ExceptionNo,
    string TypeCode,
    string TypeName,
    string CategoryCode,
    string CategoryName,
    string Description,
    int? WorkOrderId,
    string? OrderNo,
    string? ProductCode,
    string? ProductName,
    string? BatchNo,
    int LineId,
    string LineCode,
    int WorkshopId,
    string WorkshopCode,
    string? StationCode,
    string StatusCode,
    string StatusName,
    DateTime CreatedAt,
    DateTime? ClosedAt,
    string ReporterName,
    string? AssigneeName,
    bool IsOverdueOpen);

public sealed record ExceptionKpiSummary(
    int ActiveCount,
    int OverdueOpenCount,
    int AssignedCount,
    int ProcessingCount,
    int ClosedTodayCount);

public sealed record EligibleAssigneeItem(
    int EmployeeId,
    string EmployeeNo,
    string Name,
    string RoleName,
    string WorkshopCode)
{
    public string DisplayText => $"{EmployeeNo} · {Name} ({RoleName} · {WorkshopCode})";
}

public sealed record ExceptionTimelineItem(
    int SeqNo,
    string ActionCode,
    string FromStatus,
    string ToStatus,
    string OperatorName,
    DateTime ActionTime,
    string? Note);

public sealed record ExceptionDetailModel(
    ExceptionListItem Header,
    string? AcknowledgedByName,
    DateTime? AcknowledgedAt,
    DateTime? AssignedAt,
    string? ClosedByName,
    bool CanAcknowledge,
    bool CanAssign,
    bool CanStartProcessing,
    bool CanClose,
    bool CanCancel,
    List<EligibleAssigneeItem> EligibleAssignees,
    List<ExceptionTimelineItem> Timeline);

/// <summary>
/// 1.8 & 1.9 Exception Closure queries and strict forward state-machine transactions.
/// </summary>
public static class ExceptionService
{
    public static (List<ExceptionListItem> Items, ExceptionKpiSummary Kpis) LoadList(CurrentUser user, DateTime now)
    {
        var (_, bizDate) = ShiftClock.Resolve(now);
        var scope = user.ExceptionScopeSql("ex", "wo", "l");

        var rows = Db.Query($@"
SELECT ex.id, ex.exception_no, ex.description, ex.created_at, ex.closed_at,
       ex.work_order_id,
       et.code AS type_code, et.name AS type_name,
       etp.code AS cat_code, etp.name AS cat_name,
       es.code AS status_code, es.name AS status_name,
       wo.order_no, p.code AS product_code, p.name AS product_name,
       b.batch_no,
       COALESCE(ex.line_id, wo.line_id) AS eff_line_id,
       l.code AS line_code,
       COALESCE(wo.workshop_id, l.workshop_id) AS eff_workshop_id,
       w.code AS workshop_code,
       ws.code AS station_code,
       rep.name AS reporter_name,
       asg.name AS assignee_name
FROM pr_exception ex
JOIN dim_exception_type et ON et.id = ex.exception_type_id
JOIN dim_exception_type etp ON etp.id = COALESCE(et.parent_id, et.id)
JOIN dim_exception_status es ON es.id = ex.status_id
LEFT JOIN wo_work_order wo ON wo.id = ex.work_order_id
LEFT JOIN md_product p ON p.id = wo.product_id
LEFT JOIN wo_work_order_batch b ON b.id = ex.batch_id
LEFT JOIN org_line l ON l.id = COALESCE(ex.line_id, wo.line_id)
LEFT JOIN org_workshop w ON w.id = COALESCE(wo.workshop_id, l.workshop_id)
LEFT JOIN org_workstation ws ON ws.id = ex.workstation_id
JOIN org_employee rep ON rep.id = ex.reporter_id
LEFT JOIN org_employee asg ON asg.id = ex.assigned_to
WHERE ex.is_deleted = 0 AND {scope}
ORDER BY
  CASE es.code
    WHEN 'OPEN' THEN 1
    WHEN 'ACKNOWLEDGED' THEN 2
    WHEN 'ASSIGNED' THEN 3
    WHEN 'PROCESSING' THEN 4
    WHEN 'CLOSED' THEN 5
    WHEN 'CANCELLED' THEN 6
    ELSE 7
  END ASC,
  ex.created_at DESC, ex.id DESC");

        var list = new List<ExceptionListItem>(rows.Count);
        int active = 0, overdue = 0, assigned = 0, processing = 0, closedToday = 0;

        foreach (var r in rows)
        {
            var st = r.Str("status_code");
            var created = r.Date("created_at") ?? now;
            var closed = r.Date("closed_at");
            var isOverdue = st == "OPEN" && (now - created).TotalMinutes > 120.0;

            if (st is "OPEN" or "ACKNOWLEDGED" or "ASSIGNED" or "PROCESSING") active++;
            if (isOverdue) overdue++;
            if (st == "ASSIGNED") assigned++;
            if (st == "PROCESSING") processing++;
            // CANCELLED is never counted as a closure
            if (st == "CLOSED" && closed.HasValue && closed.Value.Date == bizDate.Date) closedToday++;

            list.Add(new ExceptionListItem(
                r.Int("id"),
                r.Str("exception_no"),
                r.Str("type_code"),
                r.Str("type_name"),
                r.Str("cat_code"),
                r.Str("cat_name"),
                r.Str("description"),
                r.IntOrNull("work_order_id"),
                r.StrOrNull("order_no"),
                r.StrOrNull("product_code"),
                r.StrOrNull("product_name"),
                r.StrOrNull("batch_no"),
                r.Int("eff_line_id"),
                r.Str("line_code"),
                r.Int("eff_workshop_id"),
                r.Str("workshop_code"),
                r.StrOrNull("station_code"),
                st,
                r.Str("status_name"),
                created,
                closed,
                r.Str("reporter_name"),
                r.StrOrNull("assignee_name"),
                isOverdue));
        }

        return (list, new ExceptionKpiSummary(active, overdue, assigned, processing, closedToday));
    }

    public static ExceptionDetailModel LoadDetail(CurrentUser user, int exceptionId)
    {
        var now = DateTime.Now;
        var scope = user.ExceptionScopeSql("ex", "wo", "l");

        var r = Db.QueryFirst($@"
SELECT ex.id, ex.exception_no, ex.description, ex.created_at,
       ex.acknowledged_at, ex.assigned_at, ex.closed_at,
       ex.work_order_id,
       et.code AS type_code, et.name AS type_name,
       etp.code AS cat_code, etp.name AS cat_name,
       es.code AS status_code, es.name AS status_name,
       wo.order_no, p.code AS product_code, p.name AS product_name,
       b.batch_no,
       COALESCE(ex.line_id, wo.line_id) AS eff_line_id,
       l.code AS line_code,
       COALESCE(wo.workshop_id, l.workshop_id) AS eff_workshop_id,
       w.code AS workshop_code,
       ws.code AS station_code,
       rep.name AS reporter_name,
       ack.name AS ack_name,
       asg.name AS assignee_name,
       cls.name AS closed_name
FROM pr_exception ex
JOIN dim_exception_type et ON et.id = ex.exception_type_id
JOIN dim_exception_type etp ON etp.id = COALESCE(et.parent_id, et.id)
JOIN dim_exception_status es ON es.id = ex.status_id
LEFT JOIN wo_work_order wo ON wo.id = ex.work_order_id
LEFT JOIN md_product p ON p.id = wo.product_id
LEFT JOIN wo_work_order_batch b ON b.id = ex.batch_id
LEFT JOIN org_line l ON l.id = COALESCE(ex.line_id, wo.line_id)
LEFT JOIN org_workshop w ON w.id = COALESCE(wo.workshop_id, l.workshop_id)
LEFT JOIN org_workstation ws ON ws.id = ex.workstation_id
JOIN org_employee rep ON rep.id = ex.reporter_id
LEFT JOIN org_employee ack ON ack.id = ex.acknowledged_by
LEFT JOIN org_employee asg ON asg.id = ex.assigned_to
LEFT JOIN org_employee cls ON cls.id = ex.closed_by
WHERE ex.id = @1 AND ex.is_deleted = 0 AND {scope}", exceptionId)
            ?? throw new BusinessException("Exception not found or outside your data scope.");

        var st = r.Str("status_code");
        var wsId = r.Int("eff_workshop_id");
        var lineId = r.Int("eff_line_id");
        var catCode = r.Str("cat_code");
        var created = r.Date("created_at") ?? now;

        var header = new ExceptionListItem(
            r.Int("id"),
            r.Str("exception_no"),
            r.Str("type_code"),
            r.Str("type_name"),
            catCode,
            r.Str("cat_name"),
            r.Str("description"),
            r.IntOrNull("work_order_id"),
            r.StrOrNull("order_no"),
            r.StrOrNull("product_code"),
            r.StrOrNull("product_name"),
            r.StrOrNull("batch_no"),
            lineId,
            r.Str("line_code"),
            wsId,
            r.Str("workshop_code"),
            r.StrOrNull("station_code"),
            st,
            r.Str("status_name"),
            created,
            r.Date("closed_at"),
            r.Str("reporter_name"),
            r.StrOrNull("assignee_name"),
            st == "OPEN" && (now - created).TotalMinutes > 120.0);

        // Eligible assignees: active employees of the SAME workshop only (1.9 spec)
        var assigneeRows = Db.Query(@"
SELECT e.id, e.employee_no, e.name, r.name AS role_name, w.code AS workshop_code
FROM org_employee e
JOIN dim_role r ON r.id = e.role_id
JOIN org_workshop w ON w.id = e.workshop_id
WHERE e.is_active = 1 AND e.workshop_id = @1
ORDER BY e.employee_no ASC", wsId);

        var assignees = assigneeRows.Select(a => new EligibleAssigneeItem(
            a.Int("id"), a.Str("employee_no"), a.Str("name"), a.Str("role_name"), a.Str("workshop_code"))).ToList();

        // Audit timeline (seq_no ASC) + notes from sys_audit_log
        var histRows = Db.Query(@"
SELECT h.seq_no, h.action_code, h.action_time,
       fs.name AS from_status, ts.name AS to_status,
       e.name AS operator_name
FROM pr_exception_history h
LEFT JOIN dim_exception_status fs ON fs.id = h.from_status_id
JOIN dim_exception_status ts ON ts.id = h.to_status_id
JOIN org_employee e ON e.id = h.operator_id
WHERE h.exception_id = @1
ORDER BY h.seq_no ASC, h.id ASC", exceptionId);

        var auditRows = Db.Query(@"
SELECT action_code, new_value, operated_at
FROM sys_audit_log
WHERE entity_type = 'PR_EXCEPTION' AND entity_id = @1
ORDER BY id ASC", exceptionId);

        var noteBySeq = new Dictionary<int, string>();
        var noteByAction = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ar in auditRows)
        {
            var nv = ar.StrOrNull("new_value");
            if (string.IsNullOrWhiteSpace(nv)) continue;
            try
            {
                using var doc = JsonDocument.Parse(nv);
                var note = doc.RootElement.TryGetProperty("note", out var np) ? np.GetString() : null;
                if (!string.IsNullOrWhiteSpace(note))
                {
                    if (doc.RootElement.TryGetProperty("seqNo", out var sp) && sp.TryGetInt32(out var seq))
                        noteBySeq[seq] = note;
                    else
                        noteByAction[ar.Str("action_code")] = note;
                }
            }
            catch
            {
                noteByAction[ar.Str("action_code")] = nv;
            }
        }

        var timeline = histRows.Select(h =>
        {
            var seq = h.Int("seq_no");
            var act = h.Str("action_code");
            string? note = null;
            if (!noteBySeq.TryGetValue(seq, out note))
                noteByAction.TryGetValue(act, out note);

            return new ExceptionTimelineItem(
                seq,
                act,
                h.StrOrNull("from_status") ?? "—",
                h.Str("to_status"),
                h.Str("operator_name"),
                h.Date("action_time") ?? now,
                note);
        }).ToList();

        var canManage = user.CanManageException(wsId);
        var canAck = st == "OPEN" && user.CanAcknowledgeException(wsId, lineId, catCode);
        var canAssign = st == "ACKNOWLEDGED" && canManage;
        var canProcess = st == "ASSIGNED" && canManage;
        var canClose = st == "PROCESSING" && canManage;
        var canCancel = (st is "OPEN" or "ACKNOWLEDGED") && canManage;

        return new ExceptionDetailModel(
            header,
            r.StrOrNull("ack_name"),
            r.Date("acknowledged_at"),
            r.Date("assigned_at"),
            r.StrOrNull("closed_name"),
            canAck, canAssign, canProcess, canClose, canCancel,
            assignees,
            timeline);
    }

    public static void Acknowledge(CurrentUser user, int exceptionId) =>
        Transition(user, exceptionId, "ACK", new[] { "OPEN" }, "ACKNOWLEDGED",
            assigneeId: null, note: "Acknowledged", allowQcForQuality: true);

    public static void Assign(CurrentUser user, int exceptionId, int assigneeEmployeeId) =>
        Transition(user, exceptionId, "ASSIGN", new[] { "ACKNOWLEDGED" }, "ASSIGNED",
            assigneeId: assigneeEmployeeId, note: null, allowQcForQuality: false);

    public static void StartProcessing(CurrentUser user, int exceptionId) =>
        Transition(user, exceptionId, "PROCESS", new[] { "ASSIGNED" }, "PROCESSING",
            assigneeId: null, note: "Started processing", allowQcForQuality: false);

    public static void Close(CurrentUser user, int exceptionId, string closureNote)
    {
        var trimmed = (closureNote ?? "").Trim();
        if (trimmed.Length < 2 || trimmed.Length > 100)
            throw new BusinessException("Closure note must be between 2 and 100 characters.");

        Transition(user, exceptionId, "CLOSE", new[] { "PROCESSING" }, "CLOSED",
            assigneeId: null, note: trimmed, allowQcForQuality: false);
    }

    public static void Cancel(CurrentUser user, int exceptionId, string cancelReason)
    {
        var trimmed = (cancelReason ?? "").Trim();
        if (trimmed.Length < 2 || trimmed.Length > 100)
            throw new BusinessException("Cancel reason must be between 2 and 100 characters.");

        Transition(user, exceptionId, "CANCEL", new[] { "OPEN", "ACKNOWLEDGED" }, "CANCELLED",
            assigneeId: null, note: trimmed, allowQcForQuality: false);
    }

    private static void Transition(
        CurrentUser user,
        int exceptionId,
        string actionCode,
        string[] allowedFromStatuses,
        string targetStatus,
        int? assigneeId,
        string? note,
        bool allowQcForQuality)
    {
        Db.Transaction((conn, tx) =>
        {
            var ex = Db.First(conn, tx, @"
SELECT ex.id, ex.status_id, es.code AS status_code,
       COALESCE(ex.line_id, wo.line_id) AS eff_line_id,
       COALESCE(wo.workshop_id, l.workshop_id) AS eff_workshop_id,
       etp.code AS cat_code
FROM pr_exception ex WITH (UPDLOCK, HOLDLOCK)
JOIN dim_exception_status es ON es.id = ex.status_id
JOIN dim_exception_type et ON et.id = ex.exception_type_id
JOIN dim_exception_type etp ON etp.id = COALESCE(et.parent_id, et.id)
LEFT JOIN wo_work_order wo ON wo.id = ex.work_order_id
LEFT JOIN org_line l ON l.id = COALESCE(ex.line_id, wo.line_id)
WHERE ex.id = @1 AND ex.is_deleted = 0", exceptionId)
                ?? throw new BusinessException("Exception not found.");

            var wsId = ex.Int("eff_workshop_id");
            var lineId = ex.Int("eff_line_id");
            var catCode = ex.Str("cat_code");

            if (allowQcForQuality)
            {
                if (!user.CanAcknowledgeException(wsId, lineId, catCode))
                    throw new BusinessException("Only a workshop SUPERVISOR, ADMIN, or in-scope QC inspector (for QUALITY exceptions) can acknowledge this exception.");
            }
            else
            {
                if (!user.CanManageException(wsId))
                    throw new BusinessException("Only a SUPERVISOR of the exception's workshop or an ADMIN can perform this action.");
            }

            var currentStatus = ex.Str("status_code");
            if (currentStatus is "CLOSED" or "CANCELLED")
                throw new BusinessException($"Exception is in terminal status ({currentStatus}) and cannot be modified or reopened.");
            if (!allowedFromStatuses.Contains(currentStatus, StringComparer.OrdinalIgnoreCase))
                throw new BusinessException($"Invalid transition: cannot perform {actionCode} from status {currentStatus}.");

            string? effectiveNote = note;
            if (actionCode == "ASSIGN")
            {
                if (!assigneeId.HasValue)
                    throw new BusinessException("Please select an eligible assignee.");

                var emp = Db.First(conn, tx, @"
SELECT e.id, e.employee_no, e.name, e.workshop_id, e.is_active, w.code AS workshop_code
FROM org_employee e
JOIN org_workshop w ON w.id = e.workshop_id
WHERE e.id = @1", assigneeId.Value);

                if (emp == null || !emp.Bool("is_active") || emp.Int("workshop_id") != wsId)
                    throw new BusinessException("Assignee must be an active employee of the same workshop.");

                effectiveNote = $"Assigned to {emp.Str("employee_no")} {emp.Str("name")} ({emp.Str("workshop_code")})";
            }

            var toStatusId = Convert.ToInt32(Db.Scalar(conn, tx,
                "SELECT id FROM dim_exception_status WHERE code = @1", targetStatus)
                ?? throw new BusinessException($"Status {targetStatus} not found."));

            var now = DateTime.Now;
            switch (actionCode)
            {
                case "ACK":
                    Db.NonQuery(conn, tx,
                        "UPDATE pr_exception SET status_id = @1, acknowledged_by = @2, acknowledged_at = @3 WHERE id = @4",
                        toStatusId, user.EmployeeId, now, exceptionId);
                    break;
                case "ASSIGN":
                    Db.NonQuery(conn, tx,
                        "UPDATE pr_exception SET status_id = @1, assigned_to = @2, assigned_at = @3 WHERE id = @4",
                        toStatusId, assigneeId!.Value, now, exceptionId);
                    break;
                case "PROCESS":
                    Db.NonQuery(conn, tx,
                        "UPDATE pr_exception SET status_id = @1 WHERE id = @2",
                        toStatusId, exceptionId);
                    break;
                case "CLOSE":
                    Db.NonQuery(conn, tx,
                        "UPDATE pr_exception SET status_id = @1, closed_by = @2, closed_at = @3 WHERE id = @4",
                        toStatusId, user.EmployeeId, now, exceptionId);
                    break;
                case "CANCEL":
                    Db.NonQuery(conn, tx,
                        "UPDATE pr_exception SET status_id = @1, closed_by = @2, closed_at = @3 WHERE id = @4",
                        toStatusId, user.EmployeeId, now, exceptionId);
                    break;
            }

            var maxSeq = Convert.ToInt32(Db.Scalar(conn, tx,
                "SELECT ISNULL(MAX(seq_no), 0) FROM pr_exception_history WITH (UPDLOCK, HOLDLOCK) WHERE exception_id = @1",
                exceptionId) ?? 0);
            var nextSeq = maxSeq + 1;

            Db.NonQuery(conn, tx, @"
INSERT INTO pr_exception_history (exception_id, from_status_id, to_status_id, action_code, operator_id, action_time, seq_no)
VALUES (@1, @2, @3, @4, @5, @6, @7)",
                exceptionId, ex.Int("status_id"), toStatusId, actionCode, user.EmployeeId, now, nextSeq);

            Db.NonQuery(conn, tx, @"
INSERT INTO sys_audit_log (entity_type, entity_id, action_code, old_value, new_value, operator_id, operated_at)
VALUES ('PR_EXCEPTION', @1, @2, @3, @4, @5, @6)",
                exceptionId,
                actionCode,
                JsonSerializer.Serialize(new { status = currentStatus }),
                JsonSerializer.Serialize(new { status = targetStatus, seqNo = nextSeq, note = effectiveNote }),
                user.EmployeeId,
                now);
        });
    }
}
