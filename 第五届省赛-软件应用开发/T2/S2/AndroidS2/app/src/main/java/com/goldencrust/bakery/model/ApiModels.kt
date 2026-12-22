package com.goldencrust.bakery.model

import com.google.gson.JsonObject

data class ApiErrorEnvelope(
    val error: ApiErrorBody? = null
)

data class ApiErrorBody(
    val code: String = "ERROR",
    val message: String = "Request failed",
    val details: JsonObject? = null,
    val traceId: String? = null
)

data class HealthResponse(
    val status: String = "",
    val version: String = "",
    val businessDate: String = "",
    val serverTime: String = ""
)

data class MetaResponse(
    val businessDate: String = "",
    val roles: List<String> = emptyList(),
    val terminalCodes: List<String> = emptyList(),
    val alertTypes: List<String> = emptyList(),
    val alertSubTypes: Map<String, List<String>> = emptyMap(),
    val defectCategories: List<String> = emptyList(),
    val defectSeverities: List<String> = emptyList()
) {
    fun subTypesFor(type: String): List<String> {
        return alertSubTypes[type.lowercase()]
            ?: alertSubTypes[type.uppercase()]
            ?: alertSubTypes.entries.firstOrNull { it.key.equals(type, ignoreCase = true) }?.value
            ?: emptyList()
    }
}

data class UserProfile(
    val employeeNo: String = "",
    val name: String = "",
    val role: String = "",
    val storeCode: String = "",
    val storeName: String = "",
    val shift: String = ""
)

data class LoginResponse(
    val accessToken: String = "",
    val expiresAt: String = "",
    val businessDate: String = "",
    val shift: String = "",
    val user: UserProfile = UserProfile()
)

data class FeatureFlags(
    val terminalBinding: String = "OPTIONAL", // REQUIRED | OPTIONAL
    val ovenSchedule: String = "NONE"         // EDIT | READ | NONE
)

data class MeSummary(
    val tasksInScope: Int = 0,
    val activeTasks: Int = 0,
    val openAlerts: Int = 0,
    val pendingIngredientTypes: Int = 0
)

data class MeResponse(
    val employeeNo: String = "",
    val name: String = "",
    val role: String = "",
    val storeCode: String = "",
    val storeName: String = "",
    val shift: String = "",
    val dataScope: String = "",
    val businessDate: String = "",
    val terminalCode: String? = null,
    val ovenLine: String? = null,
    val sessionValid: Boolean = true,
    val permissions: List<String> = emptyList(),
    val features: FeatureFlags = FeatureFlags(),
    val navigation: List<String> = emptyList(),
    val summary: MeSummary = MeSummary()
)

data class ContextResponse(
    val businessDate: String = "",
    val shift: String = "",
    val storeCode: String = "",
    val storeName: String = "",
    val role: String = "",
    val dataScope: String = "",
    val terminalCode: String? = null,
    val permissions: List<String> = emptyList(),
    val features: FeatureFlags = FeatureFlags(),
    val navigation: List<String> = emptyList(),
    val serverTime: String = ""
)

data class BindTerminalResponse(
    val terminalCode: String = "",
    val stationCode: String = "",
    val ovenLine: String = "",
    val storeCode: String = "",
    val storeName: String = "",
    val boundAt: String = "",
    val message: String = ""
)

data class MessageResponse(
    val message: String = ""
)

// ==================== Tasks ====================

data class TaskSummary(
    val plannedQty: Int = 0,
    val reportedQty: Int = 0,
    val remainingQty: Int = 0,
    val progress: Double = 0.0,
    val taskCount: Int = 0
)

data class TaskItem(
    val taskNo: String = "",
    val storeCode: String = "",
    val stationCode: String = "",
    val productName: String = "",
    val productCode: String = "",
    val unit: String = "PCS",
    val status: String = "",
    val statusLabel: String = "",
    val priority: String = "",
    val planStart: String = "",
    val planEnd: String = "",
    val batchCount: Int = 0,
    val plannedQty: Int = 0,
    val goodQty: Int = 0,
    val heldQty: Int = 0,
    val discardQty: Int = 0,
    val remainingQty: Int = 0,
    val progress: Double = 0.0,
    val crossDay: Boolean = false,
    val assignedEmployeeNo: String? = null
) {
    val reportedQty: Int get() = goodQty + heldQty + discardQty
}

data class TaskListResponse(
    val businessDate: String = "",
    val dataScope: String = "",
    val shift: String = "",
    val lastRefresh: String = "",
    val summary: TaskSummary? = null,
    val items: List<TaskItem> = emptyList()
)

data class TaskStep(
    val seq: Int = 0,
    val code: String = "",
    val name: String = "",
    val plannedMinutes: Int = 0,
    val status: String = ""
)

data class TaskBatch(
    val batchNo: String = "",
    val status: String = "",
    val plannedQty: Int = 0,
    val goodQty: Int = 0,
    val heldQty: Int = 0,
    val discardQty: Int = 0,
    val availableQty: Int = 0,
    val bakedAt: String? = null,
    val expiryAt: String? = null,
    val freshnessGrade: String? = null,
    val markdownLevel: Int? = null,
    val finalCheckDone: Boolean = false
)

data class TaskIngredient(
    val code: String = "",
    val name: String = "",
    val category: String = "",
    val unit: String = "",
    val requiredQty: Double = 0.0,
    val issuedQty: Double = 0.0,
    val pendingQty: Double = 0.0,
    val issued: Boolean = false,
    val status: String? = null,
    val progress: Double = 0.0,
    val lotManaged: Boolean = true
)

data class IngredientSummary(
    val materialCount: Int = 0,
    val fullyIssuedCount: Int = 0,
    val pendingCount: Int = 0
)

data class ProductionReportItem(
    val reportNo: String = "",
    val taskNo: String = "",
    val batchNo: String = "",
    val stepCode: String = "",
    val stationCode: String = "",
    val goodQty: Int = 0,
    val heldQty: Int = 0,
    val discardQty: Int = 0,
    val reporterNo: String = "",
    val reporterName: String = "",
    val reportedAt: String = "",
    val businessDate: String = "",
    val reversed: Boolean = false
)

data class DefectEntry(
    val category: String = "",
    val severity: String = "",
    val count: Int = 1
)

data class FreshnessCheckItem(
    val checkNo: String = "",
    val taskNo: String = "",
    val batchNo: String = "",
    val checkType: String = "",
    val version: Int = 1,
    val grade: String = "",
    val markdownLevel: Int = 0,
    val verdict: String = "",
    val final: Boolean = false,
    val temperatureC: Double = 0.0,
    val appearanceScore: Int = 0,
    val textureScore: Int = 0,
    val aromaScore: Int = 0,
    val defects: List<DefectEntry> = emptyList(),
    val inspectorNo: String = "",
    val inspectorName: String = "",
    val checkedAt: String = "",
    val shelfLifeHoursRemaining: Double = 0.0
)

data class RelatedScreens(
    val freshnessQueue: Boolean = false,
    val alerts: Boolean = false
)

data class TaskDetailResponse(
    val taskNo: String = "",
    val storeCode: String = "",
    val storeName: String = "",
    val stationCode: String = "",
    val productName: String = "",
    val productCode: String = "",
    val unit: String = "PCS",
    val status: String = "",
    val statusLabel: String = "",
    val priority: String = "",
    val planStart: String = "",
    val planEnd: String = "",
    val actualStart: String? = null,
    val actualEnd: String? = null,
    val plannedQty: Int = 0,
    val goodQty: Int = 0,
    val heldQty: Int = 0,
    val discardQty: Int = 0,
    val remainingQty: Int = 0,
    val progress: Double = 0.0,
    val crossDay: Boolean = false,
    val steps: List<TaskStep> = emptyList(),
    val batches: List<TaskBatch> = emptyList(),
    val ingredients: List<TaskIngredient> = emptyList(),
    val ingredientSummary: IngredientSummary = IngredientSummary(),
    val recentReports: List<ProductionReportItem> = emptyList(),
    val freshnessChecks: List<FreshnessCheckItem> = emptyList(),
    val allowedActions: List<String> = emptyList(),
    val relatedScreens: RelatedScreens? = null,
    val lastUpdated: String = "",
    val message: String? = null
) {
    val reportedQty: Int get() = goodQty + heldQty + discardQty
}

data class SubmitReportResponse(
    val reportNo: String = "",
    val taskNo: String = "",
    val batchNo: String = "",
    val stepCode: String = "",
    val goodQty: Int = 0,
    val heldQty: Int = 0,
    val discardQty: Int = 0,
    val remainingQty: Int = 0,
    val batchAvailableQty: Int = 0,
    val taskStatus: String = "",
    val businessDate: String = "",
    val message: String = "",
    val idempotentReplay: Boolean = false
)

// ==================== Freshness ====================

data class FreshnessQueueItem(
    val taskNo: String = "",
    val batchNo: String = "",
    val productName: String = "",
    val productCode: String = "",
    val storeCode: String = "",
    val stationCode: String = "",
    val plannedQty: Int = 0,
    val goodQty: Int = 0,
    val bakedAt: String? = null,
    val expiryAt: String? = null,
    val checkCount: Int = 0
)

data class FreshnessQueueResponse(
    val count: Int = 0,
    val items: List<FreshnessQueueItem> = emptyList()
)

data class SubmitFreshnessResponse(
    val checkNo: String = "",
    val taskNo: String = "",
    val batchNo: String = "",
    val checkType: String = "",
    val version: Int = 1,
    val final: Boolean = false,
    val grade: String = "",
    val markdownLevel: Int = 0,
    val verdict: String = "",
    val shelfLifeHoursRemaining: Double = 0.0,
    val taskStatus: String = "",
    val message: String = "",
    val idempotentReplay: Boolean = false
)

// ==================== Ingredients ====================

data class IngredientListResponse(
    val taskNo: String = "",
    val productName: String = "",
    val businessDate: String = "",
    val summary: IngredientSummary = IngredientSummary(),
    val items: List<TaskIngredient> = emptyList()
)

data class IngredientLot(
    val lotNo: String = "",
    val expiryDate: String = "",
    val availableQty: Double = 0.0,
    val status: String = "",
    val usable: Boolean = false,
    val reason: String? = null,
    val expiresToday: Boolean = false
)

data class IngredientLotsResponse(
    val ingredientCode: String = "",
    val ingredientName: String = "",
    val unit: String = "",
    val pendingQty: Double = 0.0,
    val lots: List<IngredientLot> = emptyList()
)

data class AllocationLine(
    val lotNo: String = "",
    val expiryDate: String = "",
    val qty: Double = 0.0
)

data class CreateIngredientRequestResponse(
    val requestNo: String = "",
    val taskNo: String = "",
    val ingredientCode: String = "",
    val ingredientName: String = "",
    val requestedQty: Double = 0.0,
    val unit: String = "",
    val allocations: List<AllocationLine> = emptyList(),
    val remainingPendingQty: Double = 0.0,
    val message: String = "",
    val idempotentReplay: Boolean = false
)

// ==================== Alerts & Uploads ====================

data class AlertListItem(
    val alertNo: String = "",
    val type: String = "",
    val subType: String = "",
    val description: String = "",
    val taskNo: String? = null,
    val location: String = "",
    val status: String = "",
    val reporterNo: String = "",
    val reporterName: String = "",
    val reportedAt: String = "",
    val photoCount: Int = 0,
    val timelineCount: Int = 0
)

data class AlertListResponse(
    val dataScope: String = "",
    val count: Int = 0,
    val items: List<AlertListItem> = emptyList()
)

data class AlertTimelineItem(
    val seq: Int = 0,
    val action: String = "",
    val fromStatus: String? = null,
    val toStatus: String = "",
    val actor: String = "",
    val occurredAt: String = "",
    val note: String? = null
)

data class AlertDetailResponse(
    val alertNo: String = "",
    val type: String = "",
    val subType: String = "",
    val description: String = "",
    val taskNo: String? = null,
    val location: String = "",
    val storeCode: String = "",
    val status: String = "",
    val reporterNo: String = "",
    val reporterName: String = "",
    val reportedAt: String = "",
    val photos: List<String> = emptyList(),
    val timeline: List<AlertTimelineItem> = emptyList()
)

data class CreateAlertResponse(
    val alertNo: String = "",
    val status: String = "",
    val type: String = "",
    val subType: String = "",
    val taskNo: String? = null,
    val reportedAt: String = "",
    val timelineCount: Int = 1,
    val message: String = "",
    val idempotentReplay: Boolean = false
)

data class UploadPhotoResponse(
    val fileId: String = "",
    val fileName: String = "",
    val contentType: String = "",
    val size: Long = 0L,
    val url: String = ""
)

// ==================== Oven Schedule Board ====================

data class OvenScheduleTask(
    val taskNo: String = "",
    val productCode: String = "",
    val productName: String = "",
    val status: String = "",
    val statusLabel: String = "",
    val priority: String = "",
    val start: String = "",
    val end: String = "",
    val plannedQty: Int = 0,
    val batchCount: Int = 0,
    val movable: Boolean = false,
    val lockedReason: String? = null,
    val version: Int = 1,
    val conflict: Boolean = false,
    val conflictWith: List<String> = emptyList()
)

data class OvenLane(
    val ovenCode: String = "",
    val ovenLine: String = "",
    val stationCode: String = "",
    val status: String = "ACTIVE",
    val tasks: List<OvenScheduleTask> = emptyList()
)

data class OvenScheduleSummary(
    val taskCount: Int = 0,
    val conflictCount: Int = 0,
    val movableCount: Int = 0
)

data class OvenScheduleResponse(
    val storeCode: String = "",
    val storeName: String = "",
    val date: String = "",
    val serverTime: String = "",
    val slotMinutes: Int = 5,
    val dayStart: String = "06:00",
    val dayEnd: String = "22:00",
    val lanes: List<OvenLane> = emptyList(),
    val summary: OvenScheduleSummary = OvenScheduleSummary(),
    val version: Int = 1
)

data class MovedFromInfo(
    val ovenCode: String = "",
    val start: String = "",
    val end: String = ""
)

data class MoveOvenTaskResponse(
    val taskNo: String = "",
    val ovenCode: String = "",
    val ovenLine: String = "",
    val stationCode: String = "",
    val start: String = "",
    val end: String = "",
    val version: Int = 1,
    val movedFrom: MovedFromInfo? = null,
    val scheduleVersion: Int = 1,
    val unchanged: Boolean = false,
    val message: String = ""
)

data class ScheduleConflictItem(
    val taskNo: String = "",
    val productName: String = "",
    val start: String = "",
    val end: String = ""
)

data class ScheduleConflictDetails(
    val conflicts: List<ScheduleConflictItem> = emptyList(),
    val suggestedSlots: List<String> = emptyList()
)
