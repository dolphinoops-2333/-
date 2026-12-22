package com.suimei.mes.model

// 3.1 Health
data class HealthResponse(
    val status: String = "",
    val serverTime: String = "",
    val businessDate: String = "",
    val version: String = ""
)

// 3.2 Login & User
data class LoginRequest(val employeeNo: String, val password: String)

data class LoginResponse(
    val token: String = "",
    val expiresAt: String = "",
    val businessDate: String = "",
    val serverTime: String = "",
    val user: UserView = UserView()
)

data class UserView(
    val employeeNo: String = "",
    val name: String = "",
    val role: String = "",
    val roleName: String = "",
    val workshop: String = "",
    val line: String = "",
    val shift: String = "",
    val defaultStation: String = ""
)

data class MessageResponse(val message: String = "")

// 3.4 Change password
data class ChangePasswordRequest(val oldPassword: String, val newPassword: String)

// 3.5 Personal Center (/api/v1/me)
data class ProfileView(
    val user: UserView = UserView(),
    val stationBinding: BindingView? = null,
    val businessDate: String = "",
    val shift: String = "",
    val serverTime: String = "",
    val stats: ProfileStats = ProfileStats(),
    val permissions: PermissionView = PermissionView(),
    val features: FeatureAvailability = FeatureAvailability(),
    val app: AppInfo = AppInfo()
)

data class ProfileStats(
    val taskCount: Int = 0,
    val activeTaskCount: Int = 0,
    val openExceptionCount: Int = 0,
    val pendingMaterialCount: Int = 0
)

data class PermissionView(
    val stationBindingRequired: Boolean = false,
    val canViewAllLines: Boolean = false,
    val canRequestMaterial: Boolean = false,
    val canCreateException: Boolean = false,
    val canStartPauseTask: Boolean = false,
    val canScanReport: Boolean = false,
    val canQcEntry: Boolean = false,
    val canReverseReport: Boolean = false
)

data class FeatureAvailability(
    val scanReport: Boolean = true,
    val qcEntry: Boolean = true,
    val workReportReversal: Boolean = true,
    val offlineQueue: Boolean = true
)

data class AppInfo(
    val name: String = "",
    val version: String = "",
    val apiVersion: String = ""
)

// 3.6 Context
data class ContextView(
    val businessDate: String = "",
    val shift: String = "",
    val serverTime: String = "",
    val stationBinding: BindingView? = null
)

// 3.7 - 3.10 Station
data class BindingView(
    val employeeNo: String = "",
    val employeeName: String = "",
    val stationCode: String = "",
    val line: String = "",
    val boundAt: String = ""
)

data class StationView(
    val stationCode: String = "",
    val name: String = "",
    val line: String = "",
    val workshop: String = "",
    val status: String = "",
    val occupiedBy: String? = null
)

data class BindStationRequest(val stationCode: String)

// Generic list wrapper
data class ListResponse<T>(
    val items: List<T> = emptyList(),
    val total: Int = 0,
    val businessDate: String = "",
    val serverTime: String = ""
)

// 3.11 - 3.15 Tasks
data class TaskCardView(
    val taskNo: String = "",
    val productName: String = "",
    val productCode: String = "",
    val line: String = "",
    val status: String = "",
    val plannedQty: Double = 0.0,
    val reportedQty: Double = 0.0,
    val remainingQty: Double = 0.0,
    val goodQty: Double = 0.0,
    val reworkQty: Double = 0.0,
    val scrapQty: Double = 0.0,
    val progressPercent: Double = 0.0,
    val startTime: String = "",
    val endTime: String = "",
    val crossDay: Boolean = false,
    val batchCount: Int = 0
)

data class BatchInfo(
    val batchNo: String = "",
    val plannedQty: Double = 0.0,
    val goodQty: Double = 0.0,
    val reworkQty: Double = 0.0,
    val scrapQty: Double = 0.0,
    val status: String = ""
) {
    /** Available quantity = planned - (good + rework + scrap), per S2 specification 1.6 & 1.7 */
    fun availableQty(): Double = maxOf(0.0, plannedQty - (goodQty + reworkQty + scrapQty))
}

data class OperationInfo(
    val seq: String = "",
    val name: String = "",
    val stationCode: String = "",
    val plannedQty: Double = 0.0,
    val completedQty: Double = 0.0,
    val status: String = ""
)

data class MaterialProgressView(
    val materialCode: String = "",
    val materialName: String = "",
    val unit: String = "",
    val requiredQty: Double = 0.0,
    val issuedQty: Double = 0.0,
    val pendingQty: Double = 0.0,
    val issuedPercent: Double = 0.0
)

data class WorkReportView(
    val reportNo: String = "",
    val taskNo: String = "",
    val batchNo: String = "",
    val operation: String = "",
    val goodQty: Double = 0.0,
    val reworkQty: Double = 0.0,
    val scrapQty: Double = 0.0,
    val reportedBy: String = "",
    val reportedAt: String = "",
    val businessDate: String = "",
    val crossDay: Boolean = false,
    val reversible: Boolean = false,
    val reversed: Boolean = false,
    val reversalOf: String? = null,
    val reversalReason: String? = null,
    val reversedBy: String? = null,
    val state: String = "",
    val lockReason: String? = null
)

data class ScreenLink(
    val screen: String = "",
    val label: String = ""
)

data class TaskDetailView(
    val task: TaskCardView = TaskCardView(),
    val batches: List<BatchInfo> = emptyList(),
    val operations: List<OperationInfo> = emptyList(),
    val materialProgress: List<MaterialProgressView> = emptyList(),
    val recentReports: List<WorkReportView> = emptyList(),
    val relatedScreens: List<ScreenLink> = emptyList(),
    val businessDate: String = "",
    val serverTime: String = ""
)

data class TaskActionView(
    val task: TaskDetailView = TaskDetailView(),
    val message: String = ""
)

// 3.16 Scan & Report
data class WorkReportRequest(
    val batchNo: String,
    val stationCode: String?,
    val operation: String,
    val goodQty: Double,
    val reworkQty: Double,
    val scrapQty: Double
)

data class WorkReportResult(
    val report: WorkReportView = WorkReportView(),
    val task: TaskCardView = TaskCardView(),
    val batchAvailableQty: Double = 0.0,
    val message: String = "",
    val idempotentReplay: Boolean = false
)

// 3.17 - 3.18 QC Inspections
data class QcDefect(
    val category: String = "",
    val severity: String = "Minor",
    val count: Int = 1
)

data class QcInspectionRequest(
    val batchNo: String,
    val type: String,
    val defects: List<QcDefect>
)

data class QcInspectionRecord(
    val inspectionNo: String = "",
    val taskNo: String = "",
    val batchNo: String = "",
    val type: String = "",
    val version: Int = 1,
    val sampleSize: Int = 0,
    val accept: Int = 0,
    val reject: Int = 0,
    val defects: List<QcDefect> = emptyList(),
    val verdict: String = "",
    val final: Boolean = false,
    val inspectedBy: String = "",
    val inspectedAt: String = "",
    val businessDate: String = "",
    val orderStatus: String? = null,
    val message: String? = null,
    val idempotentReplay: Boolean = false
)

// 3.22 - 3.24 Materials
data class MaterialSummary(
    val materialCount: Int = 0,
    val fullyIssuedCount: Int = 0,
    val pendingCount: Int = 0
)

data class MaterialRowView(
    val materialCode: String = "",
    val name: String = "",
    val category: String = "",
    val unit: String = "",
    val requiredQty: Double = 0.0,
    val issuedQty: Double = 0.0,
    val pendingQty: Double = 0.0,
    val status: String = "",
    val hasLots: Boolean = false,
    val note: String? = null
)

data class MaterialListResponse(
    val taskNo: String = "",
    val productName: String = "",
    val summary: MaterialSummary = MaterialSummary(),
    val items: List<MaterialRowView> = emptyList(),
    val businessDate: String = "",
    val serverTime: String = ""
)

data class MaterialLotView(
    val lotNo: String = "",
    val expiryDate: String? = null,
    val onHandQty: Double = 0.0,
    val reservedQty: Double = 0.0,
    val availableQty: Double = 0.0,
    val status: String = "",
    val usable: Boolean = false,
    val reason: String? = null,
    val note: String? = null
)

data class MaterialLotListResponse(
    val taskNo: String = "",
    val materialCode: String = "",
    val materialName: String = "",
    val unit: String = "",
    val requiredQty: Double = 0.0,
    val issuedQty: Double = 0.0,
    val pendingQty: Double = 0.0,
    val usableQty: Double = 0.0,
    val lots: List<MaterialLotView> = emptyList(),
    val businessDate: String = "",
    val serverTime: String = ""
)

data class MaterialRequestBody(
    val taskNo: String,
    val materialCode: String,
    val quantity: Double
)

data class LotAllocation(
    val lotNo: String = "",
    val expiryDate: String? = null,
    val quantity: Double = 0.0
)

data class MaterialRequestResult(
    val requestNo: String = "",
    val taskNo: String = "",
    val materialCode: String = "",
    val materialName: String = "",
    val unit: String = "",
    val quantity: Double = 0.0,
    val pendingBefore: Double = 0.0,
    val pendingAfter: Double = 0.0,
    val status: String = "",
    val requestedBy: String = "",
    val stationCode: String = "",
    val createdAt: String = "",
    val allocations: List<LotAllocation> = emptyList(),
    val message: String = ""
)

// 3.26 - 3.29 Exceptions & Uploads
data class ExceptionSummaryView(
    val exceptionNo: String = "",
    val type: String = "",
    val subtype: String = "",
    val status: String = "",
    val severity: String = "",
    val taskNo: String = "",
    val location: String = "",
    val reportedBy: String = "",
    val reportedAt: String = "",
    val photoCount: Int = 0,
    val timelineCount: Int = 0,
    val description: String = ""
)

data class AnnotationModel(
    val shape: String = "circle",
    val x1: Double = 0.0,
    val y1: Double = 0.0,
    val x2: Double = 0.0,
    val y2: Double = 0.0,
    val color: String = "#E53935"
)

data class ExceptionPhoto(
    val fileId: String? = null,
    val url: String = "",
    val fileName: String = "",
    val mimeType: String = "",
    val annotations: List<AnnotationModel> = emptyList()
)

data class TimelineEntry(
    val seq: Int = 0,
    val time: String = "",
    val actor: String = "",
    val action: String = "",
    val note: String = ""
)

data class ExceptionDetailView(
    val exceptionNo: String = "",
    val type: String = "",
    val subtype: String = "",
    val status: String = "",
    val severity: String = "",
    val taskNo: String = "",
    val location: String = "",
    val reportedBy: String = "",
    val reportedAt: String = "",
    val description: String = "",
    val businessDate: String = "",
    val photos: List<ExceptionPhoto> = emptyList(),
    val timeline: List<TimelineEntry> = emptyList(),
    val idempotencyKey: String? = null,
    val idempotentReplay: Boolean = false,
    val message: String = ""
)

data class UploadPhotoRequest(
    val fileName: String,
    val mimeType: String,
    val dataBase64: String
)

data class UploadView(
    val fileId: String = "",
    val url: String = "",
    val fileName: String = "",
    val mimeType: String = "",
    val size: Int = 0,
    val uploadedAt: String = ""
)

data class PhotoInput(
    val fileId: String,
    val annotations: List<AnnotationModel>
)

data class CreateExceptionRequest(
    val taskNo: String,
    val type: String,
    val subtype: String,
    val severity: String = "Major",
    val location: String,
    val description: String,
    val photos: List<PhotoInput>
)

// 3.32 QR Image Recognition
data class ScanRecognizeRequest(
    val purpose: String,
    val fileName: String?,
    val mimeType: String?,
    val dataBase64: String
)

data class ScannedBatch(
    val batchNo: String = "",
    val taskNo: String = "",
    val plannedQty: Double = 0.0,
    val goodQty: Double = 0.0,
    val reworkQty: Double = 0.0,
    val scrapQty: Double = 0.0,
    val status: String = ""
)

data class ScanRecognizeResult(
    val purpose: String = "",
    val codeType: String = "",
    val codeValue: String = "",
    val taskNo: String? = null,
    val station: StationView? = null,
    val task: TaskCardView? = null,
    val batch: ScannedBatch? = null,
    val message: String = ""
)

// Error payload
data class ApiErrorBody(
    val code: String? = null,
    val message: String? = null,
    val field: String? = null
)
