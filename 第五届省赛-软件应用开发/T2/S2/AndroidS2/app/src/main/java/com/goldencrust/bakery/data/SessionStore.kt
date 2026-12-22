package com.goldencrust.bakery.data

import android.content.Context
import com.google.gson.Gson
import com.google.gson.reflect.TypeToken
import com.goldencrust.bakery.model.FeatureFlags
import com.goldencrust.bakery.model.UserProfile

/**
 * Persists authentication token and session context so the app restores a valid session upon restart.
 */
class SessionStore(context: Context) {
    private val prefs = context.getSharedPreferences("golden_crust_s2_session", Context.MODE_PRIVATE)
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

    var dataScope: String
        get() = prefs.getString("dataScope", "") ?: ""
        set(value) = prefs.edit().putString("dataScope", value).apply()

    var terminalCode: String?
        get() = prefs.getString("terminalCode", null)
        set(value) = prefs.edit().putString("terminalCode", value).apply()

    var stationCode: String?
        get() = prefs.getString("stationCode", null)
        set(value) = prefs.edit().putString("stationCode", value).apply()

    var ovenLine: String?
        get() = prefs.getString("ovenLine", null)
        set(value) = prefs.edit().putString("ovenLine", value).apply()

    var user: UserProfile?
        get() = prefs.getString("user", null)?.let {
            runCatching { gson.fromJson(it, UserProfile::class.java) }.getOrNull()
        }
        set(value) = prefs.edit().putString("user", value?.let { gson.toJson(it) }).apply()

    var permissions: List<String>
        get() = prefs.getString("permissions", null)?.let {
            runCatching {
                val type = object : TypeToken<List<String>>() {}.type
                gson.fromJson<List<String>>(it, type)
            }.getOrNull()
        } ?: emptyList()
        set(value) = prefs.edit().putString("permissions", gson.toJson(value)).apply()

    var navigation: List<String>
        get() = prefs.getString("navigation", null)?.let {
            runCatching {
                val type = object : TypeToken<List<String>>() {}.type
                gson.fromJson<List<String>>(it, type)
            }.getOrNull()
        } ?: emptyList()
        set(value) = prefs.edit().putString("navigation", gson.toJson(value)).apply()

    var features: FeatureFlags
        get() = prefs.getString("features", null)?.let {
            runCatching { gson.fromJson(it, FeatureFlags::class.java) }.getOrNull()
        } ?: FeatureFlags()
        set(value) = prefs.edit().putString("features", gson.toJson(value)).apply()

    fun clearBinding() {
        terminalCode = null
        stationCode = null
        ovenLine = null
    }

    fun clear() {
        prefs.edit().clear().apply()
    }
}
