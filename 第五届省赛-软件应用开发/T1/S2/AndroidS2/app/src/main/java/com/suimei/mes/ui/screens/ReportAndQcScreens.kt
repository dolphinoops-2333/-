package com.suimei.mes.ui.screens

import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.CheckCircle
import androidx.compose.material.icons.filled.Delete
import androidx.compose.material.icons.filled.QrCodeScanner
import androidx.compose.material.icons.filled.Warning
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.suimei.mes.api.ApiException
import com.suimei.mes.api.MesApiClient
import com.suimei.mes.model.*
import com.suimei.mes.ui.components.*
import com.suimei.mes.ui.theme.SuimeiColors
import kotlinx.coroutines.launch
import java.util.UUID

/**
 * 1.7 Scan and Report Screen
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ScanAndReportScreen(
    api: MesApiClient,
    token: String,
    boundStationCode: String?,
    lockedTaskNo: String?, // non-null when opened from Work Order Detail (read-only WO)
    availableTasks: List<TaskCardView>,
    onBack: (reloadParent: Boolean) -> Unit,
    onAuthExpired: (String) -> Unit,
    onHealthCheck: () -> Unit
) {
    val scope = rememberCoroutineScope()
    val context = LocalContext.current

    var selectedTaskNo by remember {
        mutableStateOf(
            lockedTaskNo
                ?: availableTasks.firstOrNull { it.status.equals("STARTED", ignoreCase = true) }?.taskNo
                ?: availableTasks.firstOrNull()?.taskNo
                ?: ""
        )
    }
    var detail by remember { mutableStateOf<TaskDetailView?>(null) }
    var loading by remember { mutableStateOf(false) }
    var submitting by remember { mutableStateOf(false) }
    var errorMsg by remember { mutableStateOf<String?>(null) }

    var selectedBatchNo by remember { mutableStateOf("") }
    var stationInput by remember { mutableStateOf(boundStationCode ?: "") }
    var selectedOperation by remember { mutableStateOf("") }
    var goodText by remember { mutableStateOf("0") }
    var reworkText by remember { mutableStateOf("0") }
    var scrapText by remember { mutableStateOf("0") }

    // Same idempotency key is reused across timeout retries; new key only on new report
    var idempotencyKey by remember { mutableStateOf(UUID.randomUUID().toString()) }
    var resultPanel by remember { mutableStateOf<WorkReportResult?>(null) }
    var pendingScanPurpose by remember { mutableStateOf("work-order") }

    fun loadTask(tNo: String) {
        if (tNo.isBlank()) return
        scope.launch {
            loading = true
            errorMsg = null
            try {
                val d = api.getTaskDetail(token, tNo)
                detail = d
                // Preselect first open batch (available > 0) or first batch
                if (selectedBatchNo.isBlank() || d.batches.none { it.batchNo == selectedBatchNo }) {
                    selectedBatchNo = d.batches.firstOrNull { it.availableQty() > 0 }?.batchNo
                        ?: d.batches.firstOrNull()?.batchNo
                        ?: ""
                }
                if (selectedOperation.isBlank() || d.operations.none { it.name == selectedOperation }) {
                    selectedOperation = d.operations.firstOrNull { !it.status.equals("Completed", ignoreCase = true) }?.name
                        ?: d.operations.firstOrNull()?.name
                        ?: ""
                }
                onHealthCheck()
            } catch (e: ApiException) {
                if (e.statusCode == 401) onAuthExpired(e.message) else errorMsg = e.message
                onHealthCheck()
            } finally {
                loading = false
            }
        }
    }

    LaunchedEffect(selectedTaskNo) { loadTask(selectedTaskNo) }

    val qrPicker = rememberLauncherForActivityResult(ActivityResultContracts.GetContent()) { uri ->
        if (uri == null) return@rememberLauncherForActivityResult
        scope.launch {
            errorMsg = null
            val picked = readImageFromUri(context, uri)
            if (picked == null) {
                errorMsg = "Could not read selected QR image."
                return@launch
            }
            try {
                val res = api.recognizeQr(token, pendingScanPurpose, picked.fileName, picked.mimeType, picked.base64)
                when (pendingScanPurpose) {
                    "work-order" -> {
                        val tNo = res.task?.taskNo ?: res.taskNo ?: res.codeValue
                        selectedTaskNo = tNo
                        loadTask(tNo)
                    }
                    "batch" -> {
                        val bNo = res.batch?.batchNo ?: res.codeValue
                        val tNo = res.taskNo ?: res.batch?.taskNo
                        if (lockedTaskNo == null && !tNo.isNullOrBlank() && tNo != selectedTaskNo) {
                            selectedTaskNo = tNo
                            loadTask(tNo)
                        }
                        selectedBatchNo = bNo
                    }
                    "station" -> {
                        stationInput = (res.station?.stationCode ?: res.codeValue).uppercase()
                    }
                }
                Toast.makeText(context, res.message.ifBlank { "Scanned: ${res.codeValue}" }, Toast.LENGTH_SHORT).show()
            } catch (e: ApiException) {
                if (e.statusCode == 401) onAuthExpired(e.message) else errorMsg = e.message
                onHealthCheck()
            }
        }
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(SuimeiColors.SurfaceBg)
            .verticalScroll(rememberScrollState())
            .padding(14.dp)
    ) {
        TextButton(onClick = { onBack(resultPanel != null) }) {
            Text("< Back", color = SuimeiColors.MainBlue, fontWeight = FontWeight.Bold)
        }

        // Result Panel after successful submission
        val res = resultPanel
        if (res != null) {
            Card(
                modifier = Modifier.fillMaxWidth(),
                colors = CardDefaults.cardColors(containerColor = Color.White),
                border = BorderStroke(1.dp, SuimeiColors.OnlineGreen),
                shape = RoundedCornerShape(14.dp)
            ) {
                Column(modifier = Modifier.padding(18.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                    Icon(Icons.Default.CheckCircle, contentDescription = null, tint = SuimeiColors.OnlineGreen, modifier = Modifier.size(48.dp))
                    Spacer(Modifier.height(8.dp))
                    Text("Report accepted", style = MaterialTheme.typography.headlineMedium, color = SuimeiColors.DarkGreen)
                    Text(res.report.reportNo, fontWeight = FontWeight.Bold, color = SuimeiColors.MainBlue)
                    if (res.idempotentReplay) {
                        Spacer(Modifier.height(4.dp))
                        StatusPill("Report already exists (idempotent replay)", SuimeiColors.MainYellow, SuimeiColors.DarkGold)
                    }
                    if (res.message.isNotBlank()) {
                        Spacer(Modifier.height(6.dp))
                        Text(res.message, style = MaterialTheme.typography.bodySmall)
                    }

                    HorizontalDivider(modifier = Modifier.padding(vertical = 12.dp))

                    ResultRow("Work order", res.task.taskNo)
                    ResultRow("Batch", res.report.batchNo)
                    ResultRow("Operation", res.report.operation)
                    ResultRow("Good", fmtQty(res.report.goodQty))
                    ResultRow("Rework / Scrap", "${fmtQty(res.report.reworkQty)} / ${fmtQty(res.report.scrapQty)}")
                    ResultRow("Order remaining", "${fmtQty(res.task.remainingQty)} pcs")
                    ResultRow("Batch available", "${fmtQty(res.batchAvailableQty)} pcs")

                    Spacer(Modifier.height(16.dp))
                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                        Button(
                            onClick = {
                                // Start new report with fresh idempotency key
                                resultPanel = null
                                idempotencyKey = UUID.randomUUID().toString()
                                goodText = "0"
                                reworkText = "0"
                                scrapText = "0"
                                loadTask(selectedTaskNo)
                            },
                            colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.MainBlue),
                            modifier = Modifier.weight(1f)
                        ) { Text("New report") }
                        OutlinedButton(
                            onClick = { onBack(true) },
                            modifier = Modifier.weight(1f)
                        ) { Text("Back to work order") }
                    }
                }
            }
            return
        }

        Text("Scan & report", style = MaterialTheme.typography.headlineMedium)
        Spacer(Modifier.height(10.dp))

        if (!errorMsg.isNullOrBlank()) {
            ErrorBanner(message = errorMsg!!, onRetry = { loadTask(selectedTaskNo) })
            Spacer(Modifier.height(8.dp))
        }

        // Work order selector (read-only if opened from detail)
        Card(
            modifier = Modifier.fillMaxWidth(),
            colors = CardDefaults.cardColors(containerColor = Color.White),
            border = BorderStroke(1.dp, SuimeiColors.BorderLight)
        ) {
            Column(modifier = Modifier.padding(12.dp)) {
                Text("Work Order", style = MaterialTheme.typography.labelMedium, color = SuimeiColors.TextSecondary)
                Spacer(Modifier.height(4.dp))
                if (lockedTaskNo != null) {
                    Text(lockedTaskNo, fontWeight = FontWeight.Bold, fontSize = 15.sp)
                } else {
                    var woMenuOpen by remember { mutableStateOf(false) }
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        ExposedDropdownMenuBox(
                            expanded = woMenuOpen,
                            onExpandedChange = { woMenuOpen = it },
                            modifier = Modifier.weight(1f)
                        ) {
                            OutlinedTextField(
                                value = selectedTaskNo,
                                onValueChange = {},
                                readOnly = true,
                                modifier = Modifier.menuAnchor(MenuAnchorType.PrimaryNotEditable, enabled = true).fillMaxWidth(),
                                trailingIcon = { ExposedDropdownMenuDefaults.TrailingIcon(expanded = woMenuOpen) }
                            )
                            ExposedDropdownMenu(expanded = woMenuOpen, onDismissRequest = { woMenuOpen = false }) {
                                availableTasks.forEach { t ->
                                    DropdownMenuItem(
                                        text = { Text("${t.taskNo} (${taskStatusLabel(t.status)})") },
                                        onClick = {
                                            woMenuOpen = false
                                            selectedTaskNo = t.taskNo
                                        }
                                    )
                                }
                            }
                        }
                        Spacer(Modifier.width(6.dp))
                        IconButton(onClick = {
                            pendingScanPurpose = "work-order"
                            qrPicker.launch("image/*")
                        }) {
                            Icon(Icons.Default.QrCodeScanner, contentDescription = "Scan WO QR", tint = SuimeiColors.MainBlue)
                        }
                    }
                }

                val t = detail?.task
                if (t != null) {
                    Spacer(Modifier.height(6.dp))
                    Text("${t.productName} (${t.productCode})", style = MaterialTheme.typography.bodyMedium)
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Text("${t.line} · ${taskStatusLabel(t.status)}", style = MaterialTheme.typography.bodySmall)
                        Text("${fmtQty(t.remainingQty)} pcs remaining", fontWeight = FontWeight.Bold, color = SuimeiColors.MainOrange)
                    }
                    if (t.status.equals("PAUSED", ignoreCase = true)) {
                        Spacer(Modifier.height(6.dp))
                        Text(
                            "Warning: This work order is Paused. Resume it from Work Order Detail before reporting.",
                            color = SuimeiColors.OfflineRed,
                            fontSize = 12.sp,
                            fontWeight = FontWeight.Bold
                        )
                    }
                }
            }
        }

        if (loading && detail == null) {
            LoadingStateBox("Loading work order...")
            return
        }

        val d = detail ?: return
        val isStarted = d.task.status.equals("STARTED", ignoreCase = true)

        Spacer(Modifier.height(10.dp))

        // Batch chips + QR scan button
        Card(
            modifier = Modifier.fillMaxWidth(),
            colors = CardDefaults.cardColors(containerColor = Color.White),
            border = BorderStroke(1.dp, SuimeiColors.BorderLight)
        ) {
            Column(modifier = Modifier.padding(12.dp)) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text("Batch", style = MaterialTheme.typography.labelMedium)
                    TextButton(onClick = {
                        pendingScanPurpose = "batch"
                        qrPicker.launch("image/*")
                    }) {
                        Icon(Icons.Default.QrCodeScanner, contentDescription = null, modifier = Modifier.size(16.dp))
                        Spacer(Modifier.width(4.dp))
                        Text("Scan batch")
                    }
                }
                Row(
                    modifier = Modifier.horizontalScroll(rememberScrollState()),
                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    d.batches.forEach { b ->
                        FilterChip(
                            selected = selectedBatchNo == b.batchNo,
                            onClick = { selectedBatchNo = b.batchNo },
                            label = { Text("${b.batchNo} (${fmtQty(b.availableQty())} pcs)") },
                            colors = FilterChipDefaults.filterChipColors(
                                selectedContainerColor = SuimeiColors.MainBlue,
                                selectedLabelColor = Color.White
                            )
                        )
                    }
                }
            }
        }

        Spacer(Modifier.height(10.dp))

        // Station & Operation
        Card(
            modifier = Modifier.fillMaxWidth(),
            colors = CardDefaults.cardColors(containerColor = Color.White),
            border = BorderStroke(1.dp, SuimeiColors.BorderLight)
        ) {
            Column(modifier = Modifier.padding(12.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                OutlinedTextField(
                    value = stationInput,
                    onValueChange = { stationInput = it },
                    label = { Text("Station") },
                    singleLine = true,
                    trailingIcon = {
                        IconButton(onClick = {
                            pendingScanPurpose = "station"
                            qrPicker.launch("image/*")
                        }) {
                            Icon(Icons.Default.QrCodeScanner, contentDescription = "Scan Station", tint = SuimeiColors.MainBlue)
                        }
                    },
                    modifier = Modifier.fillMaxWidth()
                )

                var opMenuOpen by remember { mutableStateOf(false) }
                ExposedDropdownMenuBox(expanded = opMenuOpen, onExpandedChange = { opMenuOpen = it }) {
                    OutlinedTextField(
                        value = selectedOperation,
                        onValueChange = {},
                        readOnly = true,
                        label = { Text("Operation") },
                        trailingIcon = { ExposedDropdownMenuDefaults.TrailingIcon(expanded = opMenuOpen) },
                        modifier = Modifier.menuAnchor(MenuAnchorType.PrimaryNotEditable, enabled = true).fillMaxWidth()
                    )
                    ExposedDropdownMenu(expanded = opMenuOpen, onDismissRequest = { opMenuOpen = false }) {
                        d.operations.forEach { op ->
                            DropdownMenuItem(
                                text = { Text("${op.seq} ${op.name} (${op.status})") },
                                onClick = {
                                    opMenuOpen = false
                                    selectedOperation = op.name
                                }
                            )
                        }
                    }
                }

                // Quantities
                Text("Reported quantities", style = MaterialTheme.typography.labelMedium)
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedTextField(
                        value = goodText,
                        onValueChange = { goodText = it },
                        label = { Text("Good") },
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal),
                        singleLine = true,
                        modifier = Modifier.weight(1f)
                    )
                    OutlinedTextField(
                        value = reworkText,
                        onValueChange = { reworkText = it },
                        label = { Text("Rework") },
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal),
                        singleLine = true,
                        modifier = Modifier.weight(1f)
                    )
                    OutlinedTextField(
                        value = scrapText,
                        onValueChange = { scrapText = it },
                        label = { Text("Scrap") },
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal),
                        singleLine = true,
                        modifier = Modifier.weight(1f)
                    )
                }

                Button(
                    onClick = {
                        val g = goodText.toDoubleOrNull()
                        val r = reworkText.toDoubleOrNull()
                        val s = scrapText.toDoubleOrNull()
                        if (g == null || r == null || s == null || g < 0 || r < 0 || s < 0) {
                            errorMsg = "Quantities must be non-negative numbers."
                            return@Button
                        }
                        val sum = g + r + s
                        if (sum <= 0.0) {
                            errorMsg = "At least one quantity must be greater than zero."
                            return@Button
                        }
                        if (selectedBatchNo.isBlank() || selectedOperation.isBlank()) {
                            errorMsg = "Please select a batch and an operation."
                            return@Button
                        }
                        val selectedBatch = d.batches.firstOrNull { it.batchNo == selectedBatchNo }
                        if (sum > d.task.remainingQty) {
                            errorMsg = "Total quantity (${fmtQty(sum)}) exceeds work order remaining (${fmtQty(d.task.remainingQty)})."
                            return@Button
                        }
                        if (selectedBatch != null && sum > selectedBatch.availableQty()) {
                            errorMsg = "Total quantity (${fmtQty(sum)}) exceeds batch available (${fmtQty(selectedBatch.availableQty())})."
                            return@Button
                        }

                        scope.launch {
                            submitting = true
                            errorMsg = null
                            try {
                                val req = WorkReportRequest(
                                    batchNo = selectedBatchNo,
                                    stationCode = stationInput.trim().uppercase().takeIf { it.isNotBlank() },
                                    operation = selectedOperation,
                                    goodQty = g,
                                    reworkQty = r,
                                    scrapQty = s
                                )
                                val resObj = api.submitReport(token, d.task.taskNo, idempotencyKey, req)
                                resultPanel = resObj
                            } catch (e: ApiException) {
                                if (e.statusCode == 401) onAuthExpired(e.message)
                                else {
                                    errorMsg = e.message
                                    if (e.statusCode == 409 || e.statusCode == 422) {
                                        loadTask(d.task.taskNo)
                                    }
                                }
                                onHealthCheck()
                            } finally {
                                submitting = false
                            }
                        }
                    },
                    enabled = isStarted && !submitting,
                    colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.MainBlue),
                    modifier = Modifier.fillMaxWidth().height(48.dp)
                ) {
                    if (submitting) {
                        CircularProgressIndicator(modifier = Modifier.size(20.dp), color = Color.White, strokeWidth = 2.dp)
                    } else {
                        Text("Submit report", fontWeight = FontWeight.Bold)
                    }
                }
            }
        }
    }
}

@Composable
private fun ResultRow(label: String, value: String) {
    Row(
        modifier = Modifier.fillMaxWidth().padding(vertical = 3.dp),
        horizontalArrangement = Arrangement.SpaceBetween
    ) {
        Text(label, style = MaterialTheme.typography.bodySmall)
        Text(value, style = MaterialTheme.typography.bodyMedium, fontWeight = FontWeight.Bold)
    }
}

/**
 * 1.8 QC Entry Screen
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun QcEntryScreen(
    api: MesApiClient,
    token: String,
    initialTaskNo: String?,
    onBack: (() -> Unit)?,
    onAuthExpired: (String) -> Unit,
    onHealthCheck: () -> Unit
) {
    val scope = rememberCoroutineScope()

    var tasks by remember { mutableStateOf<List<TaskCardView>>(emptyList()) }
    var selectedTaskNo by remember { mutableStateOf(initialTaskNo ?: "") }
    var detail by remember { mutableStateOf<TaskDetailView?>(null) }
    var selectedBatchNo by remember { mutableStateOf("") }
    var selectedType by remember { mutableStateOf("FQC") }
    var defectCategories by remember { mutableStateOf<List<String>>(emptyList()) }
    var defectRows by remember { mutableStateOf<List<QcDefect>>(emptyList()) }
    var history by remember { mutableStateOf<List<QcInspectionRecord>>(emptyList()) }
    var resultRecord by remember { mutableStateOf<QcInspectionRecord?>(null) }
    var idempotencyKey by remember { mutableStateOf(UUID.randomUUID().toString()) }

    var loading by remember { mutableStateOf(true) }
    var submitting by remember { mutableStateOf(false) }
    var errorMsg by remember { mutableStateOf<String?>(null) }

    fun loadTaskAndHistory(tNo: String) {
        if (tNo.isBlank()) return
        scope.launch {
            loading = true
            errorMsg = null
            try {
                val d = api.getTaskDetail(token, tNo)
                detail = d
                if (selectedBatchNo.isBlank() || d.batches.none { it.batchNo == selectedBatchNo }) {
                    selectedBatchNo = d.batches.firstOrNull()?.batchNo ?: ""
                }
                history = api.getQcInspections(token, tNo).items
                onHealthCheck()
            } catch (e: ApiException) {
                if (e.statusCode == 401) onAuthExpired(e.message) else errorMsg = e.message
                onHealthCheck()
            } finally {
                loading = false
            }
        }
    }

    // Load defect categories dictionary from API (never hardcoded!) and task list
    LaunchedEffect(Unit) {
        loading = true
        try {
            defectCategories = api.getQcDefectCategories(token).items
            val taskResp = api.getTasks(token)
            tasks = taskResp.items
            if (selectedTaskNo.isBlank()) {
                selectedTaskNo = tasks.firstOrNull { it.status.equals("QC_PENDING", ignoreCase = true) }?.taskNo
                    ?: tasks.firstOrNull { it.status.equals("STARTED", ignoreCase = true) }?.taskNo
                    ?: tasks.firstOrNull()?.taskNo
                    ?: ""
            }
            if (selectedTaskNo.isNotBlank()) loadTaskAndHistory(selectedTaskNo)
        } catch (e: ApiException) {
            if (e.statusCode == 401) onAuthExpired(e.message) else errorMsg = e.message
            onHealthCheck()
        } finally {
            loading = false
        }
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(SuimeiColors.SurfaceBg)
            .verticalScroll(rememberScrollState())
            .padding(14.dp)
    ) {
        if (onBack != null) {
            TextButton(onClick = onBack) {
                Text("< Back", color = SuimeiColors.MainBlue, fontWeight = FontWeight.Bold)
            }
        }

        // QC Result Panel
        val res = resultRecord
        if (res != null) {
            val isPass = res.verdict.equals("PASS", ignoreCase = true)
            Card(
                modifier = Modifier.fillMaxWidth(),
                colors = CardDefaults.cardColors(containerColor = Color.White),
                border = BorderStroke(1.5.dp, if (isPass) SuimeiColors.OnlineGreen else SuimeiColors.OfflineRed),
                shape = RoundedCornerShape(14.dp)
            ) {
                Column(modifier = Modifier.padding(18.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                    Icon(
                        imageVector = if (isPass) Icons.Default.CheckCircle else Icons.Default.Warning,
                        contentDescription = null,
                        tint = if (isPass) SuimeiColors.OnlineGreen else SuimeiColors.OfflineRed,
                        modifier = Modifier.size(48.dp)
                    )
                    Spacer(Modifier.height(6.dp))
                    Text(
                        text = "${res.verdict} - ${if (res.final) "final" else "not final"}",
                        style = MaterialTheme.typography.headlineMedium,
                        color = if (isPass) SuimeiColors.DarkGreen else SuimeiColors.OfflineRed
                    )
                    Text("${res.inspectionNo} · v${res.version}", fontWeight = FontWeight.Bold, color = SuimeiColors.MainBlue)
                    if (res.idempotentReplay) {
                        StatusPill("Idempotent replay (existing inspection)", SuimeiColors.MainYellow, SuimeiColors.DarkGold)
                    }
                    if (!res.message.isNullOrBlank()) {
                        Spacer(Modifier.height(4.dp))
                        Text(res.message, style = MaterialTheme.typography.bodySmall)
                    }

                    HorizontalDivider(modifier = Modifier.padding(vertical = 10.dp))

                    ResultRow("Work order", res.taskNo)
                    ResultRow("Batch", res.batchNo)
                    ResultRow("Type", res.type)
                    ResultRow("Sample size", "${res.sampleSize} pcs")
                    ResultRow("Acceptance (Ac / Re)", "Ac ${res.accept} / Re ${res.reject}")
                    ResultRow("Defects", "${res.defects.sumOf { it.count }} total (${res.defects.filter { it.severity == "Critical" }.sumOf { it.count }} critical)")
                    ResultRow("Order status", res.orderStatus ?: detail?.task?.status ?: "--")

                    Spacer(Modifier.height(8.dp))
                    Text(
                        text = if (isPass && res.final) "Work order is complete." else "Re-inspection is required.",
                        fontWeight = FontWeight.Bold,
                        color = if (isPass && res.final) SuimeiColors.DarkGreen else SuimeiColors.MainOrange
                    )

                    Spacer(Modifier.height(14.dp))
                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                        Button(
                            onClick = {
                                resultRecord = null
                                idempotencyKey = UUID.randomUUID().toString()
                                defectRows = emptyList()
                                loadTaskAndHistory(selectedTaskNo)
                            },
                            colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.MainBlue),
                            modifier = Modifier.weight(1f)
                        ) { Text(if (isPass) "New inspection" else "Start re-inspection") }

                        if (onBack != null) {
                            OutlinedButton(onClick = onBack, modifier = Modifier.weight(1f)) {
                                Text("Back to tasks")
                            }
                        }
                    }
                }
            }
            return
        }

        Text("QC entry", style = MaterialTheme.typography.headlineMedium)
        Spacer(Modifier.height(8.dp))

        if (!errorMsg.isNullOrBlank()) {
            ErrorBanner(message = errorMsg!!, onRetry = { loadTaskAndHistory(selectedTaskNo) })
            Spacer(Modifier.height(8.dp))
        }

        if (loading && detail == null) {
            LoadingStateBox("Loading QC data...")
            return
        }

        // Work order selector
        Card(
            modifier = Modifier.fillMaxWidth(),
            colors = CardDefaults.cardColors(containerColor = Color.White),
            border = BorderStroke(1.dp, SuimeiColors.BorderLight)
        ) {
            Column(modifier = Modifier.padding(12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                var woExpanded by remember { mutableStateOf(false) }
                ExposedDropdownMenuBox(expanded = woExpanded, onExpandedChange = { woExpanded = it }) {
                    OutlinedTextField(
                        value = selectedTaskNo,
                        onValueChange = {},
                        readOnly = true,
                        label = { Text("Work Order") },
                        trailingIcon = { ExposedDropdownMenuDefaults.TrailingIcon(expanded = woExpanded) },
                        modifier = Modifier.menuAnchor(MenuAnchorType.PrimaryNotEditable, enabled = true).fillMaxWidth()
                    )
                    ExposedDropdownMenu(expanded = woExpanded, onDismissRequest = { woExpanded = false }) {
                        tasks.forEach { t ->
                            DropdownMenuItem(
                                text = { Text("${t.taskNo} · ${t.productName} (${taskStatusLabel(t.status)})") },
                                onClick = {
                                    woExpanded = false
                                    selectedTaskNo = t.taskNo
                                    selectedBatchNo = ""
                                    loadTaskAndHistory(t.taskNo)
                                }
                            )
                        }
                    }
                }

                // Batch chips
                val d = detail
                if (d != null) {
                    Text("Batch", style = MaterialTheme.typography.labelMedium)
                    Row(
                        modifier = Modifier.horizontalScroll(rememberScrollState()),
                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        d.batches.forEach { b ->
                            FilterChip(
                                selected = selectedBatchNo == b.batchNo,
                                onClick = { selectedBatchNo = b.batchNo },
                                label = { Text("${b.batchNo} (${fmtQty(b.plannedQty)} pcs)") },
                                colors = FilterChipDefaults.filterChipColors(
                                    selectedContainerColor = SuimeiColors.MainBlue,
                                    selectedLabelColor = Color.White
                                )
                            )
                        }
                    }

                    // Inspection Type chips: IPQC, FQC, IQC
                    Text("Inspection Type", style = MaterialTheme.typography.labelMedium)
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        listOf("IPQC", "FQC", "IQC").forEach { tp ->
                            FilterChip(
                                selected = selectedType == tp,
                                onClick = { selectedType = tp },
                                label = { Text(tp) },
                                colors = FilterChipDefaults.filterChipColors(
                                    selectedContainerColor = SuimeiColors.MainOrange,
                                    selectedLabelColor = Color.White
                                )
                            )
                        }
                    }

                    // API info summary (NO sample size / Ac / Re inputs!)
                    val curBatch = d.batches.firstOrNull { it.batchNo == selectedBatchNo }
                    Surface(color = SuimeiColors.SurfaceBg, shape = RoundedCornerShape(8.dp), modifier = Modifier.fillMaxWidth()) {
                        Column(modifier = Modifier.padding(10.dp)) {
                            ResultRow("Work order", d.task.taskNo)
                            ResultRow("Product", d.task.productName)
                            ResultRow("Batch", selectedBatchNo.ifBlank { "--" })
                            ResultRow("Lot size", "${fmtQty(curBatch?.plannedQty ?: d.task.plannedQty)} pcs")
                        }
                    }
                }
            }
        }

        Spacer(Modifier.height(10.dp))

        // Defect record rows (0 or more; clean sample allowed)
        Card(
            modifier = Modifier.fillMaxWidth(),
            colors = CardDefaults.cardColors(containerColor = Color.White),
            border = BorderStroke(1.dp, SuimeiColors.BorderLight)
        ) {
            Column(modifier = Modifier.padding(12.dp)) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text("Defect records (${defectRows.size})", style = MaterialTheme.typography.titleMedium)
                    TextButton(onClick = {
                        val defaultCat = defectCategories.firstOrNull() ?: "Bottle Scratch"
                        defectRows = defectRows + QcDefect(category = defaultCat, severity = "Minor", count = 1)
                    }) {
                        Icon(Icons.Default.Add, contentDescription = null, modifier = Modifier.size(16.dp))
                        Spacer(Modifier.width(4.dp))
                        Text("Add defect")
                    }
                }

                if (defectRows.isEmpty()) {
                    Text("No defects added (clean sample may be submitted directly).", style = MaterialTheme.typography.bodySmall)
                } else {
                    defectRows.forEachIndexed { idx, row ->
                        DefectRowEditor(
                            defect = row,
                            categories = defectCategories,
                            onChange = { updated ->
                                defectRows = defectRows.toMutableList().also { it[idx] = updated }
                            },
                            onRemove = {
                                defectRows = defectRows.toMutableList().also { it.removeAt(idx) }
                            }
                        )
                        if (idx < defectRows.lastIndex) HorizontalDivider(modifier = Modifier.padding(vertical = 6.dp))
                    }
                }

                Spacer(Modifier.height(12.dp))
                Button(
                    onClick = {
                        if (selectedTaskNo.isBlank() || selectedBatchNo.isBlank()) {
                            errorMsg = "Please select a work order and batch."
                            return@Button
                        }
                        if (defectRows.any { it.count <= 0 }) {
                            errorMsg = "Every defect count must be greater than 0."
                            return@Button
                        }
                        scope.launch {
                            submitting = true
                            errorMsg = null
                            try {
                                val resObj = api.submitQcInspection(
                                    token,
                                    selectedTaskNo,
                                    idempotencyKey,
                                    QcInspectionRequest(selectedBatchNo, selectedType, defectRows)
                                )
                                resultRecord = resObj
                                history = api.getQcInspections(token, selectedTaskNo).items
                            } catch (e: ApiException) {
                                if (e.statusCode == 401) onAuthExpired(e.message)
                                else {
                                    errorMsg = e.message
                                    loadTaskAndHistory(selectedTaskNo)
                                }
                                onHealthCheck()
                            } finally {
                                submitting = false
                            }
                        }
                    },
                    enabled = !submitting && selectedBatchNo.isNotBlank(),
                    colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.MainBlue),
                    modifier = Modifier.fillMaxWidth().height(48.dp)
                ) {
                    if (submitting) {
                        CircularProgressIndicator(modifier = Modifier.size(20.dp), color = Color.White, strokeWidth = 2.dp)
                    } else {
                        Text("Submit inspection", fontWeight = FontWeight.Bold)
                    }
                }
            }
        }

        Spacer(Modifier.height(12.dp))

        // Inspection Version History
        Text("Version history", style = MaterialTheme.typography.titleMedium)
        Spacer(Modifier.height(6.dp))
        val batchHistory = history.filter { selectedBatchNo.isBlank() || it.batchNo == selectedBatchNo }
        if (batchHistory.isEmpty()) {
            EmptyStateBox("No inspection history", "Submitted inspections and re-inspections appear here.")
        } else {
            batchHistory.forEach { rec ->
                val pass = rec.verdict.equals("PASS", ignoreCase = true)
                Card(
                    modifier = Modifier.fillMaxWidth().padding(bottom = 8.dp),
                    colors = CardDefaults.cardColors(containerColor = Color.White),
                    border = BorderStroke(1.dp, SuimeiColors.BorderLight)
                ) {
                    Column(modifier = Modifier.padding(12.dp)) {
                        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                            Text(
                                "v${rec.version} · ${rec.verdict} · ${if (rec.final) "final" else "not final"}",
                                fontWeight = FontWeight.Bold,
                                color = if (pass) SuimeiColors.DarkGreen else SuimeiColors.OfflineRed
                            )
                            StatusPill(rec.type, SuimeiColors.DarkBlue)
                        }
                        val totalDef = rec.defects.sumOf { it.count }
                        val critDef = rec.defects.filter { it.severity == "Critical" }.sumOf { it.count }
                        Text("$totalDef defects ($critDef critical) · by ${rec.inspectedBy}", style = MaterialTheme.typography.bodySmall)
                        Text("${rec.inspectionNo} · ${rec.inspectedAt}", style = MaterialTheme.typography.bodySmall)
                    }
                }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun DefectRowEditor(
    defect: QcDefect,
    categories: List<String>,
    onChange: (QcDefect) -> Unit,
    onRemove: () -> Unit
) {
    var catOpen by remember { mutableStateOf(false) }
    var sevOpen by remember { mutableStateOf(false) }

    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            ExposedDropdownMenuBox(expanded = catOpen, onExpandedChange = { catOpen = it }, modifier = Modifier.weight(1f)) {
                OutlinedTextField(
                    value = defect.category,
                    onValueChange = {},
                    readOnly = true,
                    label = { Text("Category", fontSize = 11.sp) },
                    trailingIcon = { ExposedDropdownMenuDefaults.TrailingIcon(expanded = catOpen) },
                    modifier = Modifier.menuAnchor(MenuAnchorType.PrimaryNotEditable, enabled = true).fillMaxWidth()
                )
                ExposedDropdownMenu(expanded = catOpen, onDismissRequest = { catOpen = false }) {
                    categories.forEach { cat ->
                        DropdownMenuItem(text = { Text(cat) }, onClick = {
                            catOpen = false
                            onChange(defect.copy(category = cat))
                        })
                    }
                }
            }
            IconButton(onClick = onRemove) {
                Icon(Icons.Default.Delete, contentDescription = "Remove defect", tint = SuimeiColors.OfflineRed)
            }
        }
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            ExposedDropdownMenuBox(expanded = sevOpen, onExpandedChange = { sevOpen = it }, modifier = Modifier.weight(1f)) {
                OutlinedTextField(
                    value = defect.severity,
                    onValueChange = {},
                    readOnly = true,
                    label = { Text("Severity", fontSize = 11.sp) },
                    trailingIcon = { ExposedDropdownMenuDefaults.TrailingIcon(expanded = sevOpen) },
                    modifier = Modifier.menuAnchor(MenuAnchorType.PrimaryNotEditable, enabled = true).fillMaxWidth()
                )
                ExposedDropdownMenu(expanded = sevOpen, onDismissRequest = { sevOpen = false }) {
                    listOf("Minor", "Major", "Critical").forEach { sev ->
                        DropdownMenuItem(text = { Text(sev) }, onClick = {
                            sevOpen = false
                            onChange(defect.copy(severity = sev))
                        })
                    }
                }
            }
            OutlinedTextField(
                value = defect.count.toString(),
                onValueChange = { txt ->
                    val parsed = txt.toIntOrNull()
                    if (parsed != null && parsed >= 0) onChange(defect.copy(count = parsed))
                },
                label = { Text("Count", fontSize = 11.sp) },
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                singleLine = true,
                modifier = Modifier.width(96.dp)
            )
        }
    }
}
