using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace ServerS1.Controllers;

[ApiController]
public sealed class QcController : ApiControllerBase
{
    /// <summary>1.8.1 Query quality check templates: GET /api/v1/qc-templates</summary>
    [HttpGet("api/v1/qc-templates")]
    public IActionResult Templates([FromQuery] string? productCode, [FromQuery] string? typeCode)
    {
        if (string.IsNullOrWhiteSpace(productCode))
            return Error(400, "productCode is required.");

        using var conn = new SqlConnection(Db.ConnectionString);
        conn.Open();

        var prod = Db.First(conn, null,
            "SELECT id, product_code FROM md_product_main WHERE LOWER(product_code) = LOWER(@1)",
            productCode.Trim());
        if (prod == null)
            return Error(404, $"Product '{productCode}' does not exist.");

        var sql = @"
SELECT t.id, t.template_code, t.template_name, ty.code AS type_code
FROM qc_template_main t
JOIN dim_type_detail ty ON ty.id = t.qc_type_detail_id
WHERE t.product_id = @1 AND t.is_active = 1";

        var args = new List<object?> { prod.Int("id") };
        if (!string.IsNullOrWhiteSpace(typeCode))
        {
            args.Add(typeCode.Trim());
            sql += " AND LOWER(ty.code) = LOWER(@2)";
        }
        sql += " ORDER BY t.id ASC";

        var tplRows = Db.Rows(conn, null, sql, args.ToArray());
        if (tplRows.Count == 0)
            return Error(404, $"No active QC template found for product '{productCode}'.");

        var actualProdCode = prod.Str("product_code");
        var templates = new List<object>();

        foreach (var t in tplRows)
        {
            var items = Db.Rows(conn, null, @"
SELECT i.item_code, i.item_name, i.standard_value, i.min_value, i.max_value,
       u.name AS unit_name, i.is_critical
FROM qc_template_item i
JOIN dim_unit_detail u ON u.id = i.unit_detail_id
WHERE i.template_id = @1
ORDER BY i.id ASC", t.Int("id"));

            templates.Add(new
            {
                templateCode = t.Str("template_code"),
                templateName = t.Str("template_name"),
                productCode = actualProdCode,
                typeCode = t.Str("type_code"),
                items = items.Select(it =>
                {
                    var rawStd = it.Str("standard_value");
                    decimal? stdNum = decimal.TryParse(rawStd, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed)
                        ? parsed
                        : null;

                    return new
                    {
                        itemCode = it.Str("item_code"),
                        itemName = it.Str("item_name"),
                        standardValue = stdNum,
                        minValue = it.Dec("min_value"),
                        maxValue = it.Dec("max_value"),
                        unit = it.Str("unit_name"),
                        critical = it.Bool("is_critical")
                    };
                }).ToList()
            });
        }

        return Ok(new { templates });
    }

    /// <summary>1.8.2 Submit a batch quality check: POST /api/v1/batches/{batchNo}/qc-checks</summary>
    [HttpPost("api/v1/batches/{batchNo}/qc-checks")]
    public async Task<IActionResult> SubmitCheck(string batchNo)
    {
        var idemKey = Idempotency.RequireKey(Request);
        var body = await Validate.ReadJsonObjectAsync(Request);

        // Role check BEFORE existence lookup
        if (!User.IsGlobalOrRole("QC_INSPECTOR"))
            return Error(403, "Only QC_INSPECTOR or global roles may submit a batch quality check.");

        var templateCode = Validate.GetRequiredString(body, "templateCode");

        if (!body.TryGetProperty("results", out var resultsEl) || resultsEl.ValueKind != JsonValueKind.Array)
            return Error(400, "results is required and must be an array.");

        var parsedResults = new List<(string ItemCode, decimal MeasuredValue, string? Note)>();
        foreach (var rEl in resultsEl.EnumerateArray())
        {
            if (rEl.ValueKind != JsonValueKind.Object)
                return Error(400, "Each result must be a JSON object.");

            var itemCode = Validate.GetRequiredString(rEl, "itemCode");
            if (!rEl.TryGetProperty("measuredValue", out var mvEl))
                return Error(400, $"measuredValue is required for item '{itemCode}'.");

            if (mvEl.ValueKind != JsonValueKind.Number || !mvEl.TryGetDecimal(out var mv))
                return Error(422, $"measuredValue for item '{itemCode}' must be numeric.");

            var note = Validate.GetOptionalString(rEl, "note");
            if (note != null && note.Length > 100)
                return Error(422, $"note for item '{itemCode}' must not exceed 100 characters.");

            parsedResults.Add((itemCode, mv, note?.Trim()));
        }

        var parsedDefects = new List<(string DefectCode, string DefectName, string SeverityCode, int Quantity)>();
        if (body.TryGetProperty("defects", out var defectsEl) && defectsEl.ValueKind != JsonValueKind.Null)
        {
            if (defectsEl.ValueKind != JsonValueKind.Array)
                return Error(400, "defects must be an array.");

            foreach (var dEl in defectsEl.EnumerateArray())
            {
                if (dEl.ValueKind != JsonValueKind.Object)
                    return Error(422, "Each defect must be a JSON object.");

                var dCode = Validate.GetOptionalString(dEl, "defectCode")?.Trim();
                var dName = Validate.GetOptionalString(dEl, "defectName")?.Trim();
                var sevCode = Validate.GetOptionalString(dEl, "severityCode")?.Trim();

                if (string.IsNullOrWhiteSpace(dCode) || string.IsNullOrWhiteSpace(dName) || string.IsNullOrWhiteSpace(sevCode))
                    return Error(422, "Defect defectCode, defectName and severityCode are required.");

                if (!dEl.TryGetProperty("quantity", out var qEl)
                    || qEl.ValueKind != JsonValueKind.Number
                    || !qEl.TryGetInt32(out var qty)
                    || qty <= 0)
                    return Error(422, $"Defect quantity for '{dCode}' must be a positive integer.");

                parsedDefects.Add((dCode, dName, sevCode, qty));
            }
        }

        var canonical = Idempotency.CanonicalizeJson(body);

        return Idempotency.Run($"qc-checks:create:{batchNo}", User.UserId, idemKey, canonical, 201, () =>
        {
            return Db.Transaction((conn, tx) =>
            {
                Db.AppLock(conn, tx, $"BATCH_QC:{batchNo.Trim().ToUpperInvariant()}");

                var batch = Db.First(conn, tx, @"
SELECT b.id, b.batch_no, b.product_id, b.store_id, s.store_code
FROM prd_bake_batch_main b WITH (UPDLOCK, HOLDLOCK)
JOIN org_store_main s ON s.id = b.store_id
WHERE LOWER(b.batch_no) = LOWER(@1) AND b.is_deleted = 0", batchNo.Trim());

                if (batch == null)
                    throw new ApiException(404, $"Batch '{batchNo}' does not exist.");

                var storeId = batch.Int("store_id");
                if (!User.CanAccessStore(storeId))
                    throw new ApiException(403, "Batch is outside your data scope.");

                var tpl = Db.First(conn, tx,
                    "SELECT id, product_id, qc_type_detail_id, is_active FROM qc_template_main WHERE LOWER(template_code) = LOWER(@1)",
                    templateCode);
                if (tpl == null)
                    throw new ApiException(404, $"QC template '{templateCode}' does not exist.");

                if (!tpl.Bool("is_active") || tpl.Int("product_id") != batch.Int("product_id"))
                    throw new ApiException(422, "QC template is inactive or does not match the batch product.");

                var tplItems = Db.Rows(conn, tx,
                    "SELECT id, item_code, min_value, max_value, is_critical FROM qc_template_item WHERE template_id = @1 ORDER BY id ASC",
                    tpl.Int("id"));

                var expectedByCode = tplItems.ToDictionary(r => r.Str("item_code"), r => r, StringComparer.OrdinalIgnoreCase);

                var seenItems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in parsedResults)
                {
                    if (!seenItems.Add(r.ItemCode))
                        throw new ApiException(422, $"Duplicate template item '{r.ItemCode}' in results.");
                    if (!expectedByCode.ContainsKey(r.ItemCode))
                        throw new ApiException(422, $"Unknown template item '{r.ItemCode}'.");
                }

                if (seenItems.Count != expectedByCode.Count)
                    throw new ApiException(422, "Every template item must be measured exactly once.");

                // Validate defect severities
                var resolvedDefects = new List<(string Code, string Name, int SevId, int Qty)>();
                foreach (var d in parsedDefects)
                {
                    var sev = Db.First(conn, tx, @"
SELECT sd.id
FROM dim_severity_detail sd
JOIN dim_severity_main sm ON sm.id = sd.main_id
WHERE sm.group_code = 'ISSUE_SEVERITY' AND LOWER(sd.code) = LOWER(@1) AND sd.is_active = 1", d.SeverityCode);
                    if (sev == null)
                        throw new ApiException(422, $"Invalid severityCode '{d.SeverityCode}'.");

                    resolvedDefects.Add((d.DefectCode, d.DefectName, sev.Int("id"), d.Quantity));
                }

                // Evaluate pass/fail & score
                var evaluated = new List<(int ItemId, decimal Measured, bool Pass, bool Critical, string? Note)>();
                var passedItems = 0;
                var anyFailed = false;
                var anyCriticalFailed = false;

                foreach (var r in parsedResults)
                {
                    var itemRow = expectedByCode[r.ItemCode];
                    var pass = r.MeasuredValue >= itemRow.Dec("min_value") && r.MeasuredValue <= itemRow.Dec("max_value");
                    var critical = itemRow.Bool("is_critical");
                    if (pass) passedItems++;
                    else
                    {
                        anyFailed = true;
                        if (critical) anyCriticalFailed = true;
                    }
                    evaluated.Add((itemRow.Int("id"), r.MeasuredValue, pass, critical, r.Note));
                }

                var totalItems = evaluated.Count;
                var failed = anyCriticalFailed || anyFailed;
                var conclusion = failed ? "Failed" : "Passed";
                var conclusionId = failed ? 32 : 31;
                var score = totalItems > 0
                    ? Validate.Round2HalfUp((decimal)passedItems / totalItems * 100m)
                    : 0m;

                var now = DateTime.Now;
                var businessDate = now.Date;
                var batchId = batch.Int("id");
                var actualBatchNo = batch.Str("batch_no");
                var storeCode = batch.Str("store_code");

                var checkNo = Db.NextDailyNo(conn, tx, "qc_check_main", "check_no", "QC", businessDate, 4, storeCode);

                var checkId = Convert.ToInt32(Db.Scalar(conn, tx, @"
INSERT INTO qc_check_main (check_no, store_id, batch_id, template_id, qc_type_detail_id, inspector_id, check_time, business_date, conclusion_detail_id, score, status_detail_id)
OUTPUT INSERTED.id
VALUES (@1, @2, @3, @4, @5, @6, @7, @8, @9, @10, 5)",
                    checkNo, storeId, batchId, tpl.Int("id"), tpl.Int("qc_type_detail_id"),
                    User.EmployeeId, now, businessDate, conclusionId, score));

                foreach (var ev in evaluated)
                {
                    Db.NonQuery(conn, tx, @"
INSERT INTO qc_check_result (check_id, item_id, measured_value, is_pass, defect_note)
VALUES (@1, @2, @3, @4, @5)",
                        checkId, ev.ItemId, ev.Measured, ev.Pass, ev.Note);
                }

                foreach (var def in resolvedDefects)
                {
                    Db.NonQuery(conn, tx, @"
INSERT INTO qc_defect (check_id, defect_code, defect_name, severity_detail_id, qty, description)
VALUES (@1, @2, @3, @4, @5, NULL)",
                        checkId, def.Code, def.Name, def.SevId, def.Qty);
                }

                Db.NonQuery(conn, tx,
                    "UPDATE prd_bake_batch_detail SET qc_result_detail_id = @1 WHERE batch_id = @2",
                    conclusionId, batchId);

                var activeHoldCount = Convert.ToInt32(Db.Scalar(conn, tx,
                    "SELECT COUNT(*) FROM qc_hold WITH (UPDLOCK, HOLDLOCK) WHERE batch_id = @1 AND is_active = 1",
                    batchId) ?? 0);

                var held = activeHoldCount > 0;
                if (failed && !held)
                {
                    // Auto-create active hold with reason "Quality issue" (RSN_QUALITY = 4)
                    Db.NonQuery(conn, tx, @"
INSERT INTO qc_hold (batch_id, hold_reason_detail_id, held_by, held_at, released_by, released_at, is_active)
VALUES (@1, 4, @2, @3, NULL, NULL, 1)",
                        batchId, User.EmployeeId, now);
                    held = true;
                }

                Db.WriteAudit(
                    conn, tx,
                    User.EmployeeId,
                    "QC_CHECK_SUBMIT",
                    "qc_check_main",
                    checkId,
                    null,
                    new { checkNo, batchNo = actualBatchNo, conclusion, score, held },
                    null,
                    now);

                return new
                {
                    checkNo,
                    batchNo = actualBatchNo,
                    conclusion,
                    score,
                    passedItems,
                    totalItems,
                    held,
                    checkedAt = Validate.FormatDateTime(now)
                };
            });
        });
    }

    /// <summary>1.8.3 Place or release a batch hold: POST /api/v1/batches/{batchNo}/holds</summary>
    [HttpPost("api/v1/batches/{batchNo}/holds")]
    public async Task<IActionResult> HoldOrRelease(string batchNo)
    {
        if (!User.IsGlobalOrRole("QC_INSPECTOR"))
            return Error(403, "Only QC_INSPECTOR or global roles may hold or release a batch.");

        var body = await Validate.ReadJsonObjectAsync(Request);
        var action = Validate.GetRequiredString(body, "action").ToUpperInvariant();
        if (action is not ("HOLD" or "RELEASE"))
            return Error(400, "action must be HOLD or RELEASE.");

        var reason = Validate.GetRequiredString(body, "reason");
        if (reason.Length < 5 || reason.Length > 200)
            return Error(400, "reason must be 5 to 200 characters.");

        var result = Db.Transaction((conn, tx) =>
        {
            Db.AppLock(conn, tx, $"BATCH_QC:{batchNo.Trim().ToUpperInvariant()}");

            var batch = Db.First(conn, tx, @"
SELECT b.id, b.batch_no, b.store_id, b.status_detail_id, s.store_code
FROM prd_bake_batch_main b WITH (UPDLOCK, HOLDLOCK)
JOIN org_store_main s ON s.id = b.store_id
WHERE LOWER(b.batch_no) = LOWER(@1) AND b.is_deleted = 0", batchNo.Trim());

            if (batch == null)
                throw new ApiException(404, $"Batch '{batchNo}' does not exist.");

            if (!User.CanAccessStore(batch.Int("store_id")))
                throw new ApiException(403, "Batch is outside your data scope.");

            // Discarded batch (ST_DISCARDED = 18) cannot be held or released
            if (batch.Int("status_detail_id") == 18)
                throw new ApiException(409, "Cannot hold or release a Discarded batch.");

            var batchId = batch.Int("id");
            var actualBatchNo = batch.Str("batch_no");
            var storeCode = batch.Str("store_code");

            var activeHolds = Db.Rows(conn, tx,
                "SELECT id, held_at FROM qc_hold WITH (UPDLOCK, HOLDLOCK) WHERE batch_id = @1 AND is_active = 1 ORDER BY id ASC",
                batchId);

            var now = DateTime.Now;

            if (action == "HOLD")
            {
                if (activeHolds.Count > 0)
                    throw new ApiException(409, "Batch already has an active hold.");

                var holdId = Convert.ToInt32(Db.Scalar(conn, tx, @"
INSERT INTO qc_hold (batch_id, hold_reason_detail_id, held_by, held_at, released_by, released_at, is_active)
OUTPUT INSERTED.id
VALUES (@1, 4, @2, @3, NULL, NULL, 1)",
                    batchId, User.EmployeeId, now));

                Db.WriteAudit(
                    conn, tx,
                    User.EmployeeId,
                    "BATCH_HOLD",
                    "qc_hold",
                    holdId,
                    new { held = false },
                    new { held = true, batchNo = actualBatchNo },
                    reason,
                    now);

                return (object)new
                {
                    batchNo = actualBatchNo,
                    held = true,
                    holdReason = reason,
                    heldAt = Validate.FormatDateTime(now),
                    releasedAt = (string?)null
                };
            }
            else
            {
                if (activeHolds.Count != 1)
                    throw new ApiException(409, "Batch does not have an active hold to release.");

                var holdId = activeHolds[0].Int("id");
                Db.NonQuery(conn, tx, @"
UPDATE qc_hold
SET is_active = 0, released_by = @1, released_at = @2
WHERE id = @3",
                    User.EmployeeId, now, holdId);

                var nextSeq = Convert.ToInt32(Db.Scalar(conn, tx,
                    "SELECT ISNULL(MAX(seq_no), 0) + 1 FROM qc_release WITH (UPDLOCK, HOLDLOCK) WHERE batch_id = @1",
                    batchId) ?? 1);

                var releaseNo = Db.NextDailyNo(conn, tx, "qc_release", "release_no", "QCR", now.Date, 4, storeCode);

                var releaseId = Convert.ToInt32(Db.Scalar(conn, tx, @"
INSERT INTO qc_release (batch_id, release_no, release_status_detail_id, seq_no, released_by, released_at, reason)
OUTPUT INSERTED.id
VALUES (@1, @2, 34, @3, @4, @5, @6)",
                    batchId, releaseNo, nextSeq, User.EmployeeId, now, reason));

                Db.WriteAudit(
                    conn, tx,
                    User.EmployeeId,
                    "BATCH_RELEASE",
                    "qc_release",
                    releaseId,
                    new { held = true },
                    new { held = false, batchNo = actualBatchNo, releaseNo, seqNo = nextSeq },
                    reason,
                    now);

                return (object)new
                {
                    batchNo = actualBatchNo,
                    held = false,
                    holdReason = (string?)null,
                    heldAt = (string?)null,
                    releasedAt = Validate.FormatDateTime(now)
                };
            }
        });

        return Ok(result);
    }

    /// <summary>1.8.4 List quality checks: GET /api/v1/qc-checks</summary>
    [HttpGet("api/v1/qc-checks")]
    public IActionResult ListChecks(
        [FromQuery] string? batchNo,
        [FromQuery] string? productCode,
        [FromQuery] string? conclusion,
        [FromQuery] string? fromDate,
        [FromQuery] string? toDate,
        [FromQuery] string? page,
        [FromQuery] string? pageSize)
    {
        var pageNum = Validate.ParsePage(page);
        var sizeNum = Validate.ParsePageSize(pageSize);
        var fromDt = Validate.ParseDate(fromDate, "fromDate");
        var toDt = Validate.ParseDate(toDate, "toDate");

        if (fromDt.HasValue && toDt.HasValue && fromDt.Value > toDt.Value)
            return Error(400, "fromDate must not be after toDate.");

        int? conclusionId = null;
        if (!string.IsNullOrWhiteSpace(conclusion))
        {
            if (conclusion.Trim().Equals("Passed", StringComparison.OrdinalIgnoreCase)) conclusionId = 31;
            else if (conclusion.Trim().Equals("Failed", StringComparison.OrdinalIgnoreCase)) conclusionId = 32;
            else return Error(400, "conclusion must be Passed or Failed.");
        }

        using var conn = new SqlConnection(Db.ConnectionString);
        conn.Open();

        var where = new List<string> { User.StoreScopeSql("c") };
        var args = new List<object?>();

        if (!string.IsNullOrWhiteSpace(batchNo))
        {
            args.Add(batchNo.Trim());
            where.Add($"LOWER(b.batch_no) = LOWER(@{args.Count})");
        }
        if (!string.IsNullOrWhiteSpace(productCode))
        {
            args.Add(productCode.Trim());
            where.Add($"LOWER(p.product_code) = LOWER(@{args.Count})");
        }
        if (conclusionId.HasValue)
        {
            args.Add(conclusionId.Value);
            where.Add($"c.conclusion_detail_id = @{args.Count}");
        }
        if (fromDt.HasValue)
        {
            args.Add(fromDt.Value.Date);
            where.Add($"CAST(c.check_time AS date) >= @{args.Count}");
        }
        if (toDt.HasValue)
        {
            args.Add(toDt.Value.Date);
            where.Add($"CAST(c.check_time AS date) <= @{args.Count}");
        }

        var whereClause = string.Join(" AND ", where);

        var total = Convert.ToInt32(Db.Scalar(conn, null, $@"
SELECT COUNT(*)
FROM qc_check_main c
JOIN prd_bake_batch_main b ON b.id = c.batch_id
JOIN md_product_main p     ON p.id = b.product_id
WHERE {whereClause}", args.ToArray()) ?? 0);

        args.Add((pageNum - 1) * sizeNum);
        var offsetParam = args.Count;
        args.Add(sizeNum);
        var fetchParam = args.Count;

        var rows = Db.Rows(conn, null, $@"
SELECT c.id, c.check_no, b.batch_no, t.template_code, st.name AS conclusion, c.score, c.check_time
FROM qc_check_main c
JOIN prd_bake_batch_main b ON b.id = c.batch_id
JOIN md_product_main p     ON p.id = b.product_id
JOIN qc_template_main t    ON t.id = c.template_id
JOIN dim_status_detail st  ON st.id = c.conclusion_detail_id
WHERE {whereClause}
ORDER BY c.check_time DESC, c.id DESC
OFFSET @{offsetParam} ROWS FETCH NEXT @{fetchParam} ROWS ONLY", args.ToArray());

        var items = new List<object>();
        foreach (var r in rows)
        {
            var checkId = r.Int("id");
            var resRows = Db.Rows(conn, null, @"
SELECT ti.item_code, cr.measured_value, cr.is_pass
FROM qc_check_result cr
JOIN qc_template_item ti ON ti.id = cr.item_id
WHERE cr.check_id = @1
ORDER BY cr.id ASC", checkId);

            // Order defects by severity: Critical -> Major -> Minor
            var defRows = Db.Rows(conn, null, @"
SELECT d.defect_name, sd.code AS severity_code, d.qty
FROM qc_defect d
JOIN dim_severity_detail sd ON sd.id = d.severity_detail_id
WHERE d.check_id = @1
ORDER BY CASE sd.code WHEN 'SEV_CRITICAL' THEN 1 WHEN 'SEV_MAJOR' THEN 2 WHEN 'SEV_MINOR' THEN 3 ELSE 4 END ASC, d.id ASC",
                checkId);

            items.Add(new
            {
                checkNo = r.Str("check_no"),
                batchNo = r.Str("batch_no"),
                templateCode = r.Str("template_code"),
                conclusion = r.Str("conclusion"),
                score = Validate.Round2HalfUp(r.Dec("score")),
                checkedAt = r.DateTimeText("check_time"),
                results = resRows.Select(x => new
                {
                    itemCode = x.Str("item_code"),
                    measuredValue = x.Dec("measured_value"),
                    passed = x.Bool("is_pass")
                }).ToList(),
                defects = defRows.Select(x => new
                {
                    defectName = x.Str("defect_name"),
                    severityCode = x.Str("severity_code"),
                    quantity = (int)x.Dec("qty")
                }).ToList()
            });
        }

        return Ok(new { page = pageNum, pageSize = sizeNum, total, items });
    }
}
