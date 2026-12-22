using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace ServerS1.Controllers;

[ApiController]
public sealed class ProductionPlansController : ApiControllerBase
{
    private sealed record RequiredIngredient(
        int IngredientId,
        string IngredientCode,
        string IngredientName,
        string UnitName,
        decimal RequiredQty);

    private sealed record PlanContext(
        int PlanId,
        string PlanNo,
        int StoreId,
        DateTime PlanDate,
        int WarehouseId,
        string WarehouseCode,
        List<RequiredIngredient> Requirements);

    /// <summary>1.6.1 Check material requirement: POST /api/v1/production-plans/{planNo}/material-check</summary>
    [HttpPost("api/v1/production-plans/{planNo}/material-check")]
    public async Task<IActionResult> MaterialCheck(string planNo)
    {
        await Validate.ReadJsonObjectAsync(Request);

        if (!User.IsGlobalOrRole("STORE_MANAGER", "INVENTORY_CLERK"))
            return Error(403, "Only STORE_MANAGER, INVENTORY_CLERK or global roles may run material checks.");

        using var conn = new SqlConnection(Db.ConnectionString);
        conn.Open();

        var ctx = LoadAndExplodePlan(conn, null, planNo, lockPlan: false);
        var allLots = FefoHelper.EvaluateWarehouseLots(conn, null, ctx.WarehouseId, null, ctx.PlanDate, lockBalances: false);
        var usableByIng = allLots
            .Where(l => l.Usable)
            .GroupBy(l => l.IngredientId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var ownReqByIng = ctx.Requirements.ToDictionary(r => r.IngredientId, r => r.RequiredQty);

        // Track remaining spare quantity for any ingredient that may serve as a substitute
        var sparePool = new Dictionary<int, decimal>();
        decimal GetSpare(int ingId)
        {
            if (sparePool.TryGetValue(ingId, out var val)) return val;
            var avail = usableByIng.TryGetValue(ingId, out var lots) ? lots.Sum(l => l.AvailableQty) : 0m;
            var ownReq = ownReqByIng.TryGetValue(ingId, out var r) ? r : 0m;
            val = Math.Max(0m, avail - ownReq);
            sparePool[ingId] = val;
            return val;
        }

        var lineResults = new List<object>();
        var okCount = 0;
        var shortageCount = 0;
        var allShortagesCoveredBySubstitutes = true;

        foreach (var req in ctx.Requirements)
        {
            var lots = usableByIng.TryGetValue(req.IngredientId, out var found) ? found : new List<FefoHelper.EvaluatedLot>();
            var availQty = lots.Sum(l => l.AvailableQty);
            var coveredQty = Math.Min(req.RequiredQty, availQty);
            var shortageQty = Validate.Round4HalfUp(Math.Max(0m, req.RequiredQty - coveredQty));
            var status = shortageQty == 0m ? "OK" : "SHORT";
            var earliestExpiry = lots.FirstOrDefault(l => l.ExpiryDateVal.HasValue)?.ExpiryDate;

            if (shortageQty == 0m) okCount++;
            else shortageCount++;

            // Primary FEFO allocations
            var allocs = new List<object>();
            var remToTake = coveredQty;
            foreach (var lot in lots)
            {
                if (remToTake <= 0m) break;
                var take = Math.Min(remToTake, lot.AvailableQty);
                if (take <= 0m) continue;
                allocs.Add(new
                {
                    lotNo = lot.LotNo,
                    expiryDate = lot.ExpiryDate,
                    availableQty = lot.AvailableQty,
                    takeQty = take
                });
                remToTake -= take;
            }

            // Substitute proposals only when primary ingredient is short
            var subsDto = new List<object>();
            if (shortageQty > 0m)
            {
                var subRows = Db.Rows(conn, null, @"
SELECT s.substitute_ingredient_id, s.conversion_rate, s.priority,
       m.ingredient_code, m.ingredient_name
FROM md_ingredient_substitute s
JOIN md_ingredient_main m ON m.id = s.substitute_ingredient_id
WHERE s.ingredient_id = @1 AND m.is_active = 1
ORDER BY s.priority ASC, s.id ASC", req.IngredientId);

                var remPrimaryShort = shortageQty;
                foreach (var sr in subRows)
                {
                    if (remPrimaryShort <= 0m) break;

                    var subIngId = sr.Int("substitute_ingredient_id");
                    var convRate = sr.Dec("conversion_rate");
                    if (convRate <= 0m) continue;

                    var spareBefore = GetSpare(subIngId);
                    var neededSub = Validate.Round4HalfUp(remPrimaryShort * convRate);
                    var suggested = Validate.Round4HalfUp(Math.Min(spareBefore, neededSub));
                    var sufficient = spareBefore >= neededSub;

                    if (sufficient)
                    {
                        sparePool[subIngId] = Math.Max(0m, spareBefore - neededSub);
                        remPrimaryShort = 0m;
                    }
                    else
                    {
                        sparePool[subIngId] = Math.Max(0m, spareBefore - suggested);
                        var coveredPrimary = Validate.Round4HalfUp(suggested / convRate);
                        remPrimaryShort = Validate.Round4HalfUp(Math.Max(0m, remPrimaryShort - coveredPrimary));
                    }

                    subsDto.Add(new
                    {
                        ingredientCode = sr.Str("ingredient_code"),
                        ingredientName = sr.Str("ingredient_name"),
                        conversionRate = convRate,
                        spareQty = spareBefore,
                        suggestedQty = suggested,
                        sufficient
                    });
                }

                if (remPrimaryShort > 0m)
                    allShortagesCoveredBySubstitutes = false;
            }

            lineResults.Add(new
            {
                ingredientCode = req.IngredientCode,
                ingredientName = req.IngredientName,
                unit = req.UnitName,
                requiredQty = req.RequiredQty,
                availableQty = availQty,
                coveredQty,
                shortageQty,
                status,
                earliestExpiry,
                allocations = allocs,
                substitutes = subsDto
            });
        }

        return Ok(new
        {
            planNo = ctx.PlanNo,
            planStatus = "Approved",
            warehouseCode = ctx.WarehouseCode,
            lines = lineResults,
            summary = new
            {
                ingredientCount = ctx.Requirements.Count,
                okCount,
                shortageCount,
                canReserve = shortageCount == 0,
                canReserveWithSubstitutes = allShortagesCoveredBySubstitutes
            },
            checkedAt = Validate.FormatDateTime(DateTime.Now)
        });
    }

    /// <summary>1.6.2 Reserve material for a plan: POST /api/v1/production-plans/{planNo}/reserve</summary>
    [HttpPost("api/v1/production-plans/{planNo}/reserve")]
    public async Task<IActionResult> Reserve(string planNo)
    {
        var idemKey = Idempotency.RequireKey(Request);
        var body = await Validate.ReadJsonObjectAsync(Request);

        var allowSubstitutes = false;
        if (body.TryGetProperty("allowSubstitutes", out var allowEl))
        {
            if (allowEl.ValueKind != JsonValueKind.True && allowEl.ValueKind != JsonValueKind.False)
                return Error(400, "allowSubstitutes must be a boolean.");
            allowSubstitutes = allowEl.GetBoolean();
        }

        if (!User.IsGlobalOrRole("STORE_MANAGER", "INVENTORY_CLERK"))
            return Error(403, "Only STORE_MANAGER, INVENTORY_CLERK or global roles may reserve plan materials.");

        var canonical = Idempotency.CanonicalizeJson(body);

        return Idempotency.Run($"production-plans:reserve:{planNo}", User.UserId, idemKey, canonical, 201, () =>
        {
            return Db.Transaction((conn, tx) =>
            {
                Db.AppLock(conn, tx, $"PLAN_RESERVE:{planNo.Trim().ToUpperInvariant()}");

                var ctx = LoadAndExplodePlan(conn, tx, planNo, lockPlan: true);
                Db.AppLock(conn, tx, $"WH_STOCK:{ctx.WarehouseId}");

                // Check if an active reservation already exists for this plan
                var existingCount = Convert.ToInt32(Db.Scalar(conn, tx, @"
SELECT COUNT(*)
FROM inv_reservation WITH (UPDLOCK, HOLDLOCK)
WHERE reference_type = 'DAILY_PLAN' AND reference_id = @1 AND status_detail_id = 41 AND released_at IS NULL",
                    ctx.PlanId) ?? 0);

                if (existingCount > 0)
                    throw new ApiException(409, "An active reservation already exists for this production plan.");

                var allLots = FefoHelper.EvaluateWarehouseLots(conn, tx, ctx.WarehouseId, null, ctx.PlanDate, lockBalances: true);
                var usableByIng = allLots
                    .Where(l => l.Usable)
                    .GroupBy(l => l.IngredientId)
                    .ToDictionary(g => g.Key, g => g.ToList());

                var remAvailByLot = allLots.ToDictionary(l => l.LotId, l => l.AvailableQty);
                var onHandByLot = allLots.ToDictionary(l => l.LotId, l => l.OnHandQty);
                var reservedByLot = allLots.ToDictionary(l => l.LotId, l => l.ReservedQty);

                var plannedRes = new List<(string IngCode, int LotId, string LotNo, decimal Qty, string Unit, string? SubstitutedFor)>();
                var primaryShortages = new List<(RequiredIngredient Req, decimal CoveredQty, decimal ShortageQty)>();

                // Pass 1: allocate primary ingredients from their own usable lots (FEFO)
                foreach (var req in ctx.Requirements)
                {
                    var lots = usableByIng.TryGetValue(req.IngredientId, out var found) ? found : new List<FefoHelper.EvaluatedLot>();
                    var rem = req.RequiredQty;
                    decimal covered = 0m;

                    foreach (var lot in lots)
                    {
                        if (rem <= 0m) break;
                        var canTake = remAvailByLot[lot.LotId];
                        if (canTake <= 0m) continue;

                        var take = Math.Min(rem, canTake);
                        remAvailByLot[lot.LotId] -= take;
                        rem -= take;
                        covered += take;
                        plannedRes.Add((req.IngredientCode, lot.LotId, lot.LotNo, take, req.UnitName, null));
                    }

                    var shortQty = Validate.Round4HalfUp(Math.Max(0m, req.RequiredQty - covered));
                    if (shortQty > 0m)
                        primaryShortages.Add((req, covered, shortQty));
                }

                // Pass 2: handle shortages (either fail or consume substitutes' spare lots)
                var unrecoverableShortages = new List<object>();

                if (!allowSubstitutes)
                {
                    foreach (var s in primaryShortages)
                    {
                        unrecoverableShortages.Add(new
                        {
                            ingredientCode = s.Req.IngredientCode,
                            requiredQty = s.Req.RequiredQty,
                            reservableQty = s.CoveredQty,
                            substituteShortage = s.ShortageQty
                        });
                    }
                }
                else
                {
                    foreach (var s in primaryShortages)
                    {
                        var remPrimaryShort = s.ShortageQty;
                        var subRows = Db.Rows(conn, tx, @"
SELECT s.substitute_ingredient_id, s.conversion_rate, s.priority,
       m.ingredient_code, u.name AS unit_name
FROM md_ingredient_substitute s
JOIN md_ingredient_main m ON m.id = s.substitute_ingredient_id
JOIN dim_unit_detail u    ON u.id = m.unit_detail_id
WHERE s.ingredient_id = @1 AND m.is_active = 1
ORDER BY s.priority ASC, s.id ASC", s.Req.IngredientId);

                        foreach (var sr in subRows)
                        {
                            if (remPrimaryShort <= 0m) break;

                            var subIngId = sr.Int("substitute_ingredient_id");
                            var convRate = sr.Dec("conversion_rate");
                            if (convRate <= 0m) continue;

                            var subCode = sr.Str("ingredient_code");
                            var subUnit = sr.Str("unit_name");
                            var subLots = usableByIng.TryGetValue(subIngId, out var found) ? found : new List<FefoHelper.EvaluatedLot>();

                            // Because Pass 1 already reserved each ingredient's own primary requirement,
                            // remaining available quantity in subLots is strictly the substitute's spare quantity!
                            var neededSub = Validate.Round4HalfUp(remPrimaryShort * convRate);
                            var remSub = neededSub;
                            decimal takenSub = 0m;

                            foreach (var lot in subLots)
                            {
                                if (remSub <= 0m) break;
                                var canTake = remAvailByLot[lot.LotId];
                                if (canTake <= 0m) continue;

                                var take = Math.Min(remSub, canTake);
                                remAvailByLot[lot.LotId] -= take;
                                remSub -= take;
                                takenSub += take;
                                plannedRes.Add((subCode, lot.LotId, lot.LotNo, take, subUnit, s.Req.IngredientCode));
                            }

                            if (takenSub >= neededSub)
                                remPrimaryShort = 0m;
                            else if (takenSub > 0m)
                                remPrimaryShort = Validate.Round4HalfUp(Math.Max(0m, remPrimaryShort - Validate.Round4HalfUp(takenSub / convRate)));
                        }

                        if (remPrimaryShort > 0m)
                        {
                            unrecoverableShortages.Add(new
                            {
                                ingredientCode = s.Req.IngredientCode,
                                requiredQty = s.Req.RequiredQty,
                                reservableQty = Validate.Round4HalfUp(s.Req.RequiredQty - remPrimaryShort),
                                substituteShortage = remPrimaryShort
                            });
                        }
                    }
                }

                if (unrecoverableShortages.Count > 0)
                    throw new ApiException(422, "Usable stock is insufficient to reserve the production plan.", new { shortages = unrecoverableShortages });

                var now = DateTime.Now;

                foreach (var res in plannedRes)
                {
                    Db.NonQuery(conn, tx, @"
INSERT INTO inv_reservation (lot_id, reference_type, reference_id, qty, status_detail_id, created_at, released_at)
VALUES (@1, 'DAILY_PLAN', @2, @3, 41, @4, NULL)",
                        res.LotId, ctx.PlanId, res.Qty, now);

                    var newReserved = reservedByLot[res.LotId] + res.Qty;
                    var newAvail = Math.Max(0m, onHandByLot[res.LotId] - newReserved);
                    reservedByLot[res.LotId] = newReserved;

                    // On-hand quantity does NOT change during reservation
                    Db.NonQuery(conn, tx, @"
UPDATE inv_stock_balance
SET reserved_qty = @1, available_qty = @2, updated_at = @3
WHERE lot_id = @4 AND warehouse_id = @5",
                        newReserved, newAvail, now, res.LotId, ctx.WarehouseId);
                }

                Db.WriteAudit(
                    conn, tx,
                    User.EmployeeId,
                    "PLAN_RESERVE",
                    "prd_daily_plan",
                    ctx.PlanId,
                    null,
                    new
                    {
                        planNo = ctx.PlanNo,
                        allowSubstitutes,
                        lineCount = plannedRes.Count,
                        reservedQtyTotal = plannedRes.Sum(r => r.Qty)
                    },
                    null,
                    now);

                return new
                {
                    planNo = ctx.PlanNo,
                    warehouseCode = ctx.WarehouseCode,
                    status = "Reserved",
                    allowSubstitutes,
                    reservedAt = Validate.FormatDateTime(now),
                    reservedBy = User.EmployeeNo,
                    reservations = plannedRes.Select(r => new
                    {
                        ingredientCode = r.IngCode,
                        lotNo = r.LotNo,
                        quantity = r.Qty,
                        unit = r.Unit,
                        substitutedFor = r.SubstitutedFor
                    }).ToList(),
                    summary = new
                    {
                        lineCount = plannedRes.Count,
                        reservedQtyTotal = plannedRes.Sum(r => r.Qty),
                        substitutedLineCount = plannedRes.Count(r => r.SubstitutedFor != null)
                    }
                };
            });
        });
    }

    private PlanContext LoadAndExplodePlan(SqlConnection conn, SqlTransaction? tx, string planNo, bool lockPlan)
    {
        var lockHint = lockPlan ? "WITH (UPDLOCK, HOLDLOCK)" : "";
        var plan = Db.First(conn, tx, $@"
SELECT p.id, p.plan_no, p.store_id, p.business_date, p.status_detail_id
FROM prd_daily_plan p {lockHint}
WHERE LOWER(p.plan_no) = LOWER(@1)", planNo.Trim());

        if (plan == null)
            throw new ApiException(404, $"Production plan '{planNo}' does not exist.");

        var storeId = plan.Int("store_id");
        if (!User.CanAccessStore(storeId))
            throw new ApiException(403, "Production plan is outside your data scope.");

        if (plan.Int("status_detail_id") != 3)
            throw new ApiException(409, "Production plan must be in Approved status.");

        var wh = Db.First(conn, tx,
            "SELECT TOP 1 id, warehouse_code FROM inv_warehouse_main WHERE store_id = @1 AND is_active = 1 ORDER BY id ASC",
            storeId);
        if (wh == null)
            throw new ApiException(404, "Store warehouse does not exist.");

        var planId = plan.Int("id");
        var planDate = plan.Date("business_date")!.Value.Date;

        var planLines = Db.Rows(conn, tx, @"
SELECT pl.id, pl.product_id, pl.recipe_id, pl.planned_qty, p.product_code
FROM prd_daily_plan_line pl
JOIN md_product_main p ON p.id = pl.product_id
WHERE pl.plan_id = @1
ORDER BY pl.id ASC", planId);

        var conversions = Db.Rows(conn, tx,
            "SELECT ingredient_id, from_unit_detail_id, to_unit_detail_id, factor FROM md_ingredient_conversion");

        var errors = new List<object>();
        var totals = new Dictionary<int, (string Code, string Name, string Unit, decimal TotalQty)>();

        for (var i = 0; i < planLines.Count; i++)
        {
            var lineNo = i + 1;
            var pl = planLines[i];
            var productCode = pl.Str("product_code");
            var recipeId = pl.IntOrNull("recipe_id");
            var plannedQty = pl.Dec("planned_qty");

            Row? recipe = null;
            if (recipeId.HasValue)
            {
                recipe = Db.First(conn, tx, @"
SELECT id, product_id, effective_from, effective_to, yield_qty, is_active
FROM md_recipe
WHERE id = @1", recipeId.Value);
            }

            if (recipe == null
                || !recipe.Bool("is_active")
                || recipe.Int("product_id") != pl.Int("product_id")
                || recipe.Dec("yield_qty") <= 0m
                || recipe.Date("effective_from")!.Value.Date > planDate
                || (recipe.Date("effective_to").HasValue && recipe.Date("effective_to")!.Value.Date < planDate))
            {
                errors.Add(new
                {
                    lineNo,
                    productCode,
                    reason = "No active recipe effective on the plan date."
                });
                continue;
            }

            var yieldQty = recipe.Dec("yield_qty");
            var batches = plannedQty / yieldQty;

            var recipeLines = Db.Rows(conn, tx, @"
SELECT rl.ingredient_id, rl.qty_per_batch, rl.unit_detail_id AS recipe_unit_id, rl.loss_rate,
       m.ingredient_code, m.ingredient_name, m.unit_detail_id AS stock_unit_id,
       u.name AS stock_unit_name
FROM md_recipe_line rl
JOIN md_ingredient_main m ON m.id = rl.ingredient_id
JOIN dim_unit_detail u    ON u.id = m.unit_detail_id
WHERE rl.recipe_id = @1 AND rl.is_substitute = 0
ORDER BY rl.id ASC", recipe.Int("id"));

            foreach (var rl in recipeLines)
            {
                var ingId = rl.Int("ingredient_id");
                var ingCode = rl.Str("ingredient_code");
                var fromUnit = rl.Int("recipe_unit_id");
                var toUnit = rl.Int("stock_unit_id");

                var rawQty = rl.Dec("qty_per_batch") * batches * (1m + rl.Dec("loss_rate"));
                decimal converted;

                if (fromUnit == toUnit)
                {
                    converted = rawQty;
                }
                else
                {
                    var direct = conversions.FirstOrDefault(c =>
                        c.Int("ingredient_id") == ingId
                        && c.Int("from_unit_detail_id") == fromUnit
                        && c.Int("to_unit_detail_id") == toUnit);

                    if (direct != null && direct.Dec("factor") > 0m)
                    {
                        converted = rawQty * direct.Dec("factor");
                    }
                    else
                    {
                        var reverse = conversions.FirstOrDefault(c =>
                            c.Int("ingredient_id") == ingId
                            && c.Int("from_unit_detail_id") == toUnit
                            && c.Int("to_unit_detail_id") == fromUnit);

                        if (reverse != null && reverse.Dec("factor") > 0m)
                        {
                            converted = rawQty / reverse.Dec("factor");
                        }
                        else
                        {
                            errors.Add(new
                            {
                                lineNo,
                                productCode,
                                reason = $"Missing unit conversion for ingredient '{ingCode}'."
                            });
                            continue;
                        }
                    }
                }

                // Round each converted recipe-line contribution half up to 4 decimals before aggregation
                var contrib = Validate.Round4HalfUp(converted);

                if (totals.TryGetValue(ingId, out var acc))
                    totals[ingId] = (acc.Code, acc.Name, acc.Unit, acc.TotalQty + contrib);
                else
                    totals[ingId] = (ingCode, rl.Str("ingredient_name"), rl.Str("stock_unit_name"), contrib);
            }
        }

        if (errors.Count > 0)
            throw new ApiException(422, "Missing recipe or unit conversion for one or more plan lines.", new { planLines = errors });

        var reqList = totals
            .Select(kv => new RequiredIngredient(
                kv.Key,
                kv.Value.Code,
                kv.Value.Name,
                kv.Value.Unit,
                Validate.Round4HalfUp(kv.Value.TotalQty)))
            .OrderBy(r => r.IngredientCode, StringComparer.Ordinal)
            .ToList();

        return new PlanContext(
            planId,
            plan.Str("plan_no"),
            storeId,
            planDate,
            wh.Int("id"),
            wh.Str("warehouse_code"),
            reqList);
    }
}
