package com.goldencrust.bakery.ui.screens

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.CalendarMonth
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material3.*
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.goldencrust.bakery.api.ApiResult
import com.goldencrust.bakery.api.BakeryApiClient
import com.goldencrust.bakery.model.*
import com.goldencrust.bakery.ui.components.*
import com.goldencrust.bakery.ui.theme.BakeryColors
import kotlinx.coroutines.launch

private val TASK_FILTER_OPTIONS = listOf(
    "ALL" to "All",
    "STARTED" to "Started",
    "PAUSED" to "Paused",
    "FRESHNESS_CHECK" to "Freshness",
    "COMPLETED" to "Completed"
)

/**
 * 1.5 Tasks List Screen:
 * Filter chips, summary strip, pull-to-refresh, Schedule button when allowed by features.ovenSchedule,
 * preserves API ordering and list filter state.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun TaskListScreen(
    apiClient: BakeryApiClient,
    businessDate: String,
    shift: String,
    storeLabel: String,
    features: FeatureFlags,
    selectedFilter: String,
    onFilterChange: (String) -> Unit,
    isOnline: Boolean,
    onCheckHealth: () -> Unit,
    onOpenTask: (String) -> Unit,
    onOpenSchedule: () -> Unit,
    onTasksLoaded: (List<TaskItem>) -> Unit
) {
    val scope = rememberCoroutineScope()
    var response by remember { mutableStateOf<TaskListResponse?>(null) }
    var isLoading by remember { mutableStateOf(true) }
    var isRefreshing by remember { mutableStateOf(false) }
    var errorMessage by remember { mutableStateOf<String?>(null) }

    val canOpenSchedule = features.ovenSchedule.equals("EDIT", ignoreCase = true) ||
        features.ovenSchedule.equals("READ", ignoreCase = true)

    fun loadTasks(filter: String, pullRefresh: Boolean = false) {
        if (pullRefresh) isRefreshing = true else isLoading = true
        errorMessage = null
        scope.launch {
            onCheckHealth()
            when (val res = apiClient.getTasks(status = filter)) {
                is ApiResult.Success -> {
                    response = res.data
                    onTasksLoaded(res.data.items)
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

    LaunchedEffect(selectedFilter) {
        loadTasks(selectedFilter, pullRefresh = false)
    }

    val items = response?.items.orEmpty()
    val effectiveSummary = remember(response) {
        val apiSum = response?.summary
        if (apiSum != null) {
            apiSum
        } else {
            val planned = items.sumOf { it.plannedQty }
            val reported = items.sumOf { it.reportedQty }
            val remaining = items.sumOf { it.remainingQty }
            val pct = if (planned > 0) (reported * 100.0 / planned) else 0.0
            TaskSummary(
                plannedQty = planned,
                reportedQty = reported,
                remainingQty = remaining,
                progress = pct,
                taskCount = items.size
            )
        }
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(BakeryColors.SurfaceBg)
    ) {
        BakeryTopBar(
            title = if (storeLabel.isNotBlank()) "$storeLabel • $shift" else "Bake Tasks",
            subtitle = "Business date: ${fmtDateOnly(response?.businessDate?.ifBlank { businessDate } ?: businessDate)}",
            isOnline = isOnline,
            trailingAction = {
                if (canOpenSchedule) {
                    Surface(
                        shape = RoundedCornerShape(8.dp),
                        color = BakeryColors.MainOrange,
                        modifier = Modifier.clickable { onOpenSchedule() }
                    ) {
                        Row(
                            modifier = Modifier.padding(horizontal = 8.dp, vertical = 5.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Icon(
                                imageVector = Icons.Default.CalendarMonth,
                                contentDescription = "Schedule",
                                tint = Color.White,
                                modifier = Modifier.size(14.dp)
                            )
                            Spacer(Modifier.width(4.dp))
                            Text(
                                text = "Schedule",
                                color = Color.White,
                                fontSize = 11.sp,
                                fontWeight = FontWeight.Bold
                            )
                        }
                    }
                }
            }
        )

        // Status filter chips
        LazyRow(
            modifier = Modifier
                .fillMaxWidth()
                .background(Color.White)
                .padding(horizontal = 12.dp, vertical = 8.dp),
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            items(TASK_FILTER_OPTIONS) { (key, label) ->
                FilterChip(
                    selected = selectedFilter == key,
                    onClick = { onFilterChange(key) },
                    label = { Text(label, fontSize = 12.sp) },
                    colors = FilterChipDefaults.filterChipColors(
                        selectedContainerColor = BakeryColors.MainBlue,
                        selectedLabelColor = Color.White
                    )
                )
            }
        }

        // Status color legend
        ColorLegendRow(
            items = listOf(
                "Scheduled" to taskStatusColor("SCHEDULED"),
                "Started" to taskStatusColor("STARTED"),
                "Paused" to taskStatusColor("PAUSED"),
                "Freshness" to taskStatusColor("FRESHNESS_CHECK"),
                "Completed" to taskStatusColor("COMPLETED")
            ),
            modifier = Modifier.background(Color.White)
        )
        HorizontalDivider(color = BakeryColors.BorderLight)

        // Summary strip
        Surface(color = Color.White, modifier = Modifier.fillMaxWidth()) {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 12.dp, vertical = 10.dp),
                horizontalArrangement = Arrangement.SpaceBetween
            ) {
                SummarySmallStat("Tasks", effectiveSummary.taskCount.toString(), BakeryColors.DarkPurple)
                SummarySmallStat("Planned", effectiveSummary.plannedQty.toString(), BakeryColors.MainBlue)
                SummarySmallStat("Reported", effectiveSummary.reportedQty.toString(), BakeryColors.DarkGreen)
                SummarySmallStat("Remaining", effectiveSummary.remainingQty.toString(), BakeryColors.MainOrange)
                SummarySmallStat("Progress", fmtPct(effectiveSummary.progress), BakeryColors.LightBlue)
            }
        }
        HorizontalDivider(color = BakeryColors.BorderLight)

        if (!errorMessage.isNullOrBlank()) {
            ErrorBanner(message = errorMessage!!, onRetry = { loadTasks(selectedFilter) })
        }

        PullToRefreshBox(
            isRefreshing = isRefreshing,
            onRefresh = { loadTasks(selectedFilter, pullRefresh = true) },
            modifier = Modifier.weight(1f)
        ) {
            if (isLoading && response == null) {
                LoadingStateBox("Loading bake tasks...")
            } else if (items.isEmpty()) {
                LazyColumn(modifier = Modifier.fillMaxSize()) {
                    item {
                        EmptyStateBox(
                            title = "No bake tasks found",
                            subtitle = "Try another status filter or pull down to refresh."
                        )
                    }
                    item {
                        RefreshFooter(response?.lastRefresh) { loadTasks(selectedFilter, pullRefresh = true) }
                    }
                }
            } else {
                LazyColumn(
                    modifier = Modifier.fillMaxSize(),
                    contentPadding = PaddingValues(12.dp),
                    verticalArrangement = Arrangement.spacedBy(10.dp)
                ) {
                    items(items, key = { it.taskNo }) { task ->
                        TaskCard(task = task, onClick = { onOpenTask(task.taskNo) })
                    }
                    item {
                        RefreshFooter(response?.lastRefresh) { loadTasks(selectedFilter, pullRefresh = true) }
                    }
                }
            }
        }
    }
}

@Composable
private fun SummarySmallStat(label: String, value: String, color: Color) {
    Column(horizontalAlignment = Alignment.CenterHorizontally) {
        Text(value, fontWeight = FontWeight.Bold, fontSize = 14.sp, color = color)
        Text(label, fontSize = 10.sp, color = BakeryColors.TextSecondary)
    }
}

@Composable
private fun RefreshFooter(lastRefresh: String?, onRefresh: () -> Unit) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .padding(vertical = 10.dp),
        horizontalArrangement = Arrangement.Center,
        verticalAlignment = Alignment.CenterVertically
    ) {
        Text(
            text = "Last refresh: ${lastRefresh?.ifBlank { "--" } ?: "--"} • Pull down to refresh",
            style = MaterialTheme.typography.bodySmall,
            color = BakeryColors.TextSecondary
        )
        Spacer(Modifier.width(6.dp))
        IconButton(onClick = onRefresh, modifier = Modifier.size(28.dp)) {
            Icon(
                imageVector = Icons.Default.Refresh,
                contentDescription = "Refresh",
                tint = BakeryColors.MainBlue,
                modifier = Modifier.size(16.dp)
            )
        }
    }
}

@Composable
private fun TaskCard(task: TaskItem, onClick: () -> Unit) {
    val statusColor = taskStatusColor(task.status)
    Card(
        modifier = Modifier
            .fillMaxWidth()
            .clickable { onClick() },
        colors = CardDefaults.cardColors(containerColor = Color.White),
        border = BorderStroke(1.dp, BakeryColors.BorderLight),
        shape = RoundedCornerShape(10.dp)
    ) {
        Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.Top
            ) {
                Column(modifier = Modifier.weight(1f)) {
                    Text(
                        text = "${task.productName} (${task.productCode})",
                        style = MaterialTheme.typography.titleMedium,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis
                    )
                    Text(
                        text = "${task.taskNo} • Station ${task.stationCode} • Store ${task.storeCode}",
                        style = MaterialTheme.typography.bodySmall
                    )
                }
                Spacer(Modifier.width(8.dp))
                StatusPill(
                    text = taskStatusLabel(task.status, task.statusLabel),
                    bgColor = statusColor
                )
            }

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween
            ) {
                Text(
                    text = "Plan: ${task.planStart} ~ ${fmtTimeOnly(task.planEnd)}",
                    style = MaterialTheme.typography.bodySmall,
                    color = BakeryColors.DarkPurple
                )
                Text(
                    text = "Batches: ${task.batchCount}",
                    style = MaterialTheme.typography.bodySmall,
                    fontWeight = FontWeight.Bold,
                    color = BakeryColors.MainBlue
                )
            }

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween
            ) {
                Text("Planned: ${task.plannedQty} ${task.unit}", fontSize = 12.sp)
                Text("Reported: ${task.reportedQty}", fontSize = 12.sp, color = BakeryColors.DarkGreen)
                Text("Remaining: ${task.remainingQty}", fontSize = 12.sp, color = BakeryColors.MainOrange)
            }

            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically
            ) {
                LinearProgressIndicator(
                    progress = { (task.progress / 100.0).toFloat().coerceIn(0f, 1f) },
                    modifier = Modifier
                        .weight(1f)
                        .height(7.dp)
                        .clip(RoundedCornerShape(4.dp)),
                    color = statusColor,
                    trackColor = Color(0xFFE5ECF6)
                )
                Spacer(Modifier.width(10.dp))
                Text(
                    text = fmtPct(task.progress),
                    fontWeight = FontWeight.Bold,
                    fontSize = 12.sp,
                    color = statusColor
                )
            }
        }
    }
}

/**
 * 1.6 Task Detail Screen:
 * Header, read-only quantity board, allowedActions buttons, and 4 tabs (Steps, Batches, Ingredients, Reports).
 */
@Composable
fun TaskDetailScreen(
    apiClient: BakeryApiClient,
    taskNo: String,
    reloadTrigger: Int,
    permissions: List<String>,
    isOnline: Boolean,
    onCheckHealth: () -> Unit,
    onShowMessage: (String) -> Unit,
    onBack: () -> Unit,
    onOpenReport: (TaskDetailResponse) -> Unit,
    onOpenFreshness: (TaskDetailResponse, String?) -> Unit,
    onOpenIngredientsForTask: (String) -> Unit
) {
    val scope = rememberCoroutineScope()
    var detail by remember { mutableStateOf<TaskDetailResponse?>(null) }
    var isLoading by remember { mutableStateOf(true) }
    var actionLoading by remember { mutableStateOf(false) }
    var errorMessage by remember { mutableStateOf<String?>(null) }
    var selectedTab by remember { mutableIntStateOf(0) }
    val tabs = listOf("Steps", "Batches", "Ingredients", "Reports")

    fun loadDetail() {
        isLoading = true
        errorMessage = null
        scope.launch {
            onCheckHealth()
            when (val res = apiClient.getTaskDetail(taskNo)) {
                is ApiResult.Success -> {
                    detail = res.data
                    isLoading = false
                }
                is ApiResult.Error -> {
                    errorMessage = res.message
                    isLoading = false
                    onCheckHealth()
                }
            }
        }
    }

    fun runStatusAction(action: String) {
        actionLoading = true
        errorMessage = null
        scope.launch {
            val res = when (action) {
                "START" -> apiClient.startTask(taskNo)
                "PAUSE" -> apiClient.pauseTask(taskNo)
                "RESUME" -> apiClient.resumeTask(taskNo)
                else -> return@launch
            }
            when (res) {
                is ApiResult.Success -> {
                    detail = res.data
                    actionLoading = false
                    onShowMessage(res.data.message?.ifBlank { "Task updated." } ?: "Task status updated.")
                    loadDetail()
                }
                is ApiResult.Error -> {
                    actionLoading = false
                    errorMessage = res.message
                    onCheckHealth()
                }
            }
        }
    }

    LaunchedEffect(taskNo, reloadTrigger) {
        loadDetail()
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(BakeryColors.SurfaceBg)
    ) {
        BakeryTopBar(
            title = "Task Detail",
            subtitle = taskNo,
            isOnline = isOnline,
            leadingAction = {
                IconButton(onClick = onBack, modifier = Modifier.size(34.dp)) {
                    Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "Back", tint = Color.White)
                }
            },
            trailingAction = {
                IconButton(onClick = { loadDetail() }, modifier = Modifier.size(32.dp)) {
                    Icon(Icons.Default.Refresh, contentDescription = "Refresh", tint = Color.White)
                }
            }
        )

        if (!errorMessage.isNullOrBlank()) {
            ErrorBanner(message = errorMessage!!, onRetry = { loadDetail() })
        }

        if (isLoading && detail == null) {
            LoadingStateBox("Loading task detail...")
            return
        }

        val task = detail ?: return

        LazyColumn(
            modifier = Modifier.weight(1f),
            contentPadding = PaddingValues(12.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp)
        ) {
            // Header + Quantity Board
            item {
                Card(
                    modifier = Modifier.fillMaxWidth(),
                    colors = CardDefaults.cardColors(containerColor = Color.White),
                    border = BorderStroke(1.dp, BakeryColors.BorderLight)
                ) {
                    Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.Top
                        ) {
                            Column(modifier = Modifier.weight(1f)) {
                                Text("${task.productName} (${task.productCode})", style = MaterialTheme.typography.titleLarge)
                                Text(
                                    "${task.taskNo} • Station ${task.stationCode} • ${task.storeCode} ${task.storeName}",
                                    style = MaterialTheme.typography.bodySmall
                                )
                            }
                            StatusPill(
                                text = taskStatusLabel(task.status, task.statusLabel),
                                bgColor = taskStatusColor(task.status)
                            )
                        }

                        Text(
                            "Plan: ${task.planStart} ~ ${task.planEnd}",
                            style = MaterialTheme.typography.bodyMedium
                        )
                        if (!task.actualStart.isNullOrBlank()) {
                            Text(
                                "Actual: ${task.actualStart} ~ ${task.actualEnd ?: "In progress"}",
                                style = MaterialTheme.typography.bodySmall
                            )
                        }

                        HorizontalDivider(color = BakeryColors.BorderLight)

                        // Quantity Board (Planned, Reported, Remaining, Good, Held, Discard)
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.SpaceBetween
                        ) {
                            QtyCell("Planned", "${task.plannedQty}", BakeryColors.DarkPurple)
                            QtyCell("Reported", "${task.reportedQty}", BakeryColors.MainBlue)
                            QtyCell("Remaining", "${task.remainingQty}", BakeryColors.MainOrange)
                        }
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.SpaceBetween
                        ) {
                            QtyCell("Good", "${task.goodQty}", BakeryColors.OnlineGreen)
                            QtyCell("Held", "${task.heldQty}", BakeryColors.DarkGold)
                            QtyCell("Discard", "${task.discardQty}", BakeryColors.OfflineRed)
                        }
                    }
                }
            }

            // Allowed Actions strictly driven by API allowedActions[]
            if (task.allowedActions.isNotEmpty() || permissions.contains("INGREDIENT_REQUEST")) {
                item {
                    Card(
                        modifier = Modifier.fillMaxWidth(),
                        colors = CardDefaults.cardColors(containerColor = Color.White),
                        border = BorderStroke(1.dp, BakeryColors.BorderLight)
                    ) {
                        Column(modifier = Modifier.padding(12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                            Text("Available Actions", style = MaterialTheme.typography.titleMedium)
                            Row(
                                modifier = Modifier.fillMaxWidth(),
                                horizontalArrangement = Arrangement.spacedBy(8.dp)
                            ) {
                                if (task.allowedActions.contains("START")) {
                                    Button(
                                        onClick = { runStatusAction("START") },
                                        enabled = !actionLoading,
                                        colors = ButtonDefaults.buttonColors(containerColor = BakeryColors.MainBlue),
                                        modifier = Modifier.weight(1f)
                                    ) { Text("Start") }
                                }
                                if (task.allowedActions.contains("PAUSE")) {
                                    Button(
                                        onClick = { runStatusAction("PAUSE") },
                                        enabled = !actionLoading,
                                        colors = ButtonDefaults.buttonColors(containerColor = BakeryColors.MainOrange),
                                        modifier = Modifier.weight(1f)
                                    ) { Text("Pause") }
                                }
                                if (task.allowedActions.contains("RESUME")) {
                                    Button(
                                        onClick = { runStatusAction("RESUME") },
                                        enabled = !actionLoading,
                                        colors = ButtonDefaults.buttonColors(containerColor = BakeryColors.MainBlue),
                                        modifier = Modifier.weight(1f)
                                    ) { Text("Resume") }
                                }
                            }
                            Row(
                                modifier = Modifier.fillMaxWidth(),
                                horizontalArrangement = Arrangement.spacedBy(8.dp)
                            ) {
                                if (task.allowedActions.contains("REPORT")) {
                                    Button(
                                        onClick = { onOpenReport(task) },
                                        enabled = !actionLoading,
                                        colors = ButtonDefaults.buttonColors(containerColor = BakeryColors.DarkGreen),
                                        modifier = Modifier.weight(1f)
                                    ) { Text("Report production") }
                                }
                                if (task.allowedActions.contains("FRESHNESS_CHECK")) {
                                    Button(
                                        onClick = { onOpenFreshness(task, null) },
                                        enabled = !actionLoading,
                                        colors = ButtonDefaults.buttonColors(containerColor = BakeryColors.LightBlue),
                                        modifier = Modifier.weight(1f)
                                    ) { Text("Freshness check") }
                                }
                            }
                            if (permissions.contains("INGREDIENT_REQUEST") && task.ingredientSummary.pendingCount > 0) {
                                OutlinedButton(
                                    onClick = { onOpenIngredientsForTask(task.taskNo) },
                                    modifier = Modifier.fillMaxWidth()
                                ) {
                                    Text(
                                        "Request Pending Ingredients (${task.ingredientSummary.pendingCount})",
                                        color = BakeryColors.MainBlue
                                    )
                                }
                            }
                        }
                    }
                }
            }

            // Four Tabs: Steps, Batches, Ingredients, Reports
            item {
                TabRow(
                    selectedTabIndex = selectedTab,
                    containerColor = Color.White,
                    contentColor = BakeryColors.MainBlue
                ) {
                    tabs.forEachIndexed { idx, title ->
                        Tab(
                            selected = selectedTab == idx,
                            onClick = { selectedTab = idx },
                            text = { Text(title, fontSize = 12.sp, fontWeight = FontWeight.Bold) }
                        )
                    }
                }
            }

            when (selectedTab) {
                0 -> {
                    if (task.steps.isEmpty()) {
                        item { EmptyStateBox("No recipe steps recorded") }
                    } else {
                        items(task.steps) { step ->
                            Card(
                                modifier = Modifier.fillMaxWidth(),
                                colors = CardDefaults.cardColors(containerColor = Color.White),
                                border = BorderStroke(1.dp, BakeryColors.BorderLight)
                            ) {
                                Row(
                                    modifier = Modifier.fillMaxWidth().padding(12.dp),
                                    horizontalArrangement = Arrangement.SpaceBetween,
                                    verticalAlignment = Alignment.CenterVertically
                                ) {
                                    Column(modifier = Modifier.weight(1f)) {
                                        Text("${step.seq}. ${step.name} (${step.code})", fontWeight = FontWeight.Bold, fontSize = 14.sp)
                                        Text("Planned: ${step.plannedMinutes} min", style = MaterialTheme.typography.bodySmall)
                                    }
                                    StatusPill(step.status, taskStatusColor(step.status))
                                }
                            }
                        }
                    }
                }
                1 -> {
                    if (task.batches.isEmpty()) {
                        item { EmptyStateBox("No batches recorded") }
                    } else {
                        items(task.batches) { batch ->
                            Card(
                                modifier = Modifier.fillMaxWidth(),
                                colors = CardDefaults.cardColors(containerColor = Color.White),
                                border = BorderStroke(1.dp, BakeryColors.BorderLight)
                            ) {
                                Column(modifier = Modifier.padding(12.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                                    Row(
                                        modifier = Modifier.fillMaxWidth(),
                                        horizontalArrangement = Arrangement.SpaceBetween,
                                        verticalAlignment = Alignment.CenterVertically
                                    ) {
                                        Text(batch.batchNo, fontWeight = FontWeight.Bold, fontSize = 14.sp)
                                        Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                                            if (!batch.freshnessGrade.isNullOrBlank()) {
                                                StatusPill(
                                                    "Grade ${batch.freshnessGrade}",
                                                    freshnessGradeColor(batch.freshnessGrade)
                                                )
                                            }
                                            StatusPill(batch.status, BakeryColors.DarkBlue)
                                        }
                                    }
                                    Text(
                                        "Planned: ${batch.plannedQty} • Good: ${batch.goodQty} • Available: ${batch.availableQty}",
                                        style = MaterialTheme.typography.bodyMedium
                                    )
                                    Text(
                                        "Baked: ${batch.bakedAt ?: "--"} • Expiry: ${batch.expiryAt ?: "--"}",
                                        style = MaterialTheme.typography.bodySmall
                                    )
                                    if (task.allowedActions.contains("FRESHNESS_CHECK") && !batch.finalCheckDone) {
                                        TextButton(
                                            onClick = { onOpenFreshness(task, batch.batchNo) },
                                            contentPadding = PaddingValues(0.dp)
                                        ) {
                                            Text("Run freshness check on this batch", color = BakeryColors.LightBlue)
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                2 -> {
                    if (task.ingredients.isEmpty()) {
                        item { EmptyStateBox("No ingredients listed") }
                    } else {
                        items(task.ingredients) { ing ->
                            val isFullyIssued = ing.issued || ing.pendingQty <= 0.0
                            Card(
                                modifier = Modifier.fillMaxWidth(),
                                colors = CardDefaults.cardColors(containerColor = Color.White),
                                border = BorderStroke(1.dp, BakeryColors.BorderLight)
                            ) {
                                Row(
                                    modifier = Modifier.fillMaxWidth().padding(12.dp),
                                    horizontalArrangement = Arrangement.SpaceBetween,
                                    verticalAlignment = Alignment.CenterVertically
                                ) {
                                    Column(modifier = Modifier.weight(1f)) {
                                        Text("${ing.name} (${ing.code})", fontWeight = FontWeight.Bold, fontSize = 14.sp)
                                        Text(
                                            "Required: ${fmtQty(ing.requiredQty)} • Issued: ${fmtQty(ing.issuedQty)} • Pending: ${fmtQty(ing.pendingQty)} ${ing.unit}",
                                            style = MaterialTheme.typography.bodySmall
                                        )
                                    }
                                    StatusPill(
                                        text = if (isFullyIssued) "Issued" else "Pending",
                                        bgColor = if (isFullyIssued) BakeryColors.OnlineGreen else BakeryColors.MainOrange
                                    )
                                }
                            }
                        }
                    }
                }
                3 -> {
                    if (task.recentReports.isEmpty()) {
                        item { EmptyStateBox("No production reports yet") }
                    } else {
                        items(task.recentReports) { rpt ->
                            Card(
                                modifier = Modifier.fillMaxWidth(),
                                colors = CardDefaults.cardColors(containerColor = Color.White),
                                border = BorderStroke(1.dp, BakeryColors.BorderLight)
                            ) {
                                Column(modifier = Modifier.padding(12.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                                    Row(
                                        modifier = Modifier.fillMaxWidth(),
                                        horizontalArrangement = Arrangement.SpaceBetween
                                    ) {
                                        Text(rpt.reportNo, fontWeight = FontWeight.Bold, fontSize = 13.sp, color = BakeryColors.DarkPurple)
                                        Text(rpt.reportedAt, style = MaterialTheme.typography.bodySmall)
                                    }
                                    Text(
                                        "Batch: ${rpt.batchNo} • Step: ${rpt.stepCode} • Reporter: ${rpt.reporterName}",
                                        style = MaterialTheme.typography.bodySmall
                                    )
                                    Text(
                                        "Good: ${rpt.goodQty} • Held: ${rpt.heldQty} • Discard: ${rpt.discardQty}",
                                        style = MaterialTheme.typography.bodyMedium,
                                        fontWeight = FontWeight.Medium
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

@Composable
private fun QtyCell(label: String, value: String, color: Color) {
    Column(horizontalAlignment = Alignment.CenterHorizontally, modifier = Modifier.width(96.dp)) {
        Text(value, fontSize = 18.sp, fontWeight = FontWeight.Bold, color = color)
        Text(label, fontSize = 11.sp, color = BakeryColors.TextSecondary)
    }
}
