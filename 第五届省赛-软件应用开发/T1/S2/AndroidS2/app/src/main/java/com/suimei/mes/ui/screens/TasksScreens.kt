package com.suimei.mes.ui.screens

import android.widget.Toast
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.ChevronRight
import androidx.compose.material.icons.filled.QrCodeScanner
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.suimei.mes.api.ApiException
import com.suimei.mes.api.MesApiClient
import com.suimei.mes.model.*
import com.suimei.mes.ui.components.*
import com.suimei.mes.ui.theme.SuimeiColors
import kotlinx.coroutines.launch
import java.text.SimpleDateFormat
import java.util.*

private val TASK_FILTERS = listOf(
    "ALL" to "All",
    "STARTED" to "Started",
    "PAUSED" to "Paused",
    "QC_PENDING" to "QC pending",
    "COMPLETED" to "Completed"
)

/**
 * 1.5 Tasks Screen
 */
@Composable
fun TasksScreen(
    api: MesApiClient,
    token: String,
    user: UserView,
    permissions: PermissionView,
    features: FeatureAvailability,
    selectedFilter: String,
    onFilterChange: (String) -> Unit,
    onOpenDetail: (String) -> Unit,
    onOpenScanShortcut: (List<TaskCardView>) -> Unit,
    onBusinessDateUpdate: (String) -> Unit,
    onAuthExpired: (String) -> Unit,
    onStationRequired: (String) -> Unit,
    onHealthCheck: () -> Unit
) {
    var tasks by remember { mutableStateOf<List<TaskCardView>>(emptyList()) }
    var loading by remember { mutableStateOf(true) }
    var errorMsg by remember { mutableStateOf<String?>(null) }
    var lastRefresh by remember { mutableStateOf("--:--") }
    val scope = rememberCoroutineScope()
    val context = LocalContext.current
    val timeFmt = remember { SimpleDateFormat("HH:mm:ss", Locale.US) }

    fun loadTasks(filter: String = selectedFilter) {
        scope.launch {
            loading = true
            errorMsg = null
            try {
                val resp = api.getTasks(token, status = if (filter == "ALL") null else filter)
                tasks = resp.items
                if (resp.businessDate.isNotBlank()) onBusinessDateUpdate(resp.businessDate)
                lastRefresh = timeFmt.format(Date())
                onHealthCheck()
            } catch (e: ApiException) {
                when (e.statusCode) {
                    401 -> onAuthExpired(e.message)
                    428 -> onStationRequired(e.message)
                    else -> {
                        errorMsg = e.message // Keep previously loaded cards on failure!
                        onHealthCheck()
                    }
                }
            } finally {
                loading = false
            }
        }
    }

    LaunchedEffect(selectedFilter) { loadTasks(selectedFilter) }

    // Summary card calculation (excludes CANCELLED; sums API planned & reported quantities)
    val nonCancelled = tasks.filter { !it.status.equals("CANCELLED", ignoreCase = true) }
    val totalPlanned = nonCancelled.sumOf { it.plannedQty }
    val totalReported = nonCancelled.sumOf { it.reportedQty }
    val totalRemaining = maxOf(0.0, totalPlanned - totalReported)
    val overallPct = if (totalPlanned > 0.0) minOf(100.0, (totalReported / totalPlanned) * 100.0) else 0.0

    Column(modifier = Modifier.fillMaxSize().background(SuimeiColors.SurfaceBg)) {
        // Scope & Refresh bar
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .background(Color.White)
                .padding(horizontal = 14.dp, vertical = 8.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.SpaceBetween
        ) {
            Text(
                text = "${user.workshop} · ${user.line}",
                style = MaterialTheme.typography.bodyMedium,
                fontWeight = FontWeight.Bold,
                modifier = Modifier.weight(1f)
            )
            Text("Updated $lastRefresh", style = MaterialTheme.typography.bodySmall)
            IconButton(onClick = { loadTasks(selectedFilter) }, modifier = Modifier.size(32.dp)) {
                Icon(Icons.Default.Refresh, contentDescription = "Refresh", tint = SuimeiColors.MainBlue)
            }
        }

        // Status filter chips
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .horizontalScroll(rememberScrollState())
                .padding(horizontal = 12.dp, vertical = 6.dp),
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            TASK_FILTERS.forEach { (code, label) ->
                FilterChip(
                    selected = selectedFilter == code,
                    onClick = { onFilterChange(code) },
                    label = { Text(label, fontSize = 12.sp) },
                    colors = FilterChipDefaults.filterChipColors(
                        selectedContainerColor = SuimeiColors.MainBlue,
                        selectedLabelColor = Color.White
                    )
                )
            }
        }

        if (!errorMsg.isNullOrBlank()) {
            ErrorBanner(message = errorMsg!!, onRetry = { loadTasks(selectedFilter) })
        }

        LazyColumn(
            modifier = Modifier.weight(1f),
            contentPadding = PaddingValues(horizontal = 12.dp, vertical = 6.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp)
        ) {
            // Summary Card
            item {
                Card(
                    modifier = Modifier.fillMaxWidth(),
                    colors = CardDefaults.cardColors(containerColor = Color.White),
                    border = BorderStroke(1.dp, SuimeiColors.BorderLight),
                    shape = RoundedCornerShape(12.dp)
                ) {
                    Column(modifier = Modifier.padding(14.dp)) {
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.SpaceBetween
                        ) {
                            SummaryMetric("Planned", fmtQty(totalPlanned), "pieces")
                            SummaryMetric("Reported", fmtQty(totalReported), "pieces", SuimeiColors.MainBlue)
                            SummaryMetric("Remaining", fmtQty(totalRemaining), "pieces", SuimeiColors.MainOrange)
                        }
                        Spacer(Modifier.height(10.dp))
                        LinearProgressIndicator(
                            progress = { (overallPct / 100.0).toFloat() },
                            modifier = Modifier.fillMaxWidth().height(8.dp),
                            color = SuimeiColors.MainBlue,
                            trackColor = Color(0xFFE2E8F0)
                        )
                        Spacer(Modifier.height(6.dp))
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.SpaceBetween
                        ) {
                            Text("Overall progress: ${"%.1f".format(overallPct)}%", style = MaterialTheme.typography.bodySmall)
                            Text("${nonCancelled.size} orders", style = MaterialTheme.typography.bodySmall, fontWeight = FontWeight.Bold)
                        }
                    }
                }
            }

            // Work orders header + Operator Scan & report shortcut
            item {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text("Work orders", style = MaterialTheme.typography.titleMedium)
                    if (permissions.canScanReport && features.scanReport) {
                        Button(
                            onClick = {
                                val started = tasks.any { it.status.equals("STARTED", ignoreCase = true) }
                                if (!started) {
                                    Toast.makeText(
                                        context,
                                        "No work order is currently in production. Open a Released order to start it.",
                                        Toast.LENGTH_LONG
                                    ).show()
                                }
                                onOpenScanShortcut(tasks)
                            },
                            colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.MainOrange),
                            contentPadding = PaddingValues(horizontal = 12.dp, vertical = 6.dp),
                            shape = RoundedCornerShape(8.dp)
                        ) {
                            Icon(Icons.Default.QrCodeScanner, contentDescription = null, modifier = Modifier.size(16.dp))
                            Spacer(Modifier.width(6.dp))
                            Text("Scan & report", fontSize = 12.sp, fontWeight = FontWeight.Bold)
                        }
                    }
                }
            }

            if (loading && tasks.isEmpty()) {
                item { LoadingStateBox("Loading work orders...") }
            } else if (!loading && tasks.isEmpty()) {
                item { EmptyStateBox("No work orders", "No work orders match the current filter.") }
            } else {
                items(tasks, key = { it.taskNo }) { card ->
                    WorkOrderCard(card = card, onClick = { onOpenDetail(card.taskNo) })
                }
            }
        }
    }
}

@Composable
private fun SummaryMetric(label: String, value: String, unit: String, valueColor: Color = SuimeiColors.DarkPurple) {
    Column {
        Text(label, style = MaterialTheme.typography.bodySmall)
        Text(value, fontSize = 18.sp, fontWeight = FontWeight.Bold, color = valueColor)
        Text(unit, fontSize = 11.sp, color = SuimeiColors.TextSecondary)
    }
}

@Composable
private fun WorkOrderCard(card: TaskCardView, onClick: () -> Unit) {
    Card(
        modifier = Modifier
            .fillMaxWidth()
            .clickable(onClick = onClick),
        colors = CardDefaults.cardColors(containerColor = Color.White),
        border = BorderStroke(1.dp, SuimeiColors.BorderLight),
        shape = RoundedCornerShape(12.dp)
    ) {
        Column(modifier = Modifier.padding(14.dp)) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Text(card.taskNo, fontWeight = FontWeight.Bold, fontSize = 15.sp, color = SuimeiColors.DarkPurple)
                StatusPill(taskStatusLabel(card.status), taskStatusColor(card.status))
            }
            Spacer(Modifier.height(4.dp))
            Text("${card.productName} · ${card.productCode}", style = MaterialTheme.typography.bodyMedium)
            Spacer(Modifier.height(4.dp))
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text("${card.line} · Plan ${card.startTime} - ${card.endTime}", style = MaterialTheme.typography.bodySmall)
                    if (card.crossDay) {
                        Spacer(Modifier.width(6.dp))
                        StatusPill("+1 day", SuimeiColors.MainYellow, SuimeiColors.DarkGold)
                    }
                }
                Text("${card.batchCount} batches", style = MaterialTheme.typography.bodySmall)
            }
            Spacer(Modifier.height(10.dp))
            // Directly display API values — NEVER recompute remainingQty or progressPercent on client
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween
            ) {
                SummaryMetric("Planned", fmtQty(card.plannedQty), "pieces")
                SummaryMetric("Reported", fmtQty(card.reportedQty), "pieces", SuimeiColors.MainBlue)
                SummaryMetric("Remaining", fmtQty(card.remainingQty), "pieces", SuimeiColors.MainOrange)
            }
            Spacer(Modifier.height(8.dp))
            Row(verticalAlignment = Alignment.CenterVertically) {
                LinearProgressIndicator(
                    progress = { (card.progressPercent / 100.0).toFloat().coerceIn(0f, 1f) },
                    modifier = Modifier.weight(1f).height(6.dp),
                    color = taskStatusColor(card.status),
                    trackColor = Color(0xFFE2E8F0)
                )
                Spacer(Modifier.width(8.dp))
                Text("${"%.1f".format(card.progressPercent)}%", fontSize = 12.sp, fontWeight = FontWeight.Bold)
                Icon(Icons.Default.ChevronRight, contentDescription = null, tint = SuimeiColors.TextSecondary)
            }
        }
    }
}

/**
 * 1.6 Work Order Detail Screen
 */
@Composable
fun WorkOrderDetailScreen(
    api: MesApiClient,
    token: String,
    taskNo: String,
    permissions: PermissionView,
    features: FeatureAvailability,
    reloadSignal: Int,
    onBack: () -> Unit,
    onOpenScanReport: (TaskDetailView) -> Unit,
    onOpenQcEntry: (TaskDetailView) -> Unit,
    onOpenMaterials: (String) -> Unit,
    onOpenExceptions: (String) -> Unit,
    onAuthExpired: (String) -> Unit,
    onHealthCheck: () -> Unit
) {
    var detail by remember { mutableStateOf<TaskDetailView?>(null) }
    var loading by remember { mutableStateOf(true) }
    var actionBusy by remember { mutableStateOf(false) }
    var errorMsg by remember { mutableStateOf<String?>(null) }
    var selectedTab by remember { mutableStateOf(0) } // 0=Operations, 1=Batches, 2=Materials, 3=Reports
    var confirmAction by remember { mutableStateOf<String?>(null) } // "start" | "pause" | "resume"
    val scope = rememberCoroutineScope()
    val context = LocalContext.current

    fun loadDetail() {
        scope.launch {
            loading = true
            errorMsg = null
            try {
                detail = api.getTaskDetail(token, taskNo)
                onHealthCheck()
            } catch (e: ApiException) {
                if (e.statusCode == 401) onAuthExpired(e.message) else errorMsg = e.message
                onHealthCheck()
            } finally {
                loading = false
            }
        }
    }

    LaunchedEffect(taskNo, reloadSignal) { loadDetail() }

    // Confirmation dialog before Start / Pause / Resume
    confirmAction?.let { act ->
        val actionTitle = when (act) {
            "start" -> "Start production"
            "pause" -> "Pause order"
            else -> "Resume production"
        }
        AlertDialog(
            onDismissRequest = { confirmAction = null },
            title = { Text(actionTitle) },
            text = { Text("Confirm $actionTitle for work order $taskNo?") },
            confirmButton = {
                Button(
                    onClick = {
                        confirmAction = null
                        scope.launch {
                            actionBusy = true
                            errorMsg = null
                            try {
                                val res = when (act) {
                                    "start" -> api.startTask(token, taskNo)
                                    "pause" -> api.pauseTask(token, taskNo)
                                    else -> api.resumeTask(token, taskNo)
                                }
                                detail = res.task
                                Toast.makeText(context, res.message.ifBlank { "$actionTitle succeeded." }, Toast.LENGTH_SHORT).show()
                            } catch (e: ApiException) {
                                if (e.statusCode == 401) onAuthExpired(e.message)
                                else {
                                    errorMsg = e.message
                                    loadDetail() // Reload on conflict or failure
                                }
                                onHealthCheck()
                            } finally {
                                actionBusy = false
                            }
                        }
                    },
                    colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.MainBlue)
                ) { Text("Confirm") }
            },
            dismissButton = {
                TextButton(onClick = { confirmAction = null }) { Text("Cancel") }
            }
        )
    }

    Column(modifier = Modifier.fillMaxSize().background(SuimeiColors.SurfaceBg)) {
        // Back row
        Row(
            modifier = Modifier.fillMaxWidth().background(Color.White).padding(horizontal = 8.dp, vertical = 4.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.SpaceBetween
        ) {
            TextButton(onClick = onBack) {
                Text("< Back to tasks", color = SuimeiColors.MainBlue, fontWeight = FontWeight.Bold)
            }
            IconButton(onClick = { loadDetail() }) {
                Icon(Icons.Default.Refresh, contentDescription = "Reload", tint = SuimeiColors.MainBlue)
            }
        }

        if (!errorMsg.isNullOrBlank()) {
            ErrorBanner(message = errorMsg!!, onRetry = { loadDetail() })
        }

        val d = detail
        if (loading && d == null) {
            LoadingStateBox("Loading work order detail...")
            return
        }
        if (d == null) {
            EmptyStateBox("Work order unavailable", "Could not load details for $taskNo.")
            return
        }

        val t = d.task
        LazyColumn(
            modifier = Modifier.weight(1f),
            contentPadding = PaddingValues(12.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp)
        ) {
            // Header & Server-calculated Quantity Panel
            item {
                Card(
                    modifier = Modifier.fillMaxWidth(),
                    colors = CardDefaults.cardColors(containerColor = Color.White),
                    border = BorderStroke(1.dp, SuimeiColors.BorderLight),
                    shape = RoundedCornerShape(12.dp)
                ) {
                    Column(modifier = Modifier.padding(14.dp)) {
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Text(t.taskNo, style = MaterialTheme.typography.titleLarge)
                            StatusPill(taskStatusLabel(t.status), taskStatusColor(t.status))
                        }
                        Text("${t.productName} (${t.productCode})", style = MaterialTheme.typography.bodyMedium)
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Text("${t.line} · ${t.batchCount} batches · ${t.startTime} - ${t.endTime}", style = MaterialTheme.typography.bodySmall)
                            if (t.crossDay) {
                                Spacer(Modifier.width(6.dp))
                                StatusPill("+1 day", SuimeiColors.MainYellow, SuimeiColors.DarkGold)
                            }
                        }

                        HorizontalDivider(modifier = Modifier.padding(vertical = 10.dp))

                        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                            SummaryMetric("Planned", fmtQty(t.plannedQty), "pcs")
                            SummaryMetric("Good", fmtQty(t.goodQty), "pcs", SuimeiColors.DarkGreen)
                            SummaryMetric("Rework", fmtQty(t.reworkQty), "pcs", SuimeiColors.MainOrange)
                        }
                        Spacer(Modifier.height(8.dp))
                        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                            SummaryMetric("Scrap", fmtQty(t.scrapQty), "pcs", SuimeiColors.OfflineRed)
                            SummaryMetric("Remaining", fmtQty(t.remainingQty), "pcs", SuimeiColors.MainBlue)
                            SummaryMetric("Progress", "${"%.1f".format(t.progressPercent)}%", "server")
                        }
                        Spacer(Modifier.height(6.dp))
                        Text(
                            "Quantities and progress are calculated by the server (read-only).",
                            fontSize = 11.sp,
                            color = SuimeiColors.TextSecondary
                        )

                        Spacer(Modifier.height(12.dp))

                        // Status & Permission-driven Action Row
                        val st = t.status.uppercase()
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.spacedBy(8.dp)
                        ) {
                            if (st == "RELEASED" && permissions.canStartPauseTask) {
                                Button(
                                    onClick = { confirmAction = "start" },
                                    enabled = !actionBusy,
                                    colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.MainBlue),
                                    modifier = Modifier.weight(1f)
                                ) { Text("Start production") }
                            }
                            if (st == "STARTED" && permissions.canScanReport && features.scanReport) {
                                Button(
                                    onClick = { onOpenScanReport(d) },
                                    enabled = !actionBusy,
                                    colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.MainOrange),
                                    modifier = Modifier.weight(1f)
                                ) { Text("Scan & report") }
                            }
                            if (st == "STARTED" && permissions.canStartPauseTask) {
                                OutlinedButton(
                                    onClick = { confirmAction = "pause" },
                                    enabled = !actionBusy,
                                    border = BorderStroke(1.dp, SuimeiColors.MainOrange),
                                    modifier = Modifier.weight(1f)
                                ) { Text("Pause order", color = SuimeiColors.MainOrange) }
                            }
                            if (st == "PAUSED" && permissions.canStartPauseTask) {
                                Button(
                                    onClick = { confirmAction = "resume" },
                                    enabled = !actionBusy,
                                    colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.MainBlue),
                                    modifier = Modifier.weight(1f)
                                ) { Text("Resume production") }
                            }
                            if (st == "QC_PENDING" && permissions.canQcEntry && features.qcEntry) {
                                Button(
                                    onClick = { onOpenQcEntry(d) },
                                    enabled = !actionBusy,
                                    colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.LightBlue),
                                    modifier = Modifier.weight(1f)
                                ) { Text("QC entry") }
                            }
                        }

                        if (st == "QC_PENDING") {
                            Spacer(Modifier.height(6.dp))
                            Text(
                                "Production reporting is closed; this work order is waiting for the QC verdict.",
                                fontSize = 12.sp,
                                color = SuimeiColors.DarkBlue
                            )
                        } else if (st == "COMPLETED" || st == "CANCELLED") {
                            Spacer(Modifier.height(6.dp))
                            Text(
                                "This work order is $st and read-only.",
                                fontSize = 12.sp,
                                color = SuimeiColors.TextSecondary
                            )
                        }

                        // Related screen quick links (from API relatedScreens)
                        if (d.relatedScreens.isNotEmpty()) {
                            Spacer(Modifier.height(8.dp))
                            Row(
                                modifier = Modifier.horizontalScroll(rememberScrollState()),
                                horizontalArrangement = Arrangement.spacedBy(8.dp)
                            ) {
                                d.relatedScreens.forEach { link ->
                                    when (link.screen) {
                                        "materials" -> if (permissions.canRequestMaterial) {
                                            AssistChip(onClick = { onOpenMaterials(t.taskNo) }, label = { Text(link.label.ifBlank { "Materials" }) })
                                        }
                                        "exceptions" -> if (permissions.canCreateException) {
                                            AssistChip(onClick = { onOpenExceptions(t.taskNo) }, label = { Text(link.label.ifBlank { "Exceptions" }) })
                                        }
                                        "report" -> if (permissions.canScanReport && st == "STARTED") {
                                            AssistChip(onClick = { onOpenScanReport(d) }, label = { Text(link.label.ifBlank { "Scan & report" }) })
                                        }
                                        "qc" -> if (permissions.canQcEntry && (st == "STARTED" || st == "QC_PENDING")) {
                                            AssistChip(onClick = { onOpenQcEntry(d) }, label = { Text(link.label.ifBlank { "QC entry" }) })
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }

            // 4 Tabs (switching does NOT reload the whole work order)
            item {
                val tabs = listOf("Operations", "Batches", "Materials", "Reports")
                TabRow(
                    selectedTabIndex = selectedTab,
                    containerColor = Color.White,
                    contentColor = SuimeiColors.MainBlue
                ) {
                    tabs.forEachIndexed { idx, label ->
                        Tab(
                            selected = selectedTab == idx,
                            onClick = { selectedTab = idx },
                            text = {
                                Text(
                                    label,
                                    fontSize = 12.sp,
                                    fontWeight = if (selectedTab == idx) FontWeight.Bold else FontWeight.Normal
                                )
                            }
                        )
                    }
                }
            }

            when (selectedTab) {
                0 -> {
                    if (d.operations.isEmpty()) {
                        item { EmptyStateBox("No operations") }
                    } else {
                        items(d.operations) { op ->
                            val pct = if (op.plannedQty > 0) minOf(100.0, op.completedQty / op.plannedQty * 100.0) else 0.0
                            Card(
                                modifier = Modifier.fillMaxWidth(),
                                colors = CardDefaults.cardColors(containerColor = Color.White),
                                border = BorderStroke(1.dp, SuimeiColors.BorderLight)
                            ) {
                                Column(modifier = Modifier.padding(12.dp)) {
                                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                                        Text("${op.seq}  ${op.name}", fontWeight = FontWeight.Bold, fontSize = 14.sp)
                                        StatusPill(op.status, SuimeiColors.DarkBlue)
                                    }
                                    Text("Station: ${op.stationCode}", style = MaterialTheme.typography.bodySmall)
                                    Spacer(Modifier.height(6.dp))
                                    LinearProgressIndicator(
                                        progress = { (pct / 100.0).toFloat() },
                                        modifier = Modifier.fillMaxWidth().height(6.dp),
                                        color = SuimeiColors.MainBlue
                                    )
                                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                                        Text("${fmtQty(op.completedQty)} / ${fmtQty(op.plannedQty)} pcs", style = MaterialTheme.typography.bodySmall)
                                        Text("${"%.1f".format(pct)}%", style = MaterialTheme.typography.bodySmall, fontWeight = FontWeight.Bold)
                                    }
                                }
                            }
                        }
                    }
                }
                1 -> {
                    if (d.batches.isEmpty()) {
                        item { EmptyStateBox("No batches") }
                    } else {
                        items(d.batches) { b ->
                            Card(
                                modifier = Modifier.fillMaxWidth(),
                                colors = CardDefaults.cardColors(containerColor = Color.White),
                                border = BorderStroke(1.dp, SuimeiColors.BorderLight)
                            ) {
                                Column(modifier = Modifier.padding(12.dp)) {
                                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                                        Text(b.batchNo, fontWeight = FontWeight.Bold, fontSize = 14.sp)
                                        StatusPill(b.status, SuimeiColors.MainBlue)
                                    }
                                    Spacer(Modifier.height(6.dp))
                                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                                        Text("Plan: ${fmtQty(b.plannedQty)}", style = MaterialTheme.typography.bodySmall)
                                        Text("Good: ${fmtQty(b.goodQty)}", style = MaterialTheme.typography.bodySmall, color = SuimeiColors.DarkGreen)
                                        Text("Rework: ${fmtQty(b.reworkQty)}", style = MaterialTheme.typography.bodySmall, color = SuimeiColors.MainOrange)
                                        Text("Scrap: ${fmtQty(b.scrapQty)}", style = MaterialTheme.typography.bodySmall, color = SuimeiColors.OfflineRed)
                                    }
                                    Spacer(Modifier.height(4.dp))
                                    Text(
                                        "Available: ${fmtQty(b.availableQty())} pcs",
                                        fontSize = 12.sp,
                                        fontWeight = FontWeight.Bold,
                                        color = SuimeiColors.MainBlue
                                    )
                                }
                            }
                        }
                    }
                }
                2 -> {
                    if (permissions.canRequestMaterial) {
                        item {
                            Button(
                                onClick = { onOpenMaterials(t.taskNo) },
                                colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.MainBlue),
                                modifier = Modifier.fillMaxWidth()
                            ) {
                                Text("Open material call")
                            }
                        }
                    }
                    if (d.materialProgress.isEmpty()) {
                        item { EmptyStateBox("No material requirements") }
                    } else {
                        items(d.materialProgress) { m ->
                            Card(
                                modifier = Modifier.fillMaxWidth(),
                                colors = CardDefaults.cardColors(containerColor = Color.White),
                                border = BorderStroke(1.dp, SuimeiColors.BorderLight)
                            ) {
                                Column(modifier = Modifier.padding(12.dp)) {
                                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                                        Text("${m.materialCode} · ${m.materialName}", fontWeight = FontWeight.Bold, fontSize = 13.sp, modifier = Modifier.weight(1f))
                                        Text("${"%.0f".format(m.issuedPercent)}%", fontWeight = FontWeight.Bold, color = SuimeiColors.MainBlue)
                                    }
                                    Spacer(Modifier.height(4.dp))
                                    LinearProgressIndicator(
                                        progress = { (m.issuedPercent / 100.0).toFloat().coerceIn(0f, 1f) },
                                        modifier = Modifier.fillMaxWidth().height(6.dp),
                                        color = if (m.pendingQty <= 0) SuimeiColors.DarkGreen else SuimeiColors.MainOrange
                                    )
                                    Spacer(Modifier.height(4.dp))
                                    Text(
                                        "Required ${fmtQty(m.requiredQty)} ${m.unit} · Issued ${fmtQty(m.issuedQty)} · Pending ${fmtQty(m.pendingQty)}",
                                        style = MaterialTheme.typography.bodySmall
                                    )
                                }
                            }
                        }
                    }
                }
                3 -> {
                    if (d.recentReports.isEmpty()) {
                        item { EmptyStateBox("No work reports yet") }
                    } else {
                        items(d.recentReports) { r ->
                            Card(
                                modifier = Modifier.fillMaxWidth(),
                                colors = CardDefaults.cardColors(
                                    containerColor = if (r.reversed || r.state == "REVERSAL") Color(0xFFF3F4F6) else Color.White
                                ),
                                border = BorderStroke(1.dp, SuimeiColors.BorderLight)
                            ) {
                                Column(modifier = Modifier.padding(12.dp)) {
                                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                                        Text(r.reportNo, fontWeight = FontWeight.Bold, fontSize = 13.sp)
                                        StatusPill(r.state, if (r.reversed || r.state == "REVERSAL") SuimeiColors.StatusClosedGrey else SuimeiColors.MainBlue)
                                    }
                                    Text("${r.batchNo} · ${r.operation} · ${r.reportedBy}", style = MaterialTheme.typography.bodySmall)
                                    Text(
                                        "Good ${fmtQty(r.goodQty)} · Rework ${fmtQty(r.reworkQty)} · Scrap ${fmtQty(r.scrapQty)}",
                                        style = MaterialTheme.typography.bodyMedium,
                                        fontWeight = FontWeight.Bold
                                    )
                                    Text(
                                        "Reported: ${r.reportedAt} · Business date: ${fmtDateOnly(r.businessDate)}",
                                        style = MaterialTheme.typography.bodySmall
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
