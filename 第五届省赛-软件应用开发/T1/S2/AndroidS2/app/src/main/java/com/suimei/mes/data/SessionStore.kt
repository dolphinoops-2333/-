package com.suimei.mes.data

import android.content.Context
import com.google.gson.Gson
import com.suimei.mes.model.BindingView
import com.suimei.mes.model.FeatureAvailability
import com.suimei.mes.model.PermissionView
import com.suimei.mes.model.UserView

/**
 * Persists authentication token and cached session profile so the app restores a valid session upon restart.
 */
class SessionStore(context: Context) {
    private val prefs = context.getSharedPreferences("suimei_mes_session", Context.MODE_PRIVATE)
    private val gson = Gson()

    var token: String?
        get() = prefs.getString("token", null)
        set(value) = prefs.edit().putString("token", value).apply()

    var businessDate: String
        get() = prefs.getString("businessDate", "") ?: ""
        set(value) = prefs.edit().putString("businessDate", value).apply()

    var shift: String
        get() = prefs.getString("shift", "") ?: ""
        set(value) = prefs.edit().putString("shift", value).apply()

    var user: UserView?
        get() = prefs.getString("user", null)?.let { runCatching { gson.fromJson(it, UserView::class.java) }.getOrNull() }
        set(value) = prefs.edit().putString("user", value?.let { gson.toJson(it) }).apply()

    var stationBinding: BindingView?
        get() = prefs.getString("stationBinding", null)?.let { runCatching { gson.fromJson(it, BindingView::class.java) }.getOrNull() }
        set(value) = prefs.edit().putString("stationBinding", value?.let { gson.toJson(it) }).apply()

    var permissions: PermissionView
        get() = prefs.getString("permissions", null)?.let {
            runCatching { gson.fromJson(it, PermissionView::class.java) }.getOrNull()
        } ?: PermissionView()
        set(value) = prefs.edit().putString("permissions", gson.toJson(value)).apply()

    var features: FeatureAvailability
        get() = prefs.getString("features", null)?.let {
            runCatching { gson.fromJson(it, FeatureAvailability::class.java) }.getOrNull()
        } ?: FeatureAvailability()
        set(value) = prefs.edit().putString("features", gson.toJson(value)).apply()

    fun clear() {
        prefs.edit().clear().apply()
    }
}
