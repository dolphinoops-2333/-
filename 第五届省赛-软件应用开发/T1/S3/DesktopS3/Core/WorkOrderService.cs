using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace DesktopS3.Core;

public sealed record WorkOrderBatchItem(
    int Id,
    string BatchNo,
    string StatusCode,
    string StatusName,
    decimal PlannedQty,
    decimal GoodQty,
    decimal ReworkQty,
    decimal ScrapQty,
    DateTime? ProducedAt,
    string EffectiveReleaseStatus,
    int? EffectiveReleaseSeq,
    string? EffectiveReleaseReason,
    bool LatestFinalFqcPass,
    int? LatestFinalFqcId,
    bool HasActiveHold,
    bool CanRelease,
    string? ReleaseBlockReason,
    bool CanFreeze);

public sealed record WorkOrderOperationItem(
    int Id,
    int SeqNo,
    string ProcessName,
    decimal PlannedQty,
    decimal GoodQty,
    decimal ReworkQty,
    decimal ScrapQty,
    string StatusCode,
    string StatusName);

public sealed record WorkOrderMaterialIssueItem(
    string MaterialCode,
    string MaterialName,
    decimal RequiredQty,
    decimal IssuedQty,
    string UnitCode)
{
    public decimal ShortQty => Math.Max(0m, RequiredQty - IssuedQty);
    public string KittingStatus => ShortQty <= 0m ? "Kitted" : $"Short {Theme.FormatQty(ShortQty)} {UnitCode}";
}

public sealed record WorkOrderHistoryItem(
    int SeqNo,
    string ActionCode,
    string FromStatus,
    string ToStatus,
    string OperatorName,
    DateTime ActionTime);

public sealed record WorkOrderDetailModel(
    WorkOrderSummaryItem Order,
    string? ProductImageUrl,
    WorkOrderPlanResult? PlanPosition,
    bool CanStart,
    bool CanPause,
    bool CanResume,
    bool CanClose,
    List<string> CloseBlockingBatches,
    List<WorkOrderBatchItem> Batches,
    List<WorkOrderOperationItem> Operations,
    List<WorkOrderMaterialIssueItem> MaterialIssues,
    List<WorkOrderHistoryItem> StatusHistory);

/// <summary>
/// 1.7 Work Order Detail loader, state-transition transactions, and Batch Release/Freeze transactions.
/// </summary>
public static class WorkOrderService
{
    public static WorkOrderDetailModel LoadDetail(CurrentUser user, int workOrderId)
    {
        var allScope = SchedulingEngine.LoadWorkOrdersInScope(user);
        var wo = allScope.FirstOrDefault(o => o.Id == workOrderId)
            ?? throw new BusinessException("Work order not found or outside your data scope.");

        var imgUrl = Db.Value("SELECT image_url FROM md_product WHERE id = @1", wo.ProductId)?.ToString();

        // Compute scheduling position using current user's scope
        WorkOrderPlanResult? planPos = null;
        if (wo.StatusCode is "RELEASED" or "STARTED" or "PAUSED")
        {
            var plan = SchedulingEngine.Generate(user, allScope, DateTime.Now);
            plan.ByWorkOrderId.TryGetValue(wo.Id, out planPos);
        }

        // Batches with latest release seq, latest final FQC, and active hold
        var batchRows = Db.Query(@"
SELECT b.id, b.batch_no, b.planned_qty, b.good_qty, b.rework_qty, b.scrap_qty, b.produced_at,
       bs.code AS status_code, bs.name AS status_name,
       rel.release_status_code, rel.release_status_name, rel.seq_no AS release_seq, rel.reason AS release_reason,
       fqc.id AS fqc_id, fqc.result_code AS fqc_result,
       CASE WHEN EXISTS (
           SELECT 1 FROM qc_hold qh JOIN dim_hold_status hs ON hs.id = qh.hold_status_id
           WHERE qh.batch_id = b.id AND hs.code = 'ACTIVE'
       ) THEN 1 ELSE 0 END AS has_active_hold
FROM wo_work_order_batch b
JOIN dim_batch_status bs ON bs.id = b.status_id
OUTER APPLY (
    SELECT TOP 1 rs.code AS release_status_code, rs.name AS release_status_name, r.seq_no, r.reason
    FROM qc_batch_release r
    JOIN dim_release_status rs ON rs.id = r.release_status_id
    WHERE r.batch_id = b.id
    ORDER BY r.seq_no DESC, r.id DESC
) rel
OUTER APPLY (
    SELECT TOP 1 qi.id, qr.code AS result_code
    FROM qc_inspection qi
    JOIN dim_inspection_type it ON it.id = qi.inspection_type_id
    JOIN dim_qc_result qr ON qr.id = qi.result_id
    WHERE qi.batch_id = b.id AND it.code = 'FQC' AND qi.is_final = 1
    ORDER BY qi.version_no DESC, qi.id DESC
) fqc
WHERE b.work_order_id = @1 AND b.is_deleted = 0
ORDER BY b.id ASC", wo.Id);

        var canBatchAction = user.CanReleaseOrFreezeBatch(wo.WorkshopId, wo.LineId);
        var batches = new List<WorkOrderBatchItem>();
        foreach (var r in batchRows)
        {
            var stCode = r.Str("status_code");
            var fqcPass = r.Str("fqc_result") == "PASS";
            var hasHold = r.Bool("has_active_hold");
            var effRelName = r.StrOrNull("release_status_name") ?? "Not released";
            var effRelSeq = r.IntOrNull("release_seq");

            string? blockReason = null;
            if (!canBatchAction) blockReason = "Insufficient permission or out of scope";
            else if (stCode != "QC_PENDING") blockReason = "Batch status must be QC_PENDING";
            else if (!fqcPass) blockReason = "Latest final FQC must be PASS";
            else if (hasHold) blockReason = "Batch has an active QC hold";

            var canRel = blockReason == null;
            var canFrz = canBatchAction
                         && wo.StatusCode == "QC_PENDING"
                         && (stCode == "QC_PENDING" || stCode == "RELEASED");

            batches.Add(new WorkOrderBatchItem(
                r.Int("id"),
                r.Str("batch_no"),
                stCode,
                r.Str("status_name"),
                r.Dec("planned_qty"),
                r.Dec("good_qty"),
                r.Dec("rework_qty"),
                r.Dec("scrap_qty"),
                r.Date("produced_at"),
                effRelName,
                effRelSeq,
                r.StrOrNull("release_reason"),
                fqcPass,
                r.IntOrNull("fqc_id"),
                hasHold,
                canRel,
                blockReason,
                canFrz));
        }

        // Valid batches that block closing when order is COMPLETED
        var blockingBatches = batches
            .Where(b => b.StatusCode != "CANCELLED" && b.StatusCode != "RELEASED")
            .Select(b => b.BatchNo)
            .ToList();

        // Action permissions per 1.6 rules
        var canStart = wo.StatusCode == "RELEASED" && user.CanStartOrder(wo.WorkshopId, wo.LineId);
        var canPause = wo.StatusCode == "STARTED" && user.CanPauseOrResumeOrder(wo.WorkshopId);
        var canResume = wo.StatusCode == "PAUSED" && user.CanPauseOrResumeOrder(wo.WorkshopId);
        var canClose = wo.StatusCode == "COMPLETED" && user.CanCloseOrder(wo.WorkshopId, wo.LineId) && blockingBatches.Count == 0;

        // Operations ascending by seq_no
        var opRows = Db.Query(@"
SELECT op.id, op.seq_no, pr.name AS process_name,
       op.planned_qty, op.reported_good_qty, op.reported_rework_qty, op.reported_scrap_qty,
       os.code AS status_code, os.name AS status_name
FROM wo_work_order_operation op
JOIN md_process pr ON pr.id = op.process_id
JOIN dim_operation_status os ON os.id = op.status_id
WHERE op.work_order_id = @1
ORDER BY op.seq_no ASC, op.id ASC", wo.Id);

        var operations = opRows.Select(r => new WorkOrderOperationItem(
            r.Int("id"),
            r.Int("seq_no"),
            r.Str("process_name"),
            r.Dec("planned_qty"),
            r.Dec("reported_good_qty"),
            r.Dec("reported_rework_qty"),
            r.Dec("reported_scrap_qty"),
            r.Str("status_code"),
            r.Str("status_name"))).ToList();

        // Material issue list (snapshot BOM + wo_work_order_material)
        var baseQty = Convert.ToDecimal(Db.Value("SELECT base_qty FROM md_bom WHERE id = @1", wo.SnapshotBomId) ?? 1m);
        if (baseQty <= 0m) baseQty = 1m;
        var matRows = Db.Query(@"
SELECT COALESCE(wom.material_id, bl.component_material_id) AS mat_id,
       m.code AS material_code, m.name AS material_name,
       u.code AS unit_code,
       bl.qty_per_base,
       COALESCE(wom.snapshot_loss_rate, bl.loss_rate) AS loss_rate,
       wom.required_qty AS wom_req_qty,
       ISNULL(wom.issued_qty, 0) AS issued_qty
FROM md_bom_line bl
LEFT JOIN wo_work_order_material wom ON wom.work_order_id = @1 AND wom.bom_line_id = bl.id
JOIN md_material m ON m.id = COALESCE(wom.material_id, bl.component_material_id)
JOIN dim_unit u ON u.id = COALESCE(wom.unit_id, bl.unit_id)
WHERE bl.bom_id = @2
ORDER BY bl.seq_no ASC", wo.Id, wo.SnapshotBomId);

        var matIssues = matRows.Select(r =>
        {
            var req = r.Raw("wom_req_qty") != null
                ? r.Dec("wom_req_qty")
                : decimal.Round(wo.PlannedQty / baseQty * r.Dec("qty_per_base") * (1m + r.Dec("loss_rate")), 4, MidpointRounding.AwayFromZero);
            return new WorkOrderMaterialIssueItem(
                r.Str("material_code"),
                r.Str("material_name"),
                req,
                r.Dec("issued_qty"),
                r.Str("unit_code"));
        }).ToList();

        // Status history ascending by seq_no
        var histRows = Db.Query(@"
SELECT h.seq_no, h.action_code, h.action_time,
       fs.name AS from_status, ts.name AS to_status,
       e.name AS operator_name
FROM wo_work_order_status_history h
LEFT JOIN dim_work_order_status fs ON fs.id = h.from_status_id
JOIN dim_work_order_status ts ON ts.id = h.to_status_id
JOIN org_employee e ON e.id = h.operator_id
WHERE h.work_order_id = @1
ORDER BY h.seq_no ASC, h.id ASC", wo.Id);

        var history = histRows.Select(r => new WorkOrderHistoryItem(
            r.Int("seq_no"),
            r.Str("action_code"),
            r.StrOrNull("from_status") ?? "—",
            r.Str("to_status"),
            r.Str("operator_name"),
            r.Date("action_time") ?? DateTime.Now)).ToList();

        return new WorkOrderDetailModel(
            wo, imgUrl, planPos,
            canStart, canPause, canResume, canClose,
            blockingBatches,
            batches, operations, matIssues, history);
    }

    public static void StartWorkOrder(CurrentUser user, int workOrderId) =>
        TransitionWorkOrder(user, workOrderId, "START", "RELEASED", "STARTED",
            (wo) =>
            {
                if (!user.CanStartOrder(wo.Int("workshop_id"), wo.Int("line_id")))
                    throw new BusinessException("Only an OPERATOR on this line or an ADMIN can start this work order.");
            },
            setActualStart: true, setActualEnd: false, requireAllBatchesReleased: false);

    public static void PauseWorkOrder(CurrentUser user, int workOrderId) =>
        TransitionWorkOrder(user, workOrderId, "PAUSE", "STARTED", "PAUSED",
            (wo) =>
            {
                if (!user.CanPauseOrResumeOrder(wo.Int("workshop_id")))
                    throw new BusinessException("Only a SUPERVISOR of the same workshop or an ADMIN can pause this work order.");
            },
            setActualStart: false, setActualEnd: false, requireAllBatchesReleased: false);

    public static void ResumeWorkOrder(CurrentUser user, int workOrderId) =>
        TransitionWorkOrder(user, workOrderId, "RESUME", "PAUSED", "STARTED",
            (wo) =>
            {
                if (!user.CanPauseOrResumeOrder(wo.Int("workshop_id")))
                    throw new BusinessException("Only a SUPERVISOR of the same workshop or an ADMIN can resume this work order.");
            },
            setActualStart: false, setActualEnd: false, requireAllBatchesReleased: false);

    public static void CloseWorkOrder(CurrentUser user, int workOrderId) =>
        TransitionWorkOrder(user, workOrderId, "CLOSE", "COMPLETED", "CLOSED",
            (wo) =>
            {
                if (!user.CanCloseOrder(wo.Int("workshop_id"), wo.Int("line_id")))
                    throw new BusinessException("Only a SUPERVISOR or ADMIN in scope can close this work order.");
            },
            setActualStart: false, setActualEnd: true, requireAllBatchesReleased: true);

    private static void TransitionWorkOrder(
        CurrentUser user,
        int workOrderId,
        string actionCode,
        string expectedFromStatus,
        string targetStatus,
        Action<Row> checkRole,
        bool setActualStart,
        bool setActualEnd,
        bool requireAllBatchesReleased)
    {
        Db.Transaction((conn, tx) =>
        {
            var wo = Db.First(conn, tx, @"
SELECT wo.id, wo.workshop_id, wo.line_id, wo.status_id, st.code AS status_code
FROM wo_work_order wo WITH (UPDLOCK, HOLDLOCK)
JOIN dim_work_order_status st ON st.id = wo.status_id
WHERE wo.id = @1 AND wo.is_deleted = 0", workOrderId)
                ?? throw new BusinessException("Work order not found.");

            if (!user.CanAccessWorkOrder(wo.Int("workshop_id"), wo.Int("line_id")))
                throw new BusinessException("Work order is outside your data scope.");

            checkRole(wo);

            var currentStatus = wo.Str("status_code");
            if (currentStatus is "CLOSED" or "CANCELLED")
                throw new BusinessException($"Work order is in terminal status ({currentStatus}) and cannot be changed.");
            if (currentStatus != expectedFromStatus)
                throw new BusinessException($"Cannot perform {actionCode}: work order status is {currentStatus}, expected {expectedFromStatus}.");

            if (requireAllBatchesReleased)
            {
                var unReleased = Db.Rows(conn, tx, @"
SELECT b.batch_no
FROM wo_work_order_batch b WITH (UPDLOCK, HOLDLOCK)
JOIN dim_batch_status bs ON bs.id = b.status_id
WHERE b.work_order_id = @1 AND b.is_deleted = 0
  AND bs.code <> 'CANCELLED' AND bs.code <> 'RELEASED'
ORDER BY b.id ASC", workOrderId);
                if (unReleased.Count > 0)
                {
                    var list = string.Join(", ", unReleased.Select(r => r.Str("batch_no")));
                    throw new BusinessException($"Cannot close work order. Blocking batch(es) not released: {list}");
                }
            }

            // Note: DO NOT filter dim_work_order_status by is_active=1 (PAUSED has is_active=0!)
            var toStatusId = Convert.ToInt32(Db.Scalar(conn, tx,
                "SELECT id FROM dim_work_order_status WHERE code = @1", targetStatus)
                ?? throw new BusinessException($"Status {targetStatus} not found."));

            var now = DateTime.Now;
            var updateSql = "UPDATE wo_work_order SET status_id = @1";
            if (setActualStart) updateSql += ", actual_start = COALESCE(actual_start, @2)";
            if (setActualEnd) updateSql += ", actual_end = COALESCE(actual_end, @2)";
            updateSql += " WHERE id = @3";
            Db.NonQuery(conn, tx, updateSql, toStatusId, now, workOrderId);

            // S3 wo_work_order_status_history has NO reason column!
            var maxSeq = Convert.ToInt32(Db.Scalar(conn, tx,
                "SELECT ISNULL(MAX(seq_no), 0) FROM wo_work_order_status_history WITH (UPDLOCK, HOLDLOCK) WHERE work_order_id = @1",
                workOrderId) ?? 0);

            Db.NonQuery(conn, tx, @"
INSERT INTO wo_work_order_status_history (work_order_id, from_status_id, to_status_id, action_code, operator_id, action_time, seq_no)
VALUES (@1, @2, @3, @4, @5, @6, @7)",
                workOrderId, wo.Int("status_id"), toStatusId, actionCode, user.EmployeeId, now, maxSeq + 1);

            Db.NonQuery(conn, tx, @"
INSERT INTO sys_audit_log (entity_type, entity_id, action_code, old_value, new_value, operator_id, operated_at)
VALUES ('WO_WORK_ORDER', @1, @2, @3, @4, @5, @6)",
                workOrderId,
                actionCode,
                JsonSerializer.Serialize(new { status = currentStatus }),
                JsonSerializer.Serialize(new { status = targetStatus }),
                user.EmployeeId,
                now);
        });
    }

    public static bool ReleaseBatch(CurrentUser user, int batchId, string reason)
    {
        var trimmed = (reason ?? "").Trim();
        if (trimmed.Length < 2 || trimmed.Length > 100)
            throw new BusinessException("Release reason must be between 2 and 100 characters.");

        return Db.Transaction((conn, tx) =>
        {
            var b = Db.First(conn, tx, @"
SELECT b.id, b.work_order_id, b.batch_no, b.status_id, bs.code AS batch_status,
       wo.workshop_id, wo.line_id, wo.status_id AS wo_status_id, ws.code AS wo_status
FROM wo_work_order_batch b WITH (UPDLOCK, HOLDLOCK)
JOIN dim_batch_status bs ON bs.id = b.status_id
JOIN wo_work_order wo WITH (UPDLOCK, HOLDLOCK) ON wo.id = b.work_order_id
JOIN dim_work_order_status ws ON ws.id = wo.status_id
WHERE b.id = @1 AND b.is_deleted = 0 AND wo.is_deleted = 0", batchId)
                ?? throw new BusinessException("Batch not found.");

            if (!user.CanReleaseOrFreezeBatch(b.Int("workshop_id"), b.Int("line_id")))
                throw new BusinessException("Only a QC inspector, SUPERVISOR, or ADMIN in scope can release a batch.");

            if (b.Str("batch_status") != "QC_PENDING")
                throw new BusinessException($"Batch {b.Str("batch_no")} cannot be released because its status is {b.Str("batch_status")} (must be QC_PENDING).");

            // Latest final FQC record (highest version_no with is_final = 1)
            var fqc = Db.First(conn, tx, @"
SELECT TOP 1 qi.id, qr.code AS result_code
FROM qc_inspection qi
JOIN dim_inspection_type it ON it.id = qi.inspection_type_id
JOIN dim_qc_result qr ON qr.id = qi.result_id
WHERE qi.batch_id = @1 AND it.code = 'FQC' AND qi.is_final = 1
ORDER BY qi.version_no DESC, qi.id DESC", batchId);

            if (fqc == null || fqc.Str("result_code") != "PASS")
                throw new BusinessException($"Batch {b.Str("batch_no")} does not have a passing final FQC inspection.");

            var activeHolds = Convert.ToInt32(Db.Scalar(conn, tx, @"
SELECT COUNT(*) FROM qc_hold qh
JOIN dim_hold_status hs ON hs.id = qh.hold_status_id
WHERE qh.batch_id = @1 AND hs.code = 'ACTIVE'", batchId) ?? 0);

            if (activeHolds > 0)
                throw new BusinessException($"Batch {b.Str("batch_no")} has an active QC hold and cannot be released.");

            var relStatusId = Convert.ToInt32(Db.Scalar(conn, tx, "SELECT id FROM dim_release_status WHERE code = 'RELEASED'")!);
            var batchRelStatusId = Convert.ToInt32(Db.Scalar(conn, tx, "SELECT id FROM dim_batch_status WHERE code = 'RELEASED'")!);
            var maxRelSeq = Convert.ToInt32(Db.Scalar(conn, tx,
                "SELECT ISNULL(MAX(seq_no), 0) FROM qc_batch_release WITH (UPDLOCK, HOLDLOCK) WHERE batch_id = @1", batchId) ?? 0);

            var now = DateTime.Now;
            Db.NonQuery(conn, tx, @"
INSERT INTO qc_batch_release (batch_id, release_status_id, inspection_id, released_by, released_at, reason, seq_no)
VALUES (@1, @2, @3, @4, @5, @6, @7)",
                batchId, relStatusId, fqc.Int("id"), user.EmployeeId, now, trimmed, maxRelSeq + 1);

            Db.NonQuery(conn, tx, @"
UPDATE wo_work_order_batch SET status_id = @1, released_at = @2, released_by = @3 WHERE id = @4",
                batchRelStatusId, now, user.EmployeeId, batchId);

            var autoCompleted = false;
            var woId = b.Int("work_order_id");
            if (b.Str("wo_status") == "QC_PENDING")
            {
                var remainingNotReleased = Convert.ToInt32(Db.Scalar(conn, tx, @"
SELECT COUNT(*)
FROM wo_work_order_batch ob
JOIN dim_batch_status obs ON obs.id = ob.status_id
WHERE ob.work_order_id = @1 AND ob.is_deleted = 0
  AND obs.code <> 'CANCELLED' AND obs.code <> 'RELEASED'", woId) ?? 0);

                if (remainingNotReleased == 0)
                {
                    var completedStatusId = Convert.ToInt32(Db.Scalar(conn, tx,
                        "SELECT id FROM dim_work_order_status WHERE code = 'COMPLETED'")!);
                    Db.NonQuery(conn, tx,
                        "UPDATE wo_work_order SET status_id = @1, actual_end = COALESCE(actual_end, @2) WHERE id = @3",
                        completedStatusId, now, woId);

                    var maxWoSeq = Convert.ToInt32(Db.Scalar(conn, tx,
                        "SELECT ISNULL(MAX(seq_no), 0) FROM wo_work_order_status_history WITH (UPDLOCK, HOLDLOCK) WHERE work_order_id = @1",
                        woId) ?? 0);

                    Db.NonQuery(conn, tx, @"
INSERT INTO wo_work_order_status_history (work_order_id, from_status_id, to_status_id, action_code, operator_id, action_time, seq_no)
VALUES (@1, @2, @3, 'QC_PASS', @4, @5, @6)",
                        woId, b.Int("wo_status_id"), completedStatusId, user.EmployeeId, now, maxWoSeq + 1);

                    autoCompleted = true;
                }
            }

            return autoCompleted;
        });
    }

    public static void FreezeBatch(CurrentUser user, int batchId, string reason)
    {
        var trimmed = (reason ?? "").Trim();
        if (trimmed.Length < 2 || trimmed.Length > 100)
            throw new BusinessException("Freeze reason must be between 2 and 100 characters.");

        Db.Transaction((conn, tx) =>
        {
            var b = Db.First(conn, tx, @"
SELECT b.id, b.work_order_id, b.batch_no, bs.code AS batch_status,
       wo.workshop_id, wo.line_id, ws.code AS wo_status
FROM wo_work_order_batch b WITH (UPDLOCK, HOLDLOCK)
JOIN dim_batch_status bs ON bs.id = b.status_id
JOIN wo_work_order wo WITH (UPDLOCK, HOLDLOCK) ON wo.id = b.work_order_id
JOIN dim_work_order_status ws ON ws.id = wo.status_id
WHERE b.id = @1 AND b.is_deleted = 0 AND wo.is_deleted = 0", batchId)
                ?? throw new BusinessException("Batch not found.");

            if (!user.CanReleaseOrFreezeBatch(b.Int("workshop_id"), b.Int("line_id")))
                throw new BusinessException("Only a QC inspector, SUPERVISOR, or ADMIN in scope can freeze a batch.");

            if (b.Str("wo_status") != "QC_PENDING")
                throw new BusinessException("Freeze applies only while the work order is still in QC_PENDING status.");

            var bst = b.Str("batch_status");
            if (bst != "QC_PENDING" && bst != "RELEASED")
                throw new BusinessException($"Batch {b.Str("batch_no")} cannot be frozen from status {bst}.");

            var latestInspId = Db.Scalar(conn, tx, @"
SELECT TOP 1 id FROM qc_inspection WHERE batch_id = @1 ORDER BY version_no DESC, id DESC", batchId);

            var frozenRelStatusId = Convert.ToInt32(Db.Scalar(conn, tx, "SELECT id FROM dim_release_status WHERE code = 'FROZEN'")!);
            var batchFrozenStatusId = Convert.ToInt32(Db.Scalar(conn, tx, "SELECT id FROM dim_batch_status WHERE code = 'FROZEN'")!);
            var maxRelSeq = Convert.ToInt32(Db.Scalar(conn, tx,
                "SELECT ISNULL(MAX(seq_no), 0) FROM qc_batch_release WITH (UPDLOCK, HOLDLOCK) WHERE batch_id = @1", batchId) ?? 0);

            var now = DateTime.Now;
            Db.NonQuery(conn, tx, @"
INSERT INTO qc_batch_release (batch_id, release_status_id, inspection_id, released_by, released_at, reason, seq_no)
VALUES (@1, @2, @3, @4, @5, @6, @7)",
                batchId, frozenRelStatusId, latestInspId, user.EmployeeId, now, trimmed, maxRelSeq + 1);

            Db.NonQuery(conn, tx,
                "UPDATE wo_work_order_batch SET status_id = @1 WHERE id = @2",
                batchFrozenStatusId, batchId);
        });
    }
}
