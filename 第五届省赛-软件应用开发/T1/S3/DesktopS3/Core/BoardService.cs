using System.Globalization;

namespace DesktopS3.Core;

public sealed record ExceptionBadgeSummary(int ActiveCount, int OverdueOpenCount);

public sealed record BoardExceptionTag(
    int ExceptionId,
    string ExceptionNo,
    string CategoryName,
    string CategoryCode,
    string Description,
    string StatusCode,
    string StatusName,
    DateTime CreatedAt,
    bool IsOverdueOpen);

public sealed record BoardFocusOrder(
    int WorkOrderId,
    string OrderNo,
    string StatusCode,
    string StatusName,
    string ProductName,
    decimal PlannedQty,
    string UnitCode);

public sealed record BoardLineCard(
    int LineId,
    string LineCode,
    string LineName,
    int WorkshopId,
    string WorkshopCode,
    string WorkshopName,
    int ActiveBatchesCount,
    BoardFocusOrder? FocusOrder,
    decimal OpenPlanQty,
    decimal RealTimeGood,
    decimal RealTimeRework,
    decimal RealTimeScrap,
    int OpenExceptionCount,
    int ReportLineCount,
    decimal DailySummaryGood,
    decimal DailySummaryRework,
    decimal DailySummaryScrap,
    DateTime? DailyRefreshedAt,
    List<BoardExceptionTag> TopExceptions)
{
    public decimal RealTimeReported => RealTimeGood + RealTimeRework + RealTimeScrap;
    public decimal PassRatePct => RealTimeReported > 0 ? Math.Round(RealTimeGood / RealTimeReported * 100m, 1) : 0m;
    public decimal ScrapRatePct => RealTimeReported > 0 ? Math.Round(RealTimeScrap / RealTimeReported * 100m, 1) : 0m;
}

public sealed record BoardReportRow(
    int ReportId,
    int WorkOrderId,
    DateTime ReportTime,
    DateTime BusinessDate,
    string ReportNo,
    string OrderNo,
    string ProcessName,
    string StationCode,
    string EmployeeName,
    string ShiftCode,
    decimal GoodQty,
    decimal ReworkQty,
    decimal ScrapQty,
    bool IsReversed,
    bool IsCrossDay)
{
    public string MarkText
    {
        get
        {
            var parts = new List<string>();
            if (IsReversed) parts.Add("Reversed");
            if (IsCrossDay) parts.Add($"Cross-day · biz {BusinessDate:MM-dd}");
            return parts.Count > 0 ? string.Join(" | ", parts) : "—";
        }
    }
}

public sealed record BoardQueueItem(
    int Position,
    int WorkOrderId,
    string OrderNo,
    string StatusCode,
    string StatusName,
    string ProductName,
    decimal RemainingQty,
    string UnitCode);

public sealed record BoardSnapshot(
    DateTime RefreshedAt,
    DateTime BusinessDate,
    ShiftInfo CurrentShift,
    decimal TotalRealTimeGood,
    decimal TotalRealTimeRework,
    decimal TotalRealTimeScrap,
    decimal TotalDailyGood,
    decimal TotalDailyRework,
    decimal TotalDailyScrap,
    List<BoardLineCard> Lines,
    int SelectedLineId,
    List<BoardReportRow> SelectedLineReports,
    List<BoardQueueItem> SelectedLineQueue,
    List<BoardExceptionTag> SelectedLineExceptions)
{
    public decimal TotalRealTimeReported => TotalRealTimeGood + TotalRealTimeRework + TotalRealTimeScrap;
    public decimal GoodDifference => TotalRealTimeGood - TotalDailyGood;
}

/// <summary>
/// Read-only data queries for 1.4 nav badge and 1.5 Real-time Production Board.
/// </summary>
public static class BoardService
{
    public static ExceptionBadgeSummary GetExceptionBadge(CurrentUser user, DateTime now)
    {
        var scope = user.ExceptionScopeSql("ex", "wo", "l");
        var row = Db.QueryFirst($@"
SELECT COUNT(*) AS active_cnt,
       SUM(CASE WHEN es.code = 'OPEN' AND DATEDIFF(MINUTE, ex.created_at, @1) > 120 THEN 1 ELSE 0 END) AS overdue_cnt
FROM pr_exception ex
JOIN dim_exception_status es ON es.id = ex.status_id
LEFT JOIN wo_work_order wo ON wo.id = ex.work_order_id
LEFT JOIN org_line l ON l.id = COALESCE(ex.line_id, wo.line_id)
WHERE ex.is_deleted = 0
  AND es.code IN ('OPEN','ACKNOWLEDGED','ASSIGNED','PROCESSING')
  AND {scope}", now);

        return new ExceptionBadgeSummary(
            row?.Int("active_cnt") ?? 0,
            row?.Int("overdue_cnt") ?? 0);
    }

    public static BoardSnapshot LoadBoard(CurrentUser user, int? preferredLineId, DateTime now)
    {
        var (shift, bizDate) = ShiftClock.Resolve(now);
        var lineScope = user.LineScopeSql("l");
        var woScope = user.WorkOrderScopeSql("wo");
        var exScope = user.ExceptionScopeSql("ex", "wo", "l");

        // 1. Lines in scope
        var lineRows = Db.Query($@"
SELECT l.id AS line_id, l.code AS line_code, l.name AS line_name,
       w.id AS workshop_id, w.code AS workshop_code, w.name AS workshop_name
FROM org_line l
JOIN org_workshop w ON w.id = l.workshop_id
WHERE l.is_active = 1 AND {lineScope}
ORDER BY l.id ASC");

        var lineIds = lineRows.Select(r => r.Int("line_id")).ToList();
        var selectedLineId = preferredLineId.HasValue && lineIds.Contains(preferredLineId.Value)
            ? preferredLineId.Value
            : (lineIds.FirstOrDefault());

        // 2. Open work orders in scope (with batch totals for remaining qty)
        var openWos = Db.Query($@"
SELECT wo.id AS wo_id, wo.order_no, wo.line_id, wo.planned_qty,
       st.code AS status_code, st.name AS status_name,
       p.name AS product_name, u.code AS unit_code,
       ISNULL(b.good_qty, 0) AS good_qty,
       ISNULL(b.rework_qty, 0) AS rework_qty,
       ISNULL(b.scrap_qty, 0) AS scrap_qty
FROM wo_work_order wo
JOIN dim_work_order_status st ON st.id = wo.status_id
JOIN md_product p ON p.id = wo.product_id
JOIN dim_unit u ON u.id = wo.unit_id
LEFT JOIN (
    SELECT work_order_id,
           SUM(good_qty) AS good_qty,
           SUM(rework_qty) AS rework_qty,
           SUM(scrap_qty) AS scrap_qty
    FROM wo_work_order_batch
    WHERE is_deleted = 0
    GROUP BY work_order_id
) b ON b.work_order_id = wo.id
WHERE wo.is_deleted = 0
  AND st.code IN ('RELEASED','STARTED','PAUSED','QC_PENDING')
  AND {woScope}
ORDER BY wo.id ASC");

        // 3. Active batches per line
        var activeBatchRows = Db.Query($@"
SELECT wo.line_id, COUNT(*) AS cnt
FROM wo_work_order_batch b
JOIN dim_batch_status bs ON bs.id = b.status_id
JOIN wo_work_order wo ON wo.id = b.work_order_id
WHERE b.is_deleted = 0 AND wo.is_deleted = 0
  AND bs.is_open = 1
  AND {woScope}
GROUP BY wo.line_id");
        var activeBatchMap = activeBatchRows.ToDictionary(r => r.Int("line_id"), r => r.Int("cnt"));

        // 4. Real-time report summary per line for current business date (non-reversed)
        var rtRows = Db.Query($@"
SELECT wo.line_id,
       COUNT(rl.id) AS line_cnt,
       SUM(CASE WHEN qt.code = 'GOOD' THEN rl.qty ELSE 0 END) AS good_qty,
       SUM(CASE WHEN qt.code = 'REWORK' THEN rl.qty ELSE 0 END) AS rework_qty,
       SUM(CASE WHEN qt.code = 'SCRAP' THEN rl.qty ELSE 0 END) AS scrap_qty
FROM pr_report r
JOIN pr_report_line rl ON rl.report_id = r.id
JOIN dim_report_qty_type qt ON qt.id = rl.qty_type_id
JOIN wo_work_order wo ON wo.id = r.work_order_id
WHERE r.business_date = @1 AND r.is_reversed = 0 AND {woScope}
GROUP BY wo.line_id", bizDate);
        var rtMap = rtRows.ToDictionary(r => r.Int("line_id"));

        // 5. Daily output summary per line for current business date
        var dailyRows = Db.Query($@"
SELECT d.line_id,
       SUM(d.good_qty) AS good_qty,
       SUM(d.rework_qty) AS rework_qty,
       SUM(d.scrap_qty) AS scrap_qty,
       MAX(d.refreshed_at) AS refreshed_at
FROM rpt_daily_output d
JOIN org_line l ON l.id = d.line_id
WHERE d.business_date = @1 AND {lineScope}
GROUP BY d.line_id", bizDate);
        var dailyMap = dailyRows.ToDictionary(r => r.Int("line_id"));

        // 6. Active exceptions per line in scope
        var exRows = Db.Query($@"
SELECT ex.id AS ex_id, ex.exception_no, ex.description, ex.created_at,
       COALESCE(ex.line_id, wo.line_id) AS eff_line_id,
       es.code AS status_code, es.name AS status_name,
       etp.code AS cat_code, etp.name AS cat_name
FROM pr_exception ex
JOIN dim_exception_status es ON es.id = ex.status_id
JOIN dim_exception_type et ON et.id = ex.exception_type_id
JOIN dim_exception_type etp ON etp.id = COALESCE(et.parent_id, et.id)
LEFT JOIN wo_work_order wo ON wo.id = ex.work_order_id
LEFT JOIN org_line l ON l.id = COALESCE(ex.line_id, wo.line_id)
WHERE ex.is_deleted = 0
  AND es.code IN ('OPEN','ACKNOWLEDGED','ASSIGNED','PROCESSING')
  AND {exScope}
ORDER BY
  CASE es.code WHEN 'OPEN' THEN 1 WHEN 'ACKNOWLEDGED' THEN 2 WHEN 'ASSIGNED' THEN 3 WHEN 'PROCESSING' THEN 4 ELSE 5 END ASC,
  ex.created_at DESC, ex.id DESC");

        var exByLine = new Dictionary<int, List<BoardExceptionTag>>();
        foreach (var r in exRows)
        {
            var lid = r.Int("eff_line_id");
            var created = r.Date("created_at") ?? now;
            var statusCode = r.Str("status_code");
            var overdue = statusCode == "OPEN" && (now - created).TotalMinutes > 120.0;
            var tag = new BoardExceptionTag(
                r.Int("ex_id"),
                r.Str("exception_no"),
                r.Str("cat_name"),
                r.Str("cat_code"),
                r.Str("description"),
                statusCode,
                r.Str("status_name"),
                created,
                overdue);
            if (!exByLine.TryGetValue(lid, out var list))
            {
                list = new List<BoardExceptionTag>();
                exByLine[lid] = list;
            }
            list.Add(tag);
        }

        // Build Line Cards
        var lineCards = new List<BoardLineCard>();
        decimal totalRtGood = 0m, totalRtRework = 0m, totalRtScrap = 0m;
        decimal totalDailyGood = 0m, totalDailyRework = 0m, totalDailyScrap = 0m;

        foreach (var lr in lineRows)
        {
            var lid = lr.Int("line_id");
            var lineWos = openWos.Where(w => w.Int("line_id") == lid).ToList();

            // Focus order: STARTED > PAUSED > QC_PENDING > RELEASED, smallest order_no on tie
            var focusRow = lineWos
                .OrderBy(w => FocusPriority(w.Str("status_code")))
                .ThenBy(w => w.Str("order_no"), StringComparer.Ordinal)
                .FirstOrDefault();

            BoardFocusOrder? focus = focusRow == null
                ? null
                : new BoardFocusOrder(
                    focusRow.Int("wo_id"),
                    focusRow.Str("order_no"),
                    focusRow.Str("status_code"),
                    focusRow.Str("status_name"),
                    focusRow.Str("product_name"),
                    focusRow.Dec("planned_qty"),
                    focusRow.Str("unit_code"));

            var openPlan = lineWos.Sum(w => w.Dec("planned_qty"));

            rtMap.TryGetValue(lid, out var rt);
            var rtG = rt?.Dec("good_qty") ?? 0m;
            var rtR = rt?.Dec("rework_qty") ?? 0m;
            var rtS = rt?.Dec("scrap_qty") ?? 0m;
            var rtCnt = rt?.Int("line_cnt") ?? 0;

            dailyMap.TryGetValue(lid, out var dl);
            var dG = dl?.Dec("good_qty") ?? 0m;
            var dR = dl?.Dec("rework_qty") ?? 0m;
            var dS = dl?.Dec("scrap_qty") ?? 0m;
            var dRef = dl?.Date("refreshed_at");

            totalRtGood += rtG;
            totalRtRework += rtR;
            totalRtScrap += rtS;
            totalDailyGood += dG;
            totalDailyRework += dR;
            totalDailyScrap += dS;

            exByLine.TryGetValue(lid, out var lineEx);
            lineEx ??= new List<BoardExceptionTag>();

            lineCards.Add(new BoardLineCard(
                lid,
                lr.Str("line_code"),
                lr.Str("line_name"),
                lr.Int("workshop_id"),
                lr.Str("workshop_code"),
                lr.Str("workshop_name"),
                activeBatchMap.GetValueOrDefault(lid, 0),
                focus,
                openPlan,
                rtG,
                rtR,
                rtS,
                lineEx.Count,
                rtCnt,
                dG,
                dR,
                dS,
                dRef,
                lineEx.Take(3).ToList()));
        }

        // 7. Selected line reports (current business date, newest first, including reversed!)
        var selectedReports = new List<BoardReportRow>();
        if (selectedLineId > 0)
        {
            var repRows = Db.Query(@"
SELECT r.id AS report_id, r.work_order_id, r.report_time, r.business_date,
       r.report_no, r.is_reversed,
       wo.order_no,
       pr.name AS process_name,
       ws.code AS station_code,
       e.name AS employee_name,
       s.code AS shift_code, s.cross_day_flag, s.start_time AS shift_start,
       SUM(CASE WHEN qt.code = 'GOOD' THEN rl.qty ELSE 0 END) AS good_qty,
       SUM(CASE WHEN qt.code = 'REWORK' THEN rl.qty ELSE 0 END) AS rework_qty,
       SUM(CASE WHEN qt.code = 'SCRAP' THEN rl.qty ELSE 0 END) AS scrap_qty
FROM pr_report r
JOIN pr_report_line rl ON rl.report_id = r.id
JOIN dim_report_qty_type qt ON qt.id = rl.qty_type_id
JOIN wo_work_order wo ON wo.id = r.work_order_id
JOIN wo_work_order_operation op ON op.id = r.operation_id
JOIN md_process pr ON pr.id = op.process_id
JOIN org_workstation ws ON ws.id = r.workstation_id
JOIN org_employee e ON e.id = r.employee_id
JOIN dim_shift s ON s.id = r.shift_id
WHERE r.business_date = @1 AND wo.line_id = @2
GROUP BY r.id, r.work_order_id, r.report_time, r.business_date,
         r.report_no, r.is_reversed, wo.order_no, pr.name, ws.code,
         e.name, s.code, s.cross_day_flag, s.start_time
ORDER BY r.report_time DESC, r.id DESC", bizDate, selectedLineId);

            foreach (var rr in repRows)
            {
                var rtTime = rr.Date("report_time") ?? now;
                var rBiz = rr.Date("business_date") ?? bizDate;
                var crossDay = rtTime.Date > rBiz.Date
                               || (rr.Bool("cross_day_flag") && rtTime.TimeOfDay < rr.Time("shift_start", new TimeSpan(20, 0, 0)));
                selectedReports.Add(new BoardReportRow(
                    rr.Int("report_id"),
                    rr.Int("work_order_id"),
                    rtTime,
                    rBiz,
                    rr.Str("report_no"),
                    rr.Str("order_no"),
                    rr.Str("process_name"),
                    rr.Str("station_code"),
                    rr.Str("employee_name"),
                    rr.Str("shift_code"),
                    rr.Dec("good_qty"),
                    rr.Dec("rework_qty"),
                    rr.Dec("scrap_qty"),
                    rr.Bool("is_reversed"),
                    crossDay));
            }
        }

        // 8. Selected line open work-order queue (sorted by wo.id ASC)
        var queue = new List<BoardQueueItem>();
        var pos = 1;
        foreach (var w in openWos.Where(w => w.Int("line_id") == selectedLineId).OrderBy(w => w.Int("wo_id")))
        {
            var planned = w.Dec("planned_qty");
            var rem = Math.Max(0m, planned - (w.Dec("good_qty") + w.Dec("rework_qty") + w.Dec("scrap_qty")));
            queue.Add(new BoardQueueItem(
                pos++,
                w.Int("wo_id"),
                w.Str("order_no"),
                w.Str("status_code"),
                w.Str("status_name"),
                w.Str("product_name"),
                rem,
                w.Str("unit_code")));
        }

        exByLine.TryGetValue(selectedLineId, out var selEx);
        selEx ??= new List<BoardExceptionTag>();

        return new BoardSnapshot(
            now,
            bizDate,
            shift,
            totalRtGood,
            totalRtRework,
            totalRtScrap,
            totalDailyGood,
            totalDailyRework,
            totalDailyScrap,
            lineCards,
            selectedLineId,
            selectedReports,
            queue,
            selEx);
    }

    private static int FocusPriority(string statusCode) => statusCode switch
    {
        "STARTED" => 1,
        "PAUSED" => 2,
        "QC_PENDING" => 3,
        "RELEASED" => 4,
        _ => 9
    };
}
