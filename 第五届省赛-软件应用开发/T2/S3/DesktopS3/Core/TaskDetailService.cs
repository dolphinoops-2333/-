namespace DesktopS3.Core;

public sealed record TaskBatchRow(
    int BatchId,
    string BatchNo,
    int StatusId,
    string StatusName,
    decimal PlannedQty,
    decimal GoodQty,
    decimal ReworkQty,
    decimal WasteQty,
    DateTime? BakedAt,
    DateTime? ExpiryAt,
    int MarkdownLevel,
    bool IsDeleted,
    string FreshnessGrade,          // "A".."D" for On shelf, else "—"
    string RemainingShareDisplay);  // e.g. "72.5%" for On shelf, else "—"

public sealed record TaskFreshnessCheckRow(
    string CheckNo,
    DateTime CheckTime,
    string InspectorName,
    string Conclusion,
    decimal Score);

public sealed record TaskLinkedExceptionRow(
    int ExceptionId,
    string ExceptionNo,
    string BatchNo,
    string Category,
    string StatusName,
    DateTime CreatedAt,
    string AgeDisplay);

public sealed record TaskStatusHistoryRow(
    string BatchNo,
    int SeqNo,
    string ActionCode,
    string FromStatus,
    string ToStatus,
    string EmployeeName,
    DateTime ActionTime);

public sealed record TaskDetailData(
    int TaskId,
    string TaskNo,
    int StatusId,
    string StatusName,
    string ProductName,
    string OvenCode,
    string OvenName,
    string StoreCode,
    string PriorityName,
    DateTime PlannedStart,
    DateTime PlannedEnd,
    string AssignedBakerName,
    int? ElapsedMinutes,
    decimal PlannedQty,
    decimal GoodQty,
    decimal ReworkQty,
    decimal WasteQty,
    decimal RawRemainingQty,
    decimal DisplayRemainingQty,
    bool HasNegativeRemaining,
    List<string> DataConditions,
    List<TaskBatchRow> Batches,
    List<TaskFreshnessCheckRow> FreshnessChecks,
    List<TaskLinkedExceptionRow> LinkedExceptions,
    List<TaskStatusHistoryRow> StatusHistory);

/// <summary>
/// 1.7 Pure Read-only Task Detail Drawer query service.
/// </summary>
public static class TaskDetailService
{
    public static TaskDetailData GetTaskDetail(int taskId, int activeStoreId, DateTime now)
    {
        using var conn = Db.Open();

        // 1. Task header (strictly scoped to active store)
        var header = Db.QueryFirstOrDefault(conn, """
            SELECT t.id, t.task_no, t.status_detail_id, sd.name AS status_name,
                   p.product_name, o.oven_code, o.oven_name, s.store_code,
                   pd.name AS priority_name, t.planned_start, t.planned_end,
                   ISNULL(emp.full_name, 'Unassigned') AS baker_name,
                   td.actual_start, td.actual_end, pl.planned_qty
            FROM prd_bake_task_main t
            JOIN prd_daily_plan_line pl ON pl.id = t.plan_line_id
            JOIN md_product_main p ON p.id = t.product_id
            JOIN md_oven_main o ON o.id = t.oven_id
            JOIN org_store_main s ON s.id = t.store_id
            JOIN dim_status_detail sd ON sd.id = t.status_detail_id
            JOIN dim_priority_detail pd ON pd.id = t.priority_detail_id
            LEFT JOIN org_employee emp ON emp.id = t.assigned_employee_id
            LEFT JOIN prd_bake_task_detail td ON td.task_id = t.id
            WHERE t.id = @taskId AND t.store_id = @storeId
            """, r => new
        {
            Id = r.GetInt32(0),
            TaskNo = r.GetString(1),
            StatusId = r.GetInt32(2),
            StatusName = r.GetString(3),
            ProductName = r.GetString(4),
            OvenCode = r.GetString(5),
            OvenName = r.GetString(6),
            StoreCode = r.GetString(7),
            PriorityName = r.GetString(8),
            PlannedStart = r.GetDateTime(9),
            PlannedEnd = r.GetDateTime(10),
            BakerName = r.GetString(11),
            ActualStart = r.IsDBNull(12) ? (DateTime?)null : r.GetDateTime(12),
            ActualEnd = r.IsDBNull(13) ? (DateTime?)null : r.GetDateTime(13),
            PlanLineQty = r.GetDecimal(14)
        }, null, Db.Param("@taskId", taskId), Db.Param("@storeId", activeStoreId));

        if (header == null)
            throw new BusinessException("Task not found in the active store.");

        int? elapsed = null;
        if (header.StatusId == DictIds.StCompleted && header.ActualStart.HasValue && header.ActualEnd.HasValue)
            elapsed = Math.Max(0, (int)Math.Floor((header.ActualEnd.Value - header.ActualStart.Value).TotalMinutes));
        else if (header.StatusId == DictIds.BatchBaking && header.ActualStart.HasValue)
            elapsed = Math.Max(0, (int)Math.Floor((now - header.ActualStart.Value).TotalMinutes));

        // 2. All batches of the task (including deleted flag so we can exclude from conservation and report condition)
        var allBatches = Db.Query(conn, """
            SELECT b.id, b.batch_no, b.status_detail_id, sd.name AS status_name,
                   b.planned_qty, b.good_qty, b.rework_qty, b.waste_qty,
                   b.baked_at, b.expiry_at, b.markdown_level, b.is_deleted
            FROM prd_bake_batch_main b
            JOIN dim_status_detail sd ON sd.id = b.status_detail_id
            WHERE b.task_id = @taskId
            ORDER BY b.id ASC
            """, r =>
        {
            var stId = r.GetInt32(2);
            var baked = r.IsDBNull(8) ? (DateTime?)null : r.GetDateTime(8);
            var expiry = r.IsDBNull(9) ? (DateTime?)null : r.GetDateTime(9);
            var isDel = r.GetBoolean(11);

            var grade = "—";
            var shareText = "—";
            if (!isDel && stId == DictIds.BatchOnShelf)
            {
                var eval = FreshnessMarkdownService.EvaluateFreshness(baked, expiry, now);
                grade = $"Grade {eval.Grade}";
                shareText = $"{eval.SharePct:0.0}%";
            }

            return new TaskBatchRow(
                r.GetInt32(0),
                r.GetString(1),
                stId,
                isDel ? $"{r.GetString(3)} (Deleted)" : r.GetString(3),
                r.GetDecimal(4),
                r.GetDecimal(5),
                r.GetDecimal(6),
                r.GetDecimal(7),
                baked,
                expiry,
                r.GetInt32(10),
                isDel,
                grade,
                shareText);
        }, null, Db.Param("@taskId", taskId));

        var activeBatches = allBatches.Where(b => !b.IsDeleted).ToList();
        var deletedBatches = allBatches.Where(b => b.IsDeleted).ToList();

        // Quantity conservation calculated from non-deleted batches
        var planned = activeBatches.Count > 0 ? activeBatches.Sum(b => b.PlannedQty) : header.PlanLineQty;
        var good = activeBatches.Sum(b => b.GoodQty);
        var rework = activeBatches.Sum(b => b.ReworkQty);
        var waste = activeBatches.Sum(b => b.WasteQty);
        var rawRemaining = planned - good - rework - waste;
        var displayRemaining = Math.Max(0m, rawRemaining);
        var hasNeg = rawRemaining < 0m;

        // Data conditions: negative remaining, deleted batches, reversed reports
        var dataConditions = new List<string>();
        if (hasNeg)
            dataConditions.Add($"Data warning: Remaining quantity is negative ({Theme.FormatQty(rawRemaining)}); displayed as 0.");
        if (deletedBatches.Count > 0)
        {
            var names = string.Join(", ", deletedBatches.Select(b => b.BatchNo));
            dataConditions.Add($"Deleted batch excluded from conservation totals: {names}.");
        }

        var reversedReports = Db.Query(conn, """
            SELECT r.report_no, b.batch_no, r.good_qty, r.rework_qty, r.waste_qty, r.report_time
            FROM prd_bake_report r
            JOIN prd_bake_batch_main b ON b.id = r.batch_id
            WHERE b.task_id = @taskId AND r.is_reversed = 1
            ORDER BY r.report_time DESC
            """, r => $"{r.GetString(0)} on {r.GetString(1)} (good {Theme.FormatQty(r.GetDecimal(2))}, waste {Theme.FormatQty(r.GetDecimal(4))})",
            null, Db.Param("@taskId", taskId));

        if (reversedReports.Count > 0)
            dataConditions.Add($"Reversed bake report(s) detected: {string.Join("; ", reversedReports)}.");

        // 3. Freshness checks (descending check_time)
        var checks = Db.Query(conn, """
            SELECT c.check_no, c.check_time, e.full_name, cd.name AS conclusion, c.score
            FROM qc_check_main c
            JOIN prd_bake_batch_main b ON b.id = c.batch_id
            JOIN org_employee e ON e.id = c.inspector_id
            JOIN dim_status_detail cd ON cd.id = c.conclusion_detail_id
            WHERE b.task_id = @taskId
            ORDER BY c.check_time DESC, c.id DESC
            """, r => new TaskFreshnessCheckRow(
                r.GetString(0),
                r.GetDateTime(1),
                r.GetString(2),
                r.GetString(3),
                r.GetDecimal(4)),
            null, Db.Param("@taskId", taskId));

        // 4. Linked exceptions
        var linkedExcs = Db.Query(conn, """
            SELECT e.id, e.exception_no, b.batch_no, td.name AS cat_name, sd.name AS status_name, e.created_at
            FROM exc_exception_main e
            JOIN prd_bake_batch_main b ON b.id = e.batch_id
            JOIN dim_type_detail td ON td.id = e.exception_type_detail_id
            JOIN dim_status_detail sd ON sd.id = e.status_detail_id
            WHERE b.task_id = @taskId
            ORDER BY e.created_at DESC, e.id DESC
            """, r =>
        {
            var createdAt = r.GetDateTime(5);
            return new TaskLinkedExceptionRow(
                r.GetInt32(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.GetString(4),
                createdAt,
                Theme.FormatAge(createdAt, now));
        }, null, Db.Param("@taskId", taskId));

        // 5. Status history (ordered by batch then seq_no ascending)
        var history = Db.Query(conn, """
            SELECT b.batch_no, h.seq_no, h.action_code,
                   ISNULL(fs.name, '—') AS from_status,
                   ts.name AS to_status,
                   e.full_name, h.action_time
            FROM prd_batch_status_history h
            JOIN prd_bake_batch_main b ON b.id = h.batch_id
            LEFT JOIN dim_status_detail fs ON fs.id = h.from_status_detail_id
            JOIN dim_status_detail ts ON ts.id = h.to_status_detail_id
            JOIN org_employee e ON e.id = h.employee_id
            WHERE b.task_id = @taskId
            ORDER BY b.id ASC, h.seq_no ASC
            """, r => new TaskStatusHistoryRow(
                r.GetString(0),
                r.GetInt32(1),
                r.GetString(2),
                r.GetString(3),
                r.GetString(4),
                r.GetString(5),
                r.GetDateTime(6)),
            null, Db.Param("@taskId", taskId));

        return new TaskDetailData(
            header.Id, header.TaskNo, header.StatusId, header.StatusName,
            header.ProductName, header.OvenCode, header.OvenName, header.StoreCode,
            header.PriorityName, header.PlannedStart, header.PlannedEnd,
            header.BakerName, elapsed,
            planned, good, rework, waste,
            rawRemaining, displayRemaining, hasNeg,
            dataConditions, allBatches, checks, linkedExcs, history);
    }
}
