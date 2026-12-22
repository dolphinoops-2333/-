package com.suimei.mes

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.CheckCircle
import androidx.compose.material.icons.filled.Inventory2
import androidx.compose.material.icons.filled.ListAlt
import androidx.compose.material.icons.filled.Person
import androidx.compose.material.icons.filled.Warning
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import com.suimei.mes.api.ApiException
import com.suimei.mes.api.MesApiClient
import com.suimei.mes.data.SessionStore
import com.suimei.mes.model.*
import com.suimei.mes.ui.components.LoadingStateBox
import com.suimei.mes.ui.components.MesTopBar
import com.suimei.mes.ui.screens.*
import com.suimei.mes.ui.theme.SuimeiColors
import com.suimei.mes.ui.theme.SuimeiMesTheme
import kotlinx.coroutines.launch

private enum class TopRoute { RESTORING, LOGIN, BIND_STATION, MAIN }
private enum class MainTab { TASKS, MATERIALS, QC_ENTRY, EXCEPTIONS, ACCOUNT }

private sealed class OverlayScreen {
    data class WorkOrderDetail(val taskNo: String) : OverlayScreen()
    data class ScanReport(val lockedTaskNo: String?, val tasks: List<TaskCardView>) : OverlayScreen()
    data class QcEntryFromDetail(val taskNo: String) : OverlayScreen()
    data class ExceptionDetail(val exceptionNo: String) : OverlayScreen()
}

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val store = SessionStore(applicationContext)
        val api = MesApiClient("http://10.0.2.2:5080")

        setContent {
            SuimeiMesTheme {
                AndroidS2App(api = api, store = store)
            }
        }
    }
}

@Composable
private fun AndroidS2App(api: MesApiClient, store: SessionStore) {
    val scope = rememberCoroutineScope()

    var topRoute by remember { mutableStateOf(TopRoute.RESTORING) }
    var loginNotice by remember { mutableStateOf<String?>(null) }

    var token by remember { mutableStateOf(store.token ?: "") }
    var user by remember { mutableStateOf(store.user) }
    var businessDate by remember { mutableStateOf(store.businessDate) }
    var shift by remember { mutableStateOf(store.shift) }
    var stationBinding by remember { mutableStateOf(store.stationBinding) }
    var permissions by remember { mutableStateOf(store.permissions) }
    var features by remember { mutableStateOf(store.features) }

    var isOnline by remember { mutableStateOf(true) }
    var currentTab by remember { mutableStateOf(MainTab.TASKS) }
    var taskFilter by remember { mutableStateOf("ALL") }
    var materialsTargetTaskNo by remember { mutableStateOf<String?>(null) }
    var exceptionsTargetTaskNo by remember { mutableStateOf<String?>(null) }
    var overlayStack by remember { mutableStateOf<List<OverlayScreen>>(emptyList()) }
    var detailReloadSignal by remember { mutableStateOf(0) }

    fun checkHealth() {
        scope.launch {
            val res = api.checkHealth()
            isOnline = res.isSuccess
            res.getOrNull()?.let {
                if (it.businessDate.isNotBlank()) {
                    businessDate = it.businessDate
                    store.businessDate = it.businessDate
                }
            }
        }
    }

    fun forceLogout(notice: String?) {
        store.clear()
        token = ""
        user = null
        stationBinding = null
        overlayStack = emptyList()
        currentTab = MainTab.TASKS
        loginNotice = notice
        topRoute = TopRoute.LOGIN
    }

    fun applyProfile(p: ProfileView) {
        user = p.user
        store.user = p.user
        businessDate = p.businessDate
        store.businessDate = p.businessDate
        shift = p.shift.ifBlank { p.user.shift }
        store.shift = shift
        stationBinding = p.stationBinding
        store.stationBinding = p.stationBinding
        permissions = p.permissions
        store.permissions = p.permissions
        features = p.features
        store.features = p.features
    }

    // Session restoration on startup
    LaunchedEffect(Unit) {
        checkHealth()
        val savedToken = store.token
        if (savedToken.isNullOrBlank()) {
            topRoute = TopRoute.LOGIN
        } else {
            try {
                val me = api.getMe(savedToken)
                token = savedToken
                applyProfile(me)
                topRoute = if (me.permissions.stationBindingRequired && me.stationBinding == null) {
                    TopRoute.BIND_STATION
                } else {
                    TopRoute.MAIN
                }
            } catch (e: ApiException) {
                if (e.statusCode == 401) {
                    forceLogout("Session expired. Please sign in again.")
                } else if (store.user != null) {
                    // Offline or transient error with cached session
                    token = savedToken
                    topRoute = TopRoute.MAIN
                } else {
                    forceLogout(null)
                }
            }
        }
    }

    // System back handling for overlays
    BackHandler(enabled = topRoute == TopRoute.MAIN && overlayStack.isNotEmpty()) {
        val popped = overlayStack.last()
        overlayStack = overlayStack.dropLast(1)
        if (popped is OverlayScreen.ScanReport || popped is OverlayScreen.QcEntryFromDetail) {
            detailReloadSignal++
        }
    }

    when (topRoute) {
        TopRoute.RESTORING -> {
            Box(Modifier.fillMaxSize()) { LoadingStateBox("Restoring session...") }
        }
        TopRoute.LOGIN -> {
            LoginScreen(
                api = api,
                initialNotice = loginNotice,
                onLoginSuccess = { resp ->
                    loginNotice = null
                    token = resp.token
                    store.token = resp.token
                    user = resp.user
                    store.user = resp.user
                    businessDate = resp.businessDate
                    store.businessDate = resp.businessDate
                    shift = resp.user.shift
                    store.shift = resp.user.shift

                    scope.launch {
                        runCatching { api.getMe(resp.token) }.onSuccess { applyProfile(it) }
                        topRoute = TopRoute.BIND_STATION
                    }
                },
                onHealthCheck = ::checkHealth
            )
        }
        TopRoute.BIND_STATION -> {
            val u = user
            if (u == null) {
                LaunchedEffect(Unit) { forceLogout(null) }
                return
            }
            BindStationScreen(
                api = api,
                token = token,
                user = u,
                permissions = permissions,
                onBound = { b ->
                    stationBinding = b
                    store.stationBinding = b
                    currentTab = MainTab.TASKS
                    overlayStack = emptyList()
                    scope.launch { runCatching { api.getMe(token) }.onSuccess { applyProfile(it) } }
                    topRoute = TopRoute.MAIN
                },
                onSkip = {
                    currentTab = MainTab.TASKS
                    overlayStack = emptyList()
                    topRoute = TopRoute.MAIN
                },
                onBackToSignIn = {
                    scope.launch { runCatching { api.logout(token) } }
                    forceLogout(null)
                },
                onAuthExpired = { msg -> forceLogout(msg) },
                onHealthCheck = ::checkHealth
            )
        }
        TopRoute.MAIN -> {
            val u = user
            if (u == null) {
                LaunchedEffect(Unit) { forceLogout(null) }
                return
            }

            // Role & Permission-driven bottom navigation (never hard-coded by role alone)
            val navItems = remember(permissions, features) {
                buildList {
                    add(Triple(MainTab.TASKS, "Tasks", Icons.Default.ListAlt))
                    if (permissions.canQcEntry && features.qcEntry && !permissions.canRequestMaterial) {
                        add(Triple(MainTab.QC_ENTRY, "QC entry", Icons.Default.CheckCircle))
                    } else if (permissions.canRequestMaterial) {
                        add(Triple(MainTab.MATERIALS, "Materials", Icons.Default.Inventory2))
                    }
                    add(Triple(MainTab.EXCEPTIONS, "Exceptions", Icons.Default.Warning))
                    add(Triple(MainTab.ACCOUNT, "Account", Icons.Default.Person))
                }
            }

            Scaffold(
                topBar = {
                    MesTopBar(
                        shift = shift.ifBlank { u.shift },
                        businessDate = businessDate,
                        isOnline = isOnline
                    )
                },
                bottomBar = {
                    NavigationBar(containerColor = Color.White) {
                        navItems.forEach { (tab, label, icon) ->
                            val selected = currentTab == tab && overlayStack.isEmpty()
                            NavigationBarItem(
                                selected = selected,
                                onClick = {
                                    overlayStack = emptyList()
                                    if (tab == MainTab.MATERIALS) materialsTargetTaskNo = null
                                    if (tab == MainTab.EXCEPTIONS) exceptionsTargetTaskNo = null
                                    currentTab = tab
                                    checkHealth()
                                },
                                icon = { Icon(icon, contentDescription = label) },
                                label = { Text(label) },
                                colors = NavigationBarItemDefaults.colors(
                                    selectedIconColor = SuimeiColors.MainBlue,
                                    selectedTextColor = SuimeiColors.MainBlue,
                                    indicatorColor = Color(0xFFE3EEFC)
                                )
                            )
                        }
                    }
                }
            ) { innerPadding ->
                Box(modifier = Modifier.fillMaxSize().padding(innerPadding)) {
                    val topOverlay = overlayStack.lastOrNull()
                    if (topOverlay != null) {
                        when (topOverlay) {
                            is OverlayScreen.WorkOrderDetail -> {
                                WorkOrderDetailScreen(
                                    api = api,
                                    token = token,
                                    taskNo = topOverlay.taskNo,
                                    permissions = permissions,
                                    features = features,
                                    reloadSignal = detailReloadSignal,
                                    onBack = { overlayStack = overlayStack.dropLast(1) },
                                    onOpenScanReport = { d ->
                                        overlayStack = overlayStack + OverlayScreen.ScanReport(d.task.taskNo, listOf(d.task))
                                    },
                                    onOpenQcEntry = { d ->
                                        overlayStack = overlayStack + OverlayScreen.QcEntryFromDetail(d.task.taskNo)
                                    },
                                    onOpenMaterials = { tNo ->
                                        materialsTargetTaskNo = tNo
                                        overlayStack = emptyList()
                                        currentTab = MainTab.MATERIALS
                                    },
                                    onOpenExceptions = { tNo ->
                                        exceptionsTargetTaskNo = tNo
                                        overlayStack = emptyList()
                                        currentTab = MainTab.EXCEPTIONS
                                    },
                                    onAuthExpired = ::forceLogout,
                                    onHealthCheck = ::checkHealth
                                )
                            }
                            is OverlayScreen.ScanReport -> {
                                ScanAndReportScreen(
                                    api = api,
                                    token = token,
                                    boundStationCode = stationBinding?.stationCode,
                                    lockedTaskNo = topOverlay.lockedTaskNo,
                                    availableTasks = topOverlay.tasks,
                                    onBack = { shouldReload ->
                                        overlayStack = overlayStack.dropLast(1)
                                        if (shouldReload) detailReloadSignal++
                                    },
                                    onAuthExpired = ::forceLogout,
                                    onHealthCheck = ::checkHealth
                                )
                            }
                            is OverlayScreen.QcEntryFromDetail -> {
                                QcEntryScreen(
                                    api = api,
                                    token = token,
                                    initialTaskNo = topOverlay.taskNo,
                                    onBack = {
                                        overlayStack = overlayStack.dropLast(1)
                                        detailReloadSignal++
                                    },
                                    onAuthExpired = ::forceLogout,
                                    onHealthCheck = ::checkHealth
                                )
                            }
                            is OverlayScreen.ExceptionDetail -> {
                                ExceptionDetailScreen(
                                    api = api,
                                    token = token,
                                    exceptionNo = topOverlay.exceptionNo,
                                    onBack = { overlayStack = overlayStack.dropLast(1) },
                                    onAuthExpired = ::forceLogout,
                                    onHealthCheck = ::checkHealth
                                )
                            }
                        }
                    } else {
                        when (currentTab) {
                            MainTab.TASKS -> TasksScreen(
                                api = api,
                                token = token,
                                user = u,
                                permissions = permissions,
                                features = features,
                                selectedFilter = taskFilter,
                                onFilterChange = { taskFilter = it },
                                onOpenDetail = { tNo ->
                                    overlayStack = overlayStack + OverlayScreen.WorkOrderDetail(tNo)
                                },
                                onOpenScanShortcut = { tasksList ->
                                    overlayStack = overlayStack + OverlayScreen.ScanReport(null, tasksList)
                                },
                                onBusinessDateUpdate = { bd ->
                                    businessDate = bd
                                    store.businessDate = bd
                                },
                                onAuthExpired = ::forceLogout,
                                onStationRequired = { topRoute = TopRoute.BIND_STATION },
                                onHealthCheck = ::checkHealth
                            )
                            MainTab.MATERIALS -> MaterialsScreen(
                                api = api,
                                token = token,
                                initialTaskNo = materialsTargetTaskNo,
                                onAuthExpired = ::forceLogout,
                                onStationRequired = { topRoute = TopRoute.BIND_STATION },
                                onHealthCheck = ::checkHealth
                            )
                            MainTab.QC_ENTRY -> QcEntryScreen(
                                api = api,
                                token = token,
                                initialTaskNo = null,
                                onBack = null,
                                onAuthExpired = ::forceLogout,
                                onHealthCheck = ::checkHealth
                            )
                            MainTab.EXCEPTIONS -> ExceptionsScreen(
                                api = api,
                                token = token,
                                workshop = u.workshop,
                                preselectedTaskNo = exceptionsTargetTaskNo,
                                onOpenDetail = { exNo ->
                                    overlayStack = overlayStack + OverlayScreen.ExceptionDetail(exNo)
                                },
                                onAuthExpired = ::forceLogout,
                                onStationRequired = { topRoute = TopRoute.BIND_STATION },
                                onHealthCheck = ::checkHealth
                            )
                            MainTab.ACCOUNT -> AccountScreen(
                                api = api,
                                token = token,
                                onProfileRefreshed = ::applyProfile,
                                onSignedOut = ::forceLogout,
                                onAuthExpired = ::forceLogout,
                                onHealthCheck = ::checkHealth
                            )
                        }
                    }
                }
            }
        }
    }
}
