package `in`.ac.mite.tracker

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import android.telephony.SmsManager
import androidx.core.content.ContextCompat
import java.util.Locale

/**
 * Last-resort path when the phone has cell signal but no data.
 * Payload is deliberately tiny: V1|deviceId|unixSeconds|lat|lon|speed|bearing
 * It must stay under 160 characters to travel as a single GSM message.
 */
object SmsFallback {

    private const val MIN_INTERVAL_MS = 120_000L

    fun maybeSend(context: Context, prefs: Prefs, fix: Fix) {
        if (prefs.smsGateway.isEmpty()) return
        if (!hasPermission(context)) return

        val now = System.currentTimeMillis()
        if (now - prefs.lastSmsTs < MIN_INTERVAL_MS) return

        val coords = String.format(Locale.US, "%.5f|%.5f", fix.lat, fix.lon)
        val body = "V1|${prefs.deviceId}|${fix.ts / 1000}|$coords|" +
            "${fix.speed.toInt()}|${fix.bearing.toInt()}"

        try {
            val manager = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                context.getSystemService(SmsManager::class.java)
            } else {
                @Suppress("DEPRECATION")
                SmsManager.getDefault()
            }
            manager.sendTextMessage(prefs.smsGateway, null, body, null, null)
            prefs.lastSmsTs = now
        } catch (e: Exception) {
            // Best effort. A failed SMS must never interrupt tracking.
        }
    }

    private fun hasPermission(context: Context): Boolean =
        ContextCompat.checkSelfPermission(context, Manifest.permission.SEND_SMS) ==
            PackageManager.PERMISSION_GRANTED
}
