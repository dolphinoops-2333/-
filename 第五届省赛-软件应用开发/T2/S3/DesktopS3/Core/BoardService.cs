using Microsoft.Data.SqlClient;

namespace DesktopS3.Core;

public sealed record NavBadgeCounts(
    int RealTimeBoardCount,
    int BakePlanCount,
    int FreshnessBcdCount,
    int ActiveExceptionCount,
    bool HasOverdueSubmitted);

public sealed record OvenCardData(
    int OvenId,
    string OvenCode,
    string OvenName,
    int? TaskId,
    string? TaskNo,
    string StatusName,
    string ProductName,
    decimal PlannedQty,
    decimal ReportedGoodQty,
    decimal RemainingQty,
    double ProgressPct,
    int? ElapsedMinutes,
    bool IsBehindPlan,
    int BehindMinutes);

public sealed record BoardTaskRow(
    int TaskId,
    string TaskNo,
    string ProductName,
    DateTime PlannedStart,
    DateTime PlannedEnd,
    int OvenId,
    string OvenCode,
    string OvenName,
    decimal PlannedQty,
    decimal ReportedGoodQty,
    decimal RemainingQty,
    int StatusId,
    string StatusName,
    bool IsBehindPlan,
    int BehindMinutes);

public enum AttentionTargetKind { Task, Exception, Freshness }

public sealed record AttentionItem(
    int Rank,
    AttentionTargetKind TargetKind,
    int TargetId,
    string ReferenceNo,
    string Reason,
    string DetailText,
    bool IsUrgent);

public sealed record DailyOutputComparison(
    decimal LiveGood,
    decimal LiveRework,
    decimal LiveWaste,
    decimal SummaryGood,
    decimal SummaryRework,
    decimal SummaryWaste,
    bool HasSummaryRecord)
{
    public decimal GoodDifference => LiveGood - SummaryGood;
}

public sealed record BoardSnapshot(
    DateTime ReferenceTime,
    DateTime BusinessDate,
    int ActiveTasksCount,
    double ShiftProgressPct,
    int OvensInUse,
    int ActiveOvensCount,
    int BehindPlanCount,
    int LongestDelayMinutes,
    List<OvenCardData> OvenCards,
    List<BoardTaskRow> Tasks,
    List<AttentionItem> AttentionItems,
    DailyOutputComparison DailyComparison);

/// <summary>
/// 1.4 Navigation badges & 1.5 Read-only Real-time Board data queries.
/// </summary>
public static class BoardService
{
    public static NavBadgeCounts GetNavBadges(int storeId, DateTime now)
    {
        var bizDate = now.Date;
        using var conn = Db.Open();

        var rtCount = Db.Scalar<int>(conn, """
            SELECT COUNT(1)
            FROM prd_bake_task_main
            WHERE store_id = @storeId
              AND CAST(planned_start AS date) = @bizDate
              AND status_detail_id IN (@approved, @baking)
            """, null,
            Db.Param("@storeId", storeId),
            Db.Param("@bizDate", bizDate),
            Db.Param("@approved", DictIds.StApproved),
            Db.Param("@baking", DictIds.BatchBaking));

        var planCount = Db.Scalar<int>(conn, """
            SELECT COUNT(1)
            FROM prd_bake_task_main
            WHERE store_id = @storeId
              AND CAST(planned_start AS date) = @bizDate
            """, null,
            Db.Param("@storeId", storeId),
            Db.Param("@bizDate", bizDate));

        // On-shelf batches graded B, C or D at reference time
        var shelfTimes = Db.Query(conn, """
            SELECT baked_at, expiry_at
            FROM prd_bake_batch_main
            WHERE store_id = @storeId
              AND status_detail_id = @onShelf
              AND is_deleted = 0
            """, r => (
                BakedAt: r.IsDBNull(0) ? (DateTime?)null : r.GetDateTime(0),
                ExpiryAt: r.IsDBNull(1) ? (DateTime?)null : r.GetDateTime(1)),
            null,
            Db.Param("@storeId", storeId),
            Db.Param("@onShelf", DictIds.BatchOnShelf));

        var bcdCount = shelfTimes.Count(x =>
            FreshnessMarkdownService.EvaluateFreshness(x.BakedAt, x.ExpiryAt, now).Grade is "B" or "C" or "D");

        var excStats = Db.QueryFirstOrDefault(conn, """
            SELECT
                SUM(CASE WHEN status_detail_id IN (@sub, @ack, @asg, @inp) THEN 1 ELSE 0 END) AS active_cnt,
                SUM(CASE WHEN status_detail_id = @sub AND DATEDIFF(SECOND, created_at, @now) > 7200 THEN 1 ELSE 0 END) AS overdue_cnt
            FROM exc_exception_main
            WHERE store_id = @storeId
            """, r => (
                Active: r.IsDBNull(0) ? 0 : r.GetInt32(0),
                Overdue: r.IsDBNull(1) ? 0 : r.GetInt32(1)),
            null,
            Db.Param("@storeId", storeId),
            Db.Param("@now", now),
            Db.Param("@sub", DictIds.StSubmitted),
            Db.Param("@ack", DictIds.StAcknowledged),
            Db.Param("@asg", DictIds.StAssigned),
            Db.Param("@inp", DictIds.StInProgress));

        return new NavBadgeCounts(rtCount, planCount, bcdCount, excStats.Active, excStats.Overdue > 0);
    }

    public static BoardSnapshot GetBoardSnapshot(int storeId, DateTime now)
    {
        var bizDate = now.Date;
        using var conn = Db.Open();

        // 1. Active ovens of store
        var ovens = Db.Query(conn, """
            SELECT id, oven_code, oven_name
            FROM md_oven_main
            WHERE store_id = @storeId AND is_active = 1
            ORDER BY oven_code ASC
            """, r => (Id: r.GetInt32(0), Code: r.GetString(1), Name: r.GetString(2)),
            null, Db.Param("@storeId", storeId));

        // 2. All tasks of store for business date (sorted by planned_start ASC, task_no ASC)
        var rawTasks = Db.Query(conn, """
            SELECT t.id, t.task_no, p.product_name, t.planned_start, t.planned_end,
                   t.oven_id, o.oven_code, o.oven_name,
                   pl.planned_qty, t.status_detail_id, sd.name AS status_name,
                   td.actual_start, td.actual_end,
                   ISNULL(rep.good_qty, 0) AS reported_good_qty
            FROM prd_bake_task_main t
            JOIN prd_daily_plan_line pl ON pl.id = t.plan_line_id
            JOIN md_product_main p ON p.id = t.product_id
            JOIN md_oven_main o ON o.id = t.oven_id
            JOIN dim_status_detail sd ON sd.id = t.status_detail_id
            LEFT JOIN prd_bake_task_detail td ON td.task_id = t.id
            OUTER APPLY (
                SELECT SUM(r.good_qty) AS good_qty
                FROM prd_bake_report r
                JOIN prd_bake_batch_main b ON b.id = r.batch_id
                WHERE b.task_id = t.id AND b.is_deleted = 0 AND r.is_reversed = 0
            ) rep
            WHERE t.store_id = @storeId
              AND CAST(t.planned_start AS date) = @bizDate
            ORDER BY t.planned_start ASC, t.task_no ASC
            """, r =>
        {
            var id = r.GetInt32(0);
            var taskNo = r.GetString(1);
            var productName = r.GetString(2);
            var pStart = r.GetDateTime(3);
            var pEnd = r.GetDateTime(4);
            var ovenId = r.GetInt32(5);
            var ovenCode = r.GetString(6);
            var ovenName = r.GetString(7);
            var plannedQty = r.GetDecimal(8);
            var statusId = r.GetInt32(9);
            var statusName = r.GetString(10);
            var actualStart = r.IsDBNull(11) ? (DateTime?)null : r.GetDateTime(11);
            var actualEnd = r.IsDBNull(12) ? (DateTime?)null : r.GetDateTime(12);
            var repGood = r.GetDecimal(13);
            var remQty = Math.Max(0m, plannedQty - repGood);
            var isBehind = statusId != DictIds.StCompleted
                           && statusId != DictIds.StCancelled
                           && pEnd < now;
            var behindMin = isBehind ? Math.Max(1, (int)Math.Floor((now - pEnd).TotalMinutes)) : 0;

            return new
            {
                Row = new BoardTaskRow(id, taskNo, productName, pStart, pEnd,
                    ovenId, ovenCode, ovenName, plannedQty, repGood, remQty,
                    statusId, statusName, isBehind, behindMin),
                ActualStart = actualStart,
                ActualEnd = actualEnd
            };
        }, null, Db.Param("@storeId", storeId), Db.Param("@bizDate", bizDate));

        var taskRows = rawTasks.Select(x => x.Row).ToList();

        // 3. Top 4 KPIs
        var activeTasks = taskRows.Count(t => t.StatusId is DictIds.StApproved or DictIds.BatchBaking);
        var totalPlanned = taskRows.Sum(t => t.PlannedQty);
        var totalReportedGood = taskRows.Sum(t => t.ReportedGoodQty);
        var shiftProgressPct = totalPlanned > 0m
            ? Math.Round((double)(totalReportedGood / totalPlanned * 100m), 1, MidpointRounding.AwayFromZero)
            : 0.0;

        var bakingOvenIds = taskRows
            .Where(t => t.StatusId == DictIds.BatchBaking)
            .Select(t => t.OvenId)
            .Distinct()
            .ToHashSet();
        var ovensInUse = ovens.Count(o => bakingOvenIds.Contains(o.Id));

        var behindTasks = taskRows.Where(t => t.IsBehindPlan).ToList();
        var longestDelay = behindTasks.Count > 0 ? behindTasks.Max(t => t.BehindMinutes) : 0;

        // 4. One card per active oven
        var ovenCards = new List<OvenCardData>();
        foreach (var oven in ovens)
        {
            var ovenTasks = rawTasks.Where(x => x.Row.OvenId == oven.Id).ToList();
            var focus = ovenTasks.FirstOrDefault(x => x.Row.StatusId == DictIds.BatchBaking)
                        ?? ovenTasks
                            .Where(x => x.Row.StatusId == DictIds.StApproved)
                            .OrderBy(x => x.Row.PlannedStart)
                            .ThenBy(x => x.Row.TaskNo, StringComparer.Ordinal)
                            .FirstOrDefault();

            if (focus == null)
            {
                ovenCards.Add(new OvenCardData(
                    oven.Id, oven.Code, oven.Name,
                    null, null, "Idle", "No active task",
                    0m, 0m, 0m, 0.0, null, false, 0));
            }
            else
            {
                var r = focus.Row;
                int? elapsed = null;
                if (focus.ActualStart.HasValue && r.StatusId == DictIds.BatchBaking)
                    elapsed = Math.Max(0, (int)Math.Floor((now - focus.ActualStart.Value).TotalMinutes));

                var pct = r.PlannedQty > 0m
                    ? Math.Clamp((double)(r.ReportedGoodQty / r.PlannedQty * 100m), 0.0, 100.0)
                    : 0.0;

                ovenCards.Add(new OvenCardData(
                    oven.Id, oven.Code, oven.Name,
                    r.TaskId, r.TaskNo, r.StatusName, r.ProductName,
                    r.PlannedQty, r.ReportedGoodQty, r.RemainingQty,
                    Math.Round(pct, 1), elapsed, r.IsBehindPlan, r.BehindMinutes));
            }
        }

        // 5. Attention list (max 5 items, strict priority order)
        var attention = new List<AttentionItem>();

        // Priority 1: Tasks behind plan, largest delay first
        foreach (var bt in behindTasks.OrderByDescending(t => t.BehindMinutes).ThenBy(t => t.TaskNo))
        {
            if (attention.Count >= 5) break;
            attention.Add(new AttentionItem(
                attention.Count + 1,
                AttentionTargetKind.Task,
                bt.TaskId,
                bt.TaskNo,
                $"Behind plan ({bt.BehindMinutes} m)",
                $"Planned end {Theme.FormatTime(bt.PlannedEnd)} · {bt.ProductName}",
                true));
        }

        // Priority 2: Submitted exceptions > 120 minutes, oldest first
        if (attention.Count < 5)
        {
            var overdueExcs = Db.Query(conn, """
                SELECT e.id, e.exception_no, e.created_at, td.name AS cat_name
                FROM exc_exception_main e
                JOIN dim_type_detail td ON td.id = e.exception_type_detail_id
                WHERE e.store_id = @storeId
                  AND e.status_detail_id = @submitted
                  AND DATEDIFF(SECOND, e.created_at, @now) > 7200
                ORDER BY e.created_at ASC, e.id ASC
                """, r => new
            {
                Id = r.GetInt32(0),
                No = r.GetString(1),
                CreatedAt = r.GetDateTime(2),
                Cat = r.GetString(3)
            }, null,
            Db.Param("@storeId", storeId),
            Db.Param("@submitted", DictIds.StSubmitted),
            Db.Param("@now", now));

            foreach (var ex in overdueExcs)
            {
                if (attention.Count >= 5) break;
                attention.Add(new AttentionItem(
                    attention.Count + 1,
                    AttentionTargetKind.Exception,
                    ex.Id,
                    ex.No,
                    "OVERDUE Submitted (> 2h)",
                    $"Age {Theme.FormatAge(ex.CreatedAt, now)} · {ex.Cat}",
                    true));
            }
        }

        // Priority 3 & 4: On-shelf batches graded D, then expiring < 2h after reference time
        if (attention.Count < 5)
        {
            var shelfBatches = Db.Query(conn, """
                SELECT b.id, b.batch_no, b.baked_at, b.expiry_at, b.good_qty,
                       ISNULL(sold.sold_qty, 0) AS sold_qty
                FROM prd_bake_batch_main b
                OUTER APPLY (
                    SELECT SUM(l.qty) AS sold_qty
                    FROM sal_sales_order_line l
                    JOIN sal_sales_order o ON o.id = l.order_id
                    WHERE l.batch_id = b.id AND o.status_detail_id = @paidStatus
                ) sold
                WHERE b.store_id = @storeId
                  AND b.status_detail_id = @onShelf
                  AND b.is_deleted = 0
                ORDER BY b.expiry_at ASC, b.batch_no ASC
                """, r =>
            {
                var id = r.GetInt32(0);
                var no = r.GetString(1);
                var baked = r.IsDBNull(2) ? (DateTime?)null : r.GetDateTime(2);
                var exp = r.IsDBNull(3) ? (DateTime?)null : r.GetDateTime(3);
                var avail = r.GetDecimal(4) - r.GetDecimal(5);
                var eval = FreshnessMarkdownService.EvaluateFreshness(baked, exp, now);
                return new { Id = id, BatchNo = no, ExpiryAt = exp, Avail = avail, Eval = eval };
            }, null,
            Db.Param("@storeId", storeId),
            Db.Param("@onShelf", DictIds.BatchOnShelf),
            Db.Param("@paidStatus", DictIds.PayPaid));

            var usedBatchIds = new HashSet<int>();
            // Priority 3: Grade D
            foreach (var b in shelfBatches.Where(x => x.Eval.Grade == "D"))
            {
                if (attention.Count >= 5) break;
                usedBatchIds.Add(b.Id);
                var timeLabel = b.ExpiryAt.HasValue
                    ? (b.ExpiryAt.Value <= now
                        ? $"Expired {Theme.FormatTime(b.ExpiryAt.Value)}"
                        : $"Expiry {Theme.FormatTime(b.ExpiryAt.Value)}")
                    : "Expired";
                attention.Add(new AttentionItem(
                    attention.Count + 1,
                    AttentionTargetKind.Freshness,
                    b.Id,
                    b.BatchNo,
                    "Grade D — Withdraw",
                    $"{timeLabel} · available qty {Theme.FormatQty(b.Avail)}",
                    true));
            }

            // Priority 4: Expiring within 2 hours after reference time
            foreach (var b in shelfBatches.Where(x =>
                !usedBatchIds.Contains(x.Id)
                && x.ExpiryAt.HasValue
                && x.ExpiryAt.Value < now.AddHours(2)))
            {
                if (attention.Count >= 5) break;
                attention.Add(new AttentionItem(
                    attention.Count + 1,
                    AttentionTargetKind.Freshness,
                    b.Id,
                    b.BatchNo,
                    "Expiring < 2h",
                    $"Expiry {Theme.FormatTime(b.ExpiryAt)} · available qty {Theme.FormatQty(b.Avail)}",
                    false));
            }
        }

        // 6. Daily output comparison strip
        var live = Db.QueryFirstOrDefault(conn, """
            SELECT ISNULL(SUM(r.good_qty), 0), ISNULL(SUM(r.rework_qty), 0), ISNULL(SUM(r.waste_qty), 0)
            FROM prd_bake_report r
            JOIN prd_bake_batch_main b ON b.id = r.batch_id
            WHERE b.store_id = @storeId
              AND r.business_date = @bizDate
              AND r.is_reversed = 0
              AND b.is_deleted = 0
            """, r => (Good: r.GetDecimal(0), Rework: r.GetDecimal(1), Waste: r.GetDecimal(2)),
            null, Db.Param("@storeId", storeId), Db.Param("@bizDate", bizDate));

        var summary = Db.QueryFirstOrDefault(conn, """
            SELECT good_qty, rework_qty, waste_qty
            FROM rpt_daily_production
            WHERE store_id = @storeId AND business_date = @bizDate
            """, r => new { Good = r.GetDecimal(0), Rework = r.GetDecimal(1), Waste = r.GetDecimal(2) },
            null, Db.Param("@storeId", storeId), Db.Param("@bizDate", bizDate));

        var comparison = new DailyOutputComparison(
            live.Good, live.Rework, live.Waste,
            summary?.Good ?? 0m, summary?.Rework ?? 0m, summary?.Waste ?? 0m,
            summary != null);

        return new BoardSnapshot(
            now, bizDate,
            activeTasks, shiftProgressPct,
            ovensInUse, ovens.Count,
            behindTasks.Count, longestDelay,
            ovenCards, taskRows, attention, comparison);
    }
}
