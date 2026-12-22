package com.goldencrust.bakery.ui.screens

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Visibility
import androidx.compose.material.icons.filled.VisibilityOff
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.goldencrust.bakery.R
import com.goldencrust.bakery.api.ApiResult
import com.goldencrust.bakery.api.BakeryApiClient
import com.goldencrust.bakery.model.*
import com.goldencrust.bakery.ui.components.*
import com.goldencrust.bakery.ui.theme.BakeryColors
import kotlinx.coroutines.launch

/**
 * 1.3 Login Screen:
 * Employee number, password with show/hide toggle, Sign in button. No role selector.
 */
@Composable
fun LoginScreen(
    apiClient: BakeryApiClient,
    isOnline: Boolean,
    initialMessage: String?,
    onCheckHealth: () -> Unit,
    onLoginSuccess: (LoginResponse) -> Unit
) {
    val scope = rememberCoroutineScope()
    var employeeNo by remember { mutableStateOf("") }
    var password by remember { mutableStateOf("") }
    var showPassword by remember { mutableStateOf(false) }
    var isSubmitting by remember { mutableStateOf(false) }
    var errorMessage by remember { mutableStateOf(initialMessage) }

    LaunchedEffect(Unit) {
        onCheckHealth()
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(BakeryColors.SurfaceBg)
    ) {
        BakeryTopBar(
            title = "AndroidS2",
            subtitle = "Golden Crust Store Terminal",
            isOnline = isOnline
        )

        Column(
            modifier = Modifier
                .fillMaxSize()
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 24.dp, vertical = 28.dp),
            horizontalAlignment = Alignment.CenterHorizontally
        ) {
            // Brand Logo maintaining 1:1 aspect ratio
            Image(
                painter = painterResource(R.drawable.golden_crust_logo),
                contentDescription = "Golden Crust Logo",
                contentScale = ContentScale.Fit,
                modifier = Modifier.size(84.dp)
            )
            Spacer(Modifier.height(12.dp))
            Text(
                text = "Golden Crust",
                style = MaterialTheme.typography.headlineLarge,
                color = BakeryColors.DarkPurple
            )
            Text(
                text = "Bakery Operations Platform",
                style = MaterialTheme.typography.bodyMedium,
                color = BakeryColors.TextSecondary
            )
            Spacer(Modifier.height(24.dp))

            Card(
                modifier = Modifier.fillMaxWidth(),
                colors = CardDefaults.cardColors(containerColor = Color.White),
                border = BorderStroke(1.dp, BakeryColors.BorderLight),
                shape = RoundedCornerShape(12.dp)
            ) {
                Column(modifier = Modifier.padding(20.dp)) {
                    Text(
                        text = "Employee Sign In",
                        style = MaterialTheme.typography.titleLarge,
                        color = BakeryColors.DarkPurple
                    )
                    Spacer(Modifier.height(14.dp))

                    OutlinedTextField(
                        value = employeeNo,
                        onValueChange = { employeeNo = it; errorMessage = null },
                        label = { Text("Employee Number") },
                        placeholder = { Text("e.g. E1002") },
                        singleLine = true,
                        enabled = !isSubmitting,
                        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Next),
                        modifier = Modifier.fillMaxWidth()
                    )
                    Spacer(Modifier.height(12.dp))

                    OutlinedTextField(
                        value = password,
                        onValueChange = { password = it; errorMessage = null },
                        label = { Text("Password") },
                        singleLine = true,
                        enabled = !isSubmitting,
                        visualTransformation = if (showPassword) VisualTransformation.None else PasswordVisualTransformation(),
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password, imeAction = ImeAction.Done),
                        trailingIcon = {
                            IconButton(onClick = { showPassword = !showPassword }) {
                                Icon(
                                    imageVector = if (showPassword) Icons.Default.VisibilityOff else Icons.Default.Visibility,
                                    contentDescription = if (showPassword) "Hide password" else "Show password"
                                )
                            }
                        },
                        modifier = Modifier.fillMaxWidth()
                    )

                    if (!errorMessage.isNullOrBlank()) {
                        Spacer(Modifier.height(10.dp))
                        ErrorBanner(message = errorMessage!!)
                    }

                    Spacer(Modifier.height(18.dp))

                    Button(
                        onClick = {
                            val emp = employeeNo.trim()
                            if (emp.isEmpty() || password.isEmpty()) {
                                errorMessage = "Please enter both employee number and password."
                                return@Button
                            }
                            isSubmitting = true
                            errorMessage = null
                            scope.launch {
                                when (val res = apiClient.login(emp, password)) {
                                    is ApiResult.Success -> {
                                        isSubmitting = false
                                        onLoginSuccess(res.data)
                                    }
                                    is ApiResult.Error -> {
                                        isSubmitting = false
                                        errorMessage = res.message
                                        onCheckHealth()
                                    }
                                }
                            }
                        },
                        enabled = !isSubmitting,
                        colors = ButtonDefaults.buttonColors(containerColor = BakeryColors.MainBlue),
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(48.dp)
                    ) {
                        if (isSubmitting) {
                            CircularProgressIndicator(
                                color = Color.White,
                                strokeWidth = 2.dp,
                                modifier = Modifier.size(20.dp)
                            )
                            Spacer(Modifier.width(10.dp))
                            Text("Signing in...")
                        } else {
                            Text("Sign in", fontSize = 15.sp, fontWeight = FontWeight.Bold)
                        }
                    }
                }
            }
        }
    }
}

/**
 * 1.4 Bind Terminal Screen:
 * Shows employee profile, terminal code field, Bind terminal button, and Skip for now when
 * features.terminalBinding != "REQUIRED".
 */
@Composable
fun BindTerminalScreen(
    apiClient: BakeryApiClient,
    user: UserProfile,
    businessDate: String,
    shift: String,
    features: FeatureFlags,
    terminalSuggestions: List<String>,
    currentTerminalCode: String?,
    isOnline: Boolean,
    onCheckHealth: () -> Unit,
    onBindSuccess: (BindTerminalResponse) -> Unit,
    onSkip: () -> Unit,
    onLogout: () -> Unit
) {
    val scope = rememberCoroutineScope()
    var terminalCode by remember { mutableStateOf(currentTerminalCode ?: "") }
    var isSubmitting by remember { mutableStateOf(false) }
    var errorMessage by remember { mutableStateOf<String?>(null) }

    val bindingRequired = features.terminalBinding.equals("REQUIRED", ignoreCase = true)

    LaunchedEffect(Unit) {
        onCheckHealth()
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(BakeryColors.SurfaceBg)
    ) {
        BakeryTopBar(
            title = "Bind Terminal",
            subtitle = "Business date: ${fmtDateOnly(businessDate)} | $shift shift",
            isOnline = isOnline,
            trailingAction = {
                TextButton(onClick = onLogout) {
                    Text("Sign out", color = Color(0xFFFFD180), fontSize = 12.sp)
                }
            }
        )

        Column(
            modifier = Modifier
                .fillMaxSize()
                .verticalScroll(rememberScrollState())
                .padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp)
        ) {
            // Employee Info Card
            Card(
                modifier = Modifier.fillMaxWidth(),
                colors = CardDefaults.cardColors(containerColor = Color.White),
                border = BorderStroke(1.dp, BakeryColors.BorderLight)
            ) {
                Column(modifier = Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Text(user.name, style = MaterialTheme.typography.titleLarge)
                        StatusPill(text = fmtRoleName(user.role), bgColor = BakeryColors.MainBlue)
                    }
                    Text(
                        text = "Employee No: ${user.employeeNo}",
                        style = MaterialTheme.typography.bodyMedium,
                        color = BakeryColors.TextSecondary
                    )
                    Text(
                        text = "Store: ${user.storeCode} - ${user.storeName}",
                        style = MaterialTheme.typography.bodyMedium
                    )
                    Text(
                        text = "Shift: ${shift.ifBlank { user.shift }}",
                        style = MaterialTheme.typography.bodyMedium
                    )
                }
            }

            // Binding Card
            Card(
                modifier = Modifier.fillMaxWidth(),
                colors = CardDefaults.cardColors(containerColor = Color.White),
                border = BorderStroke(1.dp, BakeryColors.BorderLight)
            ) {
                Column(modifier = Modifier.padding(16.dp)) {
                    Text(
                        text = "Oven Terminal Binding",
                        style = MaterialTheme.typography.titleMedium
                    )
                    Spacer(Modifier.height(4.dp))
                    Text(
                        text = if (bindingRequired) {
                            "Terminal binding is required before starting or reporting production."
                        } else {
                            "You may bind an oven terminal now or skip for now."
                        },
                        style = MaterialTheme.typography.bodySmall
                    )
                    Spacer(Modifier.height(12.dp))

                    OutlinedTextField(
                        value = terminalCode,
                        onValueChange = { terminalCode = it; errorMessage = null },
                        label = { Text("Terminal Code") },
                        placeholder = { Text("e.g. S02-OV1") },
                        singleLine = true,
                        enabled = !isSubmitting,
                        modifier = Modifier.fillMaxWidth()
                    )

                    if (terminalSuggestions.isNotEmpty()) {
                        Spacer(Modifier.height(10.dp))
                        Text("Available terminals:", style = MaterialTheme.typography.labelSmall, color = BakeryColors.TextSecondary)
                        Spacer(Modifier.height(6.dp))
                        LazyRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            items(terminalSuggestions) { code ->
                                FilterChip(
                                    selected = terminalCode.equals(code, ignoreCase = true),
                                    onClick = { terminalCode = code; errorMessage = null },
                                    label = { Text(code) }
                                )
                            }
                        }
                    }

                    if (!errorMessage.isNullOrBlank()) {
                        Spacer(Modifier.height(10.dp))
                        ErrorBanner(message = errorMessage!!)
                    }

                    Spacer(Modifier.height(16.dp))

                    Button(
                        onClick = {
                            val code = terminalCode.trim()
                            if (code.isEmpty()) {
                                errorMessage = "Please enter a terminal code."
                                return@Button
                            }
                            isSubmitting = true
                            errorMessage = null
                            scope.launch {
                                when (val res = apiClient.bindTerminal(code)) {
                                    is ApiResult.Success -> {
                                        isSubmitting = false
                                        onBindSuccess(res.data)
                                    }
                                    is ApiResult.Error -> {
                                        isSubmitting = false
                                        errorMessage = res.message
                                        onCheckHealth()
                                    }
                                }
                            }
                        },
                        enabled = !isSubmitting,
                        colors = ButtonDefaults.buttonColors(containerColor = BakeryColors.MainBlue),
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(46.dp)
                    ) {
                        if (isSubmitting) {
                            CircularProgressIndicator(color = Color.White, strokeWidth = 2.dp, modifier = Modifier.size(18.dp))
                            Spacer(Modifier.width(8.dp))
                            Text("Binding...")
                        } else {
                            Text("Bind terminal", fontWeight = FontWeight.Bold)
                        }
                    }

                    if (!bindingRequired) {
                        Spacer(Modifier.height(8.dp))
                        OutlinedButton(
                            onClick = onSkip,
                            enabled = !isSubmitting,
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Text("Skip for now", color = BakeryColors.MainBlue)
                        }
                    }
                }
            }
        }
    }
}

/**
 * 1.13 My Screen (Personal Centre):
 * Displays employee profile, bound terminal, business date, 4 summary counts, change password, sign out.
 */
@Composable
fun MyScreen(
    apiClient: BakeryApiClient,
    isOnline: Boolean,
    onCheckHealth: () -> Unit,
    onShowMessage: (String) -> Unit,
    onOpenBindTerminal: () -> Unit,
    onSignedOut: () -> Unit
) {
    val scope = rememberCoroutineScope()
    var me by remember { mutableStateOf<MeResponse?>(null) }
    var isLoading by remember { mutableStateOf(true) }
    var loadError by remember { mutableStateOf<String?>(null) }

    // Change Password Form
    var currentPwd by remember { mutableStateOf("") }
    var newPwd by remember { mutableStateOf("") }
    var confirmPwd by remember { mutableStateOf("") }
    var showPwd by remember { mutableStateOf(false) }
    var pwdSubmitting by remember { mutableStateOf(false) }
    var pwdError by remember { mutableStateOf<String?>(null) }
    var signingOut by remember { mutableStateOf(false) }

    fun loadProfile() {
        isLoading = true
        loadError = null
        scope.launch {
            onCheckHealth()
            when (val res = apiClient.me()) {
                is ApiResult.Success -> {
                    me = res.data
                    isLoading = false
                }
                is ApiResult.Error -> {
                    loadError = res.message
                    isLoading = false
                    onCheckHealth()
                }
            }
        }
    }

    LaunchedEffect(Unit) {
        loadProfile()
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(BakeryColors.SurfaceBg)
    ) {
        BakeryTopBar(
            title = "My Account",
            subtitle = me?.let { "${it.storeCode} - ${it.storeName} | ${fmtDateOnly(it.businessDate)}" } ?: "Personal Centre",
            isOnline = isOnline,
            trailingAction = {
                TextButton(onClick = { loadProfile() }) {
                    Text("Refresh", color = Color.White, fontSize = 12.sp)
                }
            }
        )

        if (isLoading && me == null) {
            LoadingStateBox("Loading account profile...")
            return
        }

        Column(
            modifier = Modifier
                .fillMaxSize()
                .verticalScroll(rememberScrollState())
                .padding(14.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp)
        ) {
            if (!loadError.isNullOrBlank()) {
                ErrorBanner(message = loadError!!, onRetry = { loadProfile() })
            }

            me?.let { profile ->
                // Identity & Terminal Card
                Card(
                    modifier = Modifier.fillMaxWidth(),
                    colors = CardDefaults.cardColors(containerColor = Color.White),
                    border = BorderStroke(1.dp, BakeryColors.BorderLight)
                ) {
                    Column(modifier = Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                Image(
                                    painter = painterResource(R.drawable.golden_crust_logo),
                                    contentDescription = "Golden Crust Logo",
                                    contentScale = ContentScale.Fit,
                                    modifier = Modifier.size(36.dp)
                                )
                                Spacer(Modifier.width(10.dp))
                                Column {
                                    Text(profile.name, style = MaterialTheme.typography.titleLarge)
                                    Text("No: ${profile.employeeNo}", style = MaterialTheme.typography.bodySmall)
                                }
                            }
                            StatusPill(text = fmtRoleName(profile.role), bgColor = BakeryColors.MainBlue)
                        }
                        HorizontalDivider(color = BakeryColors.BorderLight, modifier = Modifier.padding(vertical = 4.dp))
                        InfoPairRow("Store", "${profile.storeCode} - ${profile.storeName}")
                        InfoPairRow("Shift", profile.shift)
                        InfoPairRow("Data Scope", profile.dataScope)
                        InfoPairRow("Business Date", fmtDateOnly(profile.businessDate))
                        InfoPairRow(
                            "Terminal",
                            if (!profile.terminalCode.isNullOrBlank()) {
                                "${profile.terminalCode}${profile.ovenLine?.let { " ($it)" } ?: ""}"
                            } else "Not bound"
                        )
                        Spacer(Modifier.height(4.dp))
                        OutlinedButton(
                            onClick = onOpenBindTerminal,
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Text(
                                if (profile.terminalCode.isNullOrBlank()) "Bind Terminal" else "Change Terminal",
                                color = BakeryColors.MainBlue
                            )
                        }
                    }
                }

                // Workload Summary 2x2
                Text("Workload Summary", style = MaterialTheme.typography.titleMedium)
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    SummaryMetricTile("Tasks in Scope", profile.summary.tasksInScope.toString(), BakeryColors.MainBlue, Modifier.weight(1f))
                    SummaryMetricTile("Active Tasks", profile.summary.activeTasks.toString(), BakeryColors.LightBlue, Modifier.weight(1f))
                }
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    SummaryMetricTile("Open Alerts", profile.summary.openAlerts.toString(), BakeryColors.MainOrange, Modifier.weight(1f))
                    SummaryMetricTile("Pending Ingredients", profile.summary.pendingIngredientTypes.toString(), BakeryColors.DarkGold, Modifier.weight(1f))
                }

                // Change Password Card
                if (profile.permissions.isEmpty() || profile.permissions.contains("PASSWORD_CHANGE")) {
                    Card(
                        modifier = Modifier.fillMaxWidth(),
                        colors = CardDefaults.cardColors(containerColor = Color.White),
                        border = BorderStroke(1.dp, BakeryColors.BorderLight)
                    ) {
                        Column(modifier = Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                            Row(
                                modifier = Modifier.fillMaxWidth(),
                                horizontalArrangement = Arrangement.SpaceBetween,
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Text("Change Password", style = MaterialTheme.typography.titleMedium)
                                TextButton(onClick = { showPwd = !showPwd }) {
                                    Text(if (showPwd) "Hide" else "Show", fontSize = 12.sp)
                                }
                            }
                            OutlinedTextField(
                                value = currentPwd,
                                onValueChange = { currentPwd = it; pwdError = null },
                                label = { Text("Current Password") },
                                singleLine = true,
                                visualTransformation = if (showPwd) VisualTransformation.None else PasswordVisualTransformation(),
                                enabled = !pwdSubmitting,
                                modifier = Modifier.fillMaxWidth()
                            )
                            OutlinedTextField(
                                value = newPwd,
                                onValueChange = { newPwd = it; pwdError = null },
                                label = { Text("New Password (min 8 chars)") },
                                singleLine = true,
                                visualTransformation = if (showPwd) VisualTransformation.None else PasswordVisualTransformation(),
                                enabled = !pwdSubmitting,
                                modifier = Modifier.fillMaxWidth()
                            )
                            OutlinedTextField(
                                value = confirmPwd,
                                onValueChange = { confirmPwd = it; pwdError = null },
                                label = { Text("Confirm New Password") },
                                singleLine = true,
                                visualTransformation = if (showPwd) VisualTransformation.None else PasswordVisualTransformation(),
                                enabled = !pwdSubmitting,
                                modifier = Modifier.fillMaxWidth()
                            )
                            if (!pwdError.isNullOrBlank()) {
                                ErrorBanner(message = pwdError!!)
                            }
                            Button(
                                onClick = {
                                    when {
                                        currentPwd.isEmpty() || newPwd.isEmpty() ->
                                            pwdError = "Please enter both current and new password."
                                        newPwd.length < 8 ->
                                            pwdError = "New password must contain at least 8 characters."
                                        newPwd != confirmPwd ->
                                            pwdError = "New password and confirmation do not match."
                                        newPwd == currentPwd ->
                                            pwdError = "New password must differ from current password."
                                        else -> {
                                            pwdSubmitting = true
                                            pwdError = null
                                            scope.launch {
                                                when (val res = apiClient.changePassword(currentPwd, newPwd)) {
                                                    is ApiResult.Success -> {
                                                        pwdSubmitting = false
                                                        currentPwd = ""
                                                        newPwd = ""
                                                        confirmPwd = ""
                                                        onShowMessage(res.data.message.ifBlank { "Password updated successfully." })
                                                    }
                                                    is ApiResult.Error -> {
                                                        pwdSubmitting = false
                                                        pwdError = res.message
                                                        onCheckHealth()
                                                    }
                                                }
                                            }
                                        }
                                    }
                                },
                                enabled = !pwdSubmitting,
                                colors = ButtonDefaults.buttonColors(containerColor = BakeryColors.MainBlue),
                                modifier = Modifier.fillMaxWidth()
                            ) {
                                Text(if (pwdSubmitting) "Updating..." else "Update Password")
                            }
                        }
                    }
                }

                // Sign Out Button
                Button(
                    onClick = {
                        signingOut = true
                        scope.launch {
                            apiClient.logout()
                            signingOut = false
                            onSignedOut()
                        }
                    },
                    enabled = !signingOut,
                    colors = ButtonDefaults.buttonColors(containerColor = BakeryColors.OfflineRed),
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(48.dp)
                ) {
                    Text(if (signingOut) "Signing out..." else "Sign out", fontWeight = FontWeight.Bold)
                }
            }
            Spacer(Modifier.height(12.dp))
        }
    }
}

@Composable
private fun InfoPairRow(label: String, value: String) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.SpaceBetween
    ) {
        Text(label, style = MaterialTheme.typography.bodySmall, color = BakeryColors.TextSecondary)
        Text(value.ifBlank { "--" }, style = MaterialTheme.typography.bodyMedium, fontWeight = FontWeight.Medium)
    }
}

@Composable
private fun SummaryMetricTile(label: String, value: String, accent: Color, modifier: Modifier = Modifier) {
    Card(
        modifier = modifier,
        colors = CardDefaults.cardColors(containerColor = Color.White),
        border = BorderStroke(1.dp, BakeryColors.BorderLight)
    ) {
        Column(modifier = Modifier.padding(12.dp)) {
            Text(value, fontSize = 22.sp, fontWeight = FontWeight.Bold, color = accent)
            Spacer(Modifier.height(2.dp))
            Text(label, style = MaterialTheme.typography.bodySmall, color = BakeryColors.TextSecondary)
        }
    }
}
