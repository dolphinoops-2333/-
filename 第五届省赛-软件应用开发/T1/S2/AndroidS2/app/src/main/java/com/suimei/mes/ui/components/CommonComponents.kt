package com.suimei.mes.ui.components

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.Uri
import android.provider.OpenableColumns
import android.util.Base64
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.suimei.mes.R
import com.suimei.mes.ui.theme.SuimeiColors
import java.io.ByteArrayOutputStream
import java.text.DecimalFormat

/** Format numbers cleanly without trailing .0 when whole. */
fun fmtQty(v: Double): String {
    val df = DecimalFormat("0.####")
    return df.format(v)
}

/** Normalize date/datetime strings to yyyy-MM-dd where a pure date is shown. */
fun fmtDateOnly(raw: String?): String {
    if (raw.isNullOrBlank()) return "--"
    return if (raw.length >= 10) raw.substring(0, 10) else raw
}

/**
 * Top application bar showing Shift, Business Date (yyyy-MM-dd), and top-right Online (green) / Offline (red) status.
 */
@Composable
fun MesTopBar(
    shift: String,
    businessDate: String,
    isOnline: Boolean,
    modifier: Modifier = Modifier
) {
    Surface(
        color = SuimeiColors.DarkPurple,
        modifier = modifier.fillMaxWidth()
    ) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .statusBarsPadding()
                .padding(horizontal = 16.dp, vertical = 10.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.SpaceBetween
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Surface(
                    shape = RoundedCornerShape(6.dp),
                    color = Color.White,
                    modifier = Modifier.height(30.dp)
                ) {
                    Image(
                        painter = painterResource(R.drawable.suimei_logo),
                        contentDescription = "SuiMei Logo",
                        contentScale = ContentScale.Fit,
                        modifier = Modifier
                            .fillMaxHeight()
                            .padding(horizontal = 6.dp, vertical = 3.dp)
                    )
                }
                Spacer(Modifier.width(10.dp))
                Column {
                    Text(
                        text = if (shift.isNotBlank()) "$shift shift" else "SuiMei MES",
                        color = Color.White,
                        fontWeight = FontWeight.Bold,
                        fontSize = 14.sp
                    )
                    Text(
                        text = "Business date: ${fmtDateOnly(businessDate)}",
                        color = Color(0xFFD6E4F7),
                        fontSize = 12.sp
                    )
                }
            }
            Surface(
                shape = RoundedCornerShape(16.dp),
                color = if (isOnline) Color(0xFF153E2B) else Color(0xFF4A1818),
                border = BorderStroke(1.dp, if (isOnline) SuimeiColors.OnlineGreen else SuimeiColors.OfflineRed)
            ) {
                Row(
                    modifier = Modifier.padding(horizontal = 10.dp, vertical = 4.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Box(
                        modifier = Modifier
                            .size(8.dp)
                            .clip(CircleShape)
                            .background(if (isOnline) SuimeiColors.OnlineGreen else SuimeiColors.OfflineRed)
                    )
                    Spacer(Modifier.width(6.dp))
                    Text(
                        text = if (isOnline) "Online" else "Offline",
                        color = if (isOnline) Color(0xFF81F499) else Color(0xFFFF8A80),
                        fontSize = 12.sp,
                        fontWeight = FontWeight.Bold
                    )
                }
            }
        }
    }
}

@Composable
fun StatusPill(text: String, bgColor: Color, textColor: Color = Color.White) {
    Surface(
        shape = RoundedCornerShape(12.dp),
        color = bgColor
    ) {
        Text(
            text = text,
            color = textColor,
            fontSize = 11.sp,
            fontWeight = FontWeight.Bold,
            modifier = Modifier.padding(horizontal = 8.dp, vertical = 3.dp)
        )
    }
}

fun taskStatusColor(status: String): Color = when (status.uppercase()) {
    "STARTED" -> SuimeiColors.MainBlue
    "PAUSED" -> SuimeiColors.MainOrange
    "QC_PENDING" -> SuimeiColors.LightBlue
    "COMPLETED" -> SuimeiColors.DarkGreen
    "RELEASED" -> SuimeiColors.DarkBlue
    else -> SuimeiColors.StatusClosedGrey
}

fun taskStatusLabel(status: String): String = when (status.uppercase()) {
    "STARTED" -> "Started"
    "PAUSED" -> "Paused"
    "QC_PENDING" -> "QC pending"
    "COMPLETED" -> "Completed"
    "RELEASED" -> "Released"
    "CANCELLED" -> "Cancelled"
    else -> status
}

/**
 * Exception status color rule from S2 1.10: Open = green, Processing = blue, Closed = grey.
 */
fun exceptionStatusColor(status: String): Color = when (status.uppercase()) {
    "OPEN" -> SuimeiColors.StatusOpenGreen
    "PROCESSING", "ASSIGNED" -> SuimeiColors.StatusProcessingBlue
    "CLOSED", "CANCELLED", "RESOLVED" -> SuimeiColors.StatusClosedGrey
    else -> SuimeiColors.DarkBlue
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
            CircularProgressIndicator(color = SuimeiColors.MainBlue)
            Spacer(Modifier.height(10.dp))
            Text(message, style = MaterialTheme.typography.bodyMedium, color = SuimeiColors.TextSecondary)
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
        border = BorderStroke(1.dp, SuimeiColors.BorderLight)
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(24.dp),
            horizontalAlignment = Alignment.CenterHorizontally
        ) {
            Text(title, style = MaterialTheme.typography.titleMedium, color = SuimeiColors.DarkPurple)
            if (subtitle.isNotBlank()) {
                Spacer(Modifier.height(6.dp))
                Text(subtitle, style = MaterialTheme.typography.bodySmall, color = SuimeiColors.TextSecondary)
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
        border = BorderStroke(1.dp, SuimeiColors.OfflineRed)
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
                    Text("Retry", color = SuimeiColors.MainBlue, fontWeight = FontWeight.Bold)
                }
            }
        }
    }
}

data class PickedImageData(
    val fileName: String,
    val mimeType: String,
    val base64: String,
    val bitmap: Bitmap?
)

/**
 * Reads an image URI into Base64 + MIME type + Bitmap for QR recognition or exception photo upload.
 */
fun readImageFromUri(context: Context, uri: Uri): PickedImageData? {
    return try {
        val cr = context.contentResolver
        val mime = cr.getType(uri)?.takeIf {
            it == "image/jpeg" || it == "image/png" || it == "image/webp"
        } ?: "image/png"
        var name = "photo_${System.currentTimeMillis()}.png"
        cr.query(uri, null, null, null, null)?.use { c ->
            val idx = c.getColumnIndex(OpenableColumns.DISPLAY_NAME)
            if (idx >= 0 && c.moveToFirst()) {
                val found = c.getString(idx)
                if (!found.isNullOrBlank()) name = found
            }
        }
        val bytes = cr.openInputStream(uri)?.use { it.readBytes() } ?: return null
        val bmp = BitmapFactory.decodeByteArray(bytes, 0, bytes.size)
        val b64 = Base64.encodeToString(bytes, Base64.NO_WRAP)
        PickedImageData(name, mime, b64, bmp)
    } catch (_: Exception) {
        null
    }
}

fun bitmapToPickedImage(bitmap: Bitmap): PickedImageData {
    val baos = ByteArrayOutputStream()
    bitmap.compress(Bitmap.CompressFormat.JPEG, 90, baos)
    val bytes = baos.toByteArray()
    val b64 = Base64.encodeToString(bytes, Base64.NO_WRAP)
    return PickedImageData("camera_${System.currentTimeMillis()}.jpg", "image/jpeg", b64, bitmap)
}
