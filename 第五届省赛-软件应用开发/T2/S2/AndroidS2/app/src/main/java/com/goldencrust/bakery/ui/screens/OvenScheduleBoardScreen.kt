package com.goldencrust.bakery.ui.screens

import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.VectorConverter
import androidx.compose.animation.core.tween
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.calculateZoom
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Lock
import androidx.compose.material.icons.filled.MyLocation
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Undo
import androidx.compose.material.icons.filled.ZoomIn
import androidx.compose.material.icons.filled.ZoomOut
import androidx.compose.material3.*
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.draw.scale
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.goldencrust.bakery.api.ApiResult
import com.goldencrust.bakery.api.BakeryApiClient
import com.goldencrust.bakery.model.*
import com.goldencrust.bakery.ui.components.*
import com.goldencrust.bakery.ui.theme.BakeryColors
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlin.math.abs
import kotlin.math.roundToInt

private data class ActiveDragState(
    val task: OvenScheduleTask,
    val originLaneIndex: Int,
    val originStartMin: Int,
    val durationMin: Int,
    val fingerOffsetInTimelineX: Float, // Finger X in timeline viewport px
    val dragDeltaX: Float,              // Cumulative finger delta X in px
    val dragDeltaY: Float,              // Cumulative finger delta Y in px
    val startScrollX: Int               // hScrollState.value at lift time
)

private data class SpringBackState(
    val task: OvenScheduleTask,
    val fromX: Float,
    val fromY: Float,
    val toX: Float,
    val toY: Float
)

private data class UndoMoveState(
    val taskNo: String,
    val previousOvenCode: String,
    val previousStart: String,
    val currentVersion: Int,
    val label: String
)

private data class ConflictSheetState(
    val task: OvenScheduleTask,
    val targetOvenCode: String,
    val message: String,
    val details: ScheduleConflictDetails
)

private fun parseMinutesOfDay(dateTimeOrTime: String?): Int {
    if (dateTimeOrTime.isNullOrBlank()) return 360
    val hhmm = if (dateTimeOrTime.length >= 16) dateTimeOrTime.substring(11, 16) else dateTimeOrTime.trim()
    val parts = hhmm.split(":")
    if (parts.size < 2) return 360
    val h = parts[0].toIntOrNull() ?: 6
    val m = parts[1].toIntOrNull() ?: 0
    return h * 60 + m
}

private fun formatMinutesOfDay(totalMin: Int): String {
    val clamped = totalMin.coerceIn(0, 24 * 60)
    val h = clamped / 60
    val m = clamped % 60
    return "%02d:%02d".format(h, m)
}

/**
 * 1.7 Oven Schedule Board Screen (3.00 pts core custom component):
 * Custom horizontally scrollable timeline with sticky oven lane headers & time ruler,
 * pinch + button zoom, live Now indicator, 300ms long-press cross-lane drag with edge auto-scroll
 * & 5-minute snapping, real-time dashed red conflict preview, 409 conflict sheet with suggestedSlots,
 * 412 version conflict reload, single-step Undo, and read-only task summary sheet.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun OvenScheduleBoardScreen(
    apiClient: BakeryApiClient,
    initialStoreCode: String,
    businessDate: String,
    dataScope: String,
    features: FeatureFlags,
    isOnline: Boolean,
    onCheckHealth: () -> Unit,
    onBack: () -> Unit,
    onOpenTaskDetail: (String) -> Unit
) {
    val scope = rememberCoroutineScope()
    val density = LocalDensity.current
    val haptic = LocalHapticFeedback.current
    val snackbarHostState = remember { SnackbarHostState() }

    val canEdit = features.ovenSchedule.equals("EDIT", ignoreCase = true)
    val isAreaScope = dataScope.equals("Area", ignoreCase = true)

    var selectedStoreCode by remember { mutableStateOf(initialStoreCode.ifBlank { "S02" }) }
    var schedule by remember { mutableStateOf<OvenScheduleResponse?>(null) }
    var isLoading by remember { mutableStateOf(true) }
    var isRefreshing by remember { mutableStateOf(false) }
    var errorMessage by remember { mutableStateOf<String?>(null) }

    // Zoom scale: dp per minute (0.55f ~ half day, 3.5f ~ 2 hours)
    var dpPerMin by remember { mutableFloatStateOf(1.6f) }
    val hScrollState = rememberScrollState()
    var viewportWidthPx by remember { mutableIntStateOf(800) }

    // Minute ticker for live "Now" line
    var elapsedMinutesSinceFetch by remember { mutableIntStateOf(0) }
    LaunchedEffect(schedule?.serverTime) {
        elapsedMinutesSinceFetch = 0
        while (true) {
            delay(60_000L)
            elapsedMinutesSinceFetch += 1
        }
    }

    // Drag, spring-back, saving, undo, summary, conflict states
    var activeDrag by remember { mutableStateOf<ActiveDragState?>(null) }
    var springBack by remember { mutableStateOf<SpringBackState?>(null) }
    var savingTaskNo by remember { mutableStateOf<String?>(null) }
    var undoState by remember { mutableStateOf<UndoMoveState?>(null) }
    var summaryTarget by remember { mutableStateOf<Pair<OvenLane, OvenScheduleTask>?>(null) }
    var conflictSheet by remember { mutableStateOf<ConflictSheetState?>(null) }

    val laneHeaderWidthDp = 96.dp
    val rulerHeightDp = 34.dp
    val laneHeightDp = 88.dp
    val laneHeightPx = with(density) { laneHeightDp.toPx() }
    val pxPerMin = with(density) { dpPerMin.dp.toPx() }

    fun loadSchedule(pullRefresh: Boolean = false) {
        if (pullRefresh) isRefreshing = true else isLoading = true
        errorMessage = null
        undoState = null // Per spec: clear undo step when board is reloaded
        scope.launch {
            onCheckHealth()
            when (val res = apiClient.getOvenSchedule(selectedStoreCode, fmtDateOnly(businessDate))) {
                is ApiResult.Success -> {
                    schedule = res.data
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

    LaunchedEffect(selectedStoreCode, businessDate) {
        loadSchedule(pullRefresh = false)
    }

    // Apply successful move result directly to local schedule state (preserving zoom & scroll)
    fun applyMoveSuccess(res: MoveOvenTaskResponse, taskOriginal: OvenScheduleTask) {
        val current = schedule ?: return
        val updatedLanes = current.lanes.map { lane ->
            val filtered = lane.tasks.filterNot { it.taskNo == res.taskNo }
            if (lane.ovenCode == res.ovenCode) {
                val movedTask = taskOriginal.copy(
                    start = res.start,
                    end = res.end,
                    version = res.version,
                    conflict = false,
                    conflictWith = emptyList()
                )
                lane.copy(tasks = (filtered + movedTask).sortedBy { parseMinutesOfDay(it.start) })
            } else {
                lane.copy(tasks = filtered)
            }
        }
        schedule = current.copy(lanes = updatedLanes, version = res.scheduleVersion)
    }

    fun triggerSpringBack(task: OvenScheduleTask, fromX: Float, fromY: Float, toX: Float, toY: Float) {
        springBack = SpringBackState(task, fromX, fromY, toX, toY)
    }

    // Execute move API call (used by drop, conflict alternative slot, and Undo)
    fun executeMove(
        task: OvenScheduleTask,
        targetOvenCode: String,
        newStartStr: String,
        expectedVersion: Int,
        isUndo: Boolean = false,
        springBackFrom: Pair<Float, Float>? = null,
        springBackTo: Pair<Float, Float>? = null
    ) {
        savingTaskNo = task.taskNo
        scope.launch {
            when (val res = apiClient.moveOvenTask(task.taskNo, targetOvenCode, newStartStr, expectedVersion)) {
                is ApiResult.Success -> {
                    savingTaskNo = null
                    val data = res.data
                    applyMoveSuccess(data, task)
                    if (isUndo) {
                        undoState = null
                        snackbarHostState.currentSnackbarData?.dismiss()
                        snackbarHostState.showSnackbar("Move undone: ${data.taskNo} restored to ${data.ovenCode} ${fmtTimeOnly(data.start)}-${fmtTimeOnly(data.end)}")
                    } else if (!data.unchanged && data.movedFrom != null) {
                        val nextUndo = UndoMoveState(
                            taskNo = data.taskNo,
                            previousOvenCode = data.movedFrom.ovenCode,
                            previousStart = data.movedFrom.start,
                            currentVersion = data.version,
                            label = "${data.ovenCode} ${fmtTimeOnly(data.start)}-${fmtTimeOnly(data.end)}"
                        )
                        undoState = nextUndo
                        snackbarHostState.currentSnackbarData?.dismiss()
                        val actionRes = snackbarHostState.showSnackbar(
                            message = "Moved ${data.taskNo} to ${nextUndo.label}",
                            actionLabel = "Undo",
                            duration = SnackbarDuration.Long
                        )
                        if (actionRes == SnackbarResult.ActionPerformed) {
                            val u = undoState
                            if (u != null && u.taskNo == data.taskNo) {
                                val updatedTask = schedule?.lanes?.flatMap { it.tasks }?.firstOrNull { it.taskNo == u.taskNo }
                                    ?: task.copy(version = u.currentVersion)
                                executeMove(
                                    task = updatedTask,
                                    targetOvenCode = u.previousOvenCode,
                                    newStartStr = u.previousStart,
                                    expectedVersion = u.currentVersion,
                                    isUndo = true
                                )
                            }
                        }
                    } else {
                        snackbarHostState.showSnackbar(data.message.ifBlank { "Task schedule unchanged." })
                    }
                }
                is ApiResult.Error -> {
                    savingTaskNo = null
                    onCheckHealth()
                    if (springBackFrom != null && springBackTo != null) {
                        triggerSpringBack(task, springBackFrom.first, springBackFrom.second, springBackTo.first, springBackTo.second)
                    }
                    when {
                        res.statusCode == 409 && res.errorCode.equals("SCHEDULE_CONFLICT", ignoreCase = true) -> {
                            val parsed = res.parseScheduleConflict() ?: ScheduleConflictDetails()
                            conflictSheet = ConflictSheetState(
                                task = task,
                                targetOvenCode = targetOvenCode,
                                message = res.message,
                                details = parsed
                            )
                        }
                        res.statusCode == 412 || res.errorCode.equals("VERSION_CONFLICT", ignoreCase = true) -> {
                            loadSchedule(pullRefresh = true)
                            snackbarHostState.showSnackbar(res.message)
                        }
                        else -> {
                            if (isUndo) undoState = null
                            snackbarHostState.showSnackbar(res.message)
                        }
                    }
                }
            }
        }
    }

    // Edge auto-scroll loop while dragging near left/right edges of the timeline viewport
    val currentActiveDrag by rememberUpdatedState(activeDrag)
    LaunchedEffect(activeDrag != null) {
        if (activeDrag == null) return@LaunchedEffect
        val edgeMarginPx = with(density) { 52.dp.toPx() }
        while (true) {
            val d = currentActiveDrag ?: break
            val fingerX = d.fingerOffsetInTimelineX
            val step = when {
                fingerX < edgeMarginPx && hScrollState.value > 0 -> -18
                fingerX > viewportWidthPx - edgeMarginPx && hScrollState.value < hScrollState.maxValue -> 18
                else -> 0
            }
            if (step != 0) {
                hScrollState.scrollTo((hScrollState.value + step).coerceIn(0, hScrollState.maxValue))
            }
            delay(16L)
        }
    }

    val board = schedule
    val dayStartMin = remember(board?.dayStart) { parseMinutesOfDay(board?.dayStart ?: "06:00") }
    val dayEndMin = remember(board?.dayEnd) { parseMinutesOfDay(board?.dayEnd ?: "22:00") }
    val totalMinutes = (dayEndMin - dayStartMin).coerceAtLeast(60)
    val slotMinutes = (board?.slotMinutes ?: 5).coerceAtLeast(1)
    val nowMin = remember(board?.serverTime, elapsedMinutesSinceFetch) {
        parseMinutesOfDay(board?.serverTime) + elapsedMinutesSinceFetch
    }

    fun scrollToNow() {
        val targetX = ((nowMin - dayStartMin) * pxPerMin - viewportWidthPx / 2f)
            .roundToInt()
            .coerceIn(0, hScrollState.maxValue)
        scope.launch {
            hScrollState.animateScrollTo(targetX)
        }
    }

    Scaffold(
        snackbarHost = { SnackbarHost(snackbarHostState) },
        containerColor = BakeryColors.SurfaceBg
    ) { innerPadding ->
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(innerPadding)
                .background(BakeryColors.SurfaceBg)
        ) {
            BakeryTopBar(
                title = "Oven Schedule Board",
                subtitle = "${board?.storeCode ?: selectedStoreCode} ${board?.storeName.orEmpty()} • ${fmtDateOnly(board?.date ?: businessDate)}" +
                    if (!canEdit) " (Read-only)" else "",
                isOnline = isOnline,
                leadingAction = {
                    IconButton(onClick = onBack, modifier = Modifier.size(34.dp)) {
                        Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "Back", tint = Color.White)
                    }
                },
                trailingAction = {
                    IconButton(onClick = { loadSchedule(pullRefresh = true) }, modifier = Modifier.size(32.dp)) {
                        Icon(Icons.Default.Refresh, contentDescription = "Refresh", tint = Color.White)
                    }
                }
            )

            // Controls bar: Store switch (Area Supervisor), Zoom -/+, Now, Undo
            Surface(color = Color.White, modifier = Modifier.fillMaxWidth()) {
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(horizontal = 10.dp, vertical = 6.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                        if (isAreaScope) {
                            listOf("S02", "S04").forEach { st ->
                                FilterChip(
                                    selected = selectedStoreCode == st,
                                    onClick = { selectedStoreCode = st },
                                    label = { Text(st, fontSize = 11.sp) }
                                )
                            }
                        } else if (!canEdit) {
                            StatusPill("Read-only", BakeryColors.StatusClosedGrey)
                        } else {
                            Text(
                                text = "Hold 300ms to drag",
                                fontSize = 11.sp,
                                color = BakeryColors.TextSecondary
                            )
                        }
                    }

                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(2.dp)) {
                        if (undoState != null && canEdit) {
                            IconButton(
                                onClick = {
                                    val u = undoState ?: return@IconButton
                                    val t = schedule?.lanes?.flatMap { it.tasks }?.firstOrNull { it.taskNo == u.taskNo }
                                        ?: return@IconButton
                                    executeMove(t, u.previousOvenCode, u.previousStart, u.currentVersion, isUndo = true)
                                },
                                modifier = Modifier.size(32.dp)
                            ) {
                                Icon(Icons.Default.Undo, contentDescription = "Undo", tint = BakeryColors.MainOrange, modifier = Modifier.size(20.dp))
                            }
                        }
                        IconButton(
                            onClick = { dpPerMin = (dpPerMin - 0.35f).coerceIn(0.55f, 3.5f) },
                            modifier = Modifier.size(32.dp)
                        ) {
                            Icon(Icons.Default.ZoomOut, contentDescription = "Zoom out", tint = BakeryColors.MainBlue, modifier = Modifier.size(20.dp))
                        }
                        IconButton(
                            onClick = { dpPerMin = (dpPerMin + 0.35f).coerceIn(0.55f, 3.5f) },
                            modifier = Modifier.size(32.dp)
                        ) {
                            Icon(Icons.Default.ZoomIn, contentDescription = "Zoom in", tint = BakeryColors.MainBlue, modifier = Modifier.size(20.dp))
                        }
                        OutlinedButton(
                            onClick = { scrollToNow() },
                            contentPadding = PaddingValues(horizontal = 8.dp, vertical = 2.dp),
                            modifier = Modifier.height(30.dp)
                        ) {
                            Icon(Icons.Default.MyLocation, contentDescription = null, modifier = Modifier.size(13.dp), tint = BakeryColors.OfflineRed)
                            Spacer(Modifier.width(3.dp))
                            Text("Now", fontSize = 11.sp, color = BakeryColors.OfflineRed, fontWeight = FontWeight.Bold)
                        }
                    }
                }
            }

            // Status Color Legend
            ColorLegendRow(
                items = listOf(
                    "Scheduled" to taskStatusColor("SCHEDULED"),
                    "Started" to taskStatusColor("STARTED"),
                    "Paused" to taskStatusColor("PAUSED"),
                    "Freshness" to taskStatusColor("FRESHNESS_CHECK"),
                    "Done" to taskStatusColor("COMPLETED")
                ),
                modifier = Modifier.background(Color.White)
            )
            HorizontalDivider(color = BakeryColors.BorderLight)

            if (!errorMessage.isNullOrBlank()) {
                ErrorBanner(message = errorMessage!!, onRetry = { loadSchedule(true) })
            }

            PullToRefreshBox(
                isRefreshing = isRefreshing,
                onRefresh = { loadSchedule(pullRefresh = true) },
                modifier = Modifier.weight(1f)
            ) {
                val totalTasks = board?.lanes?.sumOf { it.tasks.size } ?: 0
                if (isLoading && board == null) {
                    LoadingStateBox("Loading oven schedule...")
                } else if (board == null || totalTasks == 0) {
                    Column(
                        modifier = Modifier
                            .fillMaxSize()
                            .verticalScroll(rememberScrollState())
                    ) {
                        EmptyStateBox(
                            title = "No bake tasks scheduled",
                            subtitle = "There are no scheduled oven tasks for ${fmtDateOnly(board?.date ?: businessDate)}."
                        )
                    }
                } else {
                    val lanes = board.lanes
                    val timelineWidthDp = (totalMinutes * dpPerMin).dp
                    val totalBoardHeightDp = rulerHeightDp + laneHeightDp * lanes.size

                    // Compute dragged target preview parameters
                    val drag = activeDrag
                    val dragTargetLaneIdx = if (drag != null) {
                        (drag.originLaneIndex + (drag.dragDeltaY / laneHeightPx).roundToInt())
                            .coerceIn(0, (lanes.size - 1).coerceAtLeast(0))
                    } else -1

                    val scrollDeltaDuringDrag = if (drag != null) (hScrollState.value - drag.startScrollX).toFloat() else 0f
                    val rawDraggedStartMin = if (drag != null) {
                        drag.originStartMin + ((drag.dragDeltaX + scrollDeltaDuringDrag) / pxPerMin)
                    } else 0f
                    val snappedStartMin = if (drag != null) {
                        ((rawDraggedStartMin / slotMinutes).roundToInt() * slotMinutes)
                    } else 0
                    val snappedEndMin = if (drag != null) snappedStartMin + drag.durationMin else 0
                    val isDragOutOfBounds = drag != null && (snappedStartMin < dayStartMin || snappedEndMin > dayEndMin)

                    val overlappingTasks = remember(drag, dragTargetLaneIdx, snappedStartMin, snappedEndMin, lanes) {
                        if (drag == null || dragTargetLaneIdx !in lanes.indices) emptyList()
                        else {
                            lanes[dragTargetLaneIdx].tasks.filter { other ->
                                other.taskNo != drag.task.taskNo &&
                                    !other.status.equals("CANCELLED", ignoreCase = true) &&
                                    snappedStartMin < parseMinutesOfDay(other.end) &&
                                    snappedEndMin > parseMinutesOfDay(other.start)
                            }
                        }
                    }
                    val hasConflictPreview = overlappingTasks.isNotEmpty()
                    val overlapsLockedBlock = overlappingTasks.any { !it.movable }

                    // Main Timeline Layout: Sticky Left Lane Headers + Horizontally Scrollable Right Timeline
                    Box(
                        modifier = Modifier
                            .fillMaxSize()
                            .verticalScroll(rememberScrollState())
                            // Two-finger pinch zoom listener that does NOT interfere with 1-finger scroll/drag
                            .pointerInput(Unit) {
                                awaitEachGesture {
                                    awaitFirstDown(requireUnconsumed = false, pass = PointerEventPass.Initial)
                                    do {
                                        val event = awaitPointerEvent(pass = PointerEventPass.Initial)
                                        val pressedCount = event.changes.count { it.pressed }
                                        if (pressedCount >= 2) {
                                            val zoomChange = event.calculateZoom()
                                            if (abs(zoomChange - 1f) > 0.005f) {
                                                dpPerMin = (dpPerMin * zoomChange).coerceIn(0.55f, 3.5f)
                                                event.changes.forEach { it.consume() }
                                            }
                                        }
                                    } while (event.changes.any { it.pressed })
                                }
                            }
                    ) {
                        Row(modifier = Modifier.fillMaxWidth().height(totalBoardHeightDp)) {
                            // LEFT STICKY COLUMN: Corner + Oven Lane Headers
                            Column(
                                modifier = Modifier
                                    .width(laneHeaderWidthDp)
                                    .fillMaxHeight()
                                    .background(Color.White)
                            ) {
                                Box(
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .height(rulerHeightDp)
                                        .background(BakeryColors.DarkPurple),
                                    contentAlignment = Alignment.Center
                                ) {
                                    Text("Ovens", color = Color.White, fontSize = 11.sp, fontWeight = FontWeight.Bold)
                                }
                                lanes.forEachIndexed { idx, lane ->
                                    val isDropHighlight = drag != null && dragTargetLaneIdx == idx
                                    Box(
                                        modifier = Modifier
                                            .fillMaxWidth()
                                            .height(laneHeightDp)
                                            .background(if (isDropHighlight) Color(0xFFE8F1FC) else Color.White)
                                            .drawBehind {
                                                drawLine(
                                                    color = BakeryColors.BorderLight,
                                                    start = Offset(0f, size.height),
                                                    end = Offset(size.width, size.height),
                                                    strokeWidth = 2f
                                                )
                                                drawLine(
                                                    color = BakeryColors.BorderLight,
                                                    start = Offset(size.width, 0f),
                                                    end = Offset(size.width, size.height),
                                                    strokeWidth = 2f
                                                )
                                            }
                                            .padding(horizontal = 8.dp, vertical = 6.dp),
                                        contentAlignment = Alignment.CenterStart
                                    ) {
                                        Column {
                                            Text(
                                                text = lane.ovenLine,
                                                fontWeight = FontWeight.Bold,
                                                fontSize = 12.sp,
                                                color = BakeryColors.DarkPurple,
                                                maxLines = 2,
                                                overflow = TextOverflow.Ellipsis
                                            )
                                            Text(
                                                text = lane.ovenCode,
                                                fontSize = 11.sp,
                                                color = BakeryColors.MainBlue,
                                                fontWeight = FontWeight.Medium
                                            )
                                            Text(
                                                text = lane.stationCode,
                                                fontSize = 10.sp,
                                                color = BakeryColors.TextSecondary
                                            )
                                        }
                                    }
                                }
                            }

                            // RIGHT SCROLLABLE TIMELINE
                            Box(
                                modifier = Modifier
                                    .weight(1f)
                                    .fillMaxHeight()
                                    .onSizeChanged { viewportWidthPx = it.width }
                                    .horizontalScroll(hScrollState, enabled = activeDrag == null)
                            ) {
                                Box(
                                    modifier = Modifier
                                        .width(timelineWidthDp)
                                        .fillMaxHeight()
                                ) {
                                    // Background grid + hour ruler + Now line drawn on Canvas
                                    Canvas(modifier = Modifier.fillMaxSize()) {
                                        val rulerH = rulerHeightDp.toPx()
                                        // Ruler background
                                        drawRect(
                                            color = Color(0xFFEDF2F8),
                                            size = androidx.compose.ui.geometry.Size(size.width, rulerH)
                                        )
                                        // Alternating lane backgrounds & horizontal dividers
                                        for (i in lanes.indices) {
                                            val top = rulerH + i * laneHeightPx
                                            val bg = if (drag != null && dragTargetLaneIdx == i) {
                                                Color(0xFFEAF3FF)
                                            } else if (i % 2 == 0) {
                                                Color.White
                                            } else {
                                                Color(0xFFF8FAFD)
                                            }
                                            drawRect(
                                                color = bg,
                                                topLeft = Offset(0f, top),
                                                size = androidx.compose.ui.geometry.Size(size.width, laneHeightPx)
                                            )
                                            drawLine(
                                                color = BakeryColors.BorderLight,
                                                start = Offset(0f, top + laneHeightPx),
                                                end = Offset(size.width, top + laneHeightPx),
                                                strokeWidth = 2f
                                            )
                                        }

                                        // Vertical time grid lines (30-min minor, 60-min major)
                                        val stepMin = if (dpPerMin >= 2.0f) 15 else 30
                                        var m = dayStartMin
                                        while (m <= dayEndMin) {
                                            val x = (m - dayStartMin) * pxPerMin
                                            val isHour = (m % 60 == 0)
                                            drawLine(
                                                color = if (isHour) Color(0xFFCBD5E1) else Color(0xFFE8EEF5),
                                                start = Offset(x, if (isHour) 0f else rulerH),
                                                end = Offset(x, size.height),
                                                strokeWidth = if (isHour) 2f else 1f
                                            )
                                            m += stepMin
                                        }
                                    }

                                    // Ruler hour labels
                                    var labelMin = dayStartMin
                                    while (labelMin <= dayEndMin) {
                                        if (labelMin % 60 == 0 || (dpPerMin >= 2.2f && labelMin % 30 == 0)) {
                                            val xDp = ((labelMin - dayStartMin) * dpPerMin).dp
                                            Text(
                                                text = formatMinutesOfDay(labelMin),
                                                fontSize = 10.sp,
                                                fontWeight = if (labelMin % 60 == 0) FontWeight.Bold else FontWeight.Normal,
                                                color = BakeryColors.DarkPurple,
                                                modifier = Modifier
                                                    .offset(x = xDp + 3.dp, y = 8.dp)
                                            )
                                        }
                                        labelMin += 30
                                    }

                                    // Render Task Blocks in each lane
                                    lanes.forEachIndexed { laneIdx, lane ->
                                        lane.tasks.forEach { task ->
                                            val isBeingDragged = drag?.task?.taskNo == task.taskNo
                                            val isSpringing = springBack?.task?.taskNo == task.taskNo
                                            val isSaving = savingTaskNo == task.taskNo
                                            val startM = parseMinutesOfDay(task.start)
                                            val endM = parseMinutesOfDay(task.end)
                                            val durM = (endM - startM).coerceAtLeast(15)
                                            val blockX = (startM - dayStartMin) * pxPerMin
                                            val blockY = with(density) { rulerHeightDp.toPx() } + laneIdx * laneHeightPx + with(density) { 8.dp.toPx() }
                                            val blockW = (durM * dpPerMin).dp.coerceAtLeast(52.dp)
                                            val blockH = laneHeightDp - 16.dp
                                            val blockMovable = task.movable && canEdit && !isSaving

                                            if (!isSpringing) {
                                                ScheduleTaskBlock(
                                                    task = task,
                                                    movable = blockMovable,
                                                    isSaving = isSaving,
                                                    isGhostPlaceholder = isBeingDragged,
                                                    modifier = Modifier
                                                        .offset { IntOffset(blockX.roundToInt(), blockY.roundToInt()) }
                                                        .width(blockW)
                                                        .height(blockH)
                                                        .pointerInput(task.taskNo, task.version, blockMovable, pxPerMin, laneIdx) {
                                                            awaitEachGesture {
                                                                val down = awaitFirstDown(requireUnconsumed = false)
                                                                val downPos = down.position
                                                                val slop = viewConfiguration.touchSlop

                                                                if (!blockMovable) {
                                                                    // Locked or read-only: detect simple tap for summary sheet
                                                                    var moved = false
                                                                    while (true) {
                                                                        val ev = awaitPointerEvent()
                                                                        val ch = ev.changes.firstOrNull { it.id == down.id } ?: break
                                                                        if ((ch.position - downPos).getDistance() > slop) moved = true
                                                                        if (!ch.pressed) {
                                                                            if (!moved) summaryTarget = lane to task
                                                                            break
                                                                        }
                                                                    }
                                                                    return@awaitEachGesture
                                                                }

                                                                // Movable block: wait 300ms for long-press lift vs quick tap
                                                                var lifted = false
                                                                var cancelledByMove = false
                                                                var tappedUp = false

                                                                val result = withTimeoutOrNull(300L) {
                                                                    while (true) {
                                                                        val ev = awaitPointerEvent()
                                                                        val ch = ev.changes.firstOrNull { it.id == down.id } ?: return@withTimeoutOrNull
                                                                        if (!ch.pressed) {
                                                                            tappedUp = true
                                                                            return@withTimeoutOrNull
                                                                        }
                                                                        if ((ch.position - downPos).getDistance() > slop) {
                                                                            cancelledByMove = true
                                                                            return@withTimeoutOrNull
                                                                        }
                                                                    }
                                                                }

                                                                if (tappedUp) {
                                                                    summaryTarget = lane to task
                                                                    return@awaitEachGesture
                                                                }
                                                                if (cancelledByMove || result != null) {
                                                                    return@awaitEachGesture
                                                                }

                                                                // 300ms elapsed while finger held still -> Lift block!
                                                                lifted = true
                                                                haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                                                                val initialScrollX = hScrollState.value
                                                                var totalDx = 0f
                                                                var totalDy = 0f
                                                                var lastPos = downPos

                                                                fun fingerXInViewport(): Float =
                                                                    (blockX + downPos.x + totalDx) - hScrollState.value

                                                                activeDrag = ActiveDragState(
                                                                    task = task,
                                                                    originLaneIndex = laneIdx,
                                                                    originStartMin = startM,
                                                                    durationMin = durM,
                                                                    fingerOffsetInTimelineX = fingerXInViewport(),
                                                                    dragDeltaX = 0f,
                                                                    dragDeltaY = 0f,
                                                                    startScrollX = initialScrollX
                                                                )

                                                                while (true) {
                                                                    val ev = awaitPointerEvent()
                                                                    val ch = ev.changes.firstOrNull { it.id == down.id } ?: break
                                                                    if (!ch.pressed) {
                                                                        ch.consume()
                                                                        break
                                                                    }
                                                                    val delta = ch.position - lastPos
                                                                    lastPos = ch.position
                                                                    totalDx += delta.x
                                                                    totalDy += delta.y
                                                                    ch.consume()
                                                                    activeDrag = activeDrag?.copy(
                                                                        dragDeltaX = totalDx,
                                                                        dragDeltaY = totalDy,
                                                                        fingerOffsetInTimelineX = fingerXInViewport()
                                                                    )
                                                                }

                                                                // Handle Drop
                                                                val finalDrag = activeDrag
                                                                activeDrag = null
                                                                if (lifted && finalDrag != null) {
                                                                    val dropLaneIdx = (finalDrag.originLaneIndex + (finalDrag.dragDeltaY / laneHeightPx).roundToInt())
                                                                        .coerceIn(0, (lanes.size - 1).coerceAtLeast(0))
                                                                    val scrollDelta = (hScrollState.value - finalDrag.startScrollX).toFloat()
                                                                    val rawMin = finalDrag.originStartMin + ((finalDrag.dragDeltaX + scrollDelta) / pxPerMin)
                                                                    val snapStart = (rawMin / slotMinutes).roundToInt() * slotMinutes
                                                                    val snapEnd = snapStart + finalDrag.durationMin

                                                                    val dropFromX = blockX + finalDrag.dragDeltaX + scrollDelta
                                                                    val dropFromY = blockY + finalDrag.dragDeltaY
                                                                    val targetLane = lanes[dropLaneIdx]

                                                                    val outOfWindow = snapStart < dayStartMin || snapEnd > dayEndMin
                                                                    val hitsLocked = targetLane.tasks.any { other ->
                                                                        other.taskNo != task.taskNo &&
                                                                            !other.status.equals("CANCELLED", ignoreCase = true) &&
                                                                            !other.movable &&
                                                                            snapStart < parseMinutesOfDay(other.end) &&
                                                                            snapEnd > parseMinutesOfDay(other.start)
                                                                    }

                                                                    when {
                                                                        outOfWindow -> {
                                                                            triggerSpringBack(task, dropFromX, dropFromY, blockX, blockY)
                                                                            scope.launch {
                                                                                snackbarHostState.showSnackbar("Cannot move outside day window (${board.dayStart}-${board.dayEnd}).")
                                                                            }
                                                                        }
                                                                        hitsLocked -> {
                                                                            triggerSpringBack(task, dropFromX, dropFromY, blockX, blockY)
                                                                            scope.launch {
                                                                                snackbarHostState.showSnackbar("Cannot drop onto a locked task.")
                                                                            }
                                                                        }
                                                                        else -> {
                                                                            val newStartStr = "${board.date} ${formatMinutesOfDay(snapStart)}"
                                                                            executeMove(
                                                                                task = task,
                                                                                targetOvenCode = targetLane.ovenCode,
                                                                                newStartStr = newStartStr,
                                                                                expectedVersion = task.version,
                                                                                springBackFrom = dropFromX to dropFromY,
                                                                                springBackTo = blockX to blockY
                                                                            )
                                                                        }
                                                                    }
                                                                }
                                                            }
                                                        }
                                                )
                                            }
                                        }
                                    }

                                    // Dynamic "Now" vertical indicator line
                                    if (nowMin in dayStartMin..dayEndMin) {
                                        val nowX = (nowMin - dayStartMin) * pxPerMin
                                        Canvas(modifier = Modifier.fillMaxSize()) {
                                            drawLine(
                                                color = BakeryColors.OfflineRed,
                                                start = Offset(nowX, 0f),
                                                end = Offset(nowX, size.height),
                                                strokeWidth = 3.5f
                                            )
                                            drawCircle(
                                                color = BakeryColors.OfflineRed,
                                                radius = 8f,
                                                center = Offset(nowX, rulerHeightDp.toPx())
                                            )
                                        }
                                    }

                                    // Spring-back animated block overlay
                                    springBack?.let { sb ->
                                        val animPos = remember(sb) { Animatable(Offset(sb.fromX, sb.fromY), Offset.VectorConverter) }
                                        LaunchedEffect(sb) {
                                            animPos.animateTo(Offset(sb.toX, sb.toY), animationSpec = tween(240))
                                            springBack = null
                                        }
                                        val durM = (parseMinutesOfDay(sb.task.end) - parseMinutesOfDay(sb.task.start)).coerceAtLeast(15)
                                        ScheduleTaskBlock(
                                            task = sb.task,
                                            movable = true,
                                            isSaving = false,
                                            isGhostPlaceholder = false,
                                            modifier = Modifier
                                                .offset { IntOffset(animPos.value.x.roundToInt(), animPos.value.y.roundToInt()) }
                                                .width((durM * dpPerMin).dp.coerceAtLeast(52.dp))
                                                .height(laneHeightDp - 16.dp)
                                        )
                                    }

                                    // Floating Lifted Dragged Block + Snapped Preview + Floating Time Pill
                                    if (drag != null && dragTargetLaneIdx in lanes.indices) {
                                        val snappedX = (snappedStartMin - dayStartMin) * pxPerMin
                                        val targetLaneY = with(density) { rulerHeightDp.toPx() } + dragTargetLaneIdx * laneHeightPx + with(density) { 8.dp.toPx() }
                                        val blockW = (drag.durationMin * dpPerMin).dp.coerceAtLeast(52.dp)
                                        val blockH = laneHeightDp - 16.dp
                                        val showRedDashed = hasConflictPreview || isDragOutOfBounds

                                        // Snapped target drop guide with dashed red outline on conflict
                                        Box(
                                            modifier = Modifier
                                                .offset { IntOffset(snappedX.roundToInt(), targetLaneY.roundToInt()) }
                                                .width(blockW)
                                                .height(blockH)
                                                .drawBehind {
                                                    drawRoundRect(
                                                        color = if (showRedDashed) BakeryColors.OfflineRed else BakeryColors.MainBlue,
                                                        cornerRadius = CornerRadius(18f, 18f),
                                                        style = Stroke(
                                                            width = if (showRedDashed) 6f else 4f,
                                                            pathEffect = PathEffect.dashPathEffect(floatArrayOf(14f, 8f), 0f)
                                                        )
                                                    )
                                                }
                                        )

                                        // Lifted block following finger (slightly scaled up & elevated)
                                        val originX = (drag.originStartMin - dayStartMin) * pxPerMin
                                        val originY = with(density) { rulerHeightDp.toPx() } + drag.originLaneIndex * laneHeightPx + with(density) { 8.dp.toPx() }
                                        val liftedX = originX + drag.dragDeltaX + scrollDeltaDuringDrag
                                        val liftedY = originY + drag.dragDeltaY

                                        ScheduleTaskBlock(
                                            task = drag.task,
                                            movable = true,
                                            isSaving = false,
                                            isGhostPlaceholder = false,
                                            isConflictOutlined = showRedDashed,
                                            modifier = Modifier
                                                .offset { IntOffset(liftedX.roundToInt(), liftedY.roundToInt()) }
                                                .width(blockW)
                                                .height(blockH)
                                                .scale(1.05f)
                                                .shadow(10.dp, RoundedCornerShape(8.dp))
                                        )

                                        // Floating snapped time label above lifted block
                                        val targetOvenCode = lanes[dragTargetLaneIdx].ovenCode
                                        val pillLabel = buildString {
                                            append("$targetOvenCode • ${formatMinutesOfDay(snappedStartMin)}-${formatMinutesOfDay(snappedEndMin)}")
                                            if (isDragOutOfBounds) append(" (Out of day)")
                                            else if (overlapsLockedBlock) append(" (Locked)")
                                            else if (hasConflictPreview) append(" (Conflict)")
                                        }
                                        Surface(
                                            shape = RoundedCornerShape(12.dp),
                                            color = if (showRedDashed) BakeryColors.OfflineRed else BakeryColors.DarkPurple,
                                            modifier = Modifier
                                                .offset {
                                                    IntOffset(
                                                        liftedX.roundToInt().coerceAtLeast(0),
                                                        (liftedY - with(density) { 30.dp.toPx() }).roundToInt().coerceAtLeast(0)
                                                    )
                                                }
                                        ) {
                                            Text(
                                                text = pillLabel,
                                                color = Color.White,
                                                fontSize = 11.sp,
                                                fontWeight = FontWeight.Bold,
                                                modifier = Modifier.padding(horizontal = 8.dp, vertical = 3.dp)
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
    }

    // Read-only Task Summary Bottom Sheet (tap without drag)
    summaryTarget?.let { (lane, task) ->
        ModalBottomSheet(
            onDismissRequest = { summaryTarget = null },
            containerColor = Color.White
        ) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 18.dp)
                    .padding(bottom = 28.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text(task.productName, style = MaterialTheme.typography.titleLarge)
                    StatusPill(taskStatusLabel(task.status, task.statusLabel), taskStatusColor(task.status))
                }
                Text("Task No: ${task.taskNo} (${task.productCode})", style = MaterialTheme.typography.bodyMedium)
                Text("Oven Line: ${lane.ovenLine} (${lane.ovenCode})", style = MaterialTheme.typography.bodyMedium)
                Text("Time: ${task.start} ~ ${fmtTimeOnly(task.end)}", style = MaterialTheme.typography.bodyMedium)
                Text("Planned Qty: ${task.plannedQty} • Batches: ${task.batchCount}", style = MaterialTheme.typography.bodyMedium)
                if (!task.movable && !task.lockedReason.isNullOrBlank()) {
                    Text(
                        text = "Locked: ${task.lockedReason}",
                        style = MaterialTheme.typography.bodySmall,
                        color = BakeryColors.OfflineRed
                    )
                }
                Spacer(Modifier.height(6.dp))
                Button(
                    onClick = {
                        summaryTarget = null
                        onOpenTaskDetail(task.taskNo)
                    },
                    colors = ButtonDefaults.buttonColors(containerColor = BakeryColors.MainBlue),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Text("Open task", fontWeight = FontWeight.Bold)
                }
            }
        }
    }

    // 409 SCHEDULE_CONFLICT Bottom Sheet (server-provided conflicts & suggestedSlots)
    conflictSheet?.let { cs ->
        ModalBottomSheet(
            onDismissRequest = { conflictSheet = null },
            containerColor = Color.White
        ) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .verticalScroll(rememberScrollState())
                    .padding(horizontal = 18.dp)
                    .padding(bottom = 28.dp),
                verticalArrangement = Arrangement.spacedBy(10.dp)
            ) {
                Text("Schedule Conflict", style = MaterialTheme.typography.titleLarge, color = BakeryColors.OfflineRed)
                Text(cs.message, style = MaterialTheme.typography.bodyMedium)

                if (cs.details.conflicts.isNotEmpty()) {
                    Text("Conflicting Tasks on ${cs.targetOvenCode}:", style = MaterialTheme.typography.titleMedium)
                    cs.details.conflicts.forEach { conf ->
                        Card(
                            modifier = Modifier.fillMaxWidth(),
                            colors = CardDefaults.cardColors(containerColor = Color(0xFFFDECEC)),
                            border = BorderStroke(1.dp, BakeryColors.OfflineRed.copy(alpha = 0.4f))
                        ) {
                            Column(modifier = Modifier.padding(10.dp)) {
                                Text("${conf.productName} (${conf.taskNo})", fontWeight = FontWeight.Bold, fontSize = 13.sp)
                                Text("${conf.start} ~ ${fmtTimeOnly(conf.end)}", fontSize = 12.sp, color = BakeryColors.TextSecondary)
                            }
                        }
                    }
                }

                if (cs.details.suggestedSlots.isNotEmpty()) {
                    Text("Suggested Alternative Start Times:", style = MaterialTheme.typography.titleMedium)
                    cs.details.suggestedSlots.forEach { slot ->
                        OutlinedButton(
                            onClick = {
                                conflictSheet = null
                                executeMove(
                                    task = cs.task,
                                    targetOvenCode = cs.targetOvenCode,
                                    newStartStr = slot,
                                    expectedVersion = cs.task.version
                                )
                            },
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Text("Move to ${cs.targetOvenCode} at $slot", color = BakeryColors.MainBlue, fontWeight = FontWeight.Bold)
                        }
                    }
                } else {
                    Text("No alternative slots suggested by server.", style = MaterialTheme.typography.bodySmall)
                }

                TextButton(
                    onClick = { conflictSheet = null },
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Text("Keep Original Plan")
                }
            }
        }
    }
}

@Composable
private fun ScheduleTaskBlock(
    task: OvenScheduleTask,
    movable: Boolean,
    isSaving: Boolean,
    isGhostPlaceholder: Boolean,
    isConflictOutlined: Boolean = false,
    modifier: Modifier = Modifier
) {
    val baseColor = taskStatusColor(task.status)
    val bgColor = if (isGhostPlaceholder) baseColor.copy(alpha = 0.25f) else baseColor.copy(alpha = 0.92f)

    Box(
        modifier = modifier
            .clip(RoundedCornerShape(8.dp))
            .background(bgColor)
            .then(
                if (isConflictOutlined) {
                    Modifier.drawBehind {
                        drawRoundRect(
                            color = BakeryColors.OfflineRed,
                            cornerRadius = CornerRadius(16f, 16f),
                            style = Stroke(
                                width = 6f,
                                pathEffect = PathEffect.dashPathEffect(floatArrayOf(12f, 8f), 0f)
                            )
                        )
                    }
                } else {
                    Modifier
                }
            )
            .padding(horizontal = 6.dp, vertical = 4.dp)
    ) {
        Column(
            modifier = Modifier.fillMaxSize(),
            verticalArrangement = Arrangement.SpaceBetween
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Text(
                    text = task.productName,
                    color = Color.White,
                    fontWeight = FontWeight.Bold,
                    fontSize = 11.sp,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f)
                )
                if (!movable) {
                    Spacer(Modifier.width(3.dp))
                    Icon(
                        imageVector = Icons.Default.Lock,
                        contentDescription = "Locked",
                        tint = Color.White.copy(alpha = 0.9f),
                        modifier = Modifier.size(12.dp)
                    )
                }
            }
            Text(
                text = task.taskNo,
                color = Color.White.copy(alpha = 0.9f),
                fontSize = 10.sp,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis
            )
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween
            ) {
                Text(
                    text = "${fmtTimeOnly(task.start)}-${fmtTimeOnly(task.end)}",
                    color = Color.White.copy(alpha = 0.92f),
                    fontSize = 10.sp,
                    maxLines = 1
                )
                Text(
                    text = "Qty ${task.plannedQty}",
                    color = Color.White,
                    fontWeight = FontWeight.Bold,
                    fontSize = 10.sp,
                    maxLines = 1
                )
            }
        }

        if (isSaving) {
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(Color.Black.copy(alpha = 0.45f)),
                contentAlignment = Alignment.Center
            ) {
                CircularProgressIndicator(color = Color.White, strokeWidth = 2.dp, modifier = Modifier.size(20.dp))
            }
        }
    }
}
