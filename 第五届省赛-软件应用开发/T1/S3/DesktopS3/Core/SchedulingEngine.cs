using System.Globalization;

namespace DesktopS3.Core;

public sealed record WorkOrderSummaryItem(
    int Id,
    string OrderNo,
    string SourceOrderNo,
    int ProductId,
    string ProductCode,
    string ProductName,
    int SnapshotBomId,
    int SnapshotRoutingId,
    decimal PlannedQty,
    decimal GoodQty,
    decimal ReworkQty,
    decimal ScrapQty,
    decimal RemainingQty,
    string UnitCode,
    int WorkshopId,
    string WorkshopCode,
    string WorkshopName,
    int LineId,
    string LineCode,
    string LineName,
    DateTime PlannedStart,
    DateTime PlannedEnd,
    DateTime? ActualStart,
    string StatusCode,
    string StatusName,
    bool IsOpen,
    string PriorityCode,
    string PriorityName,
    int PriorityWeight,
    string CustomerLevelCode,
    string CustomerLevelName,
    int CustomerLevelWeight);

public sealed record ProcessWindowPlan(
    int SeqNo,
    int ProcessId,
    string ProcessName,
    DateTime StartTime,
    DateTime EndTime,
    double DurationHours,
    string ShiftsAndCrewText,
    bool IsEstimated);

public sealed record CrewCapacityRow(
    int SeqNo,
    int ProcessId,
    string ProcessName,
    decimal HourlyCapacity,
    bool IsEstimated,
    int StandardCrew,
    int DayEligible,
    double DayCrewFactor,
    int NightEligible,
    double NightCrewFactor);

public sealed record MaterialCoverageRow(
    int MaterialId,
    string MaterialCode,
    string MaterialName,
    string UnitCode,
    decimal NeededQty,
    decimal IssuedQty,
    decimal UnissuedGap,
    string FefoLotsText,
    decimal ShortageQty)
{
    public bool IsCovered => ShortageQty <= 0m;
}

public enum PlanCardKind { Wip, Placed, Blocked, None }

public sealed record WorkOrderPlanResult(
    int WorkOrderId,
    PlanCardKind Kind,
    int Rank,
    int LineId,
    string LineCode,
    DateTime? StartTime,
    DateTime? EndTime,
    double EstimatedDurationMin,
    double SetupMinutes,
    bool SetupEstimated,
    double BusyMinutes,
    double Score,
    bool IsAtRisk,
    double LateHours,
    string? BlockReason,
    List<ProcessWindowPlan> ProcessWindows,
    List<CrewCapacityRow> CrewCapacities,
    List<MaterialCoverageRow> MaterialCoverage);

public sealed record LineLanePlan(
    int LineId,
    string LineCode,
    string LineName,
    int WorkshopId,
    string WorkshopCode,
    string WorkshopName,
    int DayCrewCount,
    int NightCrewCount,
    string State, // "Running" | "Idle" | "WIP locked"
    double WipMinutes,
    double PlacedBusyMinutes,
    double UtilizationPct,
    List<(WorkOrderSummaryItem Order, WorkOrderPlanResult Plan)> WipCards,
    List<(WorkOrderSummaryItem Order, WorkOrderPlanResult Plan)> PlacedCards,
    List<(WorkOrderSummaryItem Order, WorkOrderPlanResult Plan)> BlockedCards);

public sealed record SchedulePlan(
    DateTime GeneratedAt,
    DateTime BusinessDate,
    int ScheduledCount,
    int BlockedCount,
    int AtRiskCount,
    double TotalChangeoverMinutes,
    double AvgUtilizationPct,
    List<LineLanePlan> Lanes,
    Dictionary<int, WorkOrderPlanResult> ByWorkOrderId);

public sealed record WorkOrderKpiSummary(
    int ActiveOrders,
    int InProduction,
    int QcPending,
    int PlannedCount,
    int BlockedCount);

/// <summary>
/// 1.6 Finite-capacity scheduling engine — implements exact formulas from TestProject_S3.pdf P12-14.
/// </summary>
public static class SchedulingEngine
{
    public const double HorizonMinutes = 4080.0; // 20:00 on business date + 2 days
    public const double UtilizationBaseMinutes = 3100.0; // 4080 - 980 fixed buffer
    public const decimal FallbackHourlyCapacity = 800m;
    public const double FallbackChangeoverMinutes = 90.0;

    private sealed record EmpInfo(int Id, int WorkshopId, int? LineId, string ShiftCode);
    private sealed record CapInfo(decimal CapacityPerHour, int StandardCrew);
    private sealed record RoutingStepInfo(int SeqNo, int ProcessId, string ProcessName);
    private sealed record BomItemInfo(int MaterialId, string Code, string Name, string UnitCode, decimal RequiredQty, decimal IssuedQty);
    private sealed class LotPoolItem
    {
        public int LotId { get; init; }
        public int MaterialId { get; init; }
        public string LotNo { get; init; } = "";
        public DateTime? ExpiryDate { get; init; }
        public decimal Available { get; set; }
    }

    private sealed record ShiftSlot(double StartMin, double EndMin, string ShiftCode);

    public static List<WorkOrderSummaryItem> LoadWorkOrdersInScope(CurrentUser user)
    {
        var scope = user.WorkOrderScopeSql("wo");
        var rows = Db.Query($@"
SELECT wo.id, wo.order_no, wo.source_order_no,
       wo.product_id, p.code AS product_code, p.name AS product_name,
       wo.snapshot_bom_id, wo.snapshot_routing_id,
       wo.planned_qty, u.code AS unit_code,
       wo.workshop_id, w.code AS workshop_code, w.name AS workshop_name,
       wo.line_id, l.code AS line_code, l.name AS line_name,
       wo.planned_start, wo.planned_end, wo.actual_start,
       st.code AS status_code, st.name AS status_name, st.is_open,
       pr.code AS priority_code, pr.name AS priority_name, pr.weight AS priority_weight,
       cl.code AS customer_code, cl.name AS customer_name, cl.weight AS customer_weight,
       ISNULL(b.good_qty, 0) AS good_qty,
       ISNULL(b.rework_qty, 0) AS rework_qty,
       ISNULL(b.scrap_qty, 0) AS scrap_qty
FROM wo_work_order wo
JOIN md_product p ON p.id = wo.product_id
JOIN dim_unit u ON u.id = wo.unit_id
JOIN org_workshop w ON w.id = wo.workshop_id
JOIN org_line l ON l.id = wo.line_id
JOIN dim_work_order_status st ON st.id = wo.status_id
JOIN dim_priority pr ON pr.id = wo.priority_id
JOIN dim_customer_level cl ON cl.id = wo.customer_level_id
LEFT JOIN (
    SELECT work_order_id,
           SUM(good_qty) AS good_qty,
           SUM(rework_qty) AS rework_qty,
           SUM(scrap_qty) AS scrap_qty
    FROM wo_work_order_batch
    WHERE is_deleted = 0
    GROUP BY work_order_id
) b ON b.work_order_id = wo.id
WHERE wo.is_deleted = 0 AND {scope}
ORDER BY wo.id ASC");

        var list = new List<WorkOrderSummaryItem>(rows.Count);
        foreach (var r in rows)
        {
            var planned = r.Dec("planned_qty");
            var good = r.Dec("good_qty");
            var rework = r.Dec("rework_qty");
            var scrap = r.Dec("scrap_qty");
            // Quantity conservation rule: planned = good + rework + scrap + remaining
            var remaining = planned - (good + rework + scrap);
            if (remaining < 0m) remaining = 0m;

            list.Add(new WorkOrderSummaryItem(
                r.Int("id"),
                r.Str("order_no"),
                r.Str("source_order_no"),
                r.Int("product_id"),
                r.Str("product_code"),
                r.Str("product_name"),
                r.Int("snapshot_bom_id"),
                r.Int("snapshot_routing_id"),
                planned,
                good,
                rework,
                scrap,
                remaining,
                r.Str("unit_code"),
                r.Int("workshop_id"),
                r.Str("workshop_code"),
                r.Str("workshop_name"),
                r.Int("line_id"),
                r.Str("line_code"),
                r.Str("line_name"),
                r.Date("planned_start") ?? DateTime.Now,
                r.Date("planned_end") ?? DateTime.Now,
                r.Date("actual_start"),
                r.Str("status_code"),
                r.Str("status_name"),
                r.Bool("is_open"),
                r.Str("priority_code"),
                r.Str("priority_name"),
                r.Int("priority_weight"),
                r.Str("customer_code"),
                r.Str("customer_name"),
                r.Int("customer_weight")));
        }
        return list;
    }

    public static WorkOrderKpiSummary ComputeKpis(List<WorkOrderSummaryItem> fullScopeOrders, SchedulePlan fullScopePlan)
    {
        var active = fullScopeOrders.Count(o => o.StatusCode is "RELEASED" or "STARTED" or "PAUSED" or "QC_PENDING");
        var inProd = fullScopeOrders.Count(o => o.StatusCode is "STARTED" or "PAUSED");
        var qcPending = fullScopeOrders.Count(o => o.StatusCode == "QC_PENDING");
        return new WorkOrderKpiSummary(active, inProd, qcPending, fullScopePlan.ScheduledCount, fullScopePlan.BlockedCount);
    }

    public static SchedulePlan Generate(CurrentUser user, List<WorkOrderSummaryItem> orders, DateTime now)
    {
        var (currentShift, bizDate) = ShiftClock.Resolve(now);
        var nowMin = Math.Max(0.0, (now - bizDate).TotalMinutes);

        // Load lines in scope
        var lineScope = user.LineScopeSql("l");
        var lineRows = Db.Query($@"
SELECT l.id AS line_id, l.code AS line_code, l.name AS line_name,
       w.id AS workshop_id, w.code AS workshop_code, w.name AS workshop_name
FROM org_line l
JOIN org_workshop w ON w.id = l.workshop_id
WHERE l.is_active = 1 AND {lineScope}
ORDER BY l.id ASC");

        // Load eligible crew: active OPERATOR & WAREHOUSE employees
        var empRows = Db.Query(@"
SELECT e.id, e.workshop_id, e.line_id, s.code AS shift_code
FROM org_employee e
JOIN dim_role r ON r.id = e.role_id
JOIN dim_shift s ON s.id = e.shift_id
WHERE e.is_active = 1 AND r.code IN ('OPERATOR','WAREHOUSE')");
        var employees = empRows.Select(r => new EmpInfo(
            r.Int("id"), r.Int("workshop_id"), r.IntOrNull("line_id"), r.Str("shift_code"))).ToList();

        // Load employee skill matrix
        var skillRows = Db.Query("SELECT employee_id, process_id, certified_flag FROM md_employee_skill");
        var skillMap = new Dictionary<(int EmpId, int ProcId), bool>();
        foreach (var r in skillRows)
            skillMap[(r.Int("employee_id"), r.Int("process_id"))] = r.Bool("certified_flag");

        // Load line-product-process capacities
        var capRows = Db.Query(@"
SELECT line_id, product_id, process_id, capacity_per_hour, standard_crew_size
FROM md_line_product_capacity
WHERE is_active = 1");
        var capMap = new Dictionary<(int LineId, int ProductId, int ProcessId), CapInfo>();
        foreach (var r in capRows)
            capMap[(r.Int("line_id"), r.Int("product_id"), r.Int("process_id"))] =
                new CapInfo(r.Dec("capacity_per_hour"), Math.Max(1, r.Int("standard_crew_size")));

        // Load changeover matrix
        var coRows = Db.Query("SELECT line_id, from_product_id, to_product_id, changeover_minutes FROM md_changeover_matrix");
        var coMap = new Dictionary<(int LineId, int FromProd, int ToProd), int>();
        foreach (var r in coRows)
            coMap[(r.Int("line_id"), r.Int("from_product_id"), r.Int("to_product_id"))] = r.Int("changeover_minutes");

        // Identify candidate orders we need routing/BOM/operation data for (STARTED, PAUSED, RELEASED)
        var schedOrders = orders.Where(o => o.StatusCode is "STARTED" or "PAUSED" or "RELEASED").ToList();
        var routingIds = schedOrders.Select(o => o.SnapshotRoutingId).Distinct().ToList();
        var bomIds = schedOrders.Select(o => o.SnapshotBomId).Distinct().ToList();
        var schedWoIds = schedOrders.Select(o => o.Id).ToList();

        // Load routing steps
        var routingMap = new Dictionary<int, List<RoutingStepInfo>>();
        if (routingIds.Count > 0)
        {
            var rtRows = Db.Query($@"
SELECT rs.routing_id, rs.seq_no, rs.process_id, pr.name AS process_name
FROM md_routing_step rs
JOIN md_process pr ON pr.id = rs.process_id
WHERE rs.routing_id IN ({string.Join(",", routingIds)})
ORDER BY rs.routing_id ASC, rs.seq_no ASC");
            foreach (var r in rtRows)
            {
                var rid = r.Int("routing_id");
                if (!routingMap.TryGetValue(rid, out var list))
                {
                    list = new List<RoutingStepInfo>();
                    routingMap[rid] = list;
                }
                list.Add(new RoutingStepInfo(r.Int("seq_no"), r.Int("process_id"), r.Str("process_name")));
            }
        }

        // Load unfinished operations for WIP orders (STARTED / PAUSED)
        var unfinishedOpsByWo = new Dictionary<int, HashSet<int>>();
        var wipIds = schedOrders.Where(o => o.StatusCode is "STARTED" or "PAUSED").Select(o => o.Id).ToList();
        if (wipIds.Count > 0)
        {
            var opRows = Db.Query($@"
SELECT op.work_order_id, op.process_id, os.code AS status_code
FROM wo_work_order_operation op
JOIN dim_operation_status os ON os.id = op.status_id
WHERE op.work_order_id IN ({string.Join(",", wipIds)})");
            foreach (var r in opRows)
            {
                if (r.Str("status_code") != "COMPLETED")
                {
                    var woid = r.Int("work_order_id");
                    if (!unfinishedOpsByWo.TryGetValue(woid, out var set))
                    {
                        set = new HashSet<int>();
                        unfinishedOpsByWo[woid] = set;
                    }
                    set.Add(r.Int("process_id"));
                }
            }
        }

        // Load BOM lines + wo_work_order_material issued quantities
        var bomBaseQty = new Dictionary<int, decimal>();
        var bomLinesByBom = new Dictionary<int, List<Row>>();
        if (bomIds.Count > 0)
        {
            foreach (var r in Db.Query($"SELECT id, base_qty FROM md_bom WHERE id IN ({string.Join(",", bomIds)})"))
                bomBaseQty[r.Int("id")] = r.Dec("base_qty") > 0 ? r.Dec("base_qty") : 1m;

            foreach (var r in Db.Query($@"
SELECT bl.id AS bom_line_id, bl.bom_id, bl.seq_no, bl.component_material_id, bl.qty_per_base, bl.loss_rate,
       m.code AS material_code, m.name AS material_name, u.code AS unit_code
FROM md_bom_line bl
JOIN md_material m ON m.id = bl.component_material_id
JOIN dim_unit u ON u.id = bl.unit_id
WHERE bl.bom_id IN ({string.Join(",", bomIds)})
ORDER BY bl.bom_id ASC, bl.seq_no ASC"))
            {
                var bid = r.Int("bom_id");
                if (!bomLinesByBom.TryGetValue(bid, out var list))
                {
                    list = new List<Row>();
                    bomLinesByBom[bid] = list;
                }
                list.Add(r);
            }
        }

        var womByWo = new Dictionary<int, List<Row>>();
        if (schedWoIds.Count > 0)
        {
            foreach (var r in Db.Query($@"
SELECT wom.work_order_id, wom.bom_line_id, wom.material_id, wom.required_qty, wom.issued_qty, wom.snapshot_loss_rate,
       m.code AS material_code, m.name AS material_name, u.code AS unit_code
FROM wo_work_order_material wom
JOIN md_material m ON m.id = wom.material_id
JOIN dim_unit u ON u.id = wom.unit_id
WHERE wom.work_order_id IN ({string.Join(",", schedWoIds)})"))
            {
                var woid = r.Int("work_order_id");
                if (!womByWo.TryGetValue(woid, out var list))
                {
                    list = new List<Row>();
                    womByWo[woid] = list;
                }
                list.Add(r);
            }
        }

        // Load valid FEFO material lots (QC PASS, not expired, not HOLD/QUARANTINE, no active hold, available > 0)
        var lotRows = Db.Query(@"
SELECT l.id AS lot_id, l.material_id, l.lot_no, l.expiry_date,
       ISNULL(sb.on_hand_qty, 0) - ISNULL(sb.reserved_qty, 0) AS avail_qty
FROM inv_material_lot l
JOIN dim_lot_status ls ON ls.id = l.status_id
JOIN dim_qc_result qr ON qr.id = l.qc_status_id
LEFT JOIN (
    SELECT lot_id, SUM(on_hand_qty) AS on_hand_qty, SUM(reserved_qty) AS reserved_qty
    FROM inv_stock_balance
    GROUP BY lot_id
) sb ON sb.lot_id = l.id
WHERE l.is_deleted = 0
  AND qr.code = 'PASS'
  AND ls.code NOT IN ('HOLD','QUARANTINE','EXPIRED','CONSUMED','SCRAPPED')
  AND (l.expiry_date IS NULL OR l.expiry_date >= @1)
  AND (ISNULL(sb.on_hand_qty, 0) - ISNULL(sb.reserved_qty, 0)) > 0
  AND NOT EXISTS (
      SELECT 1 FROM inv_lot_hold lh JOIN dim_hold_status hs ON hs.id = lh.status_id
      WHERE lh.lot_id = l.id AND hs.code = 'ACTIVE'
  )
  AND NOT EXISTS (
      SELECT 1 FROM qc_hold qh JOIN dim_hold_status hs ON hs.id = qh.hold_status_id
      WHERE qh.lot_id = l.id AND hs.code = 'ACTIVE'
  )
ORDER BY CASE WHEN l.expiry_date IS NULL THEN 1 ELSE 0 END ASC, l.expiry_date ASC, l.id ASC", bizDate);

        var lotPool = new Dictionary<int, List<LotPoolItem>>();
        foreach (var r in lotRows)
        {
            var mid = r.Int("material_id");
            if (!lotPool.TryGetValue(mid, out var list))
            {
                list = new List<LotPoolItem>();
                lotPool[mid] = list;
            }
            list.Add(new LotPoolItem
            {
                LotId = r.Int("lot_id"),
                MaterialId = mid,
                LotNo = r.Str("lot_no"),
                ExpiryDate = r.Date("expiry_date"),
                Available = r.Dec("avail_qty")
            });
        }

        // Shift timeline slots covering [0, 4080]
        var slots = BuildShiftSlots();

        // Helpers
        List<BomItemInfo> GetOrderBom(WorkOrderSummaryItem wo)
        {
            var items = new List<BomItemInfo>();
            womByWo.TryGetValue(wo.Id, out var womList);
            var womByBomLine = womList?.ToDictionary(x => x.Int("bom_line_id")) ?? new Dictionary<int, Row>();

            if (bomLinesByBom.TryGetValue(wo.SnapshotBomId, out var bls) && bls.Count > 0)
            {
                var baseQty = bomBaseQty.GetValueOrDefault(wo.SnapshotBomId, 1m);
                foreach (var bl in bls)
                {
                    var blId = bl.Int("bom_line_id");
                    if (womByBomLine.TryGetValue(blId, out var wom))
                    {
                        items.Add(new BomItemInfo(
                            wom.Int("material_id"),
                            wom.Str("material_code"),
                            wom.Str("material_name"),
                            wom.Str("unit_code"),
                            wom.Dec("required_qty"),
                            wom.Dec("issued_qty")));
                    }
                    else
                    {
                        var req = decimal.Round(wo.PlannedQty / baseQty * bl.Dec("qty_per_base") * (1m + bl.Dec("loss_rate")), 4, MidpointRounding.AwayFromZero);
                        items.Add(new BomItemInfo(
                            bl.Int("component_material_id"),
                            bl.Str("material_code"),
                            bl.Str("material_name"),
                            bl.Str("unit_code"),
                            req,
                            0m));
                    }
                }
            }
            else if (womList != null)
            {
                foreach (var wom in womList)
                {
                    items.Add(new BomItemInfo(
                        wom.Int("material_id"),
                        wom.Str("material_code"),
                        wom.Str("material_name"),
                        wom.Str("unit_code"),
                        wom.Dec("required_qty"),
                        wom.Dec("issued_qty")));
                }
            }
            return items;
        }

        (List<MaterialCoverageRow> Rows, bool AllCovered) EvaluateKitting(WorkOrderSummaryItem wo, bool commitPool)
        {
            var bom = GetOrderBom(wo);
            var ratio = wo.PlannedQty > 0 ? wo.RemainingQty / wo.PlannedQty : 0m;
            var result = new List<MaterialCoverageRow>();
            var allCovered = true;
            var pendingDeductions = new List<(LotPoolItem Lot, decimal Qty)>();

            foreach (var b in bom)
            {
                var need = decimal.Round(b.RequiredQty * ratio, 4, MidpointRounding.AwayFromZero);
                var gap = Math.Max(0m, need - b.IssuedQty);
                var picked = new List<string>();
                var left = gap;

                if (gap > 0m && lotPool.TryGetValue(b.MaterialId, out var lots))
                {
                    foreach (var lot in lots)
                    {
                        if (left <= 0m) break;
                        if (lot.Available <= 0m) continue;
                        var take = Math.Min(left, lot.Available);
                        picked.Add($"{lot.LotNo} ({Theme.FormatQty(take)})");
                        pendingDeductions.Add((lot, take));
                        left -= take;
                    }
                }

                var shortage = Math.Max(0m, decimal.Round(left, 4, MidpointRounding.AwayFromZero));
                if (shortage > 0m) allCovered = false;

                result.Add(new MaterialCoverageRow(
                    b.MaterialId,
                    b.Code,
                    b.Name,
                    b.UnitCode,
                    need,
                    b.IssuedQty,
                    gap,
                    picked.Count > 0 ? string.Join(", ", picked) : (gap <= 0m ? "Kitted" : "None available"),
                    shortage));
            }

            if (commitPool && allCovered)
            {
                foreach (var (lot, qty) in pendingDeductions)
                    lot.Available = Math.Max(0m, lot.Available - qty);
            }

            return (result, allCovered);
        }

        List<CrewCapacityRow> BuildCrewCapacities(int lineId, int workshopId, int productId, List<RoutingStepInfo> steps)
        {
            var lineEligibleAll = employees
                .Where(e => e.WorkshopId == workshopId && (e.LineId == lineId || e.LineId == null))
                .ToList();
            var dayEmps = lineEligibleAll.Where(e => e.ShiftCode == "DAY").ToList();
            var nightEmps = lineEligibleAll.Where(e => e.ShiftCode == "NIGHT").ToList();

            var rows = new List<CrewCapacityRow>();
            foreach (var st in steps)
            {
                var hasCap = capMap.TryGetValue((lineId, productId, st.ProcessId), out var cap);
                var hourlyCap = hasCap ? cap!.CapacityPerHour : FallbackHourlyCapacity;
                var stdCrew = hasCap ? cap!.StandardCrew : 1;

                // Skill rows check among the line's eligible crew
                var hasSkillRows = lineEligibleAll.Any(e => skillMap.ContainsKey((e.Id, st.ProcessId)));

                var dayCount = hasSkillRows
                    ? dayEmps.Count(e => skillMap.TryGetValue((e.Id, st.ProcessId), out var cert) && cert)
                    : dayEmps.Count;
                var nightCount = hasSkillRows
                    ? nightEmps.Count(e => skillMap.TryGetValue((e.Id, st.ProcessId), out var cert) && cert)
                    : nightEmps.Count;

                var dayFactor = dayCount == 0 ? 0.0 : Math.Clamp((double)dayCount / stdCrew, 0.2, 1.0);
                var nightFactor = nightCount == 0 ? 0.0 : Math.Clamp((double)nightCount / stdCrew, 0.2, 1.0);

                rows.Add(new CrewCapacityRow(
                    st.SeqNo,
                    st.ProcessId,
                    st.ProcessName,
                    hourlyCap,
                    !hasCap,
                    stdCrew,
                    dayCount,
                    dayFactor,
                    nightCount,
                    nightFactor));
            }
            return rows;
        }

        // Process each line
        var lanes = new List<LineLanePlan>();
        var byWo = new Dictionary<int, WorkOrderPlanResult>();
        int totalScheduled = 0, totalBlocked = 0, totalAtRisk = 0;
        double totalChangeover = 0.0;

        foreach (var lr in lineRows)
        {
            var lineId = lr.Int("line_id");
            var lineCode = lr.Str("line_code");
            var lineName = lr.Str("line_name");
            var workshopId = lr.Int("workshop_id");
            var workshopCode = lr.Str("workshop_code");
            var workshopName = lr.Str("workshop_name");

            var dayCrewCount = employees.Count(e => e.WorkshopId == workshopId && (e.LineId == lineId || e.LineId == null) && e.ShiftCode == "DAY");
            var nightCrewCount = employees.Count(e => e.WorkshopId == workshopId && (e.LineId == lineId || e.LineId == null) && e.ShiftCode == "NIGHT");

            var lineOrders = orders.Where(o => o.LineId == lineId).ToList();
            var startedOrders = lineOrders
                .Where(o => o.StatusCode == "STARTED")
                .OrderBy(o => o.PlannedEnd)
                .ThenBy(o => o.Id)
                .ToList();
            var pausedOrders = lineOrders
                .Where(o => o.StatusCode == "PAUSED")
                .OrderBy(o => o.PlannedEnd)
                .ThenBy(o => o.Id)
                .ToList();
            var releasedOrders = lineOrders
                .Where(o => o.StatusCode == "RELEASED")
                .OrderBy(o => o.Id)
                .ToList();

            var wipCards = new List<(WorkOrderSummaryItem, WorkOrderPlanResult)>();
            var placedCards = new List<(WorkOrderSummaryItem, WorkOrderPlanResult)>();
            var blockedCards = new List<(WorkOrderSummaryItem, WorkOrderPlanResult)>();

            var cursor = Math.Max(nowMin, 480.0); // shifts start at 08:00 (480m) or current time
            if (nowMin < 480.0) cursor = nowMin; // inside early-morning night shift if < 08:00
            int? lastProductId = null;
            double wipMinutes = 0.0;
            double placedBusyMinutes = 0.0;

            // Step 1: Lock STARTED work orders
            foreach (var wo in startedOrders)
            {
                routingMap.TryGetValue(wo.SnapshotRoutingId, out var steps);
                steps ??= new List<RoutingStepInfo>();
                var crewCaps = BuildCrewCapacities(lineId, workshopId, wo.ProductId, steps);
                var (matCov, _) = EvaluateKitting(wo, commitPool: true);

                var durMin = ComputeWipDurationMinutes(wo, crewCaps, unfinishedOpsByWo.GetValueOrDefault(wo.Id), currentShift.Code);
                var startMin = cursor;
                var endMin = Math.Min(HorizonMinutes, cursor + durMin);
                cursor = endMin;
                wipMinutes += durMin;
                lastProductId = wo.ProductId;

                var plan = new WorkOrderPlanResult(
                    wo.Id, PlanCardKind.Wip, 0, lineId, lineCode,
                    bizDate.AddMinutes(startMin), bizDate.AddMinutes(endMin),
                    durMin, 0, false, durMin, 0, false, 0, null,
                    new List<ProcessWindowPlan>(), crewCaps, matCov);
                wipCards.Add((wo, plan));
                byWo[wo.Id] = plan;
            }

            // Step 2: Check PAUSED work orders (freezes entire line)
            var isFrozen = pausedOrders.Count > 0;
            foreach (var wo in pausedOrders)
            {
                routingMap.TryGetValue(wo.SnapshotRoutingId, out var steps);
                steps ??= new List<RoutingStepInfo>();
                var crewCaps = BuildCrewCapacities(lineId, workshopId, wo.ProductId, steps);
                var (matCov, _) = EvaluateKitting(wo, commitPool: false);
                var durMin = ComputeWipDurationMinutes(wo, crewCaps, unfinishedOpsByWo.GetValueOrDefault(wo.Id), currentShift.Code);

                var plan = new WorkOrderPlanResult(
                    wo.Id, PlanCardKind.Wip, 0, lineId, lineCode,
                    bizDate.AddMinutes(cursor), bizDate.AddMinutes(Math.Min(HorizonMinutes, cursor + durMin)),
                    durMin, 0, false, 0, 0, false, 0, "WIP paused (line frozen)",
                    new List<ProcessWindowPlan>(), crewCaps, matCov);
                wipCards.Add((wo, plan));
                byWo[wo.Id] = plan;
            }

            if (isFrozen)
            {
                foreach (var wo in releasedOrders)
                {
                    routingMap.TryGetValue(wo.SnapshotRoutingId, out var steps);
                    steps ??= new List<RoutingStepInfo>();
                    var crewCaps = BuildCrewCapacities(lineId, workshopId, wo.ProductId, steps);
                    var (matCov, _) = EvaluateKitting(wo, commitPool: false);
                    var plan = new WorkOrderPlanResult(
                        wo.Id, PlanCardKind.Blocked, 0, lineId, lineCode,
                        null, null, 0, 0, false, 0, 0, false, 0,
                        "Line frozen by paused work order",
                        new List<ProcessWindowPlan>(), crewCaps, matCov);
                    blockedCards.Add((wo, plan));
                    byWo[wo.Id] = plan;
                    totalBlocked++;
                }
            }
            else
            {
                // Step 3: Iteratively score and place RELEASED orders
                var remainingCandidates = new List<WorkOrderSummaryItem>();
                foreach (var wo in releasedOrders)
                {
                    if (!routingMap.TryGetValue(wo.SnapshotRoutingId, out var steps) || steps.Count == 0)
                    {
                        var (matCov, _) = EvaluateKitting(wo, commitPool: false);
                        var plan = new WorkOrderPlanResult(
                            wo.Id, PlanCardKind.Blocked, 0, lineId, lineCode,
                            null, null, 0, 0, false, 0, 0, false, 0,
                            "No product routing defined",
                            new List<ProcessWindowPlan>(), new List<CrewCapacityRow>(), matCov);
                        blockedCards.Add((wo, plan));
                        byWo[wo.Id] = plan;
                        totalBlocked++;
                        continue;
                    }
                    remainingCandidates.Add(wo);
                }

                var rank = 1;
                while (remainingCandidates.Count > 0)
                {
                    WorkOrderSummaryItem? bestOrder = null;
                    WorkOrderPlanResult? bestPlan = null;
                    var newlyBlocked = new List<(WorkOrderSummaryItem Order, WorkOrderPlanResult Plan)>();

                    foreach (var cand in remainingCandidates)
                    {
                        var steps = routingMap[cand.SnapshotRoutingId];
                        var crewCaps = BuildCrewCapacities(lineId, workshopId, cand.ProductId, steps);
                        var (matCov, allCovered) = EvaluateKitting(cand, commitPool: false);

                        if (!allCovered)
                        {
                            newlyBlocked.Add((cand, new WorkOrderPlanResult(
                                cand.Id, PlanCardKind.Blocked, 0, lineId, lineCode,
                                null, null, 0, 0, false, 0, 0, false, 0,
                                "Material shortage (FEFO)",
                                new List<ProcessWindowPlan>(), crewCaps, matCov)));
                            continue;
                        }

                        // Setup / changeover
                        double setupMin = 0.0;
                        bool setupEstimated = false;
                        if (lastProductId.HasValue && lastProductId.Value != cand.ProductId)
                        {
                            if (coMap.TryGetValue((lineId, lastProductId.Value, cand.ProductId), out var cm))
                                setupMin = cm;
                            else
                            {
                                setupMin = FallbackChangeoverMinutes;
                                setupEstimated = true;
                            }
                        }

                        // Simulate placement across routing processes inside available shifts
                        var sim = SimulatePlacement(bizDate, cursor, setupMin, cand.RemainingQty, crewCaps, slots);
                        if (!sim.Fits)
                        {
                            newlyBlocked.Add((cand, new WorkOrderPlanResult(
                                cand.Id, PlanCardKind.Blocked, 0, lineId, lineCode,
                                null, null, 0, setupMin, setupEstimated, 0, 0, false, 0,
                                sim.FailReason ?? "Exceeds 4,080 min scheduling horizon",
                                sim.Windows, crewCaps, matCov)));
                            continue;
                        }

                        // Dynamic Score (0-100) per TestProject_S3.pdf P13
                        var dueMin = (cand.PlannedEnd - bizDate).TotalMinutes;
                        var slackHours = (dueMin - cursor) / 60.0;
                        var urgency = Math.Clamp(1.0 - slackHours / 12.0, 0.0, 1.0);
                        var customer = cand.CustomerLevelWeight / 3.0;
                        var priority = cand.PriorityWeight / 3.0;
                        var capacityFit = Math.Clamp((dueMin - cursor) / Math.Max(sim.BusyMinutes, 1.0), 0.0, 1.0);
                        var changeover = setupMin == 0.0
                            ? 1.0
                            : setupEstimated
                                ? 0.7
                                : Math.Clamp(1.0 - setupMin / 120.0, 0.4, 1.0);

                        var score = Math.Round(
                            100.0 * (0.35 * urgency + 0.20 * customer + 0.15 * priority + 0.15 * capacityFit + 0.15 * changeover),
                            1,
                            MidpointRounding.AwayFromZero);

                        var isLate = sim.EndMin > dueMin;
                        var lateHrs = isLate ? Math.Round((sim.EndMin - dueMin) / 60.0, 1) : 0.0;

                        var candidatePlan = new WorkOrderPlanResult(
                            cand.Id, PlanCardKind.Placed, rank, lineId, lineCode,
                            bizDate.AddMinutes(sim.StartMin), bizDate.AddMinutes(sim.EndMin),
                            sim.BusyMinutes, setupMin, setupEstimated, sim.BusyMinutes,
                            score, isLate, lateHrs, null,
                            sim.Windows, crewCaps, matCov);

                        if (bestPlan == null
                            || candidatePlan.Score > bestPlan.Score
                            || (Math.Abs(candidatePlan.Score - bestPlan.Score) < 0.0001
                                && (cand.PlannedEnd < bestOrder!.PlannedEnd
                                    || (cand.PlannedEnd == bestOrder.PlannedEnd && cand.Id < bestOrder.Id))))
                        {
                            bestOrder = cand;
                            bestPlan = candidatePlan;
                        }
                    }

                    // Move infeasible candidates to blocked
                    foreach (var nb in newlyBlocked)
                    {
                        remainingCandidates.Remove(nb.Order);
                        blockedCards.Add(nb);
                        byWo[nb.Order.Id] = nb.Plan;
                        totalBlocked++;
                    }

                    if (bestOrder == null || bestPlan == null)
                        break;

                    // Commit winner & its FEFO stock deduction
                    EvaluateKitting(bestOrder, commitPool: true);
                    remainingCandidates.Remove(bestOrder);
                    placedCards.Add((bestOrder, bestPlan));
                    byWo[bestOrder.Id] = bestPlan;

                    cursor = (bestPlan.EndTime!.Value - bizDate).TotalMinutes;
                    lastProductId = bestOrder.ProductId;
                    placedBusyMinutes += bestPlan.BusyMinutes;
                    totalChangeover += bestPlan.SetupMinutes;
                    totalScheduled++;
                    if (bestPlan.IsAtRisk) totalAtRisk++;
                    rank++;
                }
            }

            // Sort blocked cards by work order id ascending per spec
            blockedCards = blockedCards.OrderBy(x => x.Item1.Id).ToList();

            var state = isFrozen
                ? "WIP locked"
                : (wipCards.Count > 0 || placedCards.Count > 0) ? "Running" : "Idle";
            var utilPct = Math.Round((wipMinutes + placedBusyMinutes) / UtilizationBaseMinutes * 100.0, 1);

            lanes.Add(new LineLanePlan(
                lineId, lineCode, lineName,
                workshopId, workshopCode, workshopName,
                dayCrewCount, nightCrewCount,
                state, wipMinutes, placedBusyMinutes, utilPct,
                wipCards, placedCards, blockedCards));
        }

        var avgUtil = lanes.Count > 0 ? Math.Round(lanes.Average(l => l.UtilizationPct), 1) : 0.0;

        return new SchedulePlan(
            now, bizDate,
            totalScheduled, totalBlocked, totalAtRisk,
            Math.Round(totalChangeover, 0),
            avgUtil,
            lanes,
            byWo);
    }

    private static double ComputeWipDurationMinutes(
        WorkOrderSummaryItem wo,
        List<CrewCapacityRow> crewCaps,
        HashSet<int>? unfinishedProcessIds,
        string currentShiftCode)
    {
        if (wo.RemainingQty <= 0m) return 20.0;

        var relevant = crewCaps;
        if (unfinishedProcessIds != null && unfinishedProcessIds.Count > 0)
        {
            var filtered = crewCaps.Where(c => unfinishedProcessIds.Contains(c.ProcessId)).ToList();
            if (filtered.Count > 0) relevant = filtered;
        }

        if (relevant.Count == 0)
        {
            var est = (double)wo.RemainingQty / (double)FallbackHourlyCapacity * 60.0;
            return Math.Clamp(Math.Ceiling(est), 20.0, UtilizationBaseMinutes);
        }

        // Spec P12: Hourly capacity is minimum capacity of routing processes on the line (or 800 if none)
        var nonEstCaps = crewCaps.Where(c => !c.IsEstimated).Select(c => c.HourlyCapacity).ToList();
        var minLineCap = nonEstCaps.Count > 0 ? nonEstCaps.Min() : FallbackHourlyCapacity;

        double maxMin = 0.0;
        foreach (var c in relevant)
        {
            var effCap = c.IsEstimated ? minLineCap : c.HourlyCapacity;
            var factor = currentShiftCode == "DAY" ? c.DayCrewFactor : c.NightCrewFactor;
            if (factor <= 0) factor = Math.Max(c.DayCrewFactor, c.NightCrewFactor);
            if (factor <= 0) factor = 0.2;

            var mins = (double)wo.RemainingQty / ((double)effCap * factor) * 60.0;
            if (mins > maxMin) maxMin = mins;
        }

        return Math.Clamp(Math.Ceiling(maxMin), 20.0, UtilizationBaseMinutes);
    }

    private static List<ShiftSlot> BuildShiftSlots() => new()
    {
        new(0, 480, "NIGHT"),
        new(480, 1200, "DAY"),
        new(1200, 1920, "NIGHT"),
        new(1920, 2640, "DAY"),
        new(2640, 3360, "NIGHT"),
        new(3360, 4080, "DAY")
    };

    private sealed record SimResult(
        bool Fits,
        double StartMin,
        double EndMin,
        double BusyMinutes,
        List<ProcessWindowPlan> Windows,
        string? FailReason);

    private static SimResult SimulatePlacement(
        DateTime bizDate,
        double cursor,
        double setupMinutes,
        decimal remainingQty,
        List<CrewCapacityRow> crewCaps,
        List<ShiftSlot> slots)
    {
        var windows = new List<ProcessWindowPlan>();
        if (cursor >= HorizonMinutes)
            return new SimResult(false, cursor, cursor, 0, windows, "Exceeds 4,080 min scheduling horizon");

        double cur = cursor;
        double busy = 0.0;
        double orderStart = cur;

        // Setup time inside available shifts
        if (setupMinutes > 0)
        {
            var remSetup = setupMinutes;
            foreach (var s in slots)
            {
                if (remSetup <= 0.0001) break;
                if (s.EndMin <= cur) continue;
                var segStart = Math.Max(cur, s.StartMin);
                var avail = s.EndMin - segStart;
                var take = Math.Min(remSetup, avail);
                cur = segStart + take;
                busy += take;
                remSetup -= take;
            }
            if (remSetup > 0.0001 || cur > HorizonMinutes)
                return new SimResult(false, orderStart, cur, busy, windows, "Setup exceeds scheduling horizon");
        }

        // Each routing process in sequence
        var qtyToRun = Math.Max(0m, remainingQty);
        foreach (var proc in crewCaps)
        {
            if (proc.DayCrewFactor <= 0 && proc.NightCrewFactor <= 0)
                return new SimResult(false, orderStart, cur, busy, windows, $"No eligible crew for {proc.ProcessName}");

            var remUnits = (double)qtyToRun;
            double? procStart = null;
            double procBusy = 0.0;
            var usedShifts = new List<string>();

            if (remUnits <= 0.0001)
            {
                procStart = cur;
            }
            else
            {
                foreach (var s in slots)
                {
                    if (remUnits <= 0.0001) break;
                    if (s.EndMin <= cur) continue;

                    var factor = s.ShiftCode == "DAY" ? proc.DayCrewFactor : proc.NightCrewFactor;
                    if (factor <= 0) continue;

                    var segStart = Math.Max(cur, s.StartMin);
                    var availMin = s.EndMin - segStart;
                    if (availMin <= 0) continue;

                    var ratePerMin = (double)proc.HourlyCapacity * factor / 60.0;
                    var maxUnitsInSlot = ratePerMin * availMin;

                    procStart ??= segStart;
                    var tag = $"{s.ShiftCode} ({factor:0.00})";
                    if (!usedShifts.Contains(tag)) usedShifts.Add(tag);

                    if (maxUnitsInSlot >= remUnits - 0.0001)
                    {
                        var needMin = remUnits / ratePerMin;
                        cur = segStart + needMin;
                        procBusy += needMin;
                        busy += needMin;
                        remUnits = 0;
                        break;
                    }
                    else
                    {
                        cur = s.EndMin;
                        procBusy += availMin;
                        busy += availMin;
                        remUnits -= maxUnitsInSlot;
                    }
                }
            }

            if (remUnits > 0.01 || cur > HorizonMinutes + 0.0001)
                return new SimResult(false, orderStart, cur, busy, windows, $"Cannot finish {proc.ProcessName} by 4,080 min");

            var pStart = procStart ?? cur;
            windows.Add(new ProcessWindowPlan(
                proc.SeqNo,
                proc.ProcessId,
                proc.ProcessName,
                bizDate.AddMinutes(pStart),
                bizDate.AddMinutes(cur),
                Math.Round(procBusy / 60.0, 2),
                usedShifts.Count > 0 ? string.Join(" / ", usedShifts) : "—",
                proc.IsEstimated));
        }

        return new SimResult(true, orderStart, cur, Math.Round(busy, 1), windows, null);
    }
}
