package `in`.ac.mite.tracker

import android.content.Context

/**
 * Everything that must survive a reboot: who this device is, where it reports to,
 * and whether the user asked it to be tracking.
 */
class Prefs(context: Context) {

    private val sp = context.applicationContext
        .getSharedPreferences("tracker", Context.MODE_PRIVATE)

    var serverUrl: String
        get() = sp.getString("serverUrl", "") ?: ""
        set(value) { sp.edit().putString("serverUrl", value.trim().trimEnd('/')).apply() }

    var deviceId: String
        get() = sp.getString("deviceId", "") ?: ""
        set(value) { sp.edit().putString("deviceId", value).apply() }

    var token: String
        get() = sp.getString("token", "") ?: ""
        set(value) { sp.edit().putString("token", value).apply() }

    var deviceName: String
        get() = sp.getString("deviceName", "") ?: ""
        set(value) { sp.edit().putString("deviceName", value).apply() }

    /** Empty means the SMS fallback is switched off. */
    var smsGateway: String
        get() = sp.getString("smsGateway", "") ?: ""
        set(value) { sp.edit().putString("smsGateway", value.trim()).apply() }

    var tracking: Boolean
        get() = sp.getBoolean("tracking", false)
        set(value) { sp.edit().putBoolean("tracking", value).apply() }

    var lastSmsTs: Long
        get() = sp.getLong("lastSmsTs", 0L)
        set(value) { sp.edit().putLong("lastSmsTs", value).apply() }

    val enrolled: Boolean
        get() = deviceId.isNotEmpty() && token.isNotEmpty() && serverUrl.isNotEmpty()
}
