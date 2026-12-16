package `in`.ac.mite.tracker

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.os.Build
import androidx.core.content.ContextCompat

/** Restarts tracking after a reboot, but only if the user had it switched on. */
class BootReceiver : BroadcastReceiver() {

    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action != Intent.ACTION_BOOT_COMPLETED) return

        val prefs = Prefs(context)
        if (!prefs.enrolled || !prefs.tracking) return

        val service = Intent(context, TrackingService::class.java)
        ContextCompat.startForegroundService(context, service)
    }
}
