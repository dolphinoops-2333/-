package com.goldencrust.bakery.ui.components

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.Uri
import android.provider.OpenableColumns
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.goldencrust.bakery.R
import com.goldencrust.bakery.api.BakeryApiClient
import com.goldencrust.bakery.ui.theme.BakeryColors
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.ByteArrayOutputStream
import java.text.DecimalFormat

/** Format numbers cleanly without trailing .0 when whole. */
fun fmtQty(v: Double): String {
    val df = DecimalFormat("0.####")
    return df.format(v)
}

/** Format percentage with up to 2 decimal places cleanly. */
fun fmtPct(v: Double): String {
    val df = DecimalFormat("0.##")
    return "${df.format(v)}%"
}

/** Normalize date/datetime strings to yyyy-MM-dd where a pure date is shown. */
fun fmtDateOnly(raw: String?): String {
    if (raw.isNullOrBlank()) return "--"
    return if (raw.length >= 10) raw.substring(0, 10) else raw
}

/** Extract HH:mm from a yyyy-MM-dd HH:mm string, or return raw if shorter. */
fun fmtTimeOnly(raw: String?): String {
    if (raw.isNullOrBlank()) return "--:--"
    return if (raw.length >= 16) raw.substring(11, 16) else raw
}

/** Format role code nicely for display. */
fun fmtRoleName(role: String?): String = when (role?.uppercase()) {
    "BAKER" -> "Baker"
    "FRESHNESS_CHECKER" -> "Freshness Checker"
    "STORE_MANAGER" -> "Store Manager"
    "AREA_SUPERVISOR" -> "Area Supervisor"
    else -> role ?: ""
}

/**
 * Top application bar showing Shift / Store, Business Date (yyyy-MM-dd), optional action button,
 * and top-right Online (green) / Offline (red) indicator.
 */
@Composable
fun BakeryTopBar(
    title: String,
    subtitle: String,
    isOnline: Boolean,
    modifier: Modifier = Modifier,
    leadingAction: (@Composable () -> Unit)? = null,
    trailingAction: (@Composable () -> Unit)? = null
) {
    Surface(
        color = BakeryColors.DarkPurple,
        modifier = modifier.fillMaxWidth()
    ) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .statusBarsPadding()
                .padding(horizontal = 12.dp, vertical = 10.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.SpaceBetween
        ) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                modifier = Modifier.weight(1f)
            ) {
                if (leadingAction != null) {
                    leadingAction()
                    Spacer(Modifier.width(4.dp))
                }
                Column(modifier = Modifier.weight(1f)) {
                    Text(
                        text = title.ifBlank { "Golden Crust" },
                        color = Color.White,
                        fontWeight = FontWeight.Bold,
                        fontSize = 15.sp,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis
                    )
                    if (subtitle.isNotBlank()) {
                        Text(
                            text = subtitle,
                            color = Color(0xFFD6E4F7),
                            fontSize = 11.sp,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis
                        )
                    }
                }
            }
            Row(verticalAlignment = Alignment.CenterVertically) {
                if (trailingAction != null) {
                    trailingAction()
                    Spacer(Modifier.width(8.dp))
                }
                OnlineStatusBadge(isOnline = isOnline)
            }
        }
    }
}

@Composable
fun OnlineStatusBadge(isOnline: Boolean) {
    Surface(
        shape = RoundedCornerShape(16.dp),
        color = if (isOnline) Color(0xFF153E2B) else Color(0xFF4A1818),
        border = BorderStroke(1.dp, if (isOnline) BakeryColors.OnlineGreen else BakeryColors.OfflineRed)
    ) {
        Row(
            modifier = Modifier.padding(horizontal = 9.dp, vertical = 4.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            Box(
                modifier = Modifier
                    .size(7.dp)
                    .clip(CircleShape)
                    .background(if (isOnline) BakeryColors.OnlineGreen else BakeryColors.OfflineRed)
            )
            Spacer(Modifier.width(5.dp))
            Text(
                text = if (isOnline) "Online" else "Offline",
                color = if (isOnline) Color(0xFF81F499) else Color(0xFFFF8A80),
                fontSize = 11.sp,
                fontWeight = FontWeight.Bold
            )
        }
    }
}

@Composable
fun StatusPill(
    text: String,
    bgColor: Color,
    textColor: Color = Color.White,
    modifier: Modifier = Modifier
) {
    Surface(
        shape = RoundedCornerShape(12.dp),
        color = bgColor,
        modifier = modifier
    ) {
        Text(
            text = text,
            color = textColor,
            fontSize = 11.sp,
            fontWeight = FontWeight.Bold,
            maxLines = 1,
            modifier = Modifier.padding(horizontal = 8.dp, vertical = 3.dp)
        )
    }
}

@Composable
fun ColorLegendRow(items: List<Pair<String, Color>>, modifier: Modifier = Modifier) {
    Row(
        modifier = modifier
            .fillMaxWidth()
            .padding(horizontal = 12.dp, vertical = 4.dp),
        horizontalArrangement = Arrangement.spacedBy(10.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        items.forEach { (label, color) ->
            Row(verticalAlignment = Alignment.CenterVertically) {
                Box(
                    modifier = Modifier
                        .size(9.dp)
                        .clip(CircleShape)
                        .background(color)
                )
                Spacer(Modifier.width(4.dp))
                Text(label, fontSize = 11.sp, color = BakeryColors.TextSecondary)
            }
        }
    }
}

fun taskStatusColor(status: String): Color = when (status.uppercase()) {
    "SCHEDULED" -> BakeryColors.DarkBlue
    "STARTED" -> BakeryColors.MainBlue
    "PAUSED" -> BakeryColors.MainOrange
    "FRESHNESS_CHECK" -> BakeryColors.LightBlue
    "COMPLETED" -> BakeryColors.DarkGreen
    "CANCELLED" -> BakeryColors.StatusClosedGrey
    else -> BakeryColors.StatusClosedGrey
}

fun taskStatusLabel(status: String, fallback: String = ""): String {
    if (fallback.isNotBlank()) return fallback
    return when (status.uppercase()) {
        "SCHEDULED" -> "Scheduled"
        "STARTED" -> "Started"
        "PAUSED" -> "Paused"
        "FRESHNESS_CHECK" -> "Freshness check"
        "COMPLETED" -> "Completed"
        "CANCELLED" -> "Cancelled"
        else -> status
    }
}

/**
 * Alert status color rule (Spec 1.11):
 * Open & Acknowledged = Green, Assigned = Amber, Processing = Blue, Resolved & Closed = Grey.
 */
fun alertStatusColor(status: String): Color = when (status.uppercase()) {
    "OPEN", "ACKNOWLEDGED" -> BakeryColors.StatusOpenGreen
    "ASSIGNED" -> BakeryColors.StatusAssignedAmber
    "PROCESSING" -> BakeryColors.StatusProcessingBlue
    "RESOLVED", "CLOSED" -> BakeryColors.StatusClosedGrey
    else -> BakeryColors.DarkBlue
}

fun alertStatusLabel(status: String): String = when (status.uppercase()) {
    "OPEN" -> "Open"
    "ACKNOWLEDGED" -> "Acknowledged"
    "ASSIGNED" -> "Assigned"
    "PROCESSING" -> "Processing"
    "RESOLVED" -> "Resolved"
    "CLOSED" -> "Closed"
    else -> status
}

fun freshnessGradeColor(grade: String?): Color = when (grade?.uppercase()) {
    "A" -> BakeryColors.OnlineGreen
    "B" -> BakeryColors.MainOrange
    "C" -> BakeryColors.OfflineRed
    else -> BakeryColors.StatusClosedGrey
}

/**
 * Loads a remote image URL (or relative path resolved against API origin) with automatic fallback
 * to R.drawable.no_picture (no-picture.png) when missing or failed.
 */
@Composable
fun RemotePhotoBox(
    urlOrPath: String,
    apiClient: BakeryApiClient,
    contentDescription: String,
    modifier: Modifier = Modifier
) {
    var bitmap by remember(urlOrPath) { mutableStateOf<Bitmap?>(null) }
    var loaded by remember(urlOrPath) { mutableStateOf(false) }

    LaunchedEffect(urlOrPath) {
        loaded = false
        bitmap = withContext(Dispatchers.IO) {
            apiClient.fetchImageBitmap(urlOrPath)
        }
        loaded = true
    }

    Box(
        modifier = modifier
            .clip(RoundedCornerShape(8.dp))
            .background(Color(0xFFEEF2F7)),
        contentAlignment = Alignment.Center
    ) {
        if (!loaded) {
            CircularProgressIndicator(modifier = Modifier.size(24.dp), strokeWidth = 2.dp, color = BakeryColors.MainBlue)
        } else if (bitmap != null) {
            Image(
                bitmap = bitmap!!.asImageBitmap(),
                contentDescription = contentDescription,
                contentScale = ContentScale.Crop,
                modifier = Modifier.fillMaxSize()
            )
        } else {
            Image(
                painter = painterResource(R.drawable.no_picture),
                contentDescription = "No picture",
                contentScale = ContentScale.Fit,
                modifier = Modifier.fillMaxSize().padding(8.dp)
            )
        }
    }
}

@Composable
fun LoadingStateBox(message: String = "Loading...") {
    Box(
        modifier = Modifier
            .fillMaxWidth()
            .padding(32.dp),
        contentAlignment = Alignment.Center
    ) {
        Column(horizontalAlignment = Alignment.CenterHorizontally) {
            CircularProgressIndicator(color = BakeryColors.MainBlue)
            Spacer(Modifier.height(10.dp))
            Text(message, style = MaterialTheme.typography.bodyMedium, color = BakeryColors.TextSecondary)
        }
    }
}

@Composable
fun EmptyStateBox(title: String, subtitle: String = "") {
    Card(
        modifier = Modifier
            .fillMaxWidth()
            .padding(16.dp),
        colors = CardDefaults.cardColors(containerColor = Color.White),
        border = BorderStroke(1.dp, BakeryColors.BorderLight)
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(24.dp),
            horizontalAlignment = Alignment.CenterHorizontally
        ) {
            Text(title, style = MaterialTheme.typography.titleMedium, color = BakeryColors.DarkPurple)
            if (subtitle.isNotBlank()) {
                Spacer(Modifier.height(6.dp))
                Text(subtitle, style = MaterialTheme.typography.bodySmall, color = BakeryColors.TextSecondary)
            }
        }
    }
}

@Composable
fun ErrorBanner(message: String, onRetry: (() -> Unit)? = null) {
    Card(
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = 12.dp, vertical = 6.dp),
        colors = CardDefaults.cardColors(containerColor = Color(0xFFFDECEC)),
        border = BorderStroke(1.dp, BakeryColors.OfflineRed)
    ) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(12.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.SpaceBetween
        ) {
            Text(
                text = message,
                color = Color(0xFF9C1C1C),
                style = MaterialTheme.typography.bodyMedium,
                modifier = Modifier.weight(1f)
            )
            if (onRetry != null) {
                Spacer(Modifier.width(8.dp))
                TextButton(onClick = onRetry) {
                    Text("Retry", color = BakeryColors.MainBlue, fontWeight = FontWeight.Bold)
                }
            }
        }
    }
}

data class PickedImageBytes(
    val fileName: String,
    val mimeType: String,
    val bytes: ByteArray,
    val bitmap: Bitmap?
)

fun readImageBytesFromUri(context: Context, uri: Uri): PickedImageBytes? {
    return try {
        val cr = context.contentResolver
        val mime = cr.getType(uri)?.takeIf {
            it == "image/jpeg" || it == "image/png" || it == "image/webp"
        } ?: "image/jpeg"
        var name = "photo_${System.currentTimeMillis()}.jpg"
        cr.query(uri, null, null, null, null)?.use { c ->
            val idx = c.getColumnIndex(OpenableColumns.DISPLAY_NAME)
            if (idx >= 0 && c.moveToFirst()) {
                val found = c.getString(idx)
                if (!found.isNullOrBlank()) name = found
            }
        }
        val bytes = cr.openInputStream(uri)?.use { it.readBytes() } ?: return null
        val bmp = BitmapFactory.decodeByteArray(bytes, 0, bytes.size)
        PickedImageBytes(name, mime, bytes, bmp)
    } catch (_: Exception) {
        null
    }
}

fun bitmapToPickedBytes(bitmap: Bitmap): PickedImageBytes {
    val baos = ByteArrayOutputStream()
    bitmap.compress(Bitmap.CompressFormat.JPEG, 90, baos)
    val bytes = baos.toByteArray()
    return PickedImageBytes("camera_${System.currentTimeMillis()}.jpg", "image/jpeg", bytes, bitmap)
}
