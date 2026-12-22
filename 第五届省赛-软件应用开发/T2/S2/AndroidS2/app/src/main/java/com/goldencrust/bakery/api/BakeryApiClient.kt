package com.goldencrust.bakery.api

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import com.google.gson.Gson
import com.google.gson.JsonObject
import com.goldencrust.bakery.model.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.MultipartBody
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import java.io.IOException
import java.util.concurrent.TimeUnit

sealed class ApiResult<out T> {
    data class Success<T>(val data: T, val statusCode: Int = 200) : ApiResult<T>()
    data class Error(
        val statusCode: Int,
        val errorCode: String,
        val message: String,
        val details: JsonObject? = null,
        val isNetworkError: Boolean = false
    ) : ApiResult<Nothing>() {
        fun parseScheduleConflict(gson: Gson = Gson()): ScheduleConflictDetails? {
            if (details == null) return null
            return runCatching { gson.fromJson(details, ScheduleConflictDetails::class.java) }.getOrNull()
        }
    }
}

/**
 * HTTP API client for Golden Crust AndroidS2 backend (http://10.0.2.2:5080/api/v1).
 */
class BakeryApiClient(
    private val originUrl: String = DEFAULT_ORIGIN,
    private val tokenProvider: () -> String?,
    private val onUnauthorized: (String) -> Unit,
    private val onNetworkStatusHint: (Boolean) -> Unit = {}
) {
    companion object {
        const val DEFAULT_ORIGIN = "http://10.0.2.2:5080"
        const val API_PREFIX = "/api/v1"
        private val JSON_MEDIA = "application/json; charset=utf-8".toMediaType()
    }

    private val baseUrl: String = originUrl.trimEnd('/') + API_PREFIX
    private val gson = Gson()

    private val client: OkHttpClient = OkHttpClient.Builder()
        .connectTimeout(8, TimeUnit.SECONDS)
        .readTimeout(15, TimeUnit.SECONDS)
        .writeTimeout(15, TimeUnit.SECONDS)
        .build()

    fun resolveUrl(urlOrPath: String): String {
        if (urlOrPath.startsWith("http://") || urlOrPath.startsWith("https://")) return urlOrPath
        val prefix = originUrl.trimEnd('/')
        return if (urlOrPath.startsWith("/")) "$prefix$urlOrPath" else "$prefix/$urlOrPath"
    }

    fun fetchImageBitmap(urlOrPath: String): Bitmap? {
        if (urlOrPath.isBlank()) return null
        return try {
            val req = Request.Builder().url(resolveUrl(urlOrPath)).get().build()
            client.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) return null
                val bytes = resp.body?.bytes() ?: return null
                BitmapFactory.decodeByteArray(bytes, 0, bytes.size)
            }
        } catch (_: Exception) {
            null
        }
    }

    // ==================== 1. Health & Meta ====================

    suspend fun health(): ApiResult<HealthResponse> =
        executeGet("/health", requireAuth = false, HealthResponse::class.java, isHealthCall = true)

    suspend fun meta(): ApiResult<MetaResponse> =
        executeGet("/meta", requireAuth = false, MetaResponse::class.java)

    // ==================== 2. Auth & Profile ====================

    suspend fun login(employeeNo: String, password: String): ApiResult<LoginResponse> {
        val body = mapOf("employeeNo" to employeeNo, "password" to password)
        return executePost("/auth/login", body, requireAuth = false, idempotencyKey = null, LoginResponse::class.java)
    }

    suspend fun logout(): ApiResult<Unit> = executePostEmpty("/auth/logout")

    suspend fun changePassword(currentPassword: String, newPassword: String): ApiResult<MessageResponse> {
        val body = mapOf("currentPassword" to currentPassword, "newPassword" to newPassword)
        return executePost("/auth/change-password", body, requireAuth = true, idempotencyKey = null, MessageResponse::class.java)
    }

    suspend fun me(): ApiResult<MeResponse> =
        executeGet("/me", requireAuth = true, MeResponse::class.java)

    suspend fun context(): ApiResult<ContextResponse> =
        executeGet("/context", requireAuth = true, ContextResponse::class.java)

    suspend fun bindTerminal(terminalCode: String): ApiResult<BindTerminalResponse> {
        val body = mapOf("terminalCode" to terminalCode)
        return executePost("/terminals/bind", body, requireAuth = true, idempotencyKey = null, BindTerminalResponse::class.java)
    }

    // ==================== 3. Tasks & Reports ====================

    suspend fun getTasks(
        status: String? = null,
        station: String? = null,
        store: String? = null
    ): ApiResult<TaskListResponse> {
        val params = mutableMapOf<String, String>()
        if (!status.isNullOrBlank() && !status.equals("ALL", ignoreCase = true)) params["status"] = status
        if (!station.isNullOrBlank()) params["station"] = station
        if (!store.isNullOrBlank()) params["store"] = store
        return executeGet("/tasks", requireAuth = true, TaskListResponse::class.java, queryParams = params)
    }

    suspend fun getTaskDetail(taskNo: String): ApiResult<TaskDetailResponse> =
        executeGet("/tasks/$taskNo", requireAuth = true, TaskDetailResponse::class.java)

    suspend fun startTask(taskNo: String): ApiResult<TaskDetailResponse> =
        executePost("/tasks/$taskNo/start", emptyMap<String, Any>(), requireAuth = true, idempotencyKey = null, TaskDetailResponse::class.java)

    suspend fun pauseTask(taskNo: String): ApiResult<TaskDetailResponse> =
        executePost("/tasks/$taskNo/pause", emptyMap<String, Any>(), requireAuth = true, idempotencyKey = null, TaskDetailResponse::class.java)

    suspend fun resumeTask(taskNo: String): ApiResult<TaskDetailResponse> =
        executePost("/tasks/$taskNo/resume", emptyMap<String, Any>(), requireAuth = true, idempotencyKey = null, TaskDetailResponse::class.java)

    suspend fun submitReport(
        taskNo: String,
        batchNo: String,
        stationCode: String,
        stepCode: String,
        goodQty: Int,
        heldQty: Int,
        discardQty: Int,
        idempotencyKey: String
    ): ApiResult<SubmitReportResponse> {
        val body = mapOf(
            "batchNo" to batchNo,
            "stationCode" to stationCode,
            "stepCode" to stepCode,
            "goodQty" to goodQty,
            "heldQty" to heldQty,
            "discardQty" to discardQty
        )
        return executePost("/tasks/$taskNo/reports", body, requireAuth = true, idempotencyKey = idempotencyKey, SubmitReportResponse::class.java)
    }

    // ==================== 4. Freshness ====================

    suspend fun getFreshnessQueue(): ApiResult<FreshnessQueueResponse> =
        executeGet("/freshness-queue", requireAuth = true, FreshnessQueueResponse::class.java)

    suspend fun submitFreshnessCheck(
        taskNo: String,
        batchNo: String,
        checkType: String,
        temperatureC: Double,
        appearanceScore: Int,
        textureScore: Int,
        aromaScore: Int,
        defects: List<DefectEntry>,
        idempotencyKey: String
    ): ApiResult<SubmitFreshnessResponse> {
        val body = mapOf(
            "batchNo" to batchNo,
            "checkType" to checkType,
            "temperatureC" to temperatureC,
            "appearanceScore" to appearanceScore,
            "textureScore" to textureScore,
            "aromaScore" to aromaScore,
            "defects" to defects
        )
        return executePost("/tasks/$taskNo/freshness-checks", body, requireAuth = true, idempotencyKey = idempotencyKey, SubmitFreshnessResponse::class.java)
    }

    // ==================== 5. Ingredients ====================

    suspend fun getIngredients(
        taskNo: String,
        keyword: String? = null,
        category: String? = null
    ): ApiResult<IngredientListResponse> {
        val params = mutableMapOf("taskNo" to taskNo)
        if (!keyword.isNullOrBlank()) params["keyword"] = keyword.trim()
        if (!category.isNullOrBlank() && !category.equals("ALL", ignoreCase = true)) params["category"] = category
        return executeGet("/ingredients", requireAuth = true, IngredientListResponse::class.java, queryParams = params)
    }

    suspend fun getIngredientLots(code: String, taskNo: String): ApiResult<IngredientLotsResponse> =
        executeGet("/ingredients/$code/lots", requireAuth = true, IngredientLotsResponse::class.java, queryParams = mapOf("taskNo" to taskNo))

    suspend fun createIngredientRequest(
        taskNo: String,
        ingredientCode: String,
        quantity: Double,
        idempotencyKey: String
    ): ApiResult<CreateIngredientRequestResponse> {
        val body = mapOf(
            "taskNo" to taskNo,
            "ingredientCode" to ingredientCode,
            "quantity" to quantity
        )
        return executePost("/ingredient-requests", body, requireAuth = true, idempotencyKey = idempotencyKey, CreateIngredientRequestResponse::class.java)
    }

    // ==================== 6. Alerts & Uploads ====================

    suspend fun getAlerts(status: String? = null, category: String? = null): ApiResult<AlertListResponse> {
        val params = mutableMapOf<String, String>()
        if (!status.isNullOrBlank() && !status.equals("ALL", ignoreCase = true)) params["status"] = status
        if (!category.isNullOrBlank() && !category.equals("ALL", ignoreCase = true)) params["category"] = category
        return executeGet("/alerts", requireAuth = true, AlertListResponse::class.java, queryParams = params)
    }

    suspend fun getAlertDetail(alertNo: String): ApiResult<AlertDetailResponse> =
        executeGet("/alerts/$alertNo", requireAuth = true, AlertDetailResponse::class.java)

    suspend fun uploadPhoto(fileName: String, mimeType: String, bytes: ByteArray): ApiResult<UploadPhotoResponse> =
        withContext(Dispatchers.IO) {
            val token = tokenProvider()
            val reqBody = MultipartBody.Builder()
                .setType(MultipartBody.FORM)
                .addFormDataPart("file", fileName, bytes.toRequestBody(mimeType.toMediaType()))
                .build()
            val reqBuilder = Request.Builder()
                .url("$baseUrl/uploads")
                .post(reqBody)
            if (!token.isNullOrBlank()) {
                reqBuilder.header("Authorization", "Bearer $token")
            }
            executeCall(reqBuilder.build(), requireAuth = true, UploadPhotoResponse::class.java)
        }

    suspend fun createAlert(
        type: String,
        subType: String,
        description: String,
        location: String,
        taskNo: String?,
        photoIds: List<String>,
        idempotencyKey: String
    ): ApiResult<CreateAlertResponse> {
        val body = mutableMapOf<String, Any?>(
            "type" to type,
            "subType" to subType,
            "description" to description,
            "location" to location,
            "photoIds" to photoIds
        )
        if (!taskNo.isNullOrBlank()) body["taskNo"] = taskNo
        return executePost("/alerts", body, requireAuth = true, idempotencyKey = idempotencyKey, CreateAlertResponse::class.java)
    }

    // ==================== 7. Oven Schedule Board ====================

    suspend fun getOvenSchedule(
        storeCode: String,
        date: String,
        includeCancelled: Boolean = false
    ): ApiResult<OvenScheduleResponse> {
        val params = mutableMapOf("date" to date)
        if (includeCancelled) params["includeCancelled"] = "true"
        return executeGet("/stores/$storeCode/oven-schedule", requireAuth = true, OvenScheduleResponse::class.java, queryParams = params)
    }

    suspend fun moveOvenTask(
        taskNo: String,
        ovenCode: String,
        newStart: String,
        expectedVersion: Int
    ): ApiResult<MoveOvenTaskResponse> {
        val body = mapOf(
            "ovenCode" to ovenCode,
            "newStart" to newStart,
            "expectedVersion" to expectedVersion
        )
        return executePost("/oven-schedule/tasks/$taskNo/move", body, requireAuth = true, idempotencyKey = null, MoveOvenTaskResponse::class.java)
    }

    // ==================== Internal HTTP Plumbing ====================

    private suspend fun <T> executeGet(
        path: String,
        requireAuth: Boolean,
        clazz: Class<T>,
        queryParams: Map<String, String> = emptyMap(),
        isHealthCall: Boolean = false
    ): ApiResult<T> = withContext(Dispatchers.IO) {
        val urlBuilder = "$baseUrl$path".toHttpUrl().newBuilder()
        queryParams.forEach { (k, v) -> urlBuilder.addQueryParameter(k, v) }
        val reqBuilder = Request.Builder().url(urlBuilder.build()).get()
        if (requireAuth) {
            tokenProvider()?.let { reqBuilder.header("Authorization", "Bearer $it") }
        }
        executeCall(reqBuilder.build(), requireAuth, clazz, isHealthCall)
    }

    private suspend fun <T> executePost(
        path: String,
        payload: Any,
        requireAuth: Boolean,
        idempotencyKey: String?,
        clazz: Class<T>
    ): ApiResult<T> = withContext(Dispatchers.IO) {
        val json = gson.toJson(payload)
        val reqBuilder = Request.Builder()
            .url("$baseUrl$path")
            .post(json.toRequestBody(JSON_MEDIA))
        if (requireAuth) {
            tokenProvider()?.let { reqBuilder.header("Authorization", "Bearer $it") }
        }
        if (!idempotencyKey.isNullOrBlank()) {
            reqBuilder.header("Idempotency-Key", idempotencyKey)
        }
        executeCall(reqBuilder.build(), requireAuth, clazz)
    }

    private suspend fun executePostEmpty(path: String): ApiResult<Unit> = withContext(Dispatchers.IO) {
        val reqBuilder = Request.Builder()
            .url("$baseUrl$path")
            .post("".toRequestBody(JSON_MEDIA))
        tokenProvider()?.let { reqBuilder.header("Authorization", "Bearer $it") }
        try {
            client.newCall(reqBuilder.build()).execute().use { resp ->
                if (resp.isSuccessful) {
                    onNetworkStatusHint(true)
                    ApiResult.Success(Unit, resp.code)
                } else {
                    val bodyStr = resp.body?.string().orEmpty()
                    val parsed = parseError(resp.code, bodyStr)
                    if (resp.code == 401) onUnauthorized(parsed.message)
                    ApiResult.Error(resp.code, parsed.code, parsed.message, parsed.details)
                }
            }
        } catch (e: IOException) {
            onNetworkStatusHint(false)
            ApiResult.Error(0, "NETWORK_ERROR", e.message ?: "Unable to connect to server", isNetworkError = true)
        }
    }

    private fun <T> executeCall(
        request: Request,
        requireAuth: Boolean,
        clazz: Class<T>,
        isHealthCall: Boolean = false
    ): ApiResult<T> {
        return try {
            client.newCall(request).execute().use { resp ->
                val bodyStr = resp.body?.string().orEmpty()
                if (resp.isSuccessful) {
                    if (isHealthCall) onNetworkStatusHint(true)
                    val parsed = gson.fromJson(bodyStr, clazz)
                    ApiResult.Success(parsed, resp.code)
                } else {
                    val err = parseError(resp.code, bodyStr)
                    if (resp.code == 401 && requireAuth) {
                        onUnauthorized(err.message)
                    }
                    if (!isHealthCall) {
                        // Trigger health refresh check in caller / listener when non-health fails
                    }
                    ApiResult.Error(resp.code, err.code, err.message, err.details)
                }
            }
        } catch (e: IOException) {
            onNetworkStatusHint(false)
            ApiResult.Error(0, "NETWORK_ERROR", e.message ?: "Network error: unable to reach API server.", isNetworkError = true)
        } catch (e: Exception) {
            ApiResult.Error(0, "PARSE_ERROR", e.message ?: "Failed to process response.")
        }
    }

    private fun parseError(statusCode: Int, bodyStr: String): ApiErrorBody {
        if (bodyStr.isNotBlank()) {
            runCatching {
                val env = gson.fromJson(bodyStr, ApiErrorEnvelope::class.java)
                if (env?.error != null && env.error.message.isNotBlank()) {
                    return env.error
                }
            }
        }
        return ApiErrorBody(
            code = "HTTP_$statusCode",
            message = "Request failed (HTTP $statusCode)"
        )
    }
}
