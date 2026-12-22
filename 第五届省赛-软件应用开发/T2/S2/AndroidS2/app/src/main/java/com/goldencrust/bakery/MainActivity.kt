package com.goldencrust.bakery

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Checklist
import androidx.compose.material.icons.filled.FactCheck
import androidx.compose.material.icons.filled.Inventory2
import androidx.compose.material.icons.filled.Person
import androidx.compose.material.icons.filled.WarningAmber
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.unit.sp
import com.goldencrust.bakery.api.ApiResult
import com.goldencrust.bakery.api.BakeryApiClient
import com.goldencrust.bakery.data.SessionStore
import com.goldencrust.bakery.model.*
import com.goldencrust.bakery.ui.components.LoadingStateBox
import com.goldencrust.bakery.ui.screens.*
import com.goldencrust.bakery.ui.theme.BakeryColors
import com.goldencrust.bakery.ui.theme.GoldenCrustTheme
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

private sealed class AppScreen {
    data object Restoring : AppScreen()
    data class Login(val message: String? = null) : AppScreen()
    data class BindTerminal(val fromMyScreen: Boolean = false) : AppScreen()
    data object Main : AppScreen()
}

private sealed class SubRoute {
    data class TaskDetail(val taskNo: String, val returnToSchedule: Boolean = false) : SubRoute()
    data class ReportProduction(val taskDetail: TaskDetailResponse) : SubRoute()
    data class FreshnessCheck(val taskNo: String, val batchNo: String?, val returnToTask: Boolean) : SubRoute()
    data object OvenSchedule : SubRoute()
    data class AlertDetail(val alertNo: String) : SubRoute()
}

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val sessionStore = SessionStore(applicationContext)
        setContent {
            GoldenCrustTheme {
                BakeryApp(sessionStore = sessionStore)
            }
        }
    }
}

@Composable
private fun BakeryApp(sessionStore: SessionStore) {
    val scope = rememberCoroutineScope()
    val snackbarHostState = remember { SnackbarHostState() }

    var appScreen by remember { mutableStateOf<AppScreen>(AppScreen.Restoring) }
    var isOnline by remember { mutableStateOf(true) }
    var meta by remember { mutableStateOf<MetaResponse?>(null) }

    // Session state mirrors SessionStore for Compose reactivity
    var user by remember { mutableStateOf(sessionStore.user) }
    var businessDate by remember { mutableStateOf(sessionStore.businessDate) }
    var shift by remember { mutableStateOf(sessionStore.shift) }
    var dataScope by remember { mutableStateOf(sessionStore.dataScope) }
    var terminalCode by remember { mutableStateOf(sessionStore.terminalCode) }
    var stationCode by remember { mutableStateOf(sessionStore.stationCode) }
    var ovenLine by remember { mutableStateOf(sessionStore.ovenLine) }
    var permissions by remember { mutableStateOf(sessionStore.permissions) }
    var navigation by remember { mutableStateOf(sessionStore.navigation) }
    var features by remember { mutableStateOf(sessionStore.features) }

    // Main tab & sub-route states
    var currentTab by remember { mutableStateOf("TASKS") }
    var subRoute by remember { mutableStateOf<SubRoute?>(null) }
    var selectedTaskFilter by remember { mutableStateOf("ALL") }
    var cachedTasksInScope by remember { mutableStateOf<List<TaskItem>>(emptyList()) }
    var selectedIngredientTaskNo by remember { mutableStateOf<String?>(null) }
    var taskDetailReloadTrigger by remember { mutableIntStateOf(0) }

    fun showToast(msg: String) {
        scope.launch {
            snackbarHostState.currentSnackbarData?.dismiss()
            snackbarHostState.showSnackbar(msg, duration = SnackbarDuration.Short)
        }
    }

    fun clearSessionAndGoLogin(reason: String? = null) {
        sessionStore.clear()
        user = null
        businessDate = ""
        shift = ""
        dataScope = ""
        terminalCode = null
        stationCode = null
        ovenLine = null
        permissions = emptyList()
        navigation = emptyList()
        features = FeatureFlags()
        cachedTasksInScope = emptyList()
        subRoute = null
        currentTab = "TASKS"
        appScreen = AppScreen.Login(reason)
    }

    val apiClient = remember {
        BakeryApiClient(
            tokenProvider = { sessionStore.token },
            onUnauthorized = { msg ->
                scope.launch {
                    withContext(Dispatchers.Main) {
                        clearSessionAndGoLogin(msg.ifBlank { "Session expired. Please sign in again." })
                    }
                }
            },
            onNetworkStatusHint = { online ->
                scope.launch {
                    withContext(Dispatchers.Main) { isOnline = online }
                }
            }
        )
    }

    fun checkHealth() {
        scope.launch {
            when (val res = apiClient.health()) {
                is ApiResult.Success -> {
                    isOnline = true
                    if (businessDate.isBlank() && res.data.businessDate.isNotBlank()) {
                        businessDate = res.data.businessDate
                    }
                }
                is ApiResult.Error -> {
                    isOnline = false
                }
            }
        }
    }

    suspend fun refreshMeta() {
        when (val res = apiClient.meta()) {
            is ApiResult.Success -> meta = res.data
            is ApiResult.Error -> {}
        }
    }

    fun applyContext(ctx: ContextResponse) {
        businessDate = ctx.businessDate
        shift = ctx.shift
        dataScope = ctx.dataScope
        permissions = ctx.permissions
        navigation = ctx.navigation
        features = ctx.features
        terminalCode = ctx.terminalCode
        if (ctx.terminalCode.isNullOrBlank()) {
            stationCode = null
            ovenLine = null
        }

        sessionStore.businessDate = ctx.businessDate
        sessionStore.shift = ctx.shift
        sessionStore.dataScope = ctx.dataScope
        sessionStore.permissions = ctx.permissions
        sessionStore.navigation = ctx.navigation
        sessionStore.features = ctx.features
        sessionStore.terminalCode = ctx.terminalCode
        if (ctx.terminalCode.isNullOrBlank()) {
            sessionStore.stationCode = null
            sessionStore.ovenLine = null
        }

        if (ctx.navigation.isNotEmpty() && !ctx.navigation.contains(currentTab)) {
            currentTab = ctx.navigation.first()
        }
    }

    // Startup: Check health, load meta, restore saved session if token exists
    LaunchedEffect(Unit) {
        checkHealth()
        refreshMeta()
        val savedToken = sessionStore.token
        val savedTerminalBefore = sessionStore.terminalCode
        if (savedToken.isNullOrBlank()) {
            appScreen = AppScreen.Login()
        } else {
            when (val ctxRes = apiClient.context()) {
                is ApiResult.Success -> {
                    val ctx = ctxRes.data
                    applyContext(ctx)
                    // Also fetch /me to ensure full user profile (name, employeeNo) is fresh
                    when (val meRes = apiClient.me()) {
                        is ApiResult.Success -> {
                            val m = meRes.data
                            val profile = UserProfile(
                                employeeNo = m.employeeNo,
                                name = m.name,
                                role = m.role,
                                storeCode = m.storeCode,
                                storeName = m.storeName,
                                shift = m.shift
                            )
                            user = profile
                            ovenLine = m.ovenLine
                            sessionStore.user = profile
                            sessionStore.ovenLine = m.ovenLine
                        }
                        is ApiResult.Error -> {}
                    }
                    val bindingInvalidated = !savedTerminalBefore.isNullOrBlank() && ctx.terminalCode.isNullOrBlank()
                    val bindingRequiredMissing = ctx.features.terminalBinding.equals("REQUIRED", ignoreCase = true) &&
                        ctx.terminalCode.isNullOrBlank()
                    if (bindingInvalidated || bindingRequiredMissing) {
                        if (bindingInvalidated) {
                            sessionStore.clearBinding()
                            terminalCode = null
                            stationCode = null
                            ovenLine = null
                        }
                        appScreen = AppScreen.BindTerminal(fromMyScreen = false)
                    } else {
                        appScreen = AppScreen.Main
                    }
                }
                is ApiResult.Error -> {
                    if (ctxRes.statusCode == 401) {
                        clearSessionAndGoLogin(ctxRes.message)
                    } else {
                        // Network error on startup with cached token -> allow entering cached screen if user exists
                        if (sessionStore.user != null) {
                            appScreen = AppScreen.Main
                        } else {
                            clearSessionAndGoLogin(ctxRes.message)
                        }
                    }
                }
            }
        }
    }

    // System back button support for sub-routes
    BackHandler(enabled = subRoute != null || (appScreen is AppScreen.BindTerminal && (appScreen as AppScreen.BindTerminal).fromMyScreen)) {
        val sr = subRoute
        when {
            sr is SubRoute.ReportProduction -> {
                taskDetailReloadTrigger++
                subRoute = SubRoute.TaskDetail(sr.taskDetail.taskNo)
            }
            sr is SubRoute.FreshnessCheck -> {
                if (sr.returnToTask) {
                    taskDetailReloadTrigger++
                    subRoute = SubRoute.TaskDetail(sr.taskNo)
                } else {
                    subRoute = null
                }
            }
            sr is SubRoute.TaskDetail -> {
                subRoute = if (sr.returnToSchedule) SubRoute.OvenSchedule else null
            }
            sr != null -> subRoute = null
            appScreen is AppScreen.BindTerminal && (appScreen as AppScreen.BindTerminal).fromMyScreen -> {
                appScreen = AppScreen.Main
            }
        }
    }

    val storeLabel = user?.let { "${it.storeCode} ${it.storeName}" } ?: ""

    when (val screen = appScreen) {
        is AppScreen.Restoring -> {
            Box(modifier = Modifier.fillMaxSize()) {
                LoadingStateBox("Restoring session...")
            }
        }

        is AppScreen.Login -> {
            LoginScreen(
                apiClient = apiClient,
                isOnline = isOnline,
                initialMessage = screen.message,
                onCheckHealth = { checkHealth() },
                onLoginSuccess = { loginResp ->
                    sessionStore.token = loginResp.accessToken
                    sessionStore.businessDate = loginResp.businessDate
                    sessionStore.shift = loginResp.shift
                    sessionStore.user = loginResp.user
                    user = loginResp.user
                    businessDate = loginResp.businessDate
                    shift = loginResp.shift

                    scope.launch {
                        refreshMeta()
                        when (val ctxRes = apiClient.context()) {
                            is ApiResult.Success -> applyContext(ctxRes.data)
                            is ApiResult.Error -> {}
                        }
                        showToast("Signed in as ${loginResp.user.name}")
                        appScreen = AppScreen.BindTerminal(fromMyScreen = false)
                    }
                }
            )
        }

        is AppScreen.BindTerminal -> {
            val currentUser = user ?: UserProfile()
            val allTerminals = meta?.terminalCodes.orEmpty()
            val filteredTerminals = if (dataScope.equals("Area", ignoreCase = true) || currentUser.storeCode.isBlank()) {
                allTerminals
            } else {
                val own = allTerminals.filter { it.startsWith(currentUser.storeCode, ignoreCase = true) }
                if (own.isNotEmpty()) own else allTerminals
            }
            BindTerminalScreen(
                apiClient = apiClient,
                user = currentUser,
                businessDate = businessDate,
                shift = shift,
                features = features,
                terminalSuggestions = filteredTerminals,
                currentTerminalCode = terminalCode,
                isOnline = isOnline,
                onCheckHealth = { checkHealth() },
                onBindSuccess = { bound ->
                    terminalCode = bound.terminalCode
                    stationCode = bound.stationCode
                    ovenLine = bound.ovenLine
                    sessionStore.terminalCode = bound.terminalCode
                    sessionStore.stationCode = bound.stationCode
                    sessionStore.ovenLine = bound.ovenLine
                    showToast(bound.message.ifBlank { "Bound to ${bound.terminalCode}." })
                    appScreen = AppScreen.Main
                },
                onSkip = {
                    appScreen = AppScreen.Main
                },
                onLogout = {
                    scope.launch {
                        apiClient.logout()
                        clearSessionAndGoLogin()
                    }
                }
            )
        }

        is AppScreen.Main -> {
            val activeSub = subRoute
            if (activeSub != null) {
                Scaffold(
                    snackbarHost = { SnackbarHost(snackbarHostState) },
                    containerColor = BakeryColors.SurfaceBg
                ) { pad ->
                    Box(modifier = Modifier.fillMaxSize().padding(pad)) {
                        when (activeSub) {
                            is SubRoute.TaskDetail -> {
                                TaskDetailScreen(
                                    apiClient = apiClient,
                                    taskNo = activeSub.taskNo,
                                    reloadTrigger = taskDetailReloadTrigger,
                                    permissions = permissions,
                                    isOnline = isOnline,
                                    onCheckHealth = { checkHealth() },
                                    onShowMessage = { showToast(it) },
                                    onBack = {
                                        subRoute = if (activeSub.returnToSchedule) SubRoute.OvenSchedule else null
                                    },
                                    onOpenReport = { td ->
                                        if (features.terminalBinding.equals("REQUIRED", ignoreCase = true) && terminalCode.isNullOrBlank()) {
                                            showToast("Please bind a terminal before reporting production.")
                                            appScreen = AppScreen.BindTerminal(fromMyScreen = true)
                                        } else {
                                            subRoute = SubRoute.ReportProduction(td)
                                        }
                                    },
                                    onOpenFreshness = { td, batchNo ->
                                        subRoute = SubRoute.FreshnessCheck(td.taskNo, batchNo, returnToTask = true)
                                    },
                                    onOpenIngredientsForTask = { tNo ->
                                        selectedIngredientTaskNo = tNo
                                        subRoute = null
                                        if (navigation.contains("INGREDIENTS")) {
                                            currentTab = "INGREDIENTS"
                                        }
                                    }
                                )
                            }

                            is SubRoute.ReportProduction -> {
                                ReportProductionScreen(
                                    apiClient = apiClient,
                                    task = activeSub.taskDetail,
                                    boundStationCode = stationCode,
                                    isOnline = isOnline,
                                    onCheckHealth = { checkHealth() },
                                    onShowMessage = { showToast(it) },
                                    onBack = {
                                        taskDetailReloadTrigger++
                                        subRoute = SubRoute.TaskDetail(activeSub.taskDetail.taskNo)
                                    },
                                    onSubmitted = {
                                        taskDetailReloadTrigger++
                                        subRoute = SubRoute.TaskDetail(activeSub.taskDetail.taskNo)
                                    }
                                )
                            }

                            is SubRoute.FreshnessCheck -> {
                                FreshnessCheckScreen(
                                    apiClient = apiClient,
                                    taskNo = activeSub.taskNo,
                                    presetBatchNo = activeSub.batchNo,
                                    meta = meta,
                                    isOnline = isOnline,
                                    onCheckHealth = { checkHealth() },
                                    onShowMessage = { showToast(it) },
                                    onBack = {
                                        if (activeSub.returnToTask) {
                                            taskDetailReloadTrigger++
                                            subRoute = SubRoute.TaskDetail(activeSub.taskNo)
                                        } else {
                                            subRoute = null
                                        }
                                    },
                                    onCompleted = {
                                        if (activeSub.returnToTask) {
                                            taskDetailReloadTrigger++
                                            subRoute = SubRoute.TaskDetail(activeSub.taskNo)
                                        } else {
                                            subRoute = null
                                        }
                                    }
                                )
                            }

                            is SubRoute.OvenSchedule -> {
                                OvenScheduleBoardScreen(
                                    apiClient = apiClient,
                                    initialStoreCode = user?.storeCode ?: "S02",
                                    businessDate = businessDate,
                                    dataScope = dataScope,
                                    features = features,
                                    isOnline = isOnline,
                                    onCheckHealth = { checkHealth() },
                                    onBack = { subRoute = null },
                                    onOpenTaskDetail = { taskNo ->
                                        subRoute = SubRoute.TaskDetail(taskNo, returnToSchedule = true)
                                    }
                                )
                            }

                            is SubRoute.AlertDetail -> {
                                AlertDetailScreen(
                                    apiClient = apiClient,
                                    alertNo = activeSub.alertNo,
                                    isOnline = isOnline,
                                    onCheckHealth = { checkHealth() },
                                    onBack = { subRoute = null }
                                )
                            }
                        }
                    }
                }
            } else {
                // Main tabbed scaffold strictly driven by API navigation[]
                val navItems = navigation.ifEmpty { listOf("TASKS", "ALERTS", "MY") }
                Scaffold(
                    snackbarHost = { SnackbarHost(snackbarHostState) },
                    containerColor = BakeryColors.SurfaceBg,
                    bottomBar = {
                        NavigationBar(containerColor = Color.White) {
                            navItems.forEach { navKey ->
                                val (label, icon) = navMeta(navKey)
                                NavigationBarItem(
                                    selected = currentTab == navKey,
                                    onClick = { currentTab = navKey },
                                    icon = { Icon(icon, contentDescription = label) },
                                    label = { Text(label, fontSize = 11.sp) },
                                    colors = NavigationBarItemDefaults.colors(
                                        selectedIconColor = BakeryColors.MainBlue,
                                        selectedTextColor = BakeryColors.MainBlue,
                                        indicatorColor = BakeryColors.MainBlue.copy(alpha = 0.12f)
                                    )
                                )
                            }
                        }
                    }
                ) { pad ->
                    Box(modifier = Modifier.fillMaxSize().padding(pad)) {
                        when (currentTab) {
                            "TASKS" -> TaskListScreen(
                                apiClient = apiClient,
                                businessDate = businessDate,
                                shift = shift,
                                storeLabel = storeLabel,
                                features = features,
                                selectedFilter = selectedTaskFilter,
                                onFilterChange = { selectedTaskFilter = it },
                                isOnline = isOnline,
                                onCheckHealth = { checkHealth() },
                                onOpenTask = { taskNo -> subRoute = SubRoute.TaskDetail(taskNo) },
                                onOpenSchedule = { subRoute = SubRoute.OvenSchedule },
                                onTasksLoaded = { cachedTasksInScope = it }
                            )

                            "FRESHNESS" -> FreshnessQueueScreen(
                                apiClient = apiClient,
                                businessDate = businessDate,
                                storeLabel = storeLabel,
                                permissions = permissions,
                                isOnline = isOnline,
                                onCheckHealth = { checkHealth() },
                                onOpenFreshnessCheck = { taskNo, batchNo ->
                                    subRoute = SubRoute.FreshnessCheck(taskNo, batchNo, returnToTask = false)
                                }
                            )

                            "INGREDIENTS" -> IngredientsScreen(
                                apiClient = apiClient,
                                businessDate = businessDate,
                                storeLabel = storeLabel,
                                tasksInScope = cachedTasksInScope,
                                initialTaskNo = selectedIngredientTaskNo,
                                permissions = permissions,
                                isOnline = isOnline,
                                onCheckHealth = { checkHealth() },
                                onShowMessage = { showToast(it) }
                            )

                            "ALERTS" -> AlertsScreen(
                                apiClient = apiClient,
                                businessDate = businessDate,
                                storeLabel = storeLabel,
                                meta = meta,
                                tasksInScope = cachedTasksInScope,
                                permissions = permissions,
                                isOnline = isOnline,
                                onCheckHealth = { checkHealth() },
                                onShowMessage = { showToast(it) },
                                onOpenAlertDetail = { alertNo -> subRoute = SubRoute.AlertDetail(alertNo) }
                            )

                            "MY" -> MyScreen(
                                apiClient = apiClient,
                                isOnline = isOnline,
                                onCheckHealth = { checkHealth() },
                                onShowMessage = { showToast(it) },
                                onOpenBindTerminal = { appScreen = AppScreen.BindTerminal(fromMyScreen = true) },
                                onSignedOut = { clearSessionAndGoLogin("Signed out successfully.") }
                            )
                        }
                    }
                }
            }
        }
    }
}

private fun navMeta(navKey: String): Pair<String, ImageVector> = when (navKey.uppercase()) {
    "TASKS" -> "Tasks" to Icons.Default.Checklist
    "FRESHNESS" -> "Freshness" to Icons.Default.FactCheck
    "INGREDIENTS" -> "Ingredients" to Icons.Default.Inventory2
    "ALERTS" -> "Alerts" to Icons.Default.WarningAmber
    "MY" -> "My" to Icons.Default.Person
    else -> navKey to Icons.Default.Checklist
}
