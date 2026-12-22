package com.goldencrust.bakery.ui.theme

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Typography
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.Font
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.sp
import com.goldencrust.bakery.R

/**
 * Golden Crust Bakery Operations Platform Style Guide Palette.
 */
object BakeryColors {
    // Primary Colors
    val MainBlue = Color(0xFF2666BC)
    val MainOrange = Color(0xFFF79420)

    // Secondary Colors
    val DarkBlue = Color(0xFF064B66)
    val LightBlue = Color(0xFF00A0BB)
    val DarkGreen = Color(0xFF0D4F4C)
    val DarkPurple = Color(0xFF132B4F)
    val DarkGold = Color(0xFFC2912E)
    val MainGold = Color(0xFFFAC826)
    val LightGold = Color(0xFFEDD688)
    val MainYellow = Color(0xFFFFFACB)

    // Semantic Status Colors
    val OnlineGreen = Color(0xFF1E8E3E)
    val OfflineRed = Color(0xFFD93025)
    val StatusOpenGreen = Color(0xFF1E8E3E)
    val StatusAssignedAmber = Color(0xFFF79420)
    val StatusProcessingBlue = Color(0xFF2666BC)
    val StatusClosedGrey = Color(0xFF6B7280)

    val SurfaceBg = Color(0xFFF4F7FB)
    val CardWhite = Color(0xFFFFFFFF)
    val BorderLight = Color(0xFFDCE3EE)
    val TextPrimary = Color(0xFF132B4F)
    val TextSecondary = Color(0xFF5A6A80)
}

// Style Guide Fonts: Helvetica (Primary), Myriad Pro (Title), Verdana (Secondary)
val HelveticaFamily = FontFamily(
    Font(R.font.helvetica, FontWeight.Normal),
    Font(R.font.helvetica_bold, FontWeight.Bold)
)

val MyriadProFamily = FontFamily(
    Font(R.font.myriad_pro, FontWeight.Normal),
    Font(R.font.myriad_pro_bold, FontWeight.Bold)
)

val VerdanaFamily = FontFamily(
    Font(R.font.verdana, FontWeight.Normal),
    Font(R.font.verdana_bold, FontWeight.Bold)
)

val BakeryTypography = Typography(
    headlineLarge = TextStyle(fontFamily = MyriadProFamily, fontWeight = FontWeight.Bold, fontSize = 24.sp, color = BakeryColors.DarkPurple),
    headlineMedium = TextStyle(fontFamily = MyriadProFamily, fontWeight = FontWeight.Bold, fontSize = 20.sp, color = BakeryColors.DarkPurple),
    titleLarge = TextStyle(fontFamily = MyriadProFamily, fontWeight = FontWeight.Bold, fontSize = 18.sp, color = BakeryColors.DarkPurple),
    titleMedium = TextStyle(fontFamily = MyriadProFamily, fontWeight = FontWeight.Bold, fontSize = 15.sp, color = BakeryColors.DarkPurple),
    bodyLarge = TextStyle(fontFamily = HelveticaFamily, fontWeight = FontWeight.Normal, fontSize = 15.sp, color = BakeryColors.TextPrimary),
    bodyMedium = TextStyle(fontFamily = HelveticaFamily, fontWeight = FontWeight.Normal, fontSize = 13.sp, color = BakeryColors.TextPrimary),
    bodySmall = TextStyle(fontFamily = HelveticaFamily, fontWeight = FontWeight.Normal, fontSize = 12.sp, color = BakeryColors.TextSecondary),
    labelLarge = TextStyle(fontFamily = HelveticaFamily, fontWeight = FontWeight.Bold, fontSize = 14.sp),
    labelMedium = TextStyle(fontFamily = HelveticaFamily, fontWeight = FontWeight.Bold, fontSize = 12.sp),
    labelSmall = TextStyle(fontFamily = HelveticaFamily, fontWeight = FontWeight.Normal, fontSize = 11.sp)
)

private val BakeryColorScheme = lightColorScheme(
    primary = BakeryColors.MainBlue,
    onPrimary = Color.White,
    secondary = BakeryColors.MainOrange,
    onSecondary = Color.White,
    tertiary = BakeryColors.LightBlue,
    background = BakeryColors.SurfaceBg,
    surface = BakeryColors.CardWhite,
    onBackground = BakeryColors.TextPrimary,
    onSurface = BakeryColors.TextPrimary,
    error = BakeryColors.OfflineRed,
    onError = Color.White
)

@Composable
fun GoldenCrustTheme(content: @Composable () -> Unit) {
    MaterialTheme(
        colorScheme = BakeryColorScheme,
        typography = BakeryTypography,
        content = content
    )
}
