package com.suimei.mes.ui.components

import android.graphics.Bitmap
import android.graphics.Color as AndroidColor
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.suimei.mes.R
import com.suimei.mes.api.MesApiClient
import com.suimei.mes.model.AnnotationModel
import com.suimei.mes.ui.theme.SuimeiColors
import kotlin.math.atan2
import kotlin.math.cos
import kotlin.math.hypot
import kotlin.math.max
import kotlin.math.min
import kotlin.math.round
import kotlin.math.sin

private fun parseHexColor(hex: String): Color {
    return try {
        Color(AndroidColor.parseColor(hex))
    } catch (_: Exception) {
        Color(0xFFE53935)
    }
}

/**
 * Computes the exact aspect-fit rectangle of a bitmap inside a container canvas so that normalized (0..100)
 * annotations remain accurately aligned across scaling and screen rotation.
 */
private fun computeImageRect(containerW: Float, containerH: Float, bmpW: Int, bmpH: Int): RectBounds {
    if (containerW <= 0f || containerH <= 0f || bmpW <= 0 || bmpH <= 0) {
        return RectBounds(0f, 0f, containerW, containerH)
    }
    val imgRatio = bmpW.toFloat() / bmpH.toFloat()
    val boxRatio = containerW / containerH
    return if (imgRatio > boxRatio) {
        val drawW = containerW
        val drawH = containerW / imgRatio
        RectBounds(0f, (containerH - drawH) / 2f, drawW, drawH)
    } else {
        val drawH = containerH
        val drawW = containerH * imgRatio
        RectBounds((containerW - drawW) / 2f, 0f, drawW, drawH)
    }
}

private data class RectBounds(val left: Float, val top: Float, val width: Float, val height: Float)

private fun DrawScope.drawAnnotations(annotations: List<AnnotationModel>, bounds: RectBounds, strokeWidthPx: Float) {
    for (ann in annotations) {
        val c = parseHexColor(ann.color)
        val sx = bounds.left + (ann.x1.toFloat() / 100f) * bounds.width
        val sy = bounds.top + (ann.y1.toFloat() / 100f) * bounds.height
        val ex = bounds.left + (ann.x2.toFloat() / 100f) * bounds.width
        val ey = bounds.top + (ann.y2.toFloat() / 100f) * bounds.height

        if (ann.shape.equals("circle", ignoreCase = true)) {
            val l = min(sx, ex)
            val t = min(sy, ey)
            val w = max(2f, kotlin.math.abs(ex - sx))
            val h = max(2f, kotlin.math.abs(ey - sy))
            drawOval(
                color = c,
                topLeft = Offset(l, t),
                size = Size(w, h),
                style = Stroke(width = strokeWidthPx)
            )
        } else {
            // Arrow from (sx, sy) to (ex, ey)
            drawLine(color = c, start = Offset(sx, sy), end = Offset(ex, ey), strokeWidth = strokeWidthPx)
            val angle = atan2((ey - sy).toDouble(), (ex - sx).toDouble())
            val headLen = strokeWidthPx * 4.2f
            val a1 = angle - Math.PI / 6.0
            val a2 = angle + Math.PI / 6.0
            drawLine(
                color = c,
                start = Offset(ex, ey),
                end = Offset((ex - headLen * cos(a1)).toFloat(), (ey - headLen * sin(a1)).toFloat()),
                strokeWidth = strokeWidthPx
            )
            drawLine(
                color = c,
                start = Offset(ex, ey),
                end = Offset((ex - headLen * cos(a2)).toFloat(), (ey - headLen * sin(a2)).toFloat()),
                strokeWidth = strokeWidthPx
            )
        }
    }
}

/**
 * Loads a remote photo (falling back to no-picture.png on failure) and draws normalized (0-100) annotations on top.
 * Tapping opens a full-screen zoom viewer.
 */
@Composable
fun AnnotatedRemotePhoto(
    api: MesApiClient,
    photoUrl: String,
    annotations: List<AnnotationModel>,
    modifier: Modifier = Modifier,
    enableZoom: Boolean = true
) {
    var bitmap by remember(photoUrl) { mutableStateOf<Bitmap?>(null) }
    var loaded by remember(photoUrl) { mutableStateOf(false) }
    var showFullScreen by remember { mutableStateOf(false) }

    LaunchedEffect(photoUrl) {
        loaded = false
        bitmap = if (photoUrl.isNotBlank()) api.loadBitmap(photoUrl) else null
        loaded = true
    }

    Box(
        modifier = modifier
            .background(Color(0xFFEDF1F7), RoundedCornerShape(8.dp))
            .clickable(enabled = enableZoom) { showFullScreen = true },
        contentAlignment = Alignment.Center
    ) {
        val bmp = bitmap
        if (!loaded) {
            CircularProgressIndicator(modifier = Modifier.size(24.dp), strokeWidth = 2.dp, color = SuimeiColors.MainBlue)
        } else if (bmp == null) {
            Image(
                painter = painterResource(R.drawable.no_picture),
                contentDescription = "No picture",
                modifier = Modifier.fillMaxSize().padding(8.dp),
                contentScale = ContentScale.Fit
            )
        } else {
            Image(
                bitmap = bmp.asImageBitmap(),
                contentDescription = "Exception photo",
                modifier = Modifier.fillMaxSize(),
                contentScale = ContentScale.Fit
            )
            Canvas(modifier = Modifier.fillMaxSize()) {
                val bounds = computeImageRect(size.width, size.height, bmp.width, bmp.height)
                drawAnnotations(annotations, bounds, strokeWidthPx = 4f)
            }
        }
    }

    if (showFullScreen) {
        Dialog(
            onDismissRequest = { showFullScreen = false },
            properties = DialogProperties(usePlatformDefaultWidth = false)
        ) {
            Surface(modifier = Modifier.fillMaxSize(), color = Color.Black) {
                Column(modifier = Modifier.fillMaxSize()) {
                    Row(
                        modifier = Modifier.fillMaxWidth().padding(12.dp),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Text(
                            text = "Photo Preview (${annotations.size} annotations)",
                            color = Color.White,
                            fontWeight = FontWeight.Bold
                        )
                        TextButton(onClick = { showFullScreen = false }) {
                            Text("Close", color = SuimeiColors.MainOrange, fontWeight = FontWeight.Bold)
                        }
                    }
                    Box(modifier = Modifier.weight(1f).fillMaxWidth().padding(8.dp), contentAlignment = Alignment.Center) {
                        val bmp = bitmap
                        if (bmp != null) {
                            Image(
                                bitmap = bmp.asImageBitmap(),
                                contentDescription = "Zoomed photo",
                                modifier = Modifier.fillMaxSize(),
                                contentScale = ContentScale.Fit
                            )
                            Canvas(modifier = Modifier.fillMaxSize()) {
                                val bounds = computeImageRect(size.width, size.height, bmp.width, bmp.height)
                                drawAnnotations(annotations, bounds, strokeWidthPx = 6f)
                            }
                        } else {
                            Image(
                                painter = painterResource(R.drawable.no_picture),
                                contentDescription = "No picture",
                                modifier = Modifier.size(160.dp),
                                contentScale = ContentScale.Fit
                            )
                        }
                    }
                }
            }
        }
    }
}

/**
 * Interactive Photo Annotation Editor (S2 1.10):
 * - Circle & Arrow tools, Undo, Clear, Done
 * - Max 10 annotations per photo
 * - Normalized 0..100 coordinates relative to photo bounds (never screen pixels)
 * - Circle enforces x2 > x1 and y2 > y1; Arrow enforces two distinct points.
 */
@Composable
fun PhotoAnnotationEditorDialog(
    bitmap: Bitmap?,
    initialAnnotations: List<AnnotationModel>,
    onDismiss: () -> Unit,
    onDone: (List<AnnotationModel>) -> Unit
) {
    var tool by remember { mutableStateOf("circle") }
    var colorHex by remember { mutableStateOf("#E53935") }
    var annotations by remember { mutableStateOf(initialAnnotations) }
    var dragStart by remember { mutableStateOf<Offset?>(null) }
    var dragEnd by remember { mutableStateOf<Offset?>(null) }
    var canvasSize by remember { mutableStateOf(IntSize.Zero) }
    var notice by remember { mutableStateOf<String?>(null) }

    Dialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false)
    ) {
        Surface(modifier = Modifier.fillMaxSize(), color = Color(0xFF101824)) {
            Column(modifier = Modifier.fillMaxSize().padding(12.dp)) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text(
                        "Annotate Photo (${annotations.size}/10)",
                        color = Color.White,
                        fontWeight = FontWeight.Bold,
                        fontSize = 16.sp
                    )
                    Button(
                        onClick = { onDone(annotations) },
                        colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.MainBlue)
                    ) {
                        Text("Done")
                    }
                }

                Spacer(Modifier.height(8.dp))

                // Tool bar: Circle, Arrow, Undo, Clear
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    FilterChip(
                        selected = tool == "circle",
                        onClick = { tool = "circle" },
                        label = { Text("Circle") }
                    )
                    FilterChip(
                        selected = tool == "arrow",
                        onClick = { tool = "arrow" },
                        label = { Text("Arrow") }
                    )
                    Spacer(Modifier.weight(1f))
                    OutlinedButton(
                        onClick = { if (annotations.isNotEmpty()) annotations = annotations.dropLast(1) },
                        border = BorderStroke(1.dp, Color.White)
                    ) {
                        Text("Undo", color = Color.White, fontSize = 12.sp)
                    }
                    OutlinedButton(
                        onClick = { annotations = emptyList() },
                        border = BorderStroke(1.dp, SuimeiColors.MainOrange)
                    ) {
                        Text("Clear", color = SuimeiColors.MainOrange, fontSize = 12.sp)
                    }
                }

                // Color choices
                Row(
                    modifier = Modifier.fillMaxWidth().padding(vertical = 4.dp),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text("Color:", color = Color.LightGray, fontSize = 12.sp)
                    listOf("#E53935" to "Red", "#F79420" to "Orange", "#2666BC" to "Blue").forEach { (hex, label) ->
                        FilterChip(
                            selected = colorHex == hex,
                            onClick = { colorHex = hex },
                            label = { Text(label, fontSize = 11.sp) }
                        )
                    }
                }

                if (notice != null) {
                    Text(notice!!, color = SuimeiColors.MainGold, fontSize = 12.sp, modifier = Modifier.padding(bottom = 4.dp))
                }

                // Interactive drawing canvas over photo
                Box(
                    modifier = Modifier
                        .weight(1f)
                        .fillMaxWidth()
                        .background(Color.Black, RoundedCornerShape(8.dp))
                        .onSizeChanged { canvasSize = it }
                        .pointerInput(tool, colorHex, annotations) {
                            detectDragGestures(
                                onDragStart = { offset ->
                                    if (annotations.size >= 10) {
                                        notice = "At most 10 annotations are allowed per photo."
                                        return@detectDragGestures
                                    }
                                    notice = null
                                    dragStart = offset
                                    dragEnd = offset
                                },
                                onDrag = { change, _ ->
                                    if (dragStart != null) {
                                        dragEnd = change.position
                                    }
                                },
                                onDragEnd = {
                                    val s = dragStart
                                    val e = dragEnd
                                    dragStart = null
                                    dragEnd = null
                                    if (s != null && e != null && annotations.size < 10) {
                                        val bw = bitmap?.width ?: canvasSize.width
                                        val bh = bitmap?.height ?: canvasSize.height
                                        val bounds = computeImageRect(canvasSize.width.toFloat(), canvasSize.height.toFloat(), bw, bh)
                                        if (bounds.width > 1f && bounds.height > 1f) {
                                            val nx1 = (((s.x - bounds.left) / bounds.width) * 100.0).coerceIn(0.0, 100.0)
                                            val ny1 = (((s.y - bounds.top) / bounds.height) * 100.0).coerceIn(0.0, 100.0)
                                            val nx2 = (((e.x - bounds.left) / bounds.width) * 100.0).coerceIn(0.0, 100.0)
                                            val ny2 = (((e.y - bounds.top) / bounds.height) * 100.0).coerceIn(0.0, 100.0)

                                            if (tool == "circle") {
                                                val left = min(nx1, nx2)
                                                val top = min(ny1, ny2)
                                                val right = max(nx1, nx2)
                                                val bottom = max(ny1, ny2)
                                                if (right - left >= 1.5 && bottom - top >= 1.5) {
                                                    annotations = annotations + AnnotationModel(
                                                        shape = "circle",
                                                        x1 = round(left * 100.0) / 100.0,
                                                        y1 = round(top * 100.0) / 100.0,
                                                        x2 = round(right * 100.0) / 100.0,
                                                        y2 = round(bottom * 100.0) / 100.0,
                                                        color = colorHex
                                                    )
                                                }
                                            } else {
                                                if (hypot(nx2 - nx1, ny2 - ny1) >= 1.5) {
                                                    annotations = annotations + AnnotationModel(
                                                        shape = "arrow",
                                                        x1 = round(nx1 * 100.0) / 100.0,
                                                        y1 = round(ny1 * 100.0) / 100.0,
                                                        x2 = round(nx2 * 100.0) / 100.0,
                                                        y2 = round(ny2 * 100.0) / 100.0,
                                                        color = colorHex
                                                    )
                                                }
                                            }
                                        }
                                    }
                                },
                                onDragCancel = {
                                    dragStart = null
                                    dragEnd = null
                                }
                            )
                        },
                    contentAlignment = Alignment.Center
                ) {
                    if (bitmap != null) {
                        Image(
                            bitmap = bitmap.asImageBitmap(),
                            contentDescription = "Annotate target",
                            modifier = Modifier.fillMaxSize(),
                            contentScale = ContentScale.Fit
                        )
                    } else {
                        Image(
                            painter = painterResource(R.drawable.no_picture),
                            contentDescription = "No picture",
                            modifier = Modifier.size(120.dp)
                        )
                    }

                    Canvas(modifier = Modifier.fillMaxSize()) {
                        val bw = bitmap?.width ?: size.width.toInt()
                        val bh = bitmap?.height ?: size.height.toInt()
                        val bounds = computeImageRect(size.width, size.height, bw, bh)
                        drawAnnotations(annotations, bounds, strokeWidthPx = 6f)

                        val s = dragStart
                        val e = dragEnd
                        if (s != null && e != null) {
                            val c = parseHexColor(colorHex)
                            if (tool == "circle") {
                                val l = min(s.x, e.x)
                                val t = min(s.y, e.y)
                                drawOval(
                                    color = c,
                                    topLeft = Offset(l, t),
                                    size = Size(max(2f, kotlin.math.abs(e.x - s.x)), max(2f, kotlin.math.abs(e.y - s.y))),
                                    style = Stroke(width = 6f)
                                )
                            } else {
                                drawLine(color = c, start = s, end = e, strokeWidth = 6f)
                            }
                        }
                    }
                }
            }
        }
    }
}
