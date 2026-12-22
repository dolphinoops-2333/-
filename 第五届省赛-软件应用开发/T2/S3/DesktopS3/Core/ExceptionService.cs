using System.Data;

namespace DesktopS3.Core;

public sealed record ExceptionRow(
    int ExceptionId,
    string ExceptionNo,
    int StoreId,
    string CategoryName,
    string SeverityName,
    int StatusId,
    string StatusName,
    string Description,
    string? BatchNo,
    string? OvenCode,
    string? OvenName,
    DateTime CreatedAt,
    DateTime? ClosedAt,
    string? AssigneeName,
    bool IsOverdue,
    string AgeDisplay)
{
    public string RelatedBatchOven
    {
        get
        {
            var b = string.IsNullOrWhiteSpace(BatchNo) ? "—" : BatchNo;
            var o = string.IsNullOrWhiteSpace(OvenCode) ? "—" : $"{OvenCode} ({OvenName})";
            return $"{b}\n{o}";
        }
    }
}

public sealed record ExceptionSnapshot(
    DateTime ReferenceTime,
    int ActiveCount,
    int OverdueSubmittedCount,
    int AssignedOrInProgressCount,
    int ClosedTodayCount,
    List<ExceptionRow> Rows);

public sealed record ExceptionAttachmentItem(
    int Id,
    string FileName,
    string FileUrl);

public sealed record ExceptionHistoryItem(
    int SeqNo,
    string ActionCode,
    string FromStatus,
    string ToStatus,
    string EmployeeName,
    DateTime ActionTime,
    string Note);

public sealed record AssigneeOption(
    int EmployeeId,
    string EmployeeNo,
    string FullName,
    string RoleName,
    string StoreCode)
{
    public override string ToString() => $"{EmployeeNo} - {FullName} ({RoleName}, {StoreCode})";
}

public sealed record ExceptionDetailData(
    int ExceptionId,
    string ExceptionNo,
    int StoreId,
    string StoreCode,
    string StoreName,
    int StatusId,
    string StatusName,
    string CategoryName,
    string SeverityName,
    string ReporterName,
    DateTime ReportedAt,
    string? BatchNo,
    string? OvenCode,
    string? OvenName,
    string? AssigneeName,
    DateTime? AssignedAt,
    DateTime? ClosedAt,
    string Description,
    string? LocationText,
    string? ImpactText,
    string? RootCause,
    string? CorrectiveAction,
    bool IsOverdue,
    List<ExceptionAttachmentItem> Attachments,
    List<ExceptionHistoryItem> Timeline,
    List<AssigneeOption> StoreEmployees);

/// <summary>
/// 1.9 Exception Closure & 1.10 Exception Detail workflow service.
/// </summary>
public static class ExceptionService
{
    public static readonly string[] AllCategories =
        ["Equipment", "Material", "Quality", "Safety", "Staffing", "Delivery"];

    public static readonly string[] WorkflowStatuses =
        ["Submitted", "Acknowledged", "Assigned", "In progress", "Closed", "Cancelled"];

    private static int StatusSortOrder(int statusId) => statusId switch
    {
        DictIds.StSubmitted => 0,
        DictIds.StAcknowledged => 1,
        DictIds.StAssigned => 2,
        DictIds.StInProgress => 3,
        DictIds.StClosed => 4,
        DictIds.StCancelled => 5,
        _ => 9
    };

    public static ExceptionSnapshot GetSnapshot(int storeId, DateTime now)
    {
        var bizDate = now.Date;
        using var conn = Db.Open();

        const string sql = """
            SELECT e.id, e.exception_no, e.store_id,
                   td.name AS cat_name, sv.name AS sev_name,
                   e.status_detail_id, sd.name AS status_name,
                   e.description, b.batch_no, o.oven_code, o.oven_name,
                   e.created_at, e.closed_at, asg.full_name AS assignee_name
            FROM exc_exception_main e
            JOIN dim_type_detail td ON td.id = e.exception_type_detail_id
            JOIN dim_severity_detail sv ON sv.id = e.severity_detail_id
            JOIN dim_status_detail sd ON sd.id = e.status_detail_id
            LEFT JOIN org_employee asg ON asg.id = e.assigned_to
            LEFT JOIN prd_bake_batch_main b ON b.id = e.batch_id
            LEFT JOIN prd_bake_batch_detail bd ON bd.batch_id = b.id
            LEFT JOIN prd_bake_task_main t ON t.id = b.task_id
            LEFT JOIN md_oven_main o ON o.id = COALESCE(bd.oven_id, t.oven_id)
            WHERE e.store_id = @storeId
            """;

        var rows = Db.Query(conn, sql, r =>
        {
            var statusId = r.GetInt32(5);
            var createdAt = r.GetDateTime(11);
            var closedAt = r.IsDBNull(12) ? (DateTime?)null : r.GetDateTime(12);
            var isOverdue = statusId == DictIds.StSubmitted && (now - createdAt).TotalMinutes > 120.0;

            return new ExceptionRow(
                r.GetInt32(0),
                r.GetString(1),
                r.GetInt32(2),
                r.GetString(3),
                r.GetString(4),
                statusId,
                r.GetString(6),
                r.GetString(7),
                r.IsDBNull(8) ? null : r.GetString(8),
                r.IsDBNull(9) ? null : r.GetString(9),
                r.IsDBNull(10) ? null : r.GetString(10),
                createdAt,
                closedAt,
                r.IsDBNull(13) ? null : r.GetString(13),
                isOverdue,
                Theme.FormatAge(createdAt, now));
        }, null, Db.Param("@storeId", storeId));

        // Sort strictly by workflow status order, then report time descending
        rows = rows
            .OrderBy(r => StatusSortOrder(r.StatusId))
            .ThenByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.ExceptionId)
            .ToList();

        var active = rows.Count(r => r.StatusId is DictIds.StSubmitted or DictIds.StAcknowledged or DictIds.StAssigned or DictIds.StInProgress);
        var overdue = rows.Count(r => r.IsOverdue);
        var asgOrInp = rows.Count(r => r.StatusId is DictIds.StAssigned or DictIds.StInProgress);
        var closedToday = rows.Count(r => r.StatusId == DictIds.StClosed && r.ClosedAt.HasValue && r.ClosedAt.Value.Date == bizDate);

        return new ExceptionSnapshot(now, active, overdue, asgOrInp, closedToday, rows);
    }

    public static ExceptionDetailData GetDetail(int exceptionId, int activeStoreId, DateTime now)
    {
        using var conn = Db.Open();

        var header = Db.QueryFirstOrDefault(conn, """
            SELECT e.id, e.exception_no, e.store_id, s.store_code, s.store_name,
                   e.status_detail_id, sd.name AS status_name,
                   td.name AS cat_name, sv.name AS sev_name,
                   rep.full_name AS reporter_name, e.created_at,
                   b.batch_no, o.oven_code, o.oven_name,
                   asg.full_name AS assignee_name, e.closed_at,
                   e.description, ed.location_text, ed.impact_text, ed.root_cause, ed.corrective_action
            FROM exc_exception_main e
            JOIN org_store_main s ON s.id = e.store_id
            JOIN dim_status_detail sd ON sd.id = e.status_detail_id
            JOIN dim_type_detail td ON td.id = e.exception_type_detail_id
            JOIN dim_severity_detail sv ON sv.id = e.severity_detail_id
            JOIN org_employee rep ON rep.id = e.reported_by
            LEFT JOIN org_employee asg ON asg.id = e.assigned_to
            LEFT JOIN exc_exception_detail ed ON ed.exception_id = e.id
            LEFT JOIN prd_bake_batch_main b ON b.id = e.batch_id
            LEFT JOIN prd_bake_batch_detail bd ON bd.batch_id = b.id
            LEFT JOIN prd_bake_task_main t ON t.id = b.task_id
            LEFT JOIN md_oven_main o ON o.id = COALESCE(bd.oven_id, t.oven_id)
            WHERE e.id = @id AND e.store_id = @storeId
            """, r => new
        {
            Id = r.GetInt32(0),
            No = r.GetString(1),
            StoreId = r.GetInt32(2),
            StoreCode = r.GetString(3),
            StoreName = r.GetString(4),
            StatusId = r.GetInt32(5),
            StatusName = r.GetString(6),
            Category = r.GetString(7),
            Severity = r.GetString(8),
            Reporter = r.GetString(9),
            ReportedAt = r.GetDateTime(10),
            BatchNo = r.IsDBNull(11) ? null : r.GetString(11),
            OvenCode = r.IsDBNull(12) ? null : r.GetString(12),
            OvenName = r.IsDBNull(13) ? null : r.GetString(13),
            Assignee = r.IsDBNull(14) ? null : r.GetString(14),
            ClosedAt = r.IsDBNull(15) ? (DateTime?)null : r.GetDateTime(15),
            Description = r.GetString(16),
            Location = r.IsDBNull(17) ? null : r.GetString(17),
            Impact = r.IsDBNull(18) ? null : r.GetString(18),
            RootCause = r.IsDBNull(19) ? null : r.GetString(19),
            CorrectiveAction = r.IsDBNull(20) ? null : r.GetString(20)
        }, null, Db.Param("@id", exceptionId), Db.Param("@storeId", activeStoreId));

        if (header == null)
            throw new BusinessException("Exception not found in the active store.");

        var attachments = Db.Query(conn, """
            SELECT id, file_name, file_url
            FROM exc_attachment
            WHERE exception_id = @id
            ORDER BY id ASC
            """, r => new ExceptionAttachmentItem(r.GetInt32(0), r.GetString(1), r.GetString(2)),
            null, Db.Param("@id", exceptionId));

        var timeline = Db.Query(conn, """
            SELECT h.seq_no, h.action_code,
                   ISNULL(fs.name, '—') AS from_st,
                   ts.name AS to_st,
                   e.full_name, h.action_time, ISNULL(h.note, '')
            FROM exc_exception_history h
            LEFT JOIN dim_status_detail fs ON fs.id = h.from_status_id
            JOIN dim_status_detail ts ON ts.id = h.to_status_id
            JOIN org_employee e ON e.id = h.employee_id
            WHERE h.exception_id = @id
            ORDER BY h.seq_no ASC
            """, r => new ExceptionHistoryItem(
                r.GetInt32(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.GetString(4),
                r.GetDateTime(5),
                r.GetString(6)),
            null, Db.Param("@id", exceptionId));

        var assignedAt = timeline
            .Where(h => h.ActionCode.Equals("EXCEPTION_ASSIGNED", StringComparison.OrdinalIgnoreCase)
                        || h.ToStatus.Equals("Assigned", StringComparison.OrdinalIgnoreCase))
            .Select(h => (DateTime?)h.ActionTime)
            .LastOrDefault();

        var employees = Db.Query(conn, """
            SELECT e.id, e.employee_no, e.full_name, ISNULL(r.role_name, e.role_code), s.store_code
            FROM org_employee e
            JOIN org_store_main s ON s.id = e.store_id
            LEFT JOIN sys_role r ON r.role_code = e.role_code
            WHERE e.store_id = @storeId AND e.is_active = 1
            ORDER BY e.employee_no ASC
            """, r => new AssigneeOption(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4)),
            null, Db.Param("@storeId", header.StoreId));

        var isOverdue = header.StatusId == DictIds.StSubmitted && (now - header.ReportedAt).TotalMinutes > 120.0;

        return new ExceptionDetailData(
            header.Id, header.No, header.StoreId, header.StoreCode, header.StoreName,
            header.StatusId, header.StatusName, header.Category, header.Severity,
            header.Reporter, header.ReportedAt,
            header.BatchNo, header.OvenCode, header.OvenName,
            header.Assignee, assignedAt, header.ClosedAt,
            header.Description, header.Location, header.Impact, header.RootCause, header.CorrectiveAction,
            isOverdue, attachments, timeline, employees);
    }

    public static void Acknowledge(CurrentUser user, int storeId, int exceptionId, string? note = null)
    {
        ExecuteTransition(user, storeId, exceptionId,
            expectedStatuses: [DictIds.StSubmitted],
            targetStatusId: DictIds.StAcknowledged,
            actionCode: "EXCEPTION_ACKNOWLEDGED",
            requireNote: false,
            note: string.IsNullOrWhiteSpace(note) ? "Acknowledged" : note.Trim(),
            assigneeEmployeeId: null,
            checkPermission: (u, stId, cat) => u.CanAcknowledgeException(stId, cat));
    }

    public static void Assign(CurrentUser user, int storeId, int exceptionId, int assigneeEmployeeId, string? note = null)
    {
        if (assigneeEmployeeId <= 0)
            throw new BusinessException("Please select an active employee to assign.");

        ExecuteTransition(user, storeId, exceptionId,
            expectedStatuses: [DictIds.StAcknowledged],
            targetStatusId: DictIds.StAssigned,
            actionCode: "EXCEPTION_ASSIGNED",
            requireNote: false,
            note: string.IsNullOrWhiteSpace(note) ? "Assigned to employee" : note.Trim(),
            assigneeEmployeeId: assigneeEmployeeId,
            checkPermission: (u, stId, _) => u.CanManageException(stId));
    }

    public static void StartProcessing(CurrentUser user, int storeId, int exceptionId, string? note = null)
    {
        ExecuteTransition(user, storeId, exceptionId,
            expectedStatuses: [DictIds.StAssigned],
            targetStatusId: DictIds.StInProgress,
            actionCode: "EXCEPTION_PROCESSING",
            requireNote: false,
            note: string.IsNullOrWhiteSpace(note) ? "Started processing" : note.Trim(),
            assigneeEmployeeId: null,
            checkPermission: (u, stId, _) => u.CanManageException(stId));
    }

    public static void Close(CurrentUser user, int storeId, int exceptionId, string closureNote)
    {
        var trimmed = (closureNote ?? "").Trim();
        if (trimmed.Length < 2 || trimmed.Length > 100)
            throw new BusinessException("Closure note must be between 2 and 100 characters.");

        ExecuteTransition(user, storeId, exceptionId,
            expectedStatuses: [DictIds.StInProgress],
            targetStatusId: DictIds.StClosed,
            actionCode: "EXCEPTION_CLOSED",
            requireNote: true,
            note: trimmed,
            assigneeEmployeeId: null,
            checkPermission: (u, stId, _) => u.CanManageException(stId));
    }

    public static void Cancel(CurrentUser user, int storeId, int exceptionId, string cancelReason)
    {
        var trimmed = (cancelReason ?? "").Trim();
        if (trimmed.Length < 2 || trimmed.Length > 100)
            throw new BusinessException("Cancellation reason must be between 2 and 100 characters.");

        ExecuteTransition(user, storeId, exceptionId,
            expectedStatuses: [DictIds.StSubmitted, DictIds.StAcknowledged],
            targetStatusId: DictIds.StCancelled,
            actionCode: "EXCEPTION_CANCELLED",
            requireNote: true,
            note: trimmed,
            assigneeEmployeeId: null,
            checkPermission: (u, stId, _) => u.CanManageException(stId));
    }

    private static void ExecuteTransition(
        CurrentUser user,
        int storeId,
        int exceptionId,
        int[] expectedStatuses,
        int targetStatusId,
        string actionCode,
        bool requireNote,
        string note,
        int? assigneeEmployeeId,
        Func<CurrentUser, int, string, bool> checkPermission)
    {
        if (requireNote && (note.Length < 2 || note.Length > 100))
            throw new BusinessException("Reason / note must be between 2 and 100 characters.");

        var now = BizClock.ReferenceTime();
        using var conn = Db.Open();
        using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
        try
        {
            var row = Db.QueryFirstOrDefault(conn, """
                SELECT e.id, e.store_id, e.status_detail_id, td.name AS cat_name
                FROM exc_exception_main e WITH (UPDLOCK, HOLDLOCK)
                JOIN dim_type_detail td ON td.id = e.exception_type_detail_id
                WHERE e.id = @id AND e.store_id = @storeId
                """, r => new
            {
                Id = r.GetInt32(0),
                StoreId = r.GetInt32(1),
                StatusId = r.GetInt32(2),
                Category = r.GetString(3)
            }, tx, Db.Param("@id", exceptionId), Db.Param("@storeId", storeId));

            if (row == null)
                throw new BusinessException("Exception not found in the active store.");

            if (!checkPermission(user, row.StoreId, row.Category))
                throw new BusinessException("You do not have permission to perform this action.");

            if (!expectedStatuses.Contains(row.StatusId))
                throw new BusinessException("This exception's status has changed or does not allow this transition. Please refresh.");

            if (assigneeEmployeeId.HasValue)
            {
                var empValid = Db.Scalar<int>(conn, """
                    SELECT COUNT(1)
                    FROM org_employee
                    WHERE id = @empId AND store_id = @storeId AND is_active = 1
                    """, tx, Db.Param("@empId", assigneeEmployeeId.Value), Db.Param("@storeId", row.StoreId));
                if (empValid == 0)
                    throw new BusinessException("Assignee must be an active employee of the same store.");
            }

            if (targetStatusId == DictIds.StAssigned && assigneeEmployeeId.HasValue)
            {
                Db.Exec(conn, """
                    UPDATE exc_exception_main
                    SET status_detail_id = @toSt, assigned_to = @asgId
                    WHERE id = @id
                    """, tx,
                    Db.Param("@toSt", targetStatusId),
                    Db.Param("@asgId", assigneeEmployeeId.Value),
                    Db.Param("@id", exceptionId));
            }
            else if (targetStatusId == DictIds.StClosed)
            {
                Db.Exec(conn, """
                    UPDATE exc_exception_main
                    SET status_detail_id = @toSt, closed_at = @now
                    WHERE id = @id
                    """, tx,
                    Db.Param("@toSt", targetStatusId),
                    Db.Param("@now", now),
                    Db.Param("@id", exceptionId));
            }
            else
            {
                Db.Exec(conn, """
                    UPDATE exc_exception_main
                    SET status_detail_id = @toSt
                    WHERE id = @id
                    """, tx,
                    Db.Param("@toSt", targetStatusId),
                    Db.Param("@id", exceptionId));
            }

            var nextSeq = Db.Scalar<int>(conn, """
                SELECT ISNULL(MAX(seq_no), 0) + 1
                FROM exc_exception_history WITH (UPDLOCK, HOLDLOCK)
                WHERE exception_id = @id
                """, tx, Db.Param("@id", exceptionId));

            Db.Exec(conn, """
                INSERT INTO exc_exception_history
                    (exception_id, seq_no, action_code, from_status_id, to_status_id,
                     employee_id, action_time, note)
                VALUES
                    (@id, @seqNo, @actionCode, @fromSt, @toSt, @empId, @now, @note)
                """, tx,
                Db.Param("@id", exceptionId),
                Db.Param("@seqNo", nextSeq),
                Db.Param("@actionCode", actionCode),
                Db.Param("@fromSt", row.StatusId),
                Db.Param("@toSt", targetStatusId),
                Db.Param("@empId", user.EmployeeId),
                Db.Param("@now", now),
                Db.Param("@note", note));

            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }
}
