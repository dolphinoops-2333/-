package com.goldencrust.bakery.ui.screens

import android.graphics.Bitmap
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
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
import androidx.compose.material.icons.filled.CameraAlt
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.PhotoLibrary
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Search
import androidx.compose.material3.*
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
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
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.goldencrust.bakery.R
import com.goldencrust.bakery.api.ApiResult
import com.goldencrust.bakery.api.BakeryApiClient
import com.goldencrust.bakery.model.*
import com.goldencrust.bakery.ui.components.*
import com.goldencrust.bakery.ui.theme.BakeryColors
import kotlinx.coroutines.launch
import java.util.UUID

private val INGREDIENT_CATEGORIES = listOf(
    "ALL" to "All",
    "FLOUR" to "Flour",
    "DAIRY" to "Dairy",
    "BAKING" to "Baking",
    "PRODUCE" to "Produce"
)

private val ALERT_STATUS_FILTERS = listOf(
    "ALL" to "All",
    "OPEN" to "Open",
    "ASSIGNED" to "Assigned",
    "PROCESSING" to "Processing",
    "RESOLVED" to "Resolved",
    "CLOSED" to "Closed"
)

/**
 * 1.10 Ingredients Screen:
 * Task selector, summary counts, keyword search, category filters, FEFO lot suggestion request sheet.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun IngredientsScreen(
    apiClient: BakeryApiClient,
    businessDate: String,
    storeLabel: String,
    tasksInScope: List<TaskItem>,
    initialTaskNo: String?,
    permissions: List<String>,
    isOnline: Boolean,
    onCheckHealth: () -> Unit,
    onShowMessage: (String) -> Unit
) {
    val scope = rememberCoroutineScope()
    var availableTasks by remember(tasksInScope) { mutableStateOf(tasksInScope) }
    var selectedTaskNo by remember {
        mutableStateOf(
            initialTaskNo?.takeIf { it.isNotBlank() }
                ?: tasksInScope.firstOrNull { it.status == "STARTED" || it.status == "PAUSED" }?.taskNo
                ?: tasksInScope.firstOrNull()?.taskNo.orEmpty()
        )
    }

    var keyword by remember { mutableStateOf("") }
    var selectedCategory by remember { mutableStateOf("ALL") }
    var ingredientList by remember { mutableStateOf<IngredientListResponse?>(null) }
    var isLoading by remember { mutableStateOf(false) }
    var isRefreshing by remember { mutableStateOf(false) }
    var errorMessage by remember { mutableStateOf<String?>(null) }

    var requestTarget by remember { mutableStateOf<TaskIngredient?>(null) }
    val canRequest = permissions.contains("INGREDIENT_REQUEST")

    fun loadIngredients(taskNo: String, kw: String, cat: String, pullRefresh: Boolean = false) {
        if (taskNo.isBlank()) return
        if (pullRefresh) isRefreshing = true else isLoading = true
        errorMessage = null
        scope.launch {
            onCheckHealth()
            when (val res = apiClient.getIngredients(taskNo = taskNo, keyword = kw, category = cat)) {
                is ApiResult.Success -> {
                    ingredientList = res.data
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

    // Ensure tasks list is loaded if opened directly from bottom nav
    LaunchedEffect(Unit) {
        if (availableTasks.isEmpty()) {
            when (val res = apiClient.getTasks()) {
                is ApiResult.Success -> {
                    availableTasks = res.data.items
                    if (selectedTaskNo.isBlank()) {
                        selectedTaskNo = res.data.items.firstOrNull { it.status == "STARTED" || it.status == "PAUSED" }?.taskNo
                            ?: res.data.items.firstOrNull()?.taskNo.orEmpty()
                    }
                }
                is ApiResult.Error -> {
                    errorMessage = res.message
                    onCheckHealth()
                }
            }
        }
    }

    LaunchedEffect(initialTaskNo) {
        if (!initialTaskNo.isNullOrBlank()) {
            selectedTaskNo = initialTaskNo
        }
    }

    LaunchedEffect(selectedTaskNo, selectedCategory) {
        if (selectedTaskNo.isNotBlank()) {
            loadIngredients(selectedTaskNo, keyword, selectedCategory)
        }
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(BakeryColors.SurfaceBg)
    ) {
        BakeryTopBar(
            title = "Ingredients",
            subtitle = "$storeLabel • ${fmtDateOnly(ingredientList?.businessDate?.ifBlank { businessDate } ?: businessDate)}",
            isOnline = isOnline,
            trailingAction = {
                IconButton(onClick = { loadIngredients(selectedTaskNo, keyword, selectedCategory, true) }, modifier = Modifier.size(32.dp)) {
                    Icon(Icons.Default.Refresh, contentDescription = "Refresh", tint = Color.White)
                }
            }
        )

        // Task Selector Row
        Surface(color = Color.White, modifier = Modifier.fillMaxWidth()) {
            Column(modifier = Modifier.padding(horizontal = 12.dp, vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Text(
                    text = if (ingredientList != null) {
                        "Task: ${ingredientList!!.taskNo} • ${ingredientList!!.productName}"
                    } else "Select Bake Task",
                    style = MaterialTheme.typography.titleMedium,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
                if (availableTasks.isNotEmpty()) {
                    LazyRow(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                        items(availableTasks, key = { it.taskNo }) { t ->
                            FilterChip(
                                selected = selectedTaskNo == t.taskNo,
                                onClick = { selectedTaskNo = t.taskNo },
                                label = { Text("${t.taskNo.takeLast(6)} (${t.statusLabel.ifBlank { t.status }})", fontSize = 11.sp) }
                            )
                        }
                    }
                }
            }
        }
        HorizontalDivider(color = BakeryColors.BorderLight)

        // Summary Bar
        val sum = ingredientList?.summary ?: IngredientSummary()
        Surface(color = Color.White, modifier = Modifier.fillMaxWidth()) {
            Row(
                modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 10.dp),
                horizontalArrangement = Arrangement.SpaceAround
            ) {
                IngSummaryCell("Materials", sum.materialCount.toString(), BakeryColors.DarkPurple)
                IngSummaryCell("Fully Issued", sum.fullyIssuedCount.toString(), BakeryColors.OnlineGreen)
                IngSummaryCell("Pending", sum.pendingCount.toString(), BakeryColors.MainOrange)
            }
        }
        HorizontalDivider(color = BakeryColors.BorderLight)

        // Search + Category Filter Chips
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .background(Color.White)
                .padding(horizontal = 12.dp, vertical = 8.dp),
            verticalArrangement = Arrangement.spacedBy(6.dp)
        ) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedTextField(
                    value = keyword,
                    onValueChange = { keyword = it },
                    placeholder = { Text("Search ingredient name or code...", fontSize = 13.sp) },
                    singleLine = true,
                    leadingIcon = { Icon(Icons.Default.Search, contentDescription = null, modifier = Modifier.size(18.dp)) },
                    trailingIcon = {
                        if (keyword.isNotEmpty()) {
                            IconButton(onClick = { keyword = ""; loadIngredients(selectedTaskNo, "", selectedCategory) }) {
                                Icon(Icons.Default.Close, contentDescription = "Clear", modifier = Modifier.size(16.dp))
                            }
                        }
                    },
                    modifier = Modifier.weight(1f)
                )
                Button(
                    onClick = { loadIngredients(selectedTaskNo, keyword, selectedCategory) },
                    colors = ButtonDefaults.buttonColors(containerColor = BakeryColors.MainBlue)
                ) { Text("Go") }
            }

            LazyRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                items(INGREDIENT_CATEGORIES) { (code, label) ->
                    FilterChip(
                        selected = selectedCategory == code,
                        onClick = { selectedCategory = code },
                        label = { Text(label, fontSize = 12.sp) },
                        colors = FilterChipDefaults.filterChipColors(
                            selectedContainerColor = BakeryColors.MainBlue,
                            selectedLabelColor = Color.White
                        )
                    )
                }
            }
        }
        HorizontalDivider(color = BakeryColors.BorderLight)

        if (!errorMessage.isNullOrBlank()) {
            ErrorBanner(message = errorMessage!!, onRetry = { loadIngredients(selectedTaskNo, keyword, selectedCategory) })
        }

        PullToRefreshBox(
            isRefreshing = isRefreshing,
            onRefresh = { loadIngredients(selectedTaskNo, keyword, selectedCategory, true) },
            modifier = Modifier.weight(1f)
        ) {
            val items = ingredientList?.items.orEmpty()
            if (isLoading && ingredientList == null) {
                LoadingStateBox("Loading ingredients...")
            } else if (items.isEmpty()) {
                LazyColumn(modifier = Modifier.fillMaxSize()) {
                    item { EmptyStateBox("No matching ingredients", "Try clearing filters or choosing another task.") }
                }
            } else {
                LazyColumn(
                    modifier = Modifier.fillMaxSize(),
                    contentPadding = PaddingValues(12.dp),
                    verticalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    items(items, key = { it.code }) { ing ->
                        val isFullyIssued = ing.status.equals("FULLY_ISSUED", ignoreCase = true) || ing.pendingQty <= 0.0
                        Card(
                            modifier = Modifier
                                .fillMaxWidth()
                                .clickable(enabled = !isFullyIssued && canRequest) {
                                    requestTarget = ing
                                },
                            colors = CardDefaults.cardColors(containerColor = Color.White),
                            border = BorderStroke(1.dp, if (isFullyIssued) BakeryColors.BorderLight else BakeryColors.MainOrange.copy(alpha = 0.5f))
                        ) {
                            Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                                Row(
                                    modifier = Modifier.fillMaxWidth(),
                                    horizontalArrangement = Arrangement.SpaceBetween,
                                    verticalAlignment = Alignment.CenterVertically
                                ) {
                                    Column(modifier = Modifier.weight(1f)) {
                                        Text("${ing.name} (${ing.code})", style = MaterialTheme.typography.titleMedium)
                                        Text("Category: ${ing.category}", style = MaterialTheme.typography.bodySmall)
                                    }
                                    StatusPill(
                                        text = if (isFullyIssued) "Issued" else "Pending",
                                        bgColor = if (isFullyIssued) BakeryColors.OnlineGreen else BakeryColors.MainOrange
                                    )
                                }
                                Row(
                                    modifier = Modifier.fillMaxWidth(),
                                    horizontalArrangement = Arrangement.SpaceBetween
                                ) {
                                    Text("Issued: ${fmtQty(ing.issuedQty)} / ${fmtQty(ing.requiredQty)} ${ing.unit}", fontSize = 13.sp)
                                    Text(
                                        "Pending: ${fmtQty(ing.pendingQty)} ${ing.unit}",
                                        fontSize = 13.sp,
                                        fontWeight = FontWeight.Bold,
                                        color = if (isFullyIssued) BakeryColors.OnlineGreen else BakeryColors.MainOrange
                                    )
                                }
                                if (!isFullyIssued && canRequest) {
                                    Text(
                                        "Tap to view FEFO lots & request pending quantity",
                                        style = MaterialTheme.typography.labelSmall,
                                        color = BakeryColors.MainBlue
                                    )
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    if (requestTarget != null) {
        IngredientRequestSheet(
            apiClient = apiClient,
            taskNo = selectedTaskNo,
            ingredient = requestTarget!!,
            onCheckHealth = onCheckHealth,
            onDismiss = { requestTarget = null },
            onRequestCreated = { msg ->
                onShowMessage(msg)
                loadIngredients(selectedTaskNo, keyword, selectedCategory, true)
            }
        )
    }
}

@Composable
private fun IngSummaryCell(label: String, value: String, color: Color) {
    Column(horizontalAlignment = Alignment.CenterHorizontally) {
        Text(value, fontSize = 18.sp, fontWeight = FontWeight.Bold, color = color)
        Text(label, fontSize = 11.sp, color = BakeryColors.TextSecondary)
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun IngredientRequestSheet(
    apiClient: BakeryApiClient,
    taskNo: String,
    ingredient: TaskIngredient,
    onCheckHealth: () -> Unit,
    onDismiss: () -> Unit,
    onRequestCreated: (String) -> Unit
) {
    val scope = rememberCoroutineScope()
    var lotsResp by remember { mutableStateOf<IngredientLotsResponse?>(null) }
    var loadingLots by remember { mutableStateOf(true) }
    var qtyText by remember { mutableStateOf(fmtQty(ingredient.pendingQty)) }
    var submitting by remember { mutableStateOf(false) }
    var errorMsg by remember { mutableStateOf<String?>(null) }
    var allocationResult by remember { mutableStateOf<CreateIngredientRequestResponse?>(null) }

    var lastSig by remember { mutableStateOf("") }
    var idempotencyKey by remember { mutableStateOf(UUID.randomUUID().toString()) }

    LaunchedEffect(ingredient.code, taskNo) {
        loadingLots = true
        when (val res = apiClient.getIngredientLots(ingredient.code, taskNo)) {
            is ApiResult.Success -> {
                lotsResp = res.data
                loadingLots = false
            }
            is ApiResult.Error -> {
                errorMsg = res.message
                loadingLots = false
                onCheckHealth()
            }
        }
    }

    ModalBottomSheet(
        onDismissRequest = onDismiss,
        containerColor = Color.White
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 16.dp)
                .padding(bottom = 28.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp)
        ) {
            Text(
                text = "Request Ingredient: ${ingredient.name} (${ingredient.code})",
                style = MaterialTheme.typography.titleLarge
            )
            Text(
                text = "Required: ${fmtQty(ingredient.requiredQty)} • Issued: ${fmtQty(ingredient.issuedQty)} • Pending: ${fmtQty(ingredient.pendingQty)} ${ingredient.unit}",
                style = MaterialTheme.typography.bodyMedium
            )

            if (allocationResult != null) {
                val r = allocationResult!!
                Card(
                    modifier = Modifier.fillMaxWidth(),
                    colors = CardDefaults.cardColors(containerColor = Color(0xFFEAF7EE)),
                    border = BorderStroke(1.dp, BakeryColors.OnlineGreen)
                ) {
                    Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                        Text("Request Created: ${r.requestNo}", fontWeight = FontWeight.Bold, color = BakeryColors.OnlineGreen)
                        Text("Requested: ${fmtQty(r.requestedQty)} ${r.unit} • Remaining Pending: ${fmtQty(r.remainingPendingQty)} ${r.unit}")
                        HorizontalDivider(color = BakeryColors.BorderLight)
                        Text("Server FEFO Allocations:", fontWeight = FontWeight.Bold, fontSize = 13.sp)
                        r.allocations.forEach { alloc ->
                            Row(
                                modifier = Modifier.fillMaxWidth(),
                                horizontalArrangement = Arrangement.SpaceBetween
                            ) {
                                Text("${alloc.lotNo} (Exp: ${fmtDateOnly(alloc.expiryDate)})", fontSize = 12.sp)
                                Text("${fmtQty(alloc.qty)} ${r.unit}", fontWeight = FontWeight.Bold, fontSize = 12.sp)
                            }
                        }
                        Spacer(Modifier.height(6.dp))
                        Button(
                            onClick = onDismiss,
                            colors = ButtonDefaults.buttonColors(containerColor = BakeryColors.MainBlue),
                            modifier = Modifier.fillMaxWidth()
                        ) { Text("Close") }
                    }
                }
                return@Column
            }

            OutlinedTextField(
                value = qtyText,
                onValueChange = { qtyText = it; errorMsg = null },
                label = { Text("Request Quantity (${ingredient.unit})") },
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal),
                singleLine = true,
                enabled = !submitting,
                modifier = Modifier.fillMaxWidth()
            )

            // FEFO Lot Legend & Suggestions
            Text("Available Store Lots (FEFO Order)", style = MaterialTheme.typography.titleMedium)
            ColorLegendRow(
                items = listOf(
                    "First Pick" to BakeryColors.OnlineGreen,
                    "Later Lot" to BakeryColors.MainBlue,
                    "Expired / Hold (Not offered)" to BakeryColors.OfflineRed
                )
            )

            if (loadingLots) {
                LoadingStateBox("Loading FEFO lots...")
            } else {
                val lots = lotsResp?.lots.orEmpty()
                val firstUsableIndex = lots.indexOfFirst { it.usable }
                if (lots.isEmpty()) {
                    Text("No store lots returned.", style = MaterialTheme.typography.bodySmall)
                } else {
                    lots.forEachIndexed { idx, lot ->
                        val isFirstPick = lot.usable && idx == firstUsableIndex
                        val cardBg = when {
                            isFirstPick -> Color(0xFFEAF7EE)
                            lot.usable -> Color(0xFFF3F7FD)
                            else -> Color(0xFFF9EFEF)
                        }
                        val borderCol = when {
                            isFirstPick -> BakeryColors.OnlineGreen
                            lot.usable -> BakeryColors.MainBlue.copy(alpha = 0.4f)
                            else -> BakeryColors.OfflineRed.copy(alpha = 0.4f)
                        }
                        Card(
                            modifier = Modifier.fillMaxWidth(),
                            colors = CardDefaults.cardColors(containerColor = cardBg),
                            border = BorderStroke(1.dp, borderCol)
                        ) {
                            Row(
                                modifier = Modifier.fillMaxWidth().padding(10.dp),
                                horizontalArrangement = Arrangement.SpaceBetween,
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Column(modifier = Modifier.weight(1f)) {
                                    Text(
                                        text = lot.lotNo,
                                        fontWeight = FontWeight.Bold,
                                        fontSize = 13.sp,
                                        textDecoration = if (!lot.usable) TextDecoration.LineThrough else TextDecoration.None,
                                        color = if (lot.usable) BakeryColors.DarkPurple else BakeryColors.TextSecondary
                                    )
                                    Text(
                                        text = "Exp: ${fmtDateOnly(lot.expiryDate)} • Avail: ${fmtQty(lot.availableQty)} ${ingredient.unit}",
                                        fontSize = 12.sp,
                                        color = if (lot.usable) BakeryColors.TextPrimary else BakeryColors.TextSecondary
                                    )
                                }
                                StatusPill(
                                    text = when {
                                        isFirstPick -> "First Pick"
                                        lot.usable -> if (lot.expiresToday) "Expires Today" else "Later Lot"
                                        else -> lot.reason?.ifBlank { "Unavailable" } ?: "Unavailable"
                                    },
                                    bgColor = when {
                                        isFirstPick -> BakeryColors.OnlineGreen
                                        lot.usable -> BakeryColors.MainBlue
                                        else -> BakeryColors.OfflineRed
                                    }
                                )
                            }
                        }
                    }
                }
            }

            if (!errorMsg.isNullOrBlank()) {
                ErrorBanner(message = errorMsg!!)
            }

            Button(
                onClick = {
                    val qty = qtyText.trim().toDoubleOrNull()
                    if (qty == null || qty <= 0.0) {
                        errorMsg = "Please enter a valid positive quantity."
                        return@Button
                    }
                    val sig = "$taskNo|${ingredient.code}|$qty"
                    if (sig != lastSig) {
                        lastSig = sig
                        idempotencyKey = UUID.randomUUID().toString()
                    }
                    submitting = true
                    errorMsg = null
                    scope.launch {
                        when (val res = apiClient.createIngredientRequest(taskNo, ingredient.code, qty, idempotencyKey)) {
                            is ApiResult.Success -> {
                                submitting = false
                                allocationResult = res.data
                                onRequestCreated(res.data.message.ifBlank { "Request ${res.data.requestNo} allocated." })
                            }
                            is ApiResult.Error -> {
                                submitting = false
                                errorMsg = res.message
                                onCheckHealth()
                            }
                        }
                    }
                },
                enabled = !submitting,
                colors = ButtonDefaults.buttonColors(containerColor = BakeryColors.MainBlue),
                modifier = Modifier
                    .fillMaxWidth()
                    .height(46.dp)
            ) {
                Text(if (submitting) "Submitting..." else "Submit Request", fontWeight = FontWeight.Bold)
            }
        }
    }
}

private data class UploadedPhotoDraft(
    val localId: String = UUID.randomUUID().toString(),
    val fileId: String = "",
    val url: String = "",
    val fileName: String,
    val previewBitmap: Bitmap?,
    val mimeType: String = "image/jpeg",
    val bytes: ByteArray? = null,
    val uploading: Boolean = false,
    val uploadError: String? = null
) {
    val isUploaded: Boolean get() = fileId.isNotBlank() && !uploading && uploadError == null
    val isFailed: Boolean get() = !uploading && uploadError != null
}

/**
 * 1.11 Alerts List & Report Screen:
 * Status filter chips (All/Open/Assigned/Processing/Resolved/Closed), status color legend,
 * Report sheet with dynamic subTypes, photo upload (1-3 photos via multipart POST /uploads), Idempotency-Key.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun AlertsScreen(
    apiClient: BakeryApiClient,
    businessDate: String,
    storeLabel: String,
    meta: MetaResponse?,
    tasksInScope: List<TaskItem>,
    permissions: List<String>,
    isOnline: Boolean,
    onCheckHealth: () -> Unit,
    onShowMessage: (String) -> Unit,
    onOpenAlertDetail: (String) -> Unit
) {
    val scope = rememberCoroutineScope()
    var selectedStatus by remember { mutableStateOf("ALL") }
    var alertsResp by remember { mutableStateOf<AlertListResponse?>(null) }
    var isLoading by remember { mutableStateOf(true) }
    var isRefreshing by remember { mutableStateOf(false) }
    var errorMessage by remember { mutableStateOf<String?>(null) }

    var showReportSheet by remember { mutableStateOf(false) }
    val canReport = permissions.isEmpty() || permissions.contains("ALERT_REPORT")

    fun loadAlerts(status: String, pullRefresh: Boolean = false) {
        if (pullRefresh) isRefreshing = true else isLoading = true
        errorMessage = null
        scope.launch {
            onCheckHealth()
            when (val res = apiClient.getAlerts(status = status)) {
                is ApiResult.Success -> {
                    alertsResp = res.data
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

    LaunchedEffect(selectedStatus) {
        loadAlerts(selectedStatus)
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(BakeryColors.SurfaceBg)
    ) {
        BakeryTopBar(
            title = "Floor Alerts",
            subtitle = "$storeLabel • ${fmtDateOnly(businessDate)} • Count: ${alertsResp?.count ?: 0}",
            isOnline = isOnline,
            trailingAction = {
                if (canReport) {
                    Surface(
                        shape = RoundedCornerShape(8.dp),
                        color = BakeryColors.MainOrange,
                        modifier = Modifier.clickable { showReportSheet = true }
                    ) {
                        Row(
                            modifier = Modifier.padding(horizontal = 9.dp, vertical = 5.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Icon(Icons.Default.Add, contentDescription = null, tint = Color.White, modifier = Modifier.size(14.dp))
                            Spacer(Modifier.width(3.dp))
                            Text("Report", color = Color.White, fontSize = 11.sp, fontWeight = FontWeight.Bold)
                        }
                    }
                }
            }
        )

        // Status filter chips (No separate Acknowledged chip per Spec 1.11)
        LazyRow(
            modifier = Modifier
                .fillMaxWidth()
                .background(Color.White)
                .padding(horizontal = 12.dp, vertical = 8.dp),
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            items(ALERT_STATUS_FILTERS) { (code, label) ->
                FilterChip(
                    selected = selectedStatus == code,
                    onClick = { selectedStatus = code },
                    label = { Text(label, fontSize = 12.sp) },
                    colors = FilterChipDefaults.filterChipColors(
                        selectedContainerColor = BakeryColors.MainBlue,
                        selectedLabelColor = Color.White
                    )
                )
            }
        }

        // Status color legend (Spec 1.11)
        ColorLegendRow(
            items = listOf(
                "Open / Ack" to BakeryColors.StatusOpenGreen,
                "Assigned" to BakeryColors.StatusAssignedAmber,
                "Processing" to BakeryColors.StatusProcessingBlue,
                "Resolved / Closed" to BakeryColors.StatusClosedGrey
            ),
            modifier = Modifier.background(Color.White)
        )
        HorizontalDivider(color = BakeryColors.BorderLight)

        if (!errorMessage.isNullOrBlank()) {
            ErrorBanner(message = errorMessage!!, onRetry = { loadAlerts(selectedStatus) })
        }

        PullToRefreshBox(
            isRefreshing = isRefreshing,
            onRefresh = { loadAlerts(selectedStatus, true) },
            modifier = Modifier.weight(1f)
        ) {
            val items = alertsResp?.items.orEmpty()
            if (isLoading && alertsResp == null) {
                LoadingStateBox("Loading alerts...")
            } else if (items.isEmpty()) {
                LazyColumn(modifier = Modifier.fillMaxSize()) {
                    item { EmptyStateBox("No floor alerts found", "Pull down to refresh or tap Report to log an alert.") }
                }
            } else {
                LazyColumn(
                    modifier = Modifier.fillMaxSize(),
                    contentPadding = PaddingValues(12.dp),
                    verticalArrangement = Arrangement.spacedBy(10.dp)
                ) {
                    items(items, key = { it.alertNo }) { alert ->
                        Card(
                            modifier = Modifier
                                .fillMaxWidth()
                                .clickable { onOpenAlertDetail(alert.alertNo) },
                            colors = CardDefaults.cardColors(containerColor = Color.White),
                            border = BorderStroke(1.dp, BakeryColors.BorderLight)
                        ) {
                            Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                                Row(
                                    modifier = Modifier.fillMaxWidth(),
                                    horizontalArrangement = Arrangement.SpaceBetween,
                                    verticalAlignment = Alignment.Top
                                ) {
                                    Column(modifier = Modifier.weight(1f)) {
                                        Text(
                                            text = alert.subType.ifBlank { alert.type },
                                            style = MaterialTheme.typography.titleMedium,
                                            maxLines = 1,
                                            overflow = TextOverflow.Ellipsis
                                        )
                                        Text(
                                            text = "${alert.alertNo} • ${alert.type} • ${alert.location}",
                                            style = MaterialTheme.typography.bodySmall
                                        )
                                    }
                                    Spacer(Modifier.width(8.dp))
                                    StatusPill(
                                        text = alertStatusLabel(alert.status),
                                        bgColor = alertStatusColor(alert.status)
                                    )
                                }
                                Text(
                                    text = alert.description,
                                    style = MaterialTheme.typography.bodyMedium,
                                    maxLines = 2,
                                    overflow = TextOverflow.Ellipsis
                                )
                                Row(
                                    modifier = Modifier.fillMaxWidth(),
                                    horizontalArrangement = Arrangement.SpaceBetween
                                ) {
                                    Text("${alert.reporterName} • ${alert.reportedAt}", style = MaterialTheme.typography.bodySmall)
                                    Text(
                                        "Photos: ${alert.photoCount} • Events: ${alert.timelineCount}",
                                        style = MaterialTheme.typography.bodySmall,
                                        color = BakeryColors.MainBlue
                                    )
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    if (showReportSheet) {
        ReportAlertSheet(
            apiClient = apiClient,
            meta = meta,
            tasksInScope = tasksInScope,
            onCheckHealth = onCheckHealth,
            onDismiss = { showReportSheet = false },
            onCreated = { created ->
                showReportSheet = false
                selectedStatus = "ALL"
                loadAlerts("ALL", true)
                onShowMessage("Alert ${created.alertNo} submitted (${created.status}).")
            }
        )
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun ReportAlertSheet(
    apiClient: BakeryApiClient,
    meta: MetaResponse?,
    tasksInScope: List<TaskItem>,
    onCheckHealth: () -> Unit,
    onDismiss: () -> Unit,
    onCreated: (CreateAlertResponse) -> Unit
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()

    val alertTypes = meta?.alertTypes?.takeIf { it.isNotEmpty() }
        ?: listOf("EQUIPMENT", "MATERIAL", "QUALITY", "SAFETY")

    var selectedType by remember { mutableStateOf(alertTypes.first()) }
    val subTypes = remember(selectedType, meta) { meta?.subTypesFor(selectedType).orEmpty() }
    var selectedSubType by remember(selectedType, subTypes) { mutableStateOf(subTypes.firstOrNull().orEmpty()) }
    var description by remember { mutableStateOf("") }
    var location by remember { mutableStateOf("") }
    var relatedTaskNo by remember { mutableStateOf("") }
    var uploadedPhotos by remember { mutableStateOf<List<UploadedPhotoDraft>>(emptyList()) }

    val uploadingPhoto = uploadedPhotos.any { it.uploading }
    var submitting by remember { mutableStateOf(false) }
    var errorMessage by remember { mutableStateOf<String?>(null) }

    var lastSignature by remember { mutableStateOf("") }
    var idempotencyKey by remember { mutableStateOf(UUID.randomUUID().toString()) }

    fun uploadDraft(localId: String, fileName: String, mimeType: String, bytes: ByteArray) {
        uploadedPhotos = uploadedPhotos.map {
            if (it.localId == localId) it.copy(uploading = true, uploadError = null) else it
        }
        errorMessage = null
        scope.launch {
            when (val res = apiClient.uploadPhoto(fileName, mimeType, bytes)) {
                is ApiResult.Success -> {
                    uploadedPhotos = uploadedPhotos.map {
                        if (it.localId == localId) {
                            it.copy(
                                fileId = res.data.fileId,
                                url = res.data.url,
                                fileName = res.data.fileName,
                                bytes = null,
                                uploading = false,
                                uploadError = null
                            )
                        } else it
                    }
                }
                is ApiResult.Error -> {
                    uploadedPhotos = uploadedPhotos.map {
                        if (it.localId == localId) {
                            it.copy(uploading = false, uploadError = res.message)
                        } else it
                    }
                    errorMessage = res.message
                    onCheckHealth()
                }
            }
        }
    }

    fun handlePickedImage(picked: PickedImageBytes?) {
        if (picked == null) {
            errorMessage = "Could not read selected image."
            return
        }
        if (uploadedPhotos.size >= 3) {
            errorMessage = "Maximum 3 photos allowed per alert."
            return
        }
        val draft = UploadedPhotoDraft(
            fileName = picked.fileName,
            previewBitmap = picked.bitmap,
            mimeType = picked.mimeType,
            bytes = picked.bytes,
            uploading = true
        )
        uploadedPhotos = uploadedPhotos + draft
        uploadDraft(draft.localId, picked.fileName, picked.mimeType, picked.bytes)
    }

    val galleryLauncher = rememberLauncherForActivityResult(ActivityResultContracts.GetContent()) { uri ->
        if (uri != null) {
            handlePickedImage(readImageBytesFromUri(context, uri))
        }
    }

    val cameraLauncher = rememberLauncherForActivityResult(ActivityResultContracts.TakePicturePreview()) { bmp ->
        if (bmp != null) {
            handlePickedImage(bitmapToPickedBytes(bmp))
        }
    }

    ModalBottomSheet(
        onDismissRequest = onDismiss,
        containerColor = Color.White
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 16.dp)
                .padding(bottom = 28.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp)
        ) {
            Text("Report Floor Alert", style = MaterialTheme.typography.titleLarge)

            // Category
            Text("Category", fontWeight = FontWeight.Bold, fontSize = 13.sp)
            LazyRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                items(alertTypes) { type ->
                    val label = type.lowercase().replaceFirstChar { it.uppercase() }
                    FilterChip(
                        selected = selectedType == type,
                        onClick = { selectedType = type; errorMessage = null },
                        label = { Text(label, fontSize = 12.sp) },
                        colors = FilterChipDefaults.filterChipColors(
                            selectedContainerColor = BakeryColors.MainBlue,
                            selectedLabelColor = Color.White
                        )
                    )
                }
            }

            // Sub-type dynamically loaded from GET /api/v1/meta
            Text("Sub-type", fontWeight = FontWeight.Bold, fontSize = 13.sp)
            if (subTypes.isEmpty()) {
                OutlinedTextField(
                    value = selectedSubType,
                    onValueChange = { selectedSubType = it },
                    label = { Text("Sub-type") },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth()
                )
            } else {
                LazyRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    items(subTypes) { st ->
                        FilterChip(
                            selected = selectedSubType == st,
                            onClick = { selectedSubType = st; errorMessage = null },
                            label = { Text(st, fontSize = 12.sp) }
                        )
                    }
                }
            }

            // Location (required)
            OutlinedTextField(
                value = location,
                onValueChange = { location = it; errorMessage = null },
                label = { Text("Location (required)") },
                placeholder = { Text("e.g. Oven Line 2 / Prep bench") },
                singleLine = true,
                enabled = !submitting,
                modifier = Modifier.fillMaxWidth()
            )

            // Description (5 - 500 chars)
            OutlinedTextField(
                value = description,
                onValueChange = { if (it.length <= 500) description = it; errorMessage = null },
                label = { Text("Description (5 - 500 chars) [${description.length}/500]") },
                minLines = 3,
                maxLines = 5,
                enabled = !submitting,
                modifier = Modifier.fillMaxWidth()
            )

            // Optional Related Task
            Text("Related Task (optional)", fontWeight = FontWeight.Bold, fontSize = 13.sp)
            if (tasksInScope.isNotEmpty()) {
                LazyRow(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    item {
                        FilterChip(
                            selected = relatedTaskNo.isBlank(),
                            onClick = { relatedTaskNo = "" },
                            label = { Text("None", fontSize = 11.sp) }
                        )
                    }
                    items(tasksInScope, key = { it.taskNo }) { t ->
                        FilterChip(
                            selected = relatedTaskNo == t.taskNo,
                            onClick = { relatedTaskNo = t.taskNo },
                            label = { Text(t.taskNo, fontSize = 11.sp) }
                        )
                    }
                }
            } else {
                OutlinedTextField(
                    value = relatedTaskNo,
                    onValueChange = { relatedTaskNo = it },
                    label = { Text("Related Task No (optional)") },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth()
                )
            }

            // Photo Upload Section (1 - 3 photos, no annotation)
            val uploadedCount = uploadedPhotos.count { it.isUploaded }
            Text("Photos ($uploadedCount/3 uploaded, at least 1 required)", fontWeight = FontWeight.Bold, fontSize = 13.sp)
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                OutlinedButton(
                    onClick = { cameraLauncher.launch(null) },
                    enabled = !uploadingPhoto && uploadedPhotos.size < 3,
                    modifier = Modifier.weight(1f)
                ) {
                    Icon(Icons.Default.CameraAlt, contentDescription = null, modifier = Modifier.size(16.dp))
                    Spacer(Modifier.width(6.dp))
                    Text("Camera")
                }
                OutlinedButton(
                    onClick = { galleryLauncher.launch("image/*") },
                    enabled = !uploadingPhoto && uploadedPhotos.size < 3,
                    modifier = Modifier.weight(1f)
                ) {
                    Icon(Icons.Default.PhotoLibrary, contentDescription = null, modifier = Modifier.size(16.dp))
                    Spacer(Modifier.width(6.dp))
                    Text("Gallery")
                }
            }

            if (uploadingPhoto) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                    Spacer(Modifier.width(8.dp))
                    Text("Uploading photo...", style = MaterialTheme.typography.bodySmall)
                }
            }

            if (uploadedPhotos.isNotEmpty()) {
                Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    uploadedPhotos.forEach { photo ->
                        Surface(
                            shape = RoundedCornerShape(8.dp),
                            border = if (photo.isFailed) BorderStroke(1.5.dp, BakeryColors.OfflineRed) else null,
                            modifier = Modifier.size(84.dp)
                        ) {
                            Box(modifier = Modifier.fillMaxSize()) {
                                if (photo.previewBitmap != null) {
                                    Image(
                                        bitmap = photo.previewBitmap.asImageBitmap(),
                                        contentDescription = photo.fileName,
                                        contentScale = ContentScale.Crop,
                                        modifier = Modifier.fillMaxSize()
                                    )
                                } else {
                                    Image(
                                        painter = painterResource(R.drawable.no_picture),
                                        contentDescription = "Photo preview",
                                        contentScale = ContentScale.Fit,
                                        modifier = Modifier.fillMaxSize()
                                    )
                                }
                                if (photo.uploading) {
                                    Box(
                                        modifier = Modifier
                                            .fillMaxSize()
                                            .background(Color.Black.copy(alpha = 0.45f)),
                                        contentAlignment = Alignment.Center
                                    ) {
                                        CircularProgressIndicator(
                                            color = Color.White,
                                            strokeWidth = 2.dp,
                                            modifier = Modifier.size(22.dp)
                                        )
                                    }
                                } else if (photo.isFailed) {
                                    Box(
                                        modifier = Modifier
                                            .fillMaxSize()
                                            .background(Color.Black.copy(alpha = 0.6f))
                                            .clickable {
                                                val retryBytes = photo.bytes
                                                if (retryBytes != null) {
                                                    uploadDraft(photo.localId, photo.fileName, photo.mimeType, retryBytes)
                                                }
                                            },
                                        contentAlignment = Alignment.Center
                                    ) {
                                        Column(horizontalAlignment = Alignment.CenterHorizontally) {
                                            Icon(
                                                Icons.Default.Refresh,
                                                contentDescription = "Retry upload",
                                                tint = Color.White,
                                                modifier = Modifier.size(20.dp)
                                            )
                                            Text(
                                                "Retry",
                                                color = Color.White,
                                                fontSize = 11.sp,
                                                fontWeight = FontWeight.Bold
                                            )
                                        }
                                    }
                                }
                                Surface(
                                    shape = RoundedCornerShape(12.dp),
                                    color = Color.Black.copy(alpha = 0.65f),
                                    modifier = Modifier
                                        .align(Alignment.TopEnd)
                                        .padding(2.dp)
                                        .size(22.dp)
                                        .clickable {
                                            uploadedPhotos = uploadedPhotos.filterNot { it.localId == photo.localId }
                                        }
                                ) {
                                    Icon(Icons.Default.Close, contentDescription = "Remove", tint = Color.White, modifier = Modifier.padding(3.dp))
                                }
                            }
                        }
                    }
                }
            }

            if (!errorMessage.isNullOrBlank()) {
                ErrorBanner(message = errorMessage!!)
            }

            Button(
                onClick = {
                    val desc = description.trim()
                    val loc = location.trim()
                    val hasFailedPhotos = uploadedPhotos.any { it.isFailed }
                    val readyPhotos = uploadedPhotos.filter { it.isUploaded }
                    when {
                        selectedSubType.isBlank() -> errorMessage = "Please select a sub-type."
                        loc.isBlank() -> errorMessage = "Location is required."
                        desc.length < 5 || desc.length > 500 -> errorMessage = "Description must contain 5 to 500 characters."
                        uploadingPhoto -> errorMessage = "Please wait for photos to finish uploading."
                        hasFailedPhotos -> errorMessage = "Please retry or remove failed photos before submitting."
                        readyPhotos.isEmpty() -> errorMessage = "Please upload 1 to 3 photos before submitting."
                        else -> {
                            val ids = readyPhotos.map { it.fileId }
                            val sig = "$selectedType|$selectedSubType|$loc|$desc|$relatedTaskNo|${ids.joinToString()}"
                            if (sig != lastSignature) {
                                lastSignature = sig
                                idempotencyKey = UUID.randomUUID().toString()
                            }
                            submitting = true
                            errorMessage = null
                            scope.launch {
                                when (val res = apiClient.createAlert(
                                    type = selectedType,
                                    subType = selectedSubType,
                                    description = desc,
                                    location = loc,
                                    taskNo = relatedTaskNo.trim().ifBlank { null },
                                    photoIds = ids,
                                    idempotencyKey = idempotencyKey
                                )) {
                                    is ApiResult.Success -> {
                                        submitting = false
                                        onCreated(res.data)
                                    }
                                    is ApiResult.Error -> {
                                        submitting = false
                                        errorMessage = res.message
                                        onCheckHealth()
                                    }
                                }
                            }
                        }
                    }
                },
                enabled = !submitting && !uploadingPhoto,
                colors = ButtonDefaults.buttonColors(containerColor = BakeryColors.MainBlue),
                modifier = Modifier
                    .fillMaxWidth()
                    .height(48.dp)
            ) {
                Text(if (submitting) "Submitting..." else "Submit Alert", fontWeight = FontWeight.Bold)
            }
        }
    }
}

/**
 * 1.12 Alert Detail Screen (Read-only):
 * Full report, attached photos with no-picture.png fallback, reverse chronological event timeline,
 * explicit note that workflow actions are performed in the desktop command centre.
 */
@Composable
fun AlertDetailScreen(
    apiClient: BakeryApiClient,
    alertNo: String,
    isOnline: Boolean,
    onCheckHealth: () -> Unit,
    onBack: () -> Unit
) {
    val scope = rememberCoroutineScope()
    var detail by remember { mutableStateOf<AlertDetailResponse?>(null) }
    var isLoading by remember { mutableStateOf(true) }
    var errorMessage by remember { mutableStateOf<String?>(null) }

    fun loadDetail() {
        isLoading = true
        errorMessage = null
        scope.launch {
            onCheckHealth()
            when (val res = apiClient.getAlertDetail(alertNo)) {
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

    LaunchedEffect(alertNo) {
        loadDetail()
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(BakeryColors.SurfaceBg)
    ) {
        BakeryTopBar(
            title = "Alert Detail",
            subtitle = alertNo,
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
            LoadingStateBox("Loading alert detail...")
            return
        }

        val d = detail ?: return
        val reverseTimeline = remember(d.timeline) { d.timeline.sortedByDescending { it.seq } }

        LazyColumn(
            modifier = Modifier.weight(1f),
            contentPadding = PaddingValues(14.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp)
        ) {
            // Read-only notice banner
            item {
                Card(
                    modifier = Modifier.fillMaxWidth(),
                    colors = CardDefaults.cardColors(containerColor = Color(0xFFFFF8E1)),
                    border = BorderStroke(1.dp, BakeryColors.DarkGold)
                ) {
                    Text(
                        text = "Read-only on mobile terminal. Acknowledgement, assignment, processing, and closure are handled in the desktop command centre.",
                        style = MaterialTheme.typography.bodySmall,
                        color = BakeryColors.DarkPurple,
                        modifier = Modifier.padding(12.dp)
                    )
                }
            }

            // Main Alert Details Card
            item {
                Card(
                    modifier = Modifier.fillMaxWidth(),
                    colors = CardDefaults.cardColors(containerColor = Color.White),
                    border = BorderStroke(1.dp, BakeryColors.BorderLight)
                ) {
                    Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.Top
                        ) {
                            Column(modifier = Modifier.weight(1f)) {
                                Text(d.subType.ifBlank { d.type }, style = MaterialTheme.typography.titleLarge)
                                Text("${d.alertNo} • ${d.type}", style = MaterialTheme.typography.bodySmall)
                            }
                            StatusPill(alertStatusLabel(d.status), alertStatusColor(d.status))
                        }
                        HorizontalDivider(color = BakeryColors.BorderLight)
                        Text(d.description, style = MaterialTheme.typography.bodyLarge)
                        HorizontalDivider(color = BakeryColors.BorderLight)
                        Text("Reporter: ${d.reporterName} (${d.reporterNo})", style = MaterialTheme.typography.bodySmall)
                        Text("Reported At: ${d.reportedAt}", style = MaterialTheme.typography.bodySmall)
                        Text("Location: ${d.location}", style = MaterialTheme.typography.bodyMedium)
                        Text("Related Task: ${d.taskNo?.ifBlank { "--" } ?: "--"}", style = MaterialTheme.typography.bodyMedium)
                    }
                }
            }

            // Photos Section
            item {
                Card(
                    modifier = Modifier.fillMaxWidth(),
                    colors = CardDefaults.cardColors(containerColor = Color.White),
                    border = BorderStroke(1.dp, BakeryColors.BorderLight)
                ) {
                    Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        Text("Attached Photos (${d.photos.size})", style = MaterialTheme.typography.titleMedium)
                        if (d.photos.isEmpty()) {
                            Text("No photos attached.", style = MaterialTheme.typography.bodySmall)
                        } else {
                            LazyRow(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                                items(d.photos) { photoUrl ->
                                    RemotePhotoBox(
                                        urlOrPath = photoUrl,
                                        apiClient = apiClient,
                                        contentDescription = "Alert photo",
                                        modifier = Modifier.size(130.dp)
                                    )
                                }
                            }
                        }
                    }
                }
            }

            // Reverse Chronological Event Timeline
            item {
                Text("Event Timeline (Newest First)", style = MaterialTheme.typography.titleMedium)
            }
            if (reverseTimeline.isEmpty()) {
                item { EmptyStateBox("No timeline events recorded") }
            } else {
                items(reverseTimeline, key = { it.seq }) { ev ->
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
                                Text("#${ev.seq} ${ev.action}", fontWeight = FontWeight.Bold, fontSize = 14.sp, color = BakeryColors.DarkPurple)
                                StatusPill(alertStatusLabel(ev.toStatus), alertStatusColor(ev.toStatus))
                            }
                            Text("Actor: ${ev.actor} • Time: ${ev.occurredAt}", style = MaterialTheme.typography.bodySmall)
                            if (!ev.note.isNullOrBlank()) {
                                Text("Remark: ${ev.note}", style = MaterialTheme.typography.bodyMedium)
                            }
                        }
                    }
                }
            }
        }
    }
}
