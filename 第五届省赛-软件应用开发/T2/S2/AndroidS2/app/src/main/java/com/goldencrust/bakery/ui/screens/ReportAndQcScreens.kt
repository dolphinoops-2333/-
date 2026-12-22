package com.goldencrust.bakery.ui.screens

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.Delete
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material3.*
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.goldencrust.bakery.api.ApiResult
import com.goldencrust.bakery.api.BakeryApiClient
import com.goldencrust.bakery.model.*
import com.goldencrust.bakery.ui.components.*
import com.goldencrust.bakery.ui.theme.BakeryColors
import kotlinx.coroutines.launch
import java.util.UUID

/**
 * 1.8 Report Production Screen:
 * Records good, held and discard pieces for a batch and recipe step with Idempotency-Key.
 */
@Composable
fun ReportProductionScreen(
    apiClient: BakeryApiClient,
    task: TaskDetailResponse,
    boundStationCode: String?,
    isOnline: Boolean,
    onCheckHealth: () -> Unit,
    onShowMessage: (String) -> Unit,
    onBack: () -> Unit,
    onSubmitted: () -> Unit
) {
    val scope = rememberCoroutineScope()
    val effectiveStation = boundStationCode?.takeIf { it.isNotBlank() } ?: task.stationCode

    var selectedBatchNo by remember {
        mutableStateOf(
            task.batches.firstOrNull { it.availableQty > 0 }?.batchNo
                ?: task.batches.firstOrNull()?.batchNo.orEmpty()
        )
    }
    var selectedStepCode by remember {
        mutableStateOf(
            task.steps.firstOrNull { it.code.equals("BAKE", ignoreCase = true) }?.code
                ?: task.steps.firstOrNull()?.code.orEmpty()
        )
    }
    var goodText by remember { mutableStateOf("") }
    var heldText by remember { mutableStateOf("0") }
    var discardText by remember { mutableStateOf("0") }

    var isSubmitting by remember { mutableStateOf(false) }
    var errorMessage by remember { mutableStateOf<String?>(null) }
    var submittedResult by remember { mutableStateOf<SubmitReportResponse?>(null) }

    // Keep same Idempotency-Key across retries of unchanged payload
    var lastSignature by remember { mutableStateOf("") }
    var currentIdempotencyKey by remember { mutableStateOf(UUID.randomUUID().toString()) }

    val selectedBatch = task.batches.firstOrNull { it.batchNo == selectedBatchNo }
    val selectedStep = task.steps.firstOrNull { it.code == selectedStepCode }

    LaunchedEffect(Unit) {
        onCheckHealth()
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(BakeryColors.SurfaceBg)
    ) {
        BakeryTopBar(
            title = "Report Production",
            subtitle = "${task.taskNo} • ${task.productName}",
            isOnline = isOnline,
            leadingAction = {
                IconButton(onClick = onBack, modifier = Modifier.size(34.dp)) {
                    Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "Back", tint = Color.White)
                }
            }
        )

        Column(
            modifier = Modifier
                .fillMaxSize()
                .verticalScroll(rememberScrollState())
                .padding(14.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp)
        ) {
            // Task & Limits Header
            Card(
                modifier = Modifier.fillMaxWidth(),
                colors = CardDefaults.cardColors(containerColor = Color.White),
                border = BorderStroke(1.dp, BakeryColors.BorderLight)
            ) {
                Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    Text("${task.productName} (${task.productCode})", style = MaterialTheme.typography.titleMedium)
                    Text("Task: ${task.taskNo} • Station: $effectiveStation", style = MaterialTheme.typography.bodySmall)
                    HorizontalDivider(color = BakeryColors.BorderLight)
                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                        Column {
                            Text("Task Remaining", style = MaterialTheme.typography.bodySmall)
                            Text("${task.remainingQty} ${task.unit}", fontWeight = FontWeight.Bold, fontSize = 18.sp, color = BakeryColors.MainOrange)
                        }
                        Column(horizontalAlignment = Alignment.End) {
                            Text("Batch Available", style = MaterialTheme.typography.bodySmall)
                            Text(
                                "${selectedBatch?.availableQty ?: 0} ${task.unit}",
                                fontWeight = FontWeight.Bold,
                                fontSize = 18.sp,
                                color = BakeryColors.MainBlue
                            )
                        }
                    }
                }
            }

            if (submittedResult != null) {
                val res = submittedResult!!
                Card(
                    modifier = Modifier.fillMaxWidth(),
                    colors = CardDefaults.cardColors(containerColor = Color(0xFFEAF7EE)),
                    border = BorderStroke(1.dp, BakeryColors.OnlineGreen)
                ) {
                    Column(modifier = Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                        Text(
                            text = if (res.idempotentReplay) "Report Confirmed (Idempotent Replay)" else "Production Report Submitted",
                            style = MaterialTheme.typography.titleMedium,
                            color = BakeryColors.OnlineGreen
                        )
                        Text("Report No: ${res.reportNo}", fontWeight = FontWeight.Bold)
                        Text("Batch: ${res.batchNo} • Step: ${res.stepCode}")
                        Text("Good: ${res.goodQty} • Held: ${res.heldQty} • Discard: ${res.discardQty}")
                        Text("Updated Task Remaining: ${res.remainingQty} • Batch Available: ${res.batchAvailableQty}")
                        Text("Task Status: ${res.taskStatus}", fontWeight = FontWeight.Bold, color = BakeryColors.MainBlue)
                        Spacer(Modifier.height(8.dp))
                        Button(
                            onClick = onSubmitted,
                            colors = ButtonDefaults.buttonColors(containerColor = BakeryColors.MainBlue),
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Text("Return to Task Detail")
                        }
                    }
                }
                return@Column
            }

            // Batch Selection
            Card(
                modifier = Modifier.fillMaxWidth(),
                colors = CardDefaults.cardColors(containerColor = Color.White),
                border = BorderStroke(1.dp, BakeryColors.BorderLight)
            ) {
                Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("Select Batch", style = MaterialTheme.typography.titleMedium)
                    if (task.batches.isEmpty()) {
                        Text("No batches available on this task.", style = MaterialTheme.typography.bodySmall)
                    } else {
                        LazyRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            items(task.batches) { b ->
                                FilterChip(
                                    selected = selectedBatchNo == b.batchNo,
                                    onClick = { selectedBatchNo = b.batchNo; errorMessage = null },
                                    label = { Text("${b.batchNo} (Avail: ${b.availableQty})", fontSize = 12.sp) }
                                )
                            }
                        }
                    }

                    Spacer(Modifier.height(4.dp))
                    Text("Select Recipe Step", style = MaterialTheme.typography.titleMedium)
                    if (task.steps.isEmpty()) {
                        Text("No recipe steps configured.", style = MaterialTheme.typography.bodySmall)
                    } else {
                        LazyRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            items(task.steps) { s ->
                                FilterChip(
                                    selected = selectedStepCode == s.code,
                                    onClick = { selectedStepCode = s.code; errorMessage = null },
                                    label = { Text("${s.seq}. ${s.code} (${s.name})", fontSize = 12.sp) }
                                )
                            }
                        }
                    }
                    if (selectedStep != null) {
                        Text(
                            "Selected step: ${selectedStep.code} - ${selectedStep.name}",
                            style = MaterialTheme.typography.bodySmall,
                            color = BakeryColors.MainBlue
                        )
                    }
                }
            }

            // Quantities Card
            Card(
                modifier = Modifier.fillMaxWidth(),
                colors = CardDefaults.cardColors(containerColor = Color.White),
                border = BorderStroke(1.dp, BakeryColors.BorderLight)
            ) {
                Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Text("Output Quantities (${task.unit})", style = MaterialTheme.typography.titleMedium)
                    OutlinedTextField(
                        value = goodText,
                        onValueChange = { goodText = it.filter { ch -> ch.isDigit() }; errorMessage = null },
                        label = { Text("Good Quantity") },
                        placeholder = { Text("0") },
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                        singleLine = true,
                        enabled = !isSubmitting,
                        modifier = Modifier.fillMaxWidth()
                    )
                    OutlinedTextField(
                        value = heldText,
                        onValueChange = { heldText = it.filter { ch -> ch.isDigit() }; errorMessage = null },
                        label = { Text("Held Quantity") },
                        placeholder = { Text("0") },
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                        singleLine = true,
                        enabled = !isSubmitting,
                        modifier = Modifier.fillMaxWidth()
                    )
                    OutlinedTextField(
                        value = discardText,
                        onValueChange = { discardText = it.filter { ch -> ch.isDigit() }; errorMessage = null },
                        label = { Text("Discard Quantity") },
                        placeholder = { Text("0") },
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                        singleLine = true,
                        enabled = !isSubmitting,
                        modifier = Modifier.fillMaxWidth()
                    )

                    if (!errorMessage.isNullOrBlank()) {
                        ErrorBanner(message = errorMessage!!)
                    }

                    Button(
                        onClick = {
                            val good = goodText.toIntOrNull() ?: 0
                            val held = heldText.toIntOrNull() ?: 0
                            val discard = discardText.toIntOrNull() ?: 0
                            if (selectedBatchNo.isBlank() || selectedStepCode.isBlank()) {
                                errorMessage = "Please select a batch and a recipe step."
                                return@Button
                            }
                            if (good < 0 || held < 0 || discard < 0 || (good + held + discard) <= 0) {
                                errorMessage = "At least one quantity must be greater than zero."
                                return@Button
                            }
                            val sig = "${task.taskNo}|$selectedBatchNo|$effectiveStation|$selectedStepCode|$good|$held|$discard"
                            if (sig != lastSignature) {
                                lastSignature = sig
                                currentIdempotencyKey = UUID.randomUUID().toString()
                            }
                            isSubmitting = true
                            errorMessage = null
                            scope.launch {
                                when (val res = apiClient.submitReport(
                                    taskNo = task.taskNo,
                                    batchNo = selectedBatchNo,
                                    stationCode = effectiveStation,
                                    stepCode = selectedStepCode,
                                    goodQty = good,
                                    heldQty = held,
                                    discardQty = discard,
                                    idempotencyKey = currentIdempotencyKey
                                )) {
                                    is ApiResult.Success -> {
                                        isSubmitting = false
                                        submittedResult = res.data
                                        onShowMessage(res.data.message.ifBlank { "Report ${res.data.reportNo} recorded." })
                                    }
                                    is ApiResult.Error -> {
                                        isSubmitting = false
                                        errorMessage = res.message
                                        onCheckHealth()
                                    }
                                }
                            }
                        },
                        enabled = !isSubmitting,
                        colors = ButtonDefaults.buttonColors(containerColor = BakeryColors.DarkGreen),
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(48.dp)
                    ) {
                        if (isSubmitting) {
                            CircularProgressIndicator(color = Color.White, strokeWidth = 2.dp, modifier = Modifier.size(18.dp))
                            Spacer(Modifier.width(8.dp))
                            Text("Submitting...")
                        } else {
                            Text("Submit Report", fontWeight = FontWeight.Bold)
                        }
                    }
                }
            }
        }
    }
}

/**
 * 1.9 Freshness Queue Screen (Bottom Nav tab for FRESHNESS_CHECKER, STORE_MANAGER, AREA_SUPERVISOR).
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun FreshnessQueueScreen(
    apiClient: BakeryApiClient,
    businessDate: String,
    storeLabel: String,
    permissions: List<String>,
    isOnline: Boolean,
    onCheckHealth: () -> Unit,
    onOpenFreshnessCheck: (taskNo: String, batchNo: String) -> Unit
) {
    val scope = rememberCoroutineScope()
    var queue by remember { mutableStateOf<FreshnessQueueResponse?>(null) }
    var isLoading by remember { mutableStateOf(true) }
    var isRefreshing by remember { mutableStateOf(false) }
    var errorMessage by remember { mutableStateOf<String?>(null) }

    val canSubmitCheck = permissions.contains("FRESHNESS_CHECK")

    fun loadQueue(pullRefresh: Boolean = false) {
        if (pullRefresh) isRefreshing = true else isLoading = true
        errorMessage = null
        scope.launch {
            onCheckHealth()
            when (val res = apiClient.getFreshnessQueue()) {
                is ApiResult.Success -> {
                    queue = res.data
                    isLoading = false
                    isRefreshing = false
                }
                is ApiResult.Error -> {
                    errorMessage = res.message
                    isLoading = false
                    isRefreshing = false
                    onCheckHealth()
                }
            }
        }
    }

    LaunchedEffect(Unit) {
        loadQueue()
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(BakeryColors.SurfaceBg)
    ) {
        BakeryTopBar(
            title = "Freshness Queue",
            subtitle = "$storeLabel • ${fmtDateOnly(businessDate)} • Pending: ${queue?.count ?: 0}",
            isOnline = isOnline,
            trailingAction = {
                IconButton(onClick = { loadQueue(true) }, modifier = Modifier.size(32.dp)) {
                    Icon(Icons.Default.Refresh, contentDescription = "Refresh", tint = Color.White)
                }
            }
        )

        if (!errorMessage.isNullOrBlank()) {
            ErrorBanner(message = errorMessage!!, onRetry = { loadQueue() })
        }

        PullToRefreshBox(
            isRefreshing = isRefreshing,
            onRefresh = { loadQueue(true) },
            modifier = Modifier.weight(1f)
        ) {
            val items = queue?.items.orEmpty()
            if (isLoading && queue == null) {
                LoadingStateBox("Loading freshness queue...")
            } else if (items.isEmpty()) {
                LazyColumn(modifier = Modifier.fillMaxSize()) {
                    item {
                        EmptyStateBox(
                            title = "No batches awaiting freshness check",
                            subtitle = "All batches in your scope have completed final checks or are still in baking."
                        )
                    }
                }
            } else {
                LazyColumn(
                    modifier = Modifier.fillMaxSize(),
                    contentPadding = PaddingValues(12.dp),
                    verticalArrangement = Arrangement.spacedBy(10.dp)
                ) {
                    items(items, key = { "${it.taskNo}_${it.batchNo}" }) { item ->
                        Card(
                            modifier = Modifier
                                .fillMaxWidth()
                                .clickable(enabled = canSubmitCheck) {
                                    onOpenFreshnessCheck(item.taskNo, item.batchNo)
                                },
                            colors = CardDefaults.cardColors(containerColor = Color.White),
                            border = BorderStroke(1.dp, BakeryColors.BorderLight)
                        ) {
                            Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                                Row(
                                    modifier = Modifier.fillMaxWidth(),
                                    horizontalArrangement = Arrangement.SpaceBetween,
                                    verticalAlignment = Alignment.CenterVertically
                                ) {
                                    Text("${item.productName} (${item.productCode})", style = MaterialTheme.typography.titleMedium)
                                    StatusPill(
                                        text = if (item.checkCount > 0) "Checks: ${item.checkCount}" else "Pending",
                                        bgColor = BakeryColors.LightBlue
                                    )
                                }
                                Text("Batch: ${item.batchNo}", fontWeight = FontWeight.Bold, fontSize = 13.sp, color = BakeryColors.MainBlue)
                                Text("Task: ${item.taskNo} • Store ${item.storeCode} • Station ${item.stationCode}", style = MaterialTheme.typography.bodySmall)
                                Text("Good Qty: ${item.goodQty} / Planned: ${item.plannedQty}", style = MaterialTheme.typography.bodyMedium)
                                Text("Baked: ${item.bakedAt ?: "--"} • Expiry: ${item.expiryAt ?: "--"}", style = MaterialTheme.typography.bodySmall)
                                if (!canSubmitCheck) {
                                    Text(
                                        "Read-only view (your role cannot submit freshness checks).",
                                        style = MaterialTheme.typography.labelSmall,
                                        color = BakeryColors.TextSecondary
                                    )
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

/**
 * 1.9 Freshness Check Screen:
 * Final/Inline toggle, 1-5 scores, core temperature, dynamic defects from GET /api/v1/meta,
 * displays server-returned grade, verdict, markdownLevel and remaining shelf life directly.
 */
@Composable
fun FreshnessCheckScreen(
    apiClient: BakeryApiClient,
    taskNo: String,
    presetBatchNo: String?,
    meta: MetaResponse?,
    isOnline: Boolean,
    onCheckHealth: () -> Unit,
    onShowMessage: (String) -> Unit,
    onBack: () -> Unit,
    onCompleted: () -> Unit
) {
    val scope = rememberCoroutineScope()
    var taskDetail by remember { mutableStateOf<TaskDetailResponse?>(null) }
    var isLoading by remember { mutableStateOf(true) }
    var errorMessage by remember { mutableStateOf<String?>(null) }

    var checkType by remember { mutableStateOf("FINAL") } // FINAL | INLINE
    var selectedBatchNo by remember { mutableStateOf(presetBatchNo.orEmpty()) }
    var appearanceScore by remember { mutableIntStateOf(5) }
    var textureScore by remember { mutableIntStateOf(5) }
    var aromaScore by remember { mutableIntStateOf(5) }
    var temperatureText by remember { mutableStateOf("3.5") }
    var defects by remember { mutableStateOf<List<DefectEntry>>(emptyList()) }

    // Defect entry dialog state
    var showAddDefectDialog by remember { mutableStateOf(false) }

    var isSubmitting by remember { mutableStateOf(false) }
    var result by remember { mutableStateOf<SubmitFreshnessResponse?>(null) }
    var lastSignature by remember { mutableStateOf("") }
    var idempotencyKey by remember { mutableStateOf(UUID.randomUUID().toString()) }

    val defectCategories = meta?.defectCategories?.takeIf { it.isNotEmpty() } ?: emptyList()
    val defectSeverities = meta?.defectSeverities?.takeIf { it.isNotEmpty() } ?: emptyList()

    LaunchedEffect(taskNo) {
        isLoading = true
        onCheckHealth()
        when (val res = apiClient.getTaskDetail(taskNo)) {
            is ApiResult.Success -> {
                taskDetail = res.data
                if (selectedBatchNo.isBlank()) {
                    selectedBatchNo = res.data.batches.firstOrNull { !it.finalCheckDone }?.batchNo
                        ?: res.data.batches.firstOrNull()?.batchNo.orEmpty()
                }
                isLoading = false
            }
            is ApiResult.Error -> {
                errorMessage = res.message
                isLoading = false
                onCheckHealth()
            }
        }
    }

    val currentBatch = taskDetail?.batches?.firstOrNull { it.batchNo == selectedBatchNo }
    val latestCheckForBatch = taskDetail?.freshnessChecks?.firstOrNull { it.batchNo == selectedBatchNo }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(BakeryColors.SurfaceBg)
    ) {
        BakeryTopBar(
            title = "Freshness Check",
            subtitle = "$taskNo ${if (selectedBatchNo.isNotBlank()) "• $selectedBatchNo" else ""}",
            isOnline = isOnline,
            leadingAction = {
                IconButton(onClick = onBack, modifier = Modifier.size(34.dp)) {
                    Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "Back", tint = Color.White)
                }
            }
        )

        if (isLoading && taskDetail == null) {
            LoadingStateBox("Loading batch details...")
            return
        }

        Column(
            modifier = Modifier
                .fillMaxSize()
                .verticalScroll(rememberScrollState())
                .padding(14.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp)
        ) {
            if (!errorMessage.isNullOrBlank()) {
                ErrorBanner(message = errorMessage!!)
            }

            // Server Result View (exact values from API, zero client grading)
            if (result != null) {
                val r = result!!
                val gradeColor = freshnessGradeColor(r.grade)
                val dispositionText = when (r.verdict.uppercase()) {
                    "PASS" -> "Grade A - Sold at full price (Markdown ${r.markdownLevel}%)"
                    "MARKDOWN" -> "Grade ${r.grade} - Marked down ${r.markdownLevel}% off"
                    "DISCARD" -> "Grade ${r.grade} - Batch withdrawn / discarded"
                    else -> "${r.verdict} (Markdown ${r.markdownLevel}%)"
                }
                Card(
                    modifier = Modifier.fillMaxWidth(),
                    colors = CardDefaults.cardColors(containerColor = Color.White),
                    border = BorderStroke(2.dp, gradeColor)
                ) {
                    Column(modifier = Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Text("Freshness Check Result", style = MaterialTheme.typography.titleLarge)
                            StatusPill("Grade ${r.grade}", gradeColor)
                        }
                        Text(dispositionText, fontWeight = FontWeight.Bold, color = gradeColor, fontSize = 15.sp)
                        HorizontalDivider(color = BakeryColors.BorderLight)
                        Text("Check No: ${r.checkNo} (v${r.version} • ${r.checkType})")
                        Text("Batch: ${r.batchNo}")
                        Text("Verdict: ${r.verdict}")
                        Text("Markdown Level: ${r.markdownLevel}%")
                        Text("Remaining Shelf Life: ${fmtQty(r.shelfLifeHoursRemaining)} h")
                        Text("Resulting Task Status: ${r.taskStatus}", fontWeight = FontWeight.Bold, color = BakeryColors.MainBlue)
                        if (r.message.isNotBlank()) {
                            Text(r.message, style = MaterialTheme.typography.bodySmall)
                        }
                        Spacer(Modifier.height(8.dp))
                        Button(
                            onClick = onCompleted,
                            colors = ButtonDefaults.buttonColors(containerColor = BakeryColors.MainBlue),
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Text("Done & Refresh")
                        }
                    }
                }
                return@Column
            }

            // Check Type Switch: Final check vs Inline check
            Card(
                modifier = Modifier.fillMaxWidth(),
                colors = CardDefaults.cardColors(containerColor = Color.White),
                border = BorderStroke(1.dp, BakeryColors.BorderLight)
            ) {
                Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("Check Mode", style = MaterialTheme.typography.titleMedium)
                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                        FilterChip(
                            selected = checkType == "FINAL",
                            onClick = { checkType = "FINAL"; errorMessage = null },
                            label = { Text("Final check") },
                            colors = FilterChipDefaults.filterChipColors(
                                selectedContainerColor = BakeryColors.MainBlue,
                                selectedLabelColor = Color.White
                            ),
                            modifier = Modifier.weight(1f)
                        )
                        FilterChip(
                            selected = checkType == "INLINE",
                            onClick = { checkType = "INLINE"; errorMessage = null },
                            label = { Text("Inline check") },
                            colors = FilterChipDefaults.filterChipColors(
                                selectedContainerColor = BakeryColors.LightBlue,
                                selectedLabelColor = Color.White
                            ),
                            modifier = Modifier.weight(1f)
                        )
                    }
                    Text(
                        text = if (checkType == "FINAL") {
                            "Final check releases or withdraws the batch and closes the task after the last batch."
                        } else {
                            "Inline check records an intermediate freshness reading without closing the task."
                        },
                        style = MaterialTheme.typography.bodySmall
                    )
                }
            }

            // Batch Info Card
            taskDetail?.let { td ->
                Card(
                    modifier = Modifier.fillMaxWidth(),
                    colors = CardDefaults.cardColors(containerColor = Color.White),
                    border = BorderStroke(1.dp, BakeryColors.BorderLight)
                ) {
                    Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                        Text("Batch Information", style = MaterialTheme.typography.titleMedium)
                        LazyRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            items(td.batches) { b ->
                                FilterChip(
                                    selected = selectedBatchNo == b.batchNo,
                                    onClick = { selectedBatchNo = b.batchNo; errorMessage = null },
                                    label = {
                                        Text(
                                            "${b.batchNo}${if (b.finalCheckDone) " (Done)" else ""}",
                                            fontSize = 12.sp
                                        )
                                    }
                                )
                            }
                        }
                        if (currentBatch != null) {
                            HorizontalDivider(color = BakeryColors.BorderLight)
                            Text("Product: ${td.productName} (${td.productCode})", fontWeight = FontWeight.Bold)
                            Text("Batch No: ${currentBatch.batchNo} • Good Qty: ${currentBatch.goodQty}")
                            Text("Baked At: ${currentBatch.bakedAt ?: "--"} • Expiry: ${currentBatch.expiryAt ?: "--"}", style = MaterialTheme.typography.bodySmall)
                            Text(
                                text = "Last Core Temp: ${latestCheckForBatch?.let { "${fmtQty(it.temperatureC)} °C" } ?: "--"} • " +
                                    "Remaining Shelf Life: ${latestCheckForBatch?.let { "${fmtQty(it.shelfLifeHoursRemaining)} h" } ?: "--"}",
                                style = MaterialTheme.typography.bodySmall,
                                color = BakeryColors.MainBlue
                            )
                        }
                    }
                }
            }

            // Scores & Temperature Card
            Card(
                modifier = Modifier.fillMaxWidth(),
                colors = CardDefaults.cardColors(containerColor = Color.White),
                border = BorderStroke(1.dp, BakeryColors.BorderLight)
            ) {
                Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Text("Sensory Scores (1 - 5) & Core Temperature", style = MaterialTheme.typography.titleMedium)
                    ScoreSelectorRow("Appearance", appearanceScore) { appearanceScore = it }
                    ScoreSelectorRow("Texture", textureScore) { textureScore = it }
                    ScoreSelectorRow("Aroma", aromaScore) { aromaScore = it }

                    OutlinedTextField(
                        value = temperatureText,
                        onValueChange = { temperatureText = it; errorMessage = null },
                        label = { Text("Core Temperature (°C, -20 to 40)") },
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal),
                        singleLine = true,
                        enabled = !isSubmitting,
                        modifier = Modifier.fillMaxWidth()
                    )
                }
            }

            // Optional Defects Card (dynamic from /api/v1/meta)
            Card(
                modifier = Modifier.fillMaxWidth(),
                colors = CardDefaults.cardColors(containerColor = Color.White),
                border = BorderStroke(1.dp, BakeryColors.BorderLight)
            ) {
                Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Text("Defects (${defects.size})", style = MaterialTheme.typography.titleMedium)
                        OutlinedButton(
                            onClick = { showAddDefectDialog = true },
                            enabled = defectCategories.isNotEmpty() && defectSeverities.isNotEmpty()
                        ) {
                            Icon(Icons.Default.Add, contentDescription = null, modifier = Modifier.size(16.dp))
                            Spacer(Modifier.width(4.dp))
                            Text("Add Defect")
                        }
                    }
                    if (defects.isEmpty()) {
                        Text("No defects added (optional).", style = MaterialTheme.typography.bodySmall)
                    } else {
                        defects.forEachIndexed { idx, d ->
                            Row(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .background(BakeryColors.SurfaceBg, RoundedCornerShape(8.dp))
                                    .padding(horizontal = 10.dp, vertical = 6.dp),
                                horizontalArrangement = Arrangement.SpaceBetween,
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Text("${d.category} • ${d.severity} • Qty: ${d.count}", fontSize = 13.sp)
                                IconButton(
                                    onClick = { defects = defects.toMutableList().apply { removeAt(idx) } },
                                    modifier = Modifier.size(28.dp)
                                ) {
                                    Icon(Icons.Default.Delete, contentDescription = "Remove", tint = BakeryColors.OfflineRed, modifier = Modifier.size(18.dp))
                                }
                            }
                        }
                    }
                }
            }

            // Submit Button
            Button(
                onClick = {
                    val temp = temperatureText.trim().toDoubleOrNull()
                    if (selectedBatchNo.isBlank()) {
                        errorMessage = "Please select a batch."
                        return@Button
                    }
                    if (temp == null || temp < -20.0 || temp > 40.0) {
                        errorMessage = "Core temperature must be a number between -20 and 40 °C."
                        return@Button
                    }
                    val sig = "$taskNo|$selectedBatchNo|$checkType|$temp|$appearanceScore|$textureScore|$aromaScore|${defects.joinToString()}"
                    if (sig != lastSignature) {
                        lastSignature = sig
                        idempotencyKey = UUID.randomUUID().toString()
                    }
                    isSubmitting = true
                    errorMessage = null
                    scope.launch {
                        when (val res = apiClient.submitFreshnessCheck(
                            taskNo = taskNo,
                            batchNo = selectedBatchNo,
                            checkType = checkType,
                            temperatureC = temp,
                            appearanceScore = appearanceScore,
                            textureScore = textureScore,
                            aromaScore = aromaScore,
                            defects = defects,
                            idempotencyKey = idempotencyKey
                        )) {
                            is ApiResult.Success -> {
                                isSubmitting = false
                                result = res.data
                                onShowMessage(res.data.message.ifBlank { "Freshness check ${res.data.checkNo} saved." })
                            }
                            is ApiResult.Error -> {
                                isSubmitting = false
                                errorMessage = res.message
                                onCheckHealth()
                            }
                        }
                    }
                },
                enabled = !isSubmitting,
                colors = ButtonDefaults.buttonColors(containerColor = BakeryColors.MainBlue),
                modifier = Modifier
                    .fillMaxWidth()
                    .height(48.dp)
            ) {
                if (isSubmitting) {
                    CircularProgressIndicator(color = Color.White, strokeWidth = 2.dp, modifier = Modifier.size(18.dp))
                    Spacer(Modifier.width(8.dp))
                    Text("Submitting...")
                } else {
                    Text("Submit Freshness Check", fontWeight = FontWeight.Bold)
                }
            }
            Spacer(Modifier.height(12.dp))
        }
    }

    if (showAddDefectDialog) {
        AddDefectDialog(
            categories = defectCategories,
            severities = defectSeverities,
            onDismiss = { showAddDefectDialog = false },
            onAdd = { entry ->
                defects = defects + entry
                showAddDefectDialog = false
            }
        )
    }
}

@Composable
private fun ScoreSelectorRow(label: String, value: Int, onChange: (Int) -> Unit) {
    Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
        Text("$label: $value / 5", fontSize = 13.sp, fontWeight = FontWeight.Medium)
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            (1..5).forEach { score ->
                FilterChip(
                    selected = value == score,
                    onClick = { onChange(score) },
                    label = { Text("$score") },
                    colors = FilterChipDefaults.filterChipColors(
                        selectedContainerColor = BakeryColors.MainBlue,
                        selectedLabelColor = Color.White
                    )
                )
            }
        }
    }
}

@Composable
private fun AddDefectDialog(
    categories: List<String>,
    severities: List<String>,
    onDismiss: () -> Unit,
    onAdd: (DefectEntry) -> Unit
) {
    var selectedCat by remember { mutableStateOf(categories.firstOrNull().orEmpty()) }
    var selectedSev by remember { mutableStateOf(severities.firstOrNull().orEmpty()) }
    var countText by remember { mutableStateOf("1") }
    var localError by remember { mutableStateOf<String?>(null) }

    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Add Defect") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Text("Category", fontWeight = FontWeight.Bold, fontSize = 12.sp)
                LazyRow(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    items(categories) { cat ->
                        FilterChip(
                            selected = selectedCat == cat,
                            onClick = { selectedCat = cat },
                            label = { Text(cat, fontSize = 11.sp) }
                        )
                    }
                }
                Text("Severity", fontWeight = FontWeight.Bold, fontSize = 12.sp)
                Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    severities.forEach { sev ->
                        FilterChip(
                            selected = selectedSev == sev,
                            onClick = { selectedSev = sev },
                            label = { Text(sev, fontSize = 11.sp) }
                        )
                    }
                }
                OutlinedTextField(
                    value = countText,
                    onValueChange = { countText = it.filter { ch -> ch.isDigit() }; localError = null },
                    label = { Text("Defect Count") },
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth()
                )
                if (!localError.isNullOrBlank()) {
                    Text(localError!!, color = BakeryColors.OfflineRed, fontSize = 12.sp)
                }
            }
        },
        confirmButton = {
            Button(
                onClick = {
                    val cnt = countText.toIntOrNull() ?: 0
                    if (selectedCat.isBlank() || selectedSev.isBlank() || cnt <= 0) {
                        localError = "Select category, severity and count > 0."
                        return@Button
                    }
                    onAdd(DefectEntry(selectedCat, selectedSev, cnt))
                },
                colors = ButtonDefaults.buttonColors(containerColor = BakeryColors.MainBlue)
            ) { Text("Add") }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) { Text("Cancel") }
        }
    )
}
