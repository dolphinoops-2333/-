package com.suimei.mes.ui.screens

import android.graphics.Bitmap
import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.AddAPhoto
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.Delete
import androidx.compose.material.icons.filled.PhotoLibrary
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.suimei.mes.R
import com.suimei.mes.api.ApiException
import com.suimei.mes.api.MesApiClient
import com.suimei.mes.model.*
import com.suimei.mes.ui.components.*
import com.suimei.mes.ui.theme.SuimeiColors
import kotlinx.coroutines.launch
import java.util.UUID

/**
 * 1.9 Materials Screen (FEFO material requisition)
 */
@Composable
fun MaterialsScreen(
    api: MesApiClient,
    token: String,
    initialTaskNo: String?,
    onAuthExpired: (String) -> Unit,
    onStationRequired: (String) -> Unit,
    onHealthCheck: () -> Unit
) {
    val scope = rememberCoroutineScope()
    var keyword by remember { mutableStateOf("") }
    var category by remember { mutableStateOf("All") }
    var data by remember { mutableStateOf<MaterialListResponse?>(null) }
    var loading by remember { mutableStateOf(true) }
    var errorMsg by remember { mutableStateOf<String?>(null) }

    // Issue request modal state
    var requestRow by remember { mutableStateOf<MaterialRowView?>(null) }
    var lotInfo by remember { mutableStateOf<MaterialLotListResponse?>(null) }
    var lotsLoading by remember { mutableStateOf(false) }
    var qtyInput by remember { mutableStateOf("") }
    var reqSubmitting by remember { mutableStateOf(false) }
    var reqError by remember { mutableStateOf<String?>(null) }
    var reqResult by remember { mutableStateOf<MaterialRequestResult?>(null) }
    var reqIdemKey by remember { mutableStateOf(UUID.randomUUID().toString()) }

    fun loadMaterials() {
        scope.launch {
            loading = true
            errorMsg = null
            try {
                data = api.getMaterials(
                    token = token,
                    taskNo = initialTaskNo,
                    keyword = keyword.trim().takeIf { it.isNotBlank() },
                    category = category.takeIf { it != "All" }
                )
                onHealthCheck()
            } catch (e: ApiException) {
                when (e.statusCode) {
                    401 -> onAuthExpired(e.message)
                    428 -> onStationRequired(e.message)
                    else -> {
                        errorMsg = e.message
                        onHealthCheck()
                    }
                }
            } finally {
                loading = false
            }
        }
    }

    LaunchedEffect(initialTaskNo, category) { loadMaterials() }

    fun openRequestModal(row: MaterialRowView) {
        requestRow = row
        qtyInput = fmtQty(row.pendingQty)
        reqError = null
        reqResult = null
        reqIdemKey = UUID.randomUUID().toString()
        lotInfo = null
        scope.launch {
            lotsLoading = true
            try {
                lotInfo = api.getMaterialLots(token, row.materialCode, data?.taskNo ?: initialTaskNo)
            } catch (e: ApiException) {
                if (e.statusCode == 401) onAuthExpired(e.message) else reqError = e.message
            } finally {
                lotsLoading = false
            }
        }
    }

    Column(modifier = Modifier.fillMaxSize().background(SuimeiColors.SurfaceBg)) {
        val d = data
        if (d != null) {
            Card(
                modifier = Modifier.fillMaxWidth().padding(12.dp),
                colors = CardDefaults.cardColors(containerColor = Color.White),
                border = BorderStroke(1.dp, SuimeiColors.BorderLight)
            ) {
                Column(modifier = Modifier.padding(12.dp)) {
                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                        Text(d.taskNo, fontWeight = FontWeight.Bold, color = SuimeiColors.MainBlue)
                        Text("Business date: ${fmtDateOnly(d.businessDate)}", style = MaterialTheme.typography.bodySmall)
                    }
                    Text(d.productName, style = MaterialTheme.typography.bodyMedium)
                    Spacer(Modifier.height(8.dp))
                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                        Text("Materials: ${d.summary.materialCount}", fontWeight = FontWeight.Bold, fontSize = 12.sp)
                        Text("Fully issued: ${d.summary.fullyIssuedCount}", color = SuimeiColors.DarkGreen, fontWeight = FontWeight.Bold, fontSize = 12.sp)
                        Text("Pending: ${d.summary.pendingCount}", color = SuimeiColors.MainOrange, fontWeight = FontWeight.Bold, fontSize = 12.sp)
                    }
                }
            }
        }

        // Search & Category filter chips
        Row(
            modifier = Modifier.fillMaxWidth().padding(horizontal = 12.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            OutlinedTextField(
                value = keyword,
                onValueChange = { keyword = it },
                placeholder = { Text("Search code or name") },
                singleLine = true,
                modifier = Modifier.weight(1f)
            )
            Button(
                onClick = { loadMaterials() },
                colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.MainBlue)
            ) { Text("Search") }
        }

        Row(
            modifier = Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 6.dp),
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            listOf("All", "Raw material", "Packaging").forEach { cat ->
                FilterChip(
                    selected = category == cat,
                    onClick = { category = cat },
                    label = { Text(cat, fontSize = 12.sp) },
                    colors = FilterChipDefaults.filterChipColors(
                        selectedContainerColor = SuimeiColors.MainBlue,
                        selectedLabelColor = Color.White
                    )
                )
            }
        }

        if (!errorMsg.isNullOrBlank()) {
            ErrorBanner(message = errorMsg!!, onRetry = { loadMaterials() })
        }

        if (loading && data == null) {
            LoadingStateBox("Loading material requirements...")
        } else if (data == null || data!!.items.isEmpty()) {
            EmptyStateBox("No materials found", "Try clearing filters or verify an active work order exists.")
        } else {
            LazyColumn(
                modifier = Modifier.weight(1f),
                contentPadding = PaddingValues(12.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                items(data!!.items, key = { it.materialCode }) { row ->
                    val pct = if (row.requiredQty > 0) minOf(1.0, row.issuedQty / row.requiredQty) else 1.0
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
                                Column(modifier = Modifier.weight(1f)) {
                                    Text("${row.materialCode} · ${row.name}", fontWeight = FontWeight.Bold, fontSize = 14.sp)
                                    Text(row.category, style = MaterialTheme.typography.bodySmall)
                                }
                                if (row.pendingQty > 0) {
                                    Button(
                                        onClick = { openRequestModal(row) },
                                        colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.MainOrange),
                                        contentPadding = PaddingValues(horizontal = 12.dp, vertical = 4.dp)
                                    ) { Text("Request", fontSize = 12.sp) }
                                } else {
                                    StatusPill("Fully issued", SuimeiColors.DarkGreen)
                                }
                            }
                            Spacer(Modifier.height(6.dp))
                            LinearProgressIndicator(
                                progress = { pct.toFloat() },
                                modifier = Modifier.fillMaxWidth().height(6.dp),
                                color = if (row.pendingQty <= 0) SuimeiColors.DarkGreen else SuimeiColors.MainBlue
                            )
                            Spacer(Modifier.height(4.dp))
                            Text(
                                "Required ${fmtQty(row.requiredQty)} ${row.unit} · Issued ${fmtQty(row.issuedQty)} · Pending ${fmtQty(row.pendingQty)}",
                                style = MaterialTheme.typography.bodySmall
                            )
                        }
                    }
                }
            }
        }
    }

    // Material Request Dialog with FEFO Lot List
    val activeRow = requestRow
    if (activeRow != null) {
        Dialog(
            onDismissRequest = { requestRow = null },
            properties = DialogProperties(usePlatformDefaultWidth = false)
        ) {
            Surface(
                modifier = Modifier.fillMaxWidth(0.94f).fillMaxHeight(0.86f),
                shape = RoundedCornerShape(14.dp),
                color = Color.White
            ) {
                Column(modifier = Modifier.fillMaxSize().padding(16.dp).verticalScroll(rememberScrollState())) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Text("Material request", style = MaterialTheme.typography.titleLarge)
                        IconButton(onClick = { requestRow = null }) {
                            Icon(Icons.Default.Close, contentDescription = "Close")
                        }
                    }

                    Text("${activeRow.materialCode} · ${activeRow.name}", fontWeight = FontWeight.Bold)
                    Spacer(Modifier.height(6.dp))
                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                        Text("Required: ${fmtQty(activeRow.requiredQty)} ${activeRow.unit}", fontSize = 12.sp)
                        Text("Issued: ${fmtQty(activeRow.issuedQty)}", fontSize = 12.sp)
                        Text("Pending: ${fmtQty(activeRow.pendingQty)}", fontSize = 12.sp, fontWeight = FontWeight.Bold, color = SuimeiColors.MainOrange)
                    }

                    Spacer(Modifier.height(10.dp))

                    val res = reqResult
                    if (res != null) {
                        Card(
                            modifier = Modifier.fillMaxWidth(),
                            colors = CardDefaults.cardColors(containerColor = Color(0xFFECFDF3)),
                            border = BorderStroke(1.dp, SuimeiColors.OnlineGreen)
                        ) {
                            Column(modifier = Modifier.padding(12.dp)) {
                                Text("Request Accepted: ${res.requestNo}", fontWeight = FontWeight.Bold, color = SuimeiColors.DarkGreen)
                                Text("Requested: ${fmtQty(res.quantity)} ${res.unit} · Remaining pending: ${fmtQty(res.pendingAfter)} ${res.unit}", fontSize = 12.sp)
                                if (res.allocations.isNotEmpty()) {
                                    Spacer(Modifier.height(6.dp))
                                    Text("FEFO Lot Allocations:", fontWeight = FontWeight.Bold, fontSize = 12.sp)
                                    res.allocations.forEach { a ->
                                        Text("• ${a.lotNo} (exp ${fmtDateOnly(a.expiryDate)}): ${fmtQty(a.quantity)} ${res.unit}", fontSize = 12.sp)
                                    }
                                }
                                Spacer(Modifier.height(8.dp))
                                Button(
                                    onClick = { requestRow = null },
                                    colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.MainBlue),
                                    modifier = Modifier.fillMaxWidth()
                                ) { Text("Done") }
                            }
                        }
                    } else {
                        if (!reqError.isNullOrBlank()) {
                            ErrorBanner(message = reqError!!)
                            Spacer(Modifier.height(8.dp))
                        }

                        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            OutlinedTextField(
                                value = qtyInput,
                                onValueChange = { qtyInput = it },
                                label = { Text("Issue quantity (${activeRow.unit})") },
                                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal),
                                singleLine = true,
                                modifier = Modifier.weight(1f)
                            )
                            OutlinedButton(onClick = { qtyInput = fmtQty(activeRow.pendingQty) }) {
                                Text("Use pending", fontSize = 12.sp)
                            }
                        }

                        Spacer(Modifier.height(10.dp))
                        Button(
                            onClick = {
                                val q = qtyInput.toDoubleOrNull()
                                if (q == null || q <= 0.0 || q > activeRow.pendingQty) {
                                    reqError = "Quantity must be > 0 and <= pending (${fmtQty(activeRow.pendingQty)})."
                                    return@Button
                                }
                                val targetTask = data?.taskNo ?: initialTaskNo ?: ""
                                scope.launch {
                                    reqSubmitting = true
                                    reqError = null
                                    try {
                                        val r = api.createMaterialRequest(
                                            token,
                                            reqIdemKey,
                                            MaterialRequestBody(targetTask, activeRow.materialCode, q)
                                        )
                                        reqResult = r
                                        loadMaterials()
                                    } catch (e: ApiException) {
                                        if (e.statusCode == 401) onAuthExpired(e.message)
                                        else {
                                            reqError = e.message
                                            loadMaterials()
                                        }
                                        onHealthCheck()
                                    } finally {
                                        reqSubmitting = false
                                    }
                                }
                            },
                            enabled = !reqSubmitting,
                            colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.MainBlue),
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            if (reqSubmitting) CircularProgressIndicator(modifier = Modifier.size(18.dp), color = Color.White, strokeWidth = 2.dp)
                            else Text("Submit request", fontWeight = FontWeight.Bold)
                        }

                        Spacer(Modifier.height(12.dp))
                        Text("FEFO lots", style = MaterialTheme.typography.titleMedium)
                        Spacer(Modifier.height(6.dp))
                        if (lotsLoading) {
                            LoadingStateBox("Loading FEFO lots...")
                        } else {
                            val li = lotInfo
                            if (li == null || li.lots.isEmpty()) {
                                Text("This material is not lot-managed.", style = MaterialTheme.typography.bodySmall)
                            } else {
                                val bd = fmtDateOnly(li.businessDate)
                                li.lots.forEach { lot ->
                                    val expiresToday = lot.usable && fmtDateOnly(lot.expiryDate) == bd
                                    Card(
                                        modifier = Modifier.fillMaxWidth().padding(bottom = 6.dp),
                                        colors = CardDefaults.cardColors(
                                            containerColor = if (lot.usable) Color.White else Color(0xFFF6F7F9)
                                        ),
                                        border = BorderStroke(1.dp, if (expiresToday) SuimeiColors.MainOrange else SuimeiColors.BorderLight)
                                    ) {
                                        Column(modifier = Modifier.padding(10.dp)) {
                                            Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                                                Text(lot.lotNo, fontWeight = FontWeight.Bold, fontSize = 13.sp)
                                                if (expiresToday) {
                                                    StatusPill("Expires today", SuimeiColors.MainOrange)
                                                } else if (!lot.usable) {
                                                    StatusPill("Excluded", SuimeiColors.StatusClosedGrey)
                                                } else {
                                                    StatusPill("Usable", SuimeiColors.DarkGreen)
                                                }
                                            }
                                            Text(
                                                "Status: ${lot.status} · Exp: ${fmtDateOnly(lot.expiryDate)} · Avail: ${fmtQty(lot.availableQty)} ${li.unit}",
                                                style = MaterialTheme.typography.bodySmall
                                            )
                                            if (!lot.usable && !lot.reason.isNullOrBlank()) {
                                                Text("Reason: ${lot.reason}", fontSize = 11.sp, color = SuimeiColors.OfflineRed)
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

private val EXCEPTION_SUBTYPES = mapOf(
    "Equipment" to listOf("Filler Malfunction", "Capper Torque Drift", "Conveyor Jam"),
    "Material" to listOf("Raw Material Abnormality", "Label Shortage", "Packaging Defect"),
    "Quality" to listOf("Microorganism Exceeded", "pH Deviation", "Seal Integrity")
)

private val EXCEPTION_FILTERS = listOf(
    "ALL" to "All",
    "OPEN" to "Open",
    "ASSIGNED" to "Assigned",
    "PROCESSING" to "Processing",
    "RESOLVED" to "Resolved",
    "CLOSED" to "Closed",
    "CANCELLED" to "Cancelled"
)

private data class LocalExceptionPhoto(
    val id: String = UUID.randomUUID().toString(),
    val picked: PickedImageData,
    val annotations: List<AnnotationModel> = emptyList()
)

/**
 * 1.10 Exceptions Screen (List + Report Form with Photo Upload & Normalized Annotation Editor)
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ExceptionsScreen(
    api: MesApiClient,
    token: String,
    workshop: String,
    preselectedTaskNo: String?,
    onOpenDetail: (String) -> Unit,
    onAuthExpired: (String) -> Unit,
    onStationRequired: (String) -> Unit,
    onHealthCheck: () -> Unit
) {
    val scope = rememberCoroutineScope()
    val context = LocalContext.current

    var selectedStatus by remember { mutableStateOf("ALL") }
    var exceptions by remember { mutableStateOf<List<ExceptionSummaryView>>(emptyList()) }
    var tasks by remember { mutableStateOf<List<TaskCardView>>(emptyList()) }
    var loading by remember { mutableStateOf(true) }
    var errorMsg by remember { mutableStateOf<String?>(null) }

    // Report Form Dialog state
    var showReportDialog by remember { mutableStateOf(preselectedTaskNo != null) }
    var formType by remember { mutableStateOf("Equipment") }
    var formSubtype by remember { mutableStateOf(EXCEPTION_SUBTYPES["Equipment"]!!.first()) }
    var formTaskNo by remember { mutableStateOf(preselectedTaskNo ?: "") }
    var formLocation by remember { mutableStateOf("Filling Line 1 - Filler A") }
    var formDescription by remember { mutableStateOf("") }
    var formPhotos by remember { mutableStateOf<List<LocalExceptionPhoto>>(emptyList()) }
    var formIdemKey by remember { mutableStateOf(UUID.randomUUID().toString()) }
    var formSubmitting by remember { mutableStateOf(false) }
    var formError by remember { mutableStateOf<String?>(null) }
    var editingPhotoId by remember { mutableStateOf<String?>(null) }

    fun loadExceptions(status: String = selectedStatus) {
        scope.launch {
            loading = true
            errorMsg = null
            try {
                exceptions = api.getExceptions(token, status = if (status == "ALL") null else status).items
                if (tasks.isEmpty()) {
                    tasks = api.getTasks(token).items
                    if (formTaskNo.isBlank()) {
                        formTaskNo = tasks.firstOrNull { it.status in listOf("STARTED", "PAUSED", "QC_PENDING") }?.taskNo
                            ?: tasks.firstOrNull()?.taskNo ?: ""
                    }
                }
                onHealthCheck()
            } catch (e: ApiException) {
                when (e.statusCode) {
                    401 -> onAuthExpired(e.message)
                    428 -> onStationRequired(e.message)
                    else -> {
                        errorMsg = e.message
                        onHealthCheck()
                    }
                }
            } finally {
                loading = false
            }
        }
    }

    LaunchedEffect(selectedStatus) { loadExceptions(selectedStatus) }

    val galleryLauncher = rememberLauncherForActivityResult(ActivityResultContracts.GetContent()) { uri ->
        if (uri == null) return@rememberLauncherForActivityResult
        if (formPhotos.size >= 3) {
            formError = "At most 3 photos can be attached."
            return@rememberLauncherForActivityResult
        }
        val picked = readImageFromUri(context, uri)
        if (picked != null) {
            formPhotos = formPhotos + LocalExceptionPhoto(picked = picked)
            formError = null
        } else {
            formError = "Unable to load selected image."
        }
    }

    val cameraLauncher = rememberLauncherForActivityResult(ActivityResultContracts.TakePicturePreview()) { bmp ->
        if (bmp == null) return@rememberLauncherForActivityResult
        if (formPhotos.size >= 3) {
            formError = "At most 3 photos can be attached."
            return@rememberLauncherForActivityResult
        }
        formPhotos = formPhotos + LocalExceptionPhoto(picked = bitmapToPickedImage(bmp))
        formError = null
    }

    Column(modifier = Modifier.fillMaxSize().background(SuimeiColors.SurfaceBg)) {
        // Header: workshop, count, Report button
        Row(
            modifier = Modifier.fillMaxWidth().background(Color.White).padding(horizontal = 14.dp, vertical = 10.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.SpaceBetween
        ) {
            Column(modifier = Modifier.weight(1f)) {
                Text("Shop-floor exceptions", style = MaterialTheme.typography.titleMedium)
                Text("$workshop · ${exceptions.size} exceptions", style = MaterialTheme.typography.bodySmall)
            }
            Button(
                onClick = {
                    formError = null
                    formIdemKey = UUID.randomUUID().toString()
                    showReportDialog = true
                },
                colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.MainOrange)
            ) { Text("Report", fontWeight = FontWeight.Bold) }
        }

        // Status filter chips
        Row(
            modifier = Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(horizontal = 12.dp, vertical = 6.dp),
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            EXCEPTION_FILTERS.forEach { (code, label) ->
                FilterChip(
                    selected = selectedStatus == code,
                    onClick = { selectedStatus = code },
                    label = { Text(label, fontSize = 12.sp) },
                    colors = FilterChipDefaults.filterChipColors(
                        selectedContainerColor = SuimeiColors.MainBlue,
                        selectedLabelColor = Color.White
                    )
                )
            }
        }

        // Visible Status Color Legend (Style Guide & S2 1.10 requirement!)
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 14.dp, vertical = 2.dp),
            horizontalArrangement = Arrangement.spacedBy(14.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            LegendDot("Open", SuimeiColors.StatusOpenGreen)
            LegendDot("Processing", SuimeiColors.StatusProcessingBlue)
            LegendDot("Closed", SuimeiColors.StatusClosedGrey)
        }

        if (!errorMsg.isNullOrBlank()) {
            ErrorBanner(message = errorMsg!!, onRetry = { loadExceptions(selectedStatus) })
        }

        if (loading && exceptions.isEmpty()) {
            LoadingStateBox("Loading exceptions...")
        } else if (exceptions.isEmpty()) {
            EmptyStateBox("No exceptions", "No shop-floor exceptions match the selected status.")
        } else {
            LazyColumn(
                modifier = Modifier.weight(1f),
                contentPadding = PaddingValues(12.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                items(exceptions, key = { it.exceptionNo }) { ex ->
                    Card(
                        modifier = Modifier.fillMaxWidth().clickable { onOpenDetail(ex.exceptionNo) },
                        colors = CardDefaults.cardColors(containerColor = Color.White),
                        border = BorderStroke(1.dp, SuimeiColors.BorderLight)
                    ) {
                        Column(modifier = Modifier.padding(12.dp)) {
                            Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                                Text(ex.exceptionNo, fontWeight = FontWeight.Bold, fontSize = 13.sp, color = SuimeiColors.TextSecondary)
                                StatusPill(ex.status, exceptionStatusColor(ex.status))
                            }
                            Text(ex.subtype, style = MaterialTheme.typography.titleMedium)
                            Text("${ex.type} · ${ex.taskNo} · ${ex.location}", style = MaterialTheme.typography.bodySmall)
                            Spacer(Modifier.height(4.dp))
                            Text(ex.description, style = MaterialTheme.typography.bodyMedium, maxLines = 2)
                            Spacer(Modifier.height(6.dp))
                            Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                                Text("${ex.reportedBy} · ${ex.reportedAt}", style = MaterialTheme.typography.bodySmall)
                                Text("${ex.photoCount} photos · ${ex.timelineCount} events", style = MaterialTheme.typography.bodySmall, fontWeight = FontWeight.Bold)
                            }
                        }
                    }
                }
            }
        }
    }

    // Report Exception Dialog
    if (showReportDialog) {
        Dialog(
            onDismissRequest = { if (!formSubmitting) showReportDialog = false },
            properties = DialogProperties(usePlatformDefaultWidth = false)
        ) {
            Surface(
                modifier = Modifier.fillMaxWidth(0.95f).fillMaxHeight(0.92f),
                shape = RoundedCornerShape(14.dp),
                color = Color.White
            ) {
                Column(modifier = Modifier.fillMaxSize().padding(16.dp).verticalScroll(rememberScrollState())) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Text("Report Exception", style = MaterialTheme.typography.titleLarge)
                        IconButton(onClick = { if (!formSubmitting) showReportDialog = false }) {
                            Icon(Icons.Default.Close, contentDescription = "Close")
                        }
                    }

                    if (!formError.isNullOrBlank()) {
                        ErrorBanner(message = formError!!)
                        Spacer(Modifier.height(8.dp))
                    }

                    // Type chips
                    Text("Type", style = MaterialTheme.typography.labelMedium)
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        EXCEPTION_SUBTYPES.keys.forEach { tp ->
                            FilterChip(
                                selected = formType == tp,
                                onClick = {
                                    formType = tp
                                    formSubtype = EXCEPTION_SUBTYPES[tp]!!.first()
                                },
                                label = { Text(tp) }
                            )
                        }
                    }

                    // Subtype dropdown (follows selected type!)
                    var subOpen by remember { mutableStateOf(false) }
                    ExposedDropdownMenuBox(expanded = subOpen, onExpandedChange = { subOpen = it }) {
                        OutlinedTextField(
                            value = formSubtype,
                            onValueChange = {},
                            readOnly = true,
                            label = { Text("Subtype") },
                            trailingIcon = { ExposedDropdownMenuDefaults.TrailingIcon(expanded = subOpen) },
                            modifier = Modifier.menuAnchor(MenuAnchorType.PrimaryNotEditable, enabled = true).fillMaxWidth()
                        )
                        ExposedDropdownMenu(expanded = subOpen, onDismissRequest = { subOpen = false }) {
                            (EXCEPTION_SUBTYPES[formType] ?: emptyList()).forEach { sub ->
                                DropdownMenuItem(text = { Text(sub) }, onClick = {
                                    subOpen = false
                                    formSubtype = sub
                                })
                            }
                        }
                    }

                    Spacer(Modifier.height(8.dp))

                    // Work order dropdown
                    var woOpen by remember { mutableStateOf(false) }
                    ExposedDropdownMenuBox(expanded = woOpen, onExpandedChange = { woOpen = it }) {
                        OutlinedTextField(
                            value = formTaskNo,
                            onValueChange = {},
                            readOnly = true,
                            label = { Text("Work Order") },
                            trailingIcon = { ExposedDropdownMenuDefaults.TrailingIcon(expanded = woOpen) },
                            modifier = Modifier.menuAnchor(MenuAnchorType.PrimaryNotEditable, enabled = true).fillMaxWidth()
                        )
                        ExposedDropdownMenu(expanded = woOpen, onDismissRequest = { woOpen = false }) {
                            tasks.forEach { t ->
                                DropdownMenuItem(
                                    text = { Text("${t.taskNo} (${taskStatusLabel(t.status)})") },
                                    onClick = {
                                        woOpen = false
                                        formTaskNo = t.taskNo
                                    }
                                )
                            }
                        }
                    }

                    Spacer(Modifier.height(8.dp))
                    OutlinedTextField(
                        value = formLocation,
                        onValueChange = { formLocation = it },
                        label = { Text("Location") },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth()
                    )

                    Spacer(Modifier.height(8.dp))
                    OutlinedTextField(
                        value = formDescription,
                        onValueChange = { formDescription = it },
                        label = { Text("Description (5-500 chars)") },
                        minLines = 3,
                        modifier = Modifier.fillMaxWidth()
                    )

                    Spacer(Modifier.height(10.dp))
                    Text("Photos (${formPhotos.size}/3, at least 1 required; tap thumbnail to annotate)", style = MaterialTheme.typography.labelMedium)
                    Spacer(Modifier.height(6.dp))

                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        OutlinedButton(
                            onClick = { galleryLauncher.launch("image/*") },
                            enabled = formPhotos.size < 3 && !formSubmitting
                        ) {
                            Icon(Icons.Default.PhotoLibrary, contentDescription = null, modifier = Modifier.size(16.dp))
                            Spacer(Modifier.width(4.dp))
                            Text("Gallery")
                        }
                        OutlinedButton(
                            onClick = { cameraLauncher.launch(null) },
                            enabled = formPhotos.size < 3 && !formSubmitting
                        ) {
                            Icon(Icons.Default.AddAPhoto, contentDescription = null, modifier = Modifier.size(16.dp))
                            Spacer(Modifier.width(4.dp))
                            Text("Camera")
                        }
                    }

                    if (formPhotos.isNotEmpty()) {
                        Spacer(Modifier.height(8.dp))
                        Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                            formPhotos.forEach { item ->
                                Column(horizontalAlignment = Alignment.CenterHorizontally) {
                                    Box(
                                        modifier = Modifier
                                            .size(86.dp)
                                            .clip(RoundedCornerShape(8.dp))
                                            .background(Color(0xFFEDF1F7))
                                            .clickable { editingPhotoId = item.id }
                                    ) {
                                        val bmp = item.picked.bitmap
                                        if (bmp != null) {
                                            Image(
                                                bitmap = bmp.asImageBitmap(),
                                                contentDescription = "Thumbnail",
                                                modifier = Modifier.fillMaxSize(),
                                                contentScale = ContentScale.Crop
                                            )
                                        } else {
                                            Image(painter = painterResource(R.drawable.no_picture), contentDescription = null, modifier = Modifier.fillMaxSize())
                                        }
                                        IconButton(
                                            onClick = { formPhotos = formPhotos.filterNot { it.id == item.id } },
                                            modifier = Modifier.align(Alignment.TopEnd).size(24.dp).background(Color(0xAA000000), CircleShape)
                                        ) {
                                            Icon(Icons.Default.Delete, contentDescription = "Remove", tint = Color.White, modifier = Modifier.size(14.dp))
                                        }
                                    }
                                    Text("${item.annotations.size} marks", fontSize = 11.sp, color = SuimeiColors.MainBlue)
                                }
                            }
                        }
                    }

                    Spacer(Modifier.height(16.dp))
                    Button(
                        onClick = {
                            val desc = formDescription.trim()
                            if (desc.length < 5 || desc.length > 500) {
                                formError = "Description must contain 5 to 500 characters."
                                return@Button
                            }
                            if (formTaskNo.isBlank() || formLocation.isBlank()) {
                                formError = "Work order and location are required."
                                return@Button
                            }
                            if (formPhotos.isEmpty()) {
                                formError = "At least 1 photo must be attached before submitting."
                                return@Button
                            }
                            scope.launch {
                                formSubmitting = true
                                formError = null
                                try {
                                    // Upload every photo via POST /api/v1/uploads first (never send local file paths!)
                                    val uploadedInputs = mutableListOf<PhotoInput>()
                                    for (p in formPhotos) {
                                        val up = api.uploadPhoto(token, p.picked.fileName, p.picked.mimeType, p.picked.base64)
                                        uploadedInputs.add(PhotoInput(fileId = up.fileId, annotations = p.annotations))
                                    }
                                    val created = api.reportException(
                                        token = token,
                                        idempotencyKey = formIdemKey,
                                        body = CreateExceptionRequest(
                                            taskNo = formTaskNo,
                                            type = formType,
                                            subtype = formSubtype,
                                            severity = "Major",
                                            location = formLocation.trim(),
                                            description = desc,
                                            photos = uploadedInputs
                                        )
                                    )
                                    Toast.makeText(context, "Exception reported: ${created.exceptionNo}", Toast.LENGTH_SHORT).show()
                                    // Clear form, refresh list, and open detail
                                    formDescription = ""
                                    formPhotos = emptyList()
                                    showReportDialog = false
                                    loadExceptions(selectedStatus)
                                    onOpenDetail(created.exceptionNo)
                                } catch (e: ApiException) {
                                    if (e.statusCode == 401) onAuthExpired(e.message) else formError = e.message
                                    onHealthCheck()
                                } finally {
                                    formSubmitting = false
                                }
                            }
                        },
                        enabled = !formSubmitting && formPhotos.isNotEmpty(),
                        colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.MainBlue),
                        modifier = Modifier.fillMaxWidth().height(48.dp)
                    ) {
                        if (formSubmitting) {
                            CircularProgressIndicator(modifier = Modifier.size(20.dp), color = Color.White, strokeWidth = 2.dp)
                        } else {
                            Text("Submit exception", fontWeight = FontWeight.Bold)
                        }
                    }
                }
            }
        }
    }

    // Annotation Editor Dialog
    editingPhotoId?.let { targetId ->
        val target = formPhotos.firstOrNull { it.id == targetId }
        if (target != null) {
            PhotoAnnotationEditorDialog(
                bitmap = target.picked.bitmap,
                initialAnnotations = target.annotations,
                onDismiss = { editingPhotoId = null },
                onDone = { savedAnns ->
                    formPhotos = formPhotos.map { if (it.id == targetId) it.copy(annotations = savedAnns) else it }
                    editingPhotoId = null
                }
            )
        }
    }
}

@Composable
private fun LegendDot(label: String, color: Color) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        Box(modifier = Modifier.size(8.dp).clip(CircleShape).background(color))
        Spacer(Modifier.width(4.dp))
        Text(label, fontSize = 11.sp, color = SuimeiColors.TextSecondary)
    }
}

/**
 * 1.11 Exception Detail Screen (Read-Only! No acknowledge/process/resolve/close/cancel actions)
 */
@Composable
fun ExceptionDetailScreen(
    api: MesApiClient,
    token: String,
    exceptionNo: String,
    onBack: () -> Unit,
    onAuthExpired: (String) -> Unit,
    onHealthCheck: () -> Unit
) {
    var detail by remember { mutableStateOf<ExceptionDetailView?>(null) }
    var loading by remember { mutableStateOf(true) }
    var errorMsg by remember { mutableStateOf<String?>(null) }
    val scope = rememberCoroutineScope()

    fun load() {
        scope.launch {
            loading = true
            errorMsg = null
            try {
                detail = api.getExceptionDetail(token, exceptionNo)
                onHealthCheck()
            } catch (e: ApiException) {
                if (e.statusCode == 401) onAuthExpired(e.message) else errorMsg = e.message
                onHealthCheck()
            } finally {
                loading = false
            }
        }
    }

    LaunchedEffect(exceptionNo) { load() }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(SuimeiColors.SurfaceBg)
            .verticalScroll(rememberScrollState())
            .padding(14.dp)
    ) {
        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
            TextButton(onClick = onBack) {
                Text("< Back to exceptions", color = SuimeiColors.MainBlue, fontWeight = FontWeight.Bold)
            }
            IconButton(onClick = { load() }) {
                Icon(Icons.Default.Refresh, contentDescription = "Reload", tint = SuimeiColors.MainBlue)
            }
        }

        if (!errorMsg.isNullOrBlank()) {
            ErrorBanner(message = errorMsg!!, onRetry = { load() })
        }

        val d = detail
        if (loading && d == null) {
            LoadingStateBox("Loading exception detail...")
            return
        }
        if (d == null) {
            EmptyStateBox("Exception not found")
            return
        }

        Card(
            modifier = Modifier.fillMaxWidth(),
            colors = CardDefaults.cardColors(containerColor = Color.White),
            border = BorderStroke(1.dp, SuimeiColors.BorderLight)
        ) {
            Column(modifier = Modifier.padding(14.dp)) {
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
                    Text(d.exceptionNo, fontWeight = FontWeight.Bold, color = SuimeiColors.MainBlue)
                    StatusPill(d.status, exceptionStatusColor(d.status))
                }
                Spacer(Modifier.height(4.dp))
                Text(d.subtype, style = MaterialTheme.typography.titleLarge)
                Text("${d.type} · ${d.reportedBy} · ${d.reportedAt}", style = MaterialTheme.typography.bodySmall)
                Spacer(Modifier.height(8.dp))
                Text(d.description, style = MaterialTheme.typography.bodyMedium)

                HorizontalDivider(modifier = Modifier.padding(vertical = 10.dp))
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                    Column {
                        Text("Work order", style = MaterialTheme.typography.bodySmall)
                        Text(d.taskNo, fontWeight = FontWeight.Bold)
                    }
                    Column(horizontalAlignment = Alignment.End) {
                        Text("Location", style = MaterialTheme.typography.bodySmall)
                        Text(d.location, fontWeight = FontWeight.Bold)
                    }
                }
            }
        }

        Spacer(Modifier.height(12.dp))
        Text("Photos (${d.photos.size}, tap to zoom)", style = MaterialTheme.typography.titleMedium)
        Spacer(Modifier.height(6.dp))
        if (d.photos.isEmpty()) {
            EmptyStateBox("No photos attached")
        } else {
            d.photos.forEach { ph ->
                AnnotatedRemotePhoto(
                    api = api,
                    photoUrl = ph.url,
                    annotations = ph.annotations,
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(210.dp)
                        .padding(bottom = 10.dp)
                )
            }
        }

        Spacer(Modifier.height(8.dp))
        Text("Timeline (${d.timeline.size})", style = MaterialTheme.typography.titleMedium)
        Spacer(Modifier.height(6.dp))
        Card(
            modifier = Modifier.fillMaxWidth(),
            colors = CardDefaults.cardColors(containerColor = Color.White),
            border = BorderStroke(1.dp, SuimeiColors.BorderLight)
        ) {
            Column(modifier = Modifier.padding(12.dp)) {
                d.timeline.sortedBy { it.seq }.forEachIndexed { idx, ev ->
                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                        Text("${ev.seq}. ${ev.action}", fontWeight = FontWeight.Bold, color = SuimeiColors.MainBlue)
                        Text(ev.time, style = MaterialTheme.typography.bodySmall)
                    }
                    Text(ev.actor, style = MaterialTheme.typography.bodySmall, fontWeight = FontWeight.Bold)
                    if (ev.note.isNotBlank()) Text(ev.note, style = MaterialTheme.typography.bodySmall)
                    if (idx < d.timeline.lastIndex) HorizontalDivider(modifier = Modifier.padding(vertical = 8.dp))
                }
            }
        }
    }
}

/**
 * 1.12 Account (My) Screen
 */
@Composable
fun AccountScreen(
    api: MesApiClient,
    token: String,
    onProfileRefreshed: (ProfileView) -> Unit,
    onSignedOut: (String?) -> Unit,
    onAuthExpired: (String) -> Unit,
    onHealthCheck: () -> Unit
) {
    val scope = rememberCoroutineScope()
    val context = LocalContext.current

    var profile by remember { mutableStateOf<ProfileView?>(null) }
    var loading by remember { mutableStateOf(true) }
    var errorMsg by remember { mutableStateOf<String?>(null) }

    var showPwdDialog by remember { mutableStateOf(false) }
    var oldPwd by remember { mutableStateOf("") }
    var newPwd by remember { mutableStateOf("") }
    var confirmPwd by remember { mutableStateOf("") }
    var pwdError by remember { mutableStateOf<String?>(null) }
    var pwdBusy by remember { mutableStateOf(false) }

    var showLogoutConfirm by remember { mutableStateOf(false) }

    fun loadProfile() {
        scope.launch {
            loading = true
            errorMsg = null
            try {
                val me = api.getMe(token)
                profile = me
                onProfileRefreshed(me)
                runCatching { api.getContext(token) }
                onHealthCheck()
            } catch (e: ApiException) {
                if (e.statusCode == 401) onAuthExpired(e.message) else errorMsg = e.message
                onHealthCheck()
            } finally {
                loading = false
            }
        }
    }

    LaunchedEffect(Unit) { loadProfile() }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(SuimeiColors.SurfaceBg)
            .verticalScroll(rememberScrollState())
            .padding(14.dp)
    ) {
        if (!errorMsg.isNullOrBlank()) {
            ErrorBanner(message = errorMsg!!, onRetry = { loadProfile() })
            Spacer(Modifier.height(8.dp))
        }

        val p = profile
        if (loading && p == null) {
            LoadingStateBox("Loading account...")
            return
        }
        if (p == null) {
            EmptyStateBox("Account unavailable")
            return
        }

        // User header card
        Card(
            modifier = Modifier.fillMaxWidth(),
            colors = CardDefaults.cardColors(containerColor = Color.White),
            border = BorderStroke(1.dp, SuimeiColors.BorderLight)
        ) {
            Column(modifier = Modifier.padding(14.dp)) {
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
                    Text(p.user.name, style = MaterialTheme.typography.headlineMedium)
                    StatusPill(p.user.roleName, SuimeiColors.MainBlue)
                }
                Text(p.user.workshop, style = MaterialTheme.typography.bodySmall)
            }
        }

        Spacer(Modifier.height(10.dp))

        // 4 Summary cards directly from API stats
        Card(
            modifier = Modifier.fillMaxWidth(),
            colors = CardDefaults.cardColors(containerColor = Color.White),
            border = BorderStroke(1.dp, SuimeiColors.BorderLight)
        ) {
            Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                    StatTile(p.stats.taskCount.toString(), "Tasks in scope", SuimeiColors.MainBlue, Modifier.weight(1f))
                    StatTile(p.stats.activeTaskCount.toString(), "Active orders", SuimeiColors.DarkGreen, Modifier.weight(1f))
                }
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                    StatTile(p.stats.openExceptionCount.toString(), "Open exceptions", SuimeiColors.MainOrange, Modifier.weight(1f))
                    StatTile(p.stats.pendingMaterialCount.toString(), "Pending materials", SuimeiColors.DarkBlue, Modifier.weight(1f))
                }
            }
        }

        Spacer(Modifier.height(10.dp))

        // Detail info card
        Card(
            modifier = Modifier.fillMaxWidth(),
            colors = CardDefaults.cardColors(containerColor = Color.White),
            border = BorderStroke(1.dp, SuimeiColors.BorderLight)
        ) {
            Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                InfoRow("Employee no.", p.user.employeeNo)
                InfoRow("Line / Scope", p.user.line)
                InfoRow("Shift", p.shift.ifBlank { p.user.shift })
                InfoRow("Station", p.stationBinding?.stationCode ?: "No station bound")
                InfoRow("Business date", fmtDateOnly(p.businessDate))
                InfoRow("Session status", "Active")
            }
        }

        Spacer(Modifier.height(14.dp))

        OutlinedButton(
            onClick = {
                oldPwd = ""
                newPwd = ""
                confirmPwd = ""
                pwdError = null
                showPwdDialog = true
            },
            border = BorderStroke(1.dp, SuimeiColors.MainBlue),
            modifier = Modifier.fillMaxWidth().height(46.dp)
        ) {
            Text("Change password", color = SuimeiColors.MainBlue, fontWeight = FontWeight.Bold)
        }

        Spacer(Modifier.height(10.dp))

        Button(
            onClick = { showLogoutConfirm = true },
            colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.OfflineRed),
            modifier = Modifier.fillMaxWidth().height(46.dp)
        ) {
            Text("Sign out", fontWeight = FontWeight.Bold)
        }
    }

    // Change Password Dialog
    if (showPwdDialog) {
        AlertDialog(
            onDismissRequest = { if (!pwdBusy) showPwdDialog = false },
            title = { Text("Change password") },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    if (!pwdError.isNullOrBlank()) {
                        Text(pwdError!!, color = SuimeiColors.OfflineRed, fontSize = 12.sp)
                    }
                    OutlinedTextField(
                        value = oldPwd,
                        onValueChange = { oldPwd = it },
                        label = { Text("Current password") },
                        visualTransformation = PasswordVisualTransformation(),
                        singleLine = true
                    )
                    OutlinedTextField(
                        value = newPwd,
                        onValueChange = { newPwd = it },
                        label = { Text("New password (>= 8 chars)") },
                        visualTransformation = PasswordVisualTransformation(),
                        singleLine = true
                    )
                    OutlinedTextField(
                        value = confirmPwd,
                        onValueChange = { confirmPwd = it },
                        label = { Text("Confirm new password") },
                        visualTransformation = PasswordVisualTransformation(),
                        singleLine = true
                    )
                }
            },
            confirmButton = {
                Button(
                    onClick = {
                        when {
                            oldPwd.isEmpty() -> pwdError = "Current password is required."
                            newPwd.length < 8 -> pwdError = "New password must be at least 8 characters."
                            newPwd == oldPwd -> pwdError = "New password must be different from current password."
                            newPwd != confirmPwd -> pwdError = "Confirmation password does not match."
                            else -> {
                                scope.launch {
                                    pwdBusy = true
                                    pwdError = null
                                    try {
                                        val res = api.changePassword(token, oldPwd, newPwd)
                                        Toast.makeText(context, res.message.ifBlank { "Password updated." }, Toast.LENGTH_LONG).show()
                                        showPwdDialog = false
                                        onSignedOut("Password updated. Please sign in with your new password.")
                                    } catch (e: ApiException) {
                                        if (e.statusCode == 401) onAuthExpired(e.message) else pwdError = e.message
                                        onHealthCheck()
                                    } finally {
                                        pwdBusy = false
                                    }
                                }
                            }
                        }
                    },
                    enabled = !pwdBusy,
                    colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.MainBlue)
                ) { Text(if (pwdBusy) "Saving..." else "Update") }
            },
            dismissButton = {
                TextButton(onClick = { if (!pwdBusy) showPwdDialog = false }) { Text("Cancel") }
            }
        )
    }

    // Sign Out Confirmation Dialog
    if (showLogoutConfirm) {
        AlertDialog(
            onDismissRequest = { showLogoutConfirm = false },
            title = { Text("Sign out") },
            text = { Text("Sign out and release your bound station?") },
            confirmButton = {
                Button(
                    onClick = {
                        showLogoutConfirm = false
                        scope.launch {
                            runCatching { api.logout(token) }
                            onSignedOut(null)
                        }
                    },
                    colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.OfflineRed)
                ) { Text("Sign out") }
            },
            dismissButton = {
                TextButton(onClick = { showLogoutConfirm = false }) { Text("Cancel") }
            }
        )
    }
}

@Composable
private fun StatTile(value: String, label: String, color: Color, modifier: Modifier = Modifier) {
    Column(modifier = modifier) {
        Text(value, fontSize = 22.sp, fontWeight = FontWeight.Bold, color = color)
        Text(label, style = MaterialTheme.typography.bodySmall)
    }
}

@Composable
private fun InfoRow(label: String, value: String) {
    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
        Text(label, style = MaterialTheme.typography.bodySmall)
        Text(value, style = MaterialTheme.typography.bodyMedium, fontWeight = FontWeight.Bold)
    }
}
