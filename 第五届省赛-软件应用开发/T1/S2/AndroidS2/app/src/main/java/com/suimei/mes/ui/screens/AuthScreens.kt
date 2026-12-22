package com.suimei.mes.ui.screens

import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.QrCodeScanner
import androidx.compose.material.icons.filled.Visibility
import androidx.compose.material.icons.filled.VisibilityOff
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.suimei.mes.R
import com.suimei.mes.api.ApiException
import com.suimei.mes.api.MesApiClient
import com.suimei.mes.model.BindingView
import com.suimei.mes.model.LoginResponse
import com.suimei.mes.model.PermissionView
import com.suimei.mes.model.UserView
import com.suimei.mes.ui.components.ErrorBanner
import com.suimei.mes.ui.components.readImageFromUri
import com.suimei.mes.ui.theme.SuimeiColors
import kotlinx.coroutines.launch

/**
 * 1.3 Login Screen
 */
@Composable
fun LoginScreen(
    api: MesApiClient,
    initialNotice: String?,
    onLoginSuccess: (LoginResponse) -> Unit,
    onHealthCheck: () -> Unit
) {
    var employeeNo by remember { mutableStateOf("") }
    var password by remember { mutableStateOf("") }
    var showPassword by remember { mutableStateOf(false) }
    var loading by remember { mutableStateOf(false) }
    var errorMsg by remember { mutableStateOf(initialNotice) }
    val scope = rememberCoroutineScope()
    val context = LocalContext.current

    LaunchedEffect(Unit) { onHealthCheck() }

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(SuimeiColors.SurfaceBg)
            .verticalScroll(rememberScrollState())
            .padding(24.dp),
        contentAlignment = Alignment.Center
    ) {
        Card(
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(16.dp),
            colors = CardDefaults.cardColors(containerColor = Color.White),
            elevation = CardDefaults.cardElevation(defaultElevation = 3.dp)
        ) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(24.dp),
                horizontalAlignment = Alignment.CenterHorizontally
            ) {
                // Style Guide Logo preserving original aspect ratio
                Image(
                    painter = painterResource(R.drawable.suimei_logo),
                    contentDescription = "SuiMei Logo",
                    modifier = Modifier.size(84.dp),
                    contentScale = ContentScale.Fit
                )
                Spacer(Modifier.height(12.dp))
                Text(
                    text = "SUIMEI MES",
                    style = MaterialTheme.typography.headlineLarge,
                    color = SuimeiColors.MainBlue
                )
                Text(
                    text = "Workshop Terminal",
                    style = MaterialTheme.typography.bodyMedium,
                    color = SuimeiColors.TextSecondary
                )

                Spacer(Modifier.height(24.dp))

                if (!errorMsg.isNullOrBlank()) {
                    ErrorBanner(message = errorMsg!!)
                    Spacer(Modifier.height(12.dp))
                }

                OutlinedTextField(
                    value = employeeNo,
                    onValueChange = { employeeNo = it },
                    label = { Text("Username / Employee No.") },
                    singleLine = true,
                    enabled = !loading,
                    modifier = Modifier.fillMaxWidth()
                )

                Spacer(Modifier.height(12.dp))

                OutlinedTextField(
                    value = password,
                    onValueChange = { password = it },
                    label = { Text("Password") },
                    singleLine = true,
                    enabled = !loading,
                    visualTransformation = if (showPassword) VisualTransformation.None else PasswordVisualTransformation(),
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password),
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

                Spacer(Modifier.height(20.dp))

                Button(
                    onClick = {
                        val u = employeeNo.trim()
                        if (u.isEmpty() || password.isEmpty()) {
                            errorMsg = "Employee number and password are required."
                            return@Button
                        }
                        scope.launch {
                            loading = true
                            errorMsg = null
                            try {
                                val resp = api.login(u, password)
                                Toast.makeText(context, "Welcome, ${resp.user.name}", Toast.LENGTH_SHORT).show()
                                onLoginSuccess(resp)
                            } catch (e: ApiException) {
                                errorMsg = e.message
                                onHealthCheck()
                            } catch (e: Exception) {
                                errorMsg = e.localizedMessage ?: "Sign in failed."
                                onHealthCheck()
                            } finally {
                                loading = false
                            }
                        }
                    },
                    enabled = !loading,
                    colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.MainBlue),
                    shape = RoundedCornerShape(10.dp),
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(48.dp)
                ) {
                    if (loading) {
                        CircularProgressIndicator(
                            modifier = Modifier.size(20.dp),
                            color = Color.White,
                            strokeWidth = 2.dp
                        )
                        Spacer(Modifier.width(10.dp))
                        Text("Signing in...")
                    } else {
                        Text("Sign in", fontWeight = FontWeight.Bold, fontSize = 15.sp)
                    }
                }
            }
        }
    }
}

/**
 * 1.4 Bind Station Screen
 */
@Composable
fun BindStationScreen(
    api: MesApiClient,
    token: String,
    user: UserView,
    permissions: PermissionView,
    onBound: (BindingView) -> Unit,
    onSkip: () -> Unit,
    onBackToSignIn: () -> Unit,
    onAuthExpired: (String) -> Unit,
    onHealthCheck: () -> Unit
) {
    var stationCode by remember { mutableStateOf(user.defaultStation) }
    var loading by remember { mutableStateOf(false) }
    var scanning by remember { mutableStateOf(false) }
    var errorMsg by remember { mutableStateOf<String?>(null) }
    val scope = rememberCoroutineScope()
    val context = LocalContext.current

    LaunchedEffect(Unit) { onHealthCheck() }

    val scanLauncher = rememberLauncherForActivityResult(ActivityResultContracts.GetContent()) { uri ->
        if (uri == null) return@rememberLauncherForActivityResult
        scope.launch {
            scanning = true
            errorMsg = null
            try {
                val picked = readImageFromUri(context, uri)
                if (picked == null) {
                    errorMsg = "Unable to read selected QR image."
                } else {
                    val res = api.recognizeQr(token, "station", picked.fileName, picked.mimeType, picked.base64)
                    stationCode = (res.station?.stationCode ?: res.codeValue).uppercase()
                    Toast.makeText(context, res.message.ifBlank { "Station recognized: $stationCode" }, Toast.LENGTH_SHORT).show()
                }
            } catch (e: ApiException) {
                if (e.statusCode == 401) onAuthExpired(e.message) else errorMsg = e.message
                onHealthCheck()
            } finally {
                scanning = false
            }
        }
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(SuimeiColors.SurfaceBg)
            .verticalScroll(rememberScrollState())
            .padding(20.dp)
    ) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.SpaceBetween
        ) {
            TextButton(onClick = onBackToSignIn) {
                Text("< Back to sign in", color = SuimeiColors.MainBlue, fontWeight = FontWeight.Bold)
            }
            Image(
                painter = painterResource(R.drawable.suimei_logo),
                contentDescription = "SuiMei Logo",
                contentScale = ContentScale.Fit,
                modifier = Modifier.height(30.dp)
            )
        }

        Spacer(Modifier.height(6.dp))
        Text("STATION BINDING", style = MaterialTheme.typography.labelMedium, color = SuimeiColors.MainOrange)
        Text("Bind this device", style = MaterialTheme.typography.headlineLarge)

        Spacer(Modifier.height(16.dp))

        // Signed-in employee info card
        Card(
            modifier = Modifier.fillMaxWidth(),
            colors = CardDefaults.cardColors(containerColor = Color.White),
            border = BorderStroke(1.dp, SuimeiColors.BorderLight),
            shape = RoundedCornerShape(12.dp)
        ) {
            Column(modifier = Modifier.padding(16.dp)) {
                Text(user.name, style = MaterialTheme.typography.titleLarge)
                Spacer(Modifier.height(4.dp))
                Text("${user.roleName} (${user.employeeNo})", style = MaterialTheme.typography.bodyMedium, color = SuimeiColors.MainBlue)
                Text("${user.workshop} · ${user.line}", style = MaterialTheme.typography.bodySmall)
                Text("Shift: ${user.shift}", style = MaterialTheme.typography.bodySmall)
            }
        }

        Spacer(Modifier.height(16.dp))

        if (!errorMsg.isNullOrBlank()) {
            ErrorBanner(message = errorMsg!!)
            Spacer(Modifier.height(10.dp))
        }

        OutlinedTextField(
            value = stationCode,
            onValueChange = { stationCode = it },
            label = { Text("Station Code") },
            placeholder = { Text("e.g. WS1-FILLER-A") },
            singleLine = true,
            enabled = !loading && !scanning,
            trailingIcon = {
                IconButton(onClick = { scanLauncher.launch("image/*") }, enabled = !loading && !scanning) {
                    if (scanning) {
                        CircularProgressIndicator(modifier = Modifier.size(18.dp), strokeWidth = 2.dp)
                    } else {
                        Icon(Icons.Default.QrCodeScanner, contentDescription = "Scan Station QR", tint = SuimeiColors.MainBlue)
                    }
                }
            },
            modifier = Modifier.fillMaxWidth()
        )

        Spacer(Modifier.height(16.dp))

        Button(
            onClick = {
                val code = stationCode.trim().uppercase()
                if (code.isEmpty()) {
                    errorMsg = "Please enter or scan a station code."
                    return@Button
                }
                scope.launch {
                    loading = true
                    errorMsg = null
                    try {
                        val binding = api.bindStation(token, code)
                        Toast.makeText(context, "Bound to ${binding.stationCode} (${binding.line})", Toast.LENGTH_SHORT).show()
                        onBound(binding)
                    } catch (e: ApiException) {
                        if (e.statusCode == 401) onAuthExpired(e.message) else errorMsg = e.message
                        onHealthCheck()
                    } finally {
                        loading = false
                    }
                }
            },
            enabled = !loading && !scanning,
            colors = ButtonDefaults.buttonColors(containerColor = SuimeiColors.MainBlue),
            shape = RoundedCornerShape(10.dp),
            modifier = Modifier.fillMaxWidth().height(48.dp)
        ) {
            if (loading) {
                CircularProgressIndicator(modifier = Modifier.size(20.dp), color = Color.White, strokeWidth = 2.dp)
            } else {
                Text("Bind station & continue", fontWeight = FontWeight.Bold)
            }
        }

        // Only QC inspectors & supervisors (!stationBindingRequired) may skip
        if (!permissions.stationBindingRequired) {
            Spacer(Modifier.height(12.dp))
            OutlinedButton(
                onClick = onSkip,
                enabled = !loading && !scanning,
                border = BorderStroke(1.dp, SuimeiColors.MainBlue),
                shape = RoundedCornerShape(10.dp),
                modifier = Modifier.fillMaxWidth().height(46.dp)
            ) {
                Text("Skip for now", color = SuimeiColors.MainBlue, fontWeight = FontWeight.Bold)
            }
        }
    }
}
