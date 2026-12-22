namespace DesktopS3.Core;

public sealed record PlanTaskRow(
    int TaskId,
    string TaskNo,
    int ProductId,
    string ProductName,
    int OvenId,
    string OvenCode,
    string OvenName,
    string PriorityName,
    DateTime PlannedStart,
    DateTime PlannedEnd,
    decimal PlannedQty,
    int StatusId,
    string StatusName,
    DateTime? ActualStart,
    DateTime? ActualEnd,
    bool IsBehindPlan,
    int BehindMinutes);

public enum ScheduleBlockKind { Completed, Baking, PlacedApproved, LatePlaced }

public sealed record ScheduleBlock(
    int TaskId,
    string TaskNo,
    int ProductId,
    string ProductName,
    int OvenId,
    string StatusName,
    ScheduleBlockKind Kind,
    int StartMin,          // Minutes from 00:00 of business date (including setup)
    int SetupMinutes,
    int BakeMinutes,
    int EndMin,            // StartMin + SetupMinutes + BakeMinutes
    int PlannedEndMin,
    bool IsLate,
    int LateMinutes,
    bool IsEstimated);

public sealed record OvenLanePlan(
    int OvenId,
    string OvenCode,
    string OvenName,
    List<ScheduleBlock> Blocks,
    int OccupiedMinutes,
    double UtilisationPct);

public sealed record BlockedTaskInfo(
    int TaskId,
    string TaskNo,
    string ProductName,
    string OvenCode,
    string OvenName,
    DateTime PlannedStart,
    DateTime PlannedEnd,
    int RequiredMinutes,
    string Reason);

public sealed record BakePlanSnapshot(
    DateTime ReferenceTime,
    DateTime BusinessDate,
    int ReferenceMinute,
    int HorizonEndMinute,      // 21:30 = 1290
    bool IsAutoScheduled,
    int KpiApproved,
    int KpiBaking,
    int KpiCompleted,
    int KpiBehindPlan,
    List<PlanTaskRow> AllTasks,
    List<OvenLanePlan> Lanes,
    List<BlockedTaskInfo> BlockedTasks,
    int PlacedCount,
    int BlockedCount,
    int LateCount,
    int TotalChangeoverMinutes);

/// <summary>
/// 1.6 Bake Plan & Finite-Capacity Oven Scheduling Engine.
/// </summary>
public static class SchedulingEngine
{
    public const int HorizonEndMinute = 21 * 60 + 30; // 21:30 = 1290 min from 00:00

    public static BakePlanSnapshot BuildPlan(int storeId, DateTime now, bool autoSchedule)
    {
        var bizDate = now.Date;
        var refMinute = Math.Clamp((int)Math.Floor((now - bizDate).TotalMinutes), 0, 1440);

        using var conn = Db.Open();

        // 1. Active ovens
        var ovens = Db.Query(conn, """
            SELECT id, oven_code, oven_name
            FROM md_oven_main
            WHERE store_id = @storeId AND is_active = 1
            ORDER BY oven_code ASC
            """, r => (Id: r.GetInt32(0), Code: r.GetString(1), Name: r.GetString(2)),
            null, Db.Param("@storeId", storeId));

        // 2. All tasks for store & business date, sorted by planned_start ASC, task_no ASC
        var tasks = Db.Query(conn, """
            SELECT t.id, t.task_no, t.product_id, p.product_name,
                   t.oven_id, o.oven_code, o.oven_name,
                   pd.name AS prio_name, t.planned_start, t.planned_end,
                   pl.planned_qty, t.status_detail_id, sd.name AS status_name,
                   td.actual_start, td.actual_end
            FROM prd_bake_task_main t
            JOIN prd_daily_plan_line pl ON pl.id = t.plan_line_id
            JOIN md_product_main p ON p.id = t.product_id
            JOIN md_oven_main o ON o.id = t.oven_id
            JOIN dim_priority_detail pd ON pd.id = t.priority_detail_id
            JOIN dim_status_detail sd ON sd.id = t.status_detail_id
            LEFT JOIN prd_bake_task_detail td ON td.task_id = t.id
            WHERE t.store_id = @storeId
              AND CAST(t.planned_start AS date) = @bizDate
            ORDER BY t.planned_start ASC, t.task_no ASC
            """, r =>
        {
            var pStart = r.GetDateTime(8);
            var pEnd = r.GetDateTime(9);
            var stId = r.GetInt32(11);
            var isBehind = stId != DictIds.StCompleted && stId != DictIds.StCancelled && pEnd < now;
            var behindMin = isBehind ? Math.Max(1, (int)Math.Floor((now - pEnd).TotalMinutes)) : 0;

            return new PlanTaskRow(
                r.GetInt32(0),
                r.GetString(1),
                r.GetInt32(2),
                r.GetString(3),
                r.GetInt32(4),
                r.GetString(5),
                r.GetString(6),
                r.GetString(7),
                pStart,
                pEnd,
                r.GetDecimal(10),
                stId,
                r.GetString(12),
                r.IsDBNull(13) ? null : r.GetDateTime(13),
                r.IsDBNull(14) ? null : r.GetDateTime(14),
                isBehind,
                behindMin);
        }, null, Db.Param("@storeId", storeId), Db.Param("@bizDate", bizDate));

        // 3. Changeover matrix for store: (from_product_id, to_product_id) -> minutes
        var changeoverMap = new Dictionary<(int FromProd, int ToProd), int>();
        var changeovers = Db.Query(conn, """
            SELECT from_product_id, to_product_id, minutes
            FROM md_changeover_matrix
            WHERE store_id = @storeId
            """, r => (From: r.GetInt32(0), To: r.GetInt32(1), Min: r.GetInt32(2)),
            null, Db.Param("@storeId", storeId));
        foreach (var c in changeovers)
            changeoverMap[(c.From, c.To)] = c.Min;

        // 4. Oven product capacity: (oven_id, product_id) -> (units_per_hour, bake_minutes, changeover_minutes)
        var capMap = new Dictionary<(int OvenId, int ProdId), (decimal UnitsPerHour, int BakeMin, int ChangeoverMin)>();
        var caps = Db.Query(conn, """
            SELECT c.oven_id, c.product_id, c.units_per_hour, c.bake_minutes, c.changeover_minutes
            FROM md_oven_product_capacity c
            JOIN md_oven_main o ON o.id = c.oven_id
            WHERE o.store_id = @storeId
            """, r => (Oven: r.GetInt32(0), Prod: r.GetInt32(1), Uph: r.GetDecimal(2), Bake: r.GetInt32(3), Co: r.GetInt32(4)),
            null, Db.Param("@storeId", storeId));
        foreach (var c in caps)
            capMap[(c.Oven, c.Prod)] = (c.Uph, c.Bake, c.Co);

        // 5. Top 4 KPIs (independent of list filters)
        var kpiApproved = tasks.Count(t => t.StatusId == DictIds.StApproved);
        var kpiBaking = tasks.Count(t => t.StatusId == DictIds.BatchBaking);
        var kpiCompleted = tasks.Count(t => t.StatusId == DictIds.StCompleted);
        var kpiBehind = tasks.Count(t => t.IsBehindPlan);

        // 6. Initialize lanes with fixed blocks (Completed & Baking)
        var laneBlocks = ovens.ToDictionary(o => o.Id, _ => new List<ScheduleBlock>());

        int ToMin(DateTime dt) => Math.Clamp((int)Math.Round((dt - bizDate).TotalMinutes), 0, 1440);

        foreach (var t in tasks)
        {
            if (!laneBlocks.ContainsKey(t.OvenId)) continue;

            if (t.StatusId == DictIds.StCompleted)
            {
                var startMin = ToMin(t.ActualStart ?? t.PlannedStart);
                var endMin = ToMin(t.ActualEnd ?? t.PlannedEnd);
                if (endMin < startMin) endMin = startMin;
                var plannedEndMin = ToMin(t.PlannedEnd);

                laneBlocks[t.OvenId].Add(new ScheduleBlock(
                    t.TaskId, t.TaskNo, t.ProductId, t.ProductName, t.OvenId,
                    t.StatusName, ScheduleBlockKind.Completed,
                    startMin, 0, endMin - startMin, endMin,
                    plannedEndMin, false, 0, false));
            }
            else if (t.StatusId == DictIds.BatchBaking)
            {
                var startMin = ToMin(t.ActualStart ?? t.PlannedStart);
                var endMin = Math.Max(startMin, refMinute);
                var plannedEndMin = ToMin(t.PlannedEnd);

                laneBlocks[t.OvenId].Add(new ScheduleBlock(
                    t.TaskId, t.TaskNo, t.ProductId, t.ProductName, t.OvenId,
                    t.StatusName, ScheduleBlockKind.Baking,
                    startMin, 0, endMin - startMin, endMin,
                    plannedEndMin, endMin > plannedEndMin, Math.Max(0, endMin - plannedEndMin), false));
            }
        }

        // Keep fixed blocks sorted
        foreach (var list in laneBlocks.Values)
            list.Sort((a, b) => a.StartMin.CompareTo(b.StartMin));

        // 7. Place Approved tasks when autoSchedule == true
        var blocked = new List<BlockedTaskInfo>();
        var placedCount = 0;
        var lateCount = 0;
        var totalChangeover = 0;

        if (autoSchedule)
        {
            var approvedTasks = tasks
                .Where(t => t.StatusId == DictIds.StApproved)
                .OrderBy(t => t.PlannedStart)
                .ThenBy(t => t.TaskNo, StringComparer.Ordinal)
                .ToList();

            foreach (var t in approvedTasks)
            {
                if (!laneBlocks.TryGetValue(t.OvenId, out var blocks))
                {
                    blocked.Add(new BlockedTaskInfo(
                        t.TaskId, t.TaskNo, t.ProductName, t.OvenCode, t.OvenName,
                        t.PlannedStart, t.PlannedEnd, 0, "Assigned oven is inactive."));
                    continue;
                }

                // Compute bake duration
                var hasCap = capMap.TryGetValue((t.OvenId, t.ProductId), out var cap) && cap.UnitsPerHour > 0m;
                var isEstimated = !hasCap;
                int bakeMinutes;
                if (hasCap)
                {
                    var rateMins = (int)Math.Ceiling(t.PlannedQty * 60m / cap.UnitsPerHour);
                    bakeMinutes = Math.Max(cap.BakeMin, rateMins);
                }
                else
                {
                    var rateMins = (int)Math.Ceiling(t.PlannedQty * 60m / 60m);
                    bakeMinutes = Math.Max(20, rateMins);
                }

                // Find earliest non-overlapping slot >= refMinute on this oven
                var placedBlock = TryFindEarliestSlot(
                    t, blocks, refMinute, bakeMinutes, hasCap, cap.ChangeoverMin, isEstimated,
                    changeoverMap, ToMin(t.PlannedEnd));

                if (placedBlock == null)
                {
                    // Estimate required duration using last block on lane for display
                    var lastProd = blocks.Count > 0 ? blocks[^1].ProductId : (int?)null;
                    var (estSetup, _) = ResolveSetup(lastProd, t.ProductId, hasCap, cap.ChangeoverMin, changeoverMap);
                    blocked.Add(new BlockedTaskInfo(
                        t.TaskId, t.TaskNo, t.ProductName, t.OvenCode, t.OvenName,
                        t.PlannedStart, t.PlannedEnd, estSetup + bakeMinutes,
                        "Cannot finish by 21:30 cutoff."));
                }
                else
                {
                    blocks.Add(placedBlock);
                    blocks.Sort((a, b) => a.StartMin.CompareTo(b.StartMin));
                    placedCount++;
                    totalChangeover += placedBlock.SetupMinutes;
                    if (placedBlock.IsLate) lateCount++;
                }
            }
        }

        // 8. Build oven lane summaries & utilisation
        var windowMinutes = Math.Max(0, HorizonEndMinute - refMinute);
        var lanes = new List<OvenLanePlan>();
        foreach (var oven in ovens)
        {
            var blocks = laneBlocks[oven.Id];
            var occupied = blocks.Sum(b => Math.Max(0, b.EndMin - b.StartMin));
            var utilPct = windowMinutes > 0
                ? Math.Round(occupied * 100.0 / windowMinutes, 1, MidpointRounding.AwayFromZero)
                : 0.0;
            lanes.Add(new OvenLanePlan(oven.Id, oven.Code, oven.Name, blocks, occupied, utilPct));
        }

        return new BakePlanSnapshot(
            now, bizDate, refMinute, HorizonEndMinute, autoSchedule,
            kpiApproved, kpiBaking, kpiCompleted, kpiBehind,
            tasks, lanes, blocked,
            placedCount, blocked.Count, lateCount, totalChangeover);
    }

    private static (int SetupMinutes, bool EstimatedSetup) ResolveSetup(
        int? prevProductId,
        int newProductId,
        bool hasCap,
        int defaultCapChangeover,
        Dictionary<(int FromProd, int ToProd), int> changeoverMap)
    {
        if (!prevProductId.HasValue || prevProductId.Value == newProductId)
            return (0, false);

        if (changeoverMap.TryGetValue((prevProductId.Value, newProductId), out var matrixMin))
            return (Math.Max(0, matrixMin), false);

        if (hasCap)
            return (Math.Max(0, defaultCapChangeover), false);

        return (15, true);
    }

    private static ScheduleBlock? TryFindEarliestSlot(
        PlanTaskRow task,
        List<ScheduleBlock> existingBlocks,
        int refMinute,
        int bakeMinutes,
        bool hasCap,
        int defaultCapChangeover,
        bool baseEstimated,
        Dictionary<(int FromProd, int ToProd), int> changeoverMap,
        int plannedEndMin)
    {
        // Build sorted candidate gaps starting at >= refMinute
        var sorted = existingBlocks.OrderBy(b => b.StartMin).ToList();
        var cursor = refMinute;
        int? prevProductId = null;

        // Advance cursor past any block that already covers refMinute
        foreach (var blk in sorted)
        {
            if (blk.EndMin <= cursor)
            {
                prevProductId = blk.ProductId;
                continue;
            }

            if (blk.StartMin <= cursor)
            {
                // Overlaps cursor; jump to end of this block
                cursor = blk.EndMin;
                prevProductId = blk.ProductId;
                continue;
            }

            // Gap [cursor, blk.StartMin)
            var (setup, estSetup) = ResolveSetup(prevProductId, task.ProductId, hasCap, defaultCapChangeover, changeoverMap);
            var occupied = setup + bakeMinutes;
            if (cursor + occupied <= blk.StartMin && cursor + occupied <= HorizonEndMinute)
            {
                return CreatePlacedBlock(task, cursor, setup, bakeMinutes, plannedEndMin, baseEstimated || estSetup);
            }

            // Does not fit before blk; move cursor past blk
            cursor = Math.Max(cursor, blk.EndMin);
            prevProductId = blk.ProductId;
        }

        // Check open space after all existing blocks up to 21:30
        var (tailSetup, tailEst) = ResolveSetup(prevProductId, task.ProductId, hasCap, defaultCapChangeover, changeoverMap);
        var tailOccupied = tailSetup + bakeMinutes;
        if (cursor + tailOccupied <= HorizonEndMinute)
        {
            return CreatePlacedBlock(task, cursor, tailSetup, bakeMinutes, plannedEndMin, baseEstimated || tailEst);
        }

        return null;
    }

    private static ScheduleBlock CreatePlacedBlock(
        PlanTaskRow task, int startMin, int setupMin, int bakeMin, int plannedEndMin, bool isEstimated)
    {
        var endMin = startMin + setupMin + bakeMin;
        var isLate = endMin > plannedEndMin;
        var lateMin = isLate ? endMin - plannedEndMin : 0;
        return new ScheduleBlock(
            task.TaskId, task.TaskNo, task.ProductId, task.ProductName, task.OvenId,
            task.StatusName,
            isLate ? ScheduleBlockKind.LatePlaced : ScheduleBlockKind.PlacedApproved,
            startMin, setupMin, bakeMin, endMin,
            plannedEndMin, isLate, lateMin, isEstimated);
    }

    public static string FormatMinutesOfDay(int minutes)
    {
        var clamped = Math.Clamp(minutes, 0, 1440);
        return $"{clamped / 60:00}:{clamped % 60:00}";
    }
}
