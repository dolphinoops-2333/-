package com.suimei.mes.api

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import com.google.gson.Gson
import com.google.gson.reflect.TypeToken
import com.suimei.mes.model.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import java.io.IOException
import java.util.concurrent.TimeUnit

class ApiException(
    val statusCode: Int,
    val errorCode: String,
    override val message: String,
    val field: String? = null
) : Exception(message)

/**
 * HTTP client for SuiMei MES Session 2 API (default emulator address http://10.0.2.2:5080).
 */
class MesApiClient(
    val baseRootUrl: String = "http://10.0.2.2:5080"
) {
    private val gson = Gson()
    private val jsonMedia = "application/json; charset=utf-8".toMediaType()

    private val client = OkHttpClient.Builder()
        .connectTimeout(8, TimeUnit.SECONDS)
        .readTimeout(15, TimeUnit.SECONDS)
        .writeTimeout(20, TimeUnit.SECONDS)
        .build()

    private val healthClient = OkHttpClient.Builder()
        .connectTimeout(3, TimeUnit.SECONDS)
        .readTimeout(3, TimeUnit.SECONDS)
        .build()

    fun resolveUrl(relativeOrAbsolute: String): String {
        if (relativeOrAbsolute.startsWith("http://") || relativeOrAbsolute.startsWith("https://")) {
            return relativeOrAbsolute
        }
        val cleanRoot = baseRootUrl.trimEnd('/')
        val cleanPath = if (relativeOrAbsolute.startsWith("/")) relativeOrAbsolute else "/$relativeOrAbsolute"
        return "$cleanRoot$cleanPath"
    }

    // 3.1 Health check (no auth)
    suspend fun checkHealth(): Result<HealthResponse> = withContext(Dispatchers.IO) {
        try {
            val req = Request.Builder().url("$baseRootUrl/api/v1/health").get().build()
            healthClient.newCall(req).execute().use { resp ->
                val body = resp.body?.string().orEmpty()
                if (resp.isSuccessful) {
                    Result.success(gson.fromJson(body, HealthResponse::class.java))
                } else {
                    Result.failure(ApiException(resp.code, "HEALTH_ERROR", "Server unavailable (${resp.code})"))
                }
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    // 3.2 Login
    suspend fun login(employeeNo: String, password: String): LoginResponse =
        postJson("/api/v1/auth/login", LoginRequest(employeeNo, password), null, null)

    // 3.3 Logout
    suspend fun logout(token: String): MessageResponse =
        postJson("/api/v1/auth/logout", null, token, null)

    // 3.4 Change password
    suspend fun changePassword(token: String, oldPassword: String, newPassword: String): MessageResponse =
        postJson("/api/v1/auth/change-password", ChangePasswordRequest(oldPassword, newPassword), token, null)

    // 3.5 Personal center
    suspend fun getMe(token: String): ProfileView =
        getJson("/api/v1/me", emptyMap(), token)

    // 3.6 Context
    suspend fun getContext(token: String): ContextView =
        getJson("/api/v1/context", emptyMap(), token)

    // 3.9 Bind station
    suspend fun bindStation(token: String, stationCode: String): BindingView =
        postJson("/api/v1/stations/bind", BindStationRequest(stationCode.trim().uppercase()), token, null)

    // 3.11 Task list
    suspend fun getTasks(token: String, status: String? = null, line: String? = null, keyword: String? = null): ListResponse<TaskCardView> {
        val params = mutableMapOf<String, String>()
        if (!status.isNullOrBlank() && status != "ALL") params["status"] = status
        if (!line.isNullOrBlank()) params["line"] = line
        if (!keyword.isNullOrBlank()) params["keyword"] = keyword
        return getJsonType("/api/v1/tasks", params, token, object : TypeToken<ListResponse<TaskCardView>>() {}.type)
    }

    // 3.12 Task detail
    suspend fun getTaskDetail(token: String, taskNo: String): TaskDetailView =
        getJson("/api/v1/tasks/$taskNo", emptyMap(), token)

    // 3.13 - 3.15 Task actions
    suspend fun startTask(token: String, taskNo: String): TaskActionView =
        postJson("/api/v1/tasks/$taskNo/start", null, token, null)

    suspend fun pauseTask(token: String, taskNo: String): TaskActionView =
        postJson("/api/v1/tasks/$taskNo/pause", null, token, null)

    suspend fun resumeTask(token: String, taskNo: String): TaskActionView =
        postJson("/api/v1/tasks/$taskNo/resume", null, token, null)

    // 3.16 Submit report
    suspend fun submitReport(token: String, taskNo: String, idempotencyKey: String, body: WorkReportRequest): WorkReportResult =
        postJson("/api/v1/tasks/$taskNo/reports", body, token, idempotencyKey)

    // 3.17 QC inspection history
    suspend fun getQcInspections(token: String, taskNo: String): ListResponse<QcInspectionRecord> =
        getJsonType("/api/v1/tasks/$taskNo/qc-inspections", emptyMap(), token, object : TypeToken<ListResponse<QcInspectionRecord>>() {}.type)

    // 3.18 Submit QC inspection
    suspend fun submitQcInspection(token: String, taskNo: String, idempotencyKey: String, body: QcInspectionRequest): QcInspectionRecord =
        postJson("/api/v1/tasks/$taskNo/qc-inspections", body, token, idempotencyKey)

    // 3.33 QC defect categories dictionary
    suspend fun getQcDefectCategories(token: String): ListResponse<String> =
        getJsonType("/api/v1/qc-defect-categories", emptyMap(), token, object : TypeToken<ListResponse<String>>() {}.type)

    // 3.22 Material requirement list
    suspend fun getMaterials(token: String, taskNo: String? = null, keyword: String? = null, category: String? = null): MaterialListResponse {
        val params = mutableMapOf<String, String>()
        if (!taskNo.isNullOrBlank()) params["taskNo"] = taskNo
        if (!keyword.isNullOrBlank()) params["keyword"] = keyword
        if (!category.isNullOrBlank() && category != "All") params["category"] = category
        return getJson("/api/v1/materials", params, token)
    }

    // 3.23 FEFO lots
    suspend fun getMaterialLots(token: String, materialCode: String, taskNo: String? = null): MaterialLotListResponse {
        val params = mutableMapOf<String, String>()
        if (!taskNo.isNullOrBlank()) params["taskNo"] = taskNo
        return getJson("/api/v1/materials/$materialCode/lots", params, token)
    }

    // 3.24 Submit material request
    suspend fun createMaterialRequest(token: String, idempotencyKey: String, body: MaterialRequestBody): MaterialRequestResult =
        postJson("/api/v1/material-requests", body, token, idempotencyKey)

    // 3.26 Exception list
    suspend fun getExceptions(token: String, status: String? = null): ListResponse<ExceptionSummaryView> {
        val params = mutableMapOf<String, String>()
        if (!status.isNullOrBlank() && status != "ALL") params["status"] = status
        return getJsonType("/api/v1/exceptions", params, token, object : TypeToken<ListResponse<ExceptionSummaryView>>() {}.type)
    }

    // 3.27 Exception detail
    suspend fun getExceptionDetail(token: String, exceptionNo: String): ExceptionDetailView =
        getJson("/api/v1/exceptions/$exceptionNo", emptyMap(), token)

    // 3.28 Report exception
    suspend fun reportException(token: String, idempotencyKey: String, body: CreateExceptionRequest): ExceptionDetailView =
        postJson("/api/v1/exceptions", body, token, idempotencyKey)

    // 3.29 Upload photo (Base64)
    suspend fun uploadPhoto(token: String, fileName: String, mimeType: String, base64: String): UploadView =
        postJson("/api/v1/uploads", UploadPhotoRequest(fileName, mimeType, base64), token, null)

    // 3.32 Recognize QR image
    suspend fun recognizeQr(token: String, purpose: String, fileName: String?, mimeType: String?, base64: String): ScanRecognizeResult =
        postJson("/api/v1/scans/recognize", ScanRecognizeRequest(purpose, fileName, mimeType, base64), token, null)

    // Load remote image bitmap (no auth required for /api/v1/uploads/{id} or /samples/{name})
    suspend fun loadBitmap(relativeOrAbsoluteUrl: String): Bitmap? = withContext(Dispatchers.IO) {
        try {
            val fullUrl = resolveUrl(relativeOrAbsoluteUrl)
            val req = Request.Builder().url(fullUrl).get().build()
            client.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) return@withContext null
                val bytes = resp.body?.bytes() ?: return@withContext null
                BitmapFactory.decodeByteArray(bytes, 0, bytes.size)
            }
        } catch (_: Exception) {
            null
        }
    }

    private suspend inline fun <reified T> getJson(path: String, params: Map<String, String>, token: String?): T =
        getJsonType(path, params, token, T::class.java)

    private suspend fun <T> getJsonType(path: String, params: Map<String, String>, token: String?, type: java.lang.reflect.Type): T =
        withContext(Dispatchers.IO) {
            val urlBuilder = "$baseRootUrl$path".toHttpUrl().newBuilder()
            params.forEach { (k, v) -> urlBuilder.addQueryParameter(k, v) }
            val reqBuilder = Request.Builder().url(urlBuilder.build()).get()
            if (!token.isNullOrBlank()) reqBuilder.header("Authorization", "Bearer $token")
            executeAndParse(reqBuilder.build(), type)
        }

    private suspend inline fun <reified T> postJson(path: String, bodyObj: Any?, token: String?, idempotencyKey: String?): T =
        withContext(Dispatchers.IO) {
            val json = if (bodyObj != null) gson.toJson(bodyObj) else ""
            val reqBody = json.toRequestBody(jsonMedia)
            val reqBuilder = Request.Builder().url("$baseRootUrl$path").post(reqBody)
            if (!token.isNullOrBlank()) reqBuilder.header("Authorization", "Bearer $token")
            if (!idempotencyKey.isNullOrBlank()) reqBuilder.header("Idempotency-Key", idempotencyKey)
            executeAndParse(reqBuilder.build(), T::class.java)
        }

    private fun <T> executeAndParse(request: Request, type: java.lang.reflect.Type): T {
        try {
            client.newCall(request).execute().use { resp ->
                val raw = resp.body?.string().orEmpty()
                if (resp.isSuccessful) {
                    return gson.fromJson(raw, type)
                }
                val errBody = runCatching { gson.fromJson(raw, ApiErrorBody::class.java) }.getOrNull()
                val msg = errBody?.message?.takeIf { it.isNotBlank() }
                    ?: "Request failed (HTTP ${resp.code})"
                throw ApiException(resp.code, errBody?.code ?: "HTTP_${resp.code}", msg, errBody?.field)
            }
        } catch (e: ApiException) {
            throw e
        } catch (e: IOException) {
            throw ApiException(0, "NETWORK_ERROR", "Network connection failed: ${e.localizedMessage ?: "timeout"}")
        }
    }
}
