package `in`.ac.mite.tracker

import android.Manifest
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Intent
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.location.Location
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.os.Build
import android.os.IBinder
import android.os.Looper
import android.util.Log
import androidx.core.app.NotificationCompat
import androidx.core.content.ContextCompat
import com.google.android.gms.location.FusedLocationProviderClient
import com.google.android.gms.location.LocationCallback
import com.google.android.gms.location.LocationRequest
import com.google.android.gms.location.LocationResult
import com.google.android.gms.location.LocationServices
import com.google.android.gms.location.Priority

/**
 * Foreground location service. Every fix goes to the local buffer first; sending is
 * WorkManager's job, so a network drop never loses a point.
 */
class TrackingService : Service() {

    private lateinit var prefs: Prefs
    private lateinit var db: FixDb
    private lateinit var fused: FusedLocationProviderClient
    private var sinceFlush = 0

    private val callback = object : LocationCallback() {
        override fun onLocationResult(result: LocationResult) {
            for (location in result.locations) handleFix(location)
        }
    }

    override fun onCreate() {
        super.onCreate()
        Log.d(TAG, "TrackingService onCreate")
        prefs = Prefs(this)
        db = FixDb(this)
        fused = LocationServices.getFusedLocationProviderClient(this)
        createChannel()
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        Log.d(TAG, "TrackingService onStartCommand")
        val notification = buildNotification(db.pendingCount())
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            startForeground(
                NOTIFICATION_ID,
                notification,
                ServiceInfo.FOREGROUND_SERVICE_TYPE_LOCATION
            )
        } else {
            startForeground(NOTIFICATION_ID, notification)
        }

        prefs.tracking = true
        requestUpdates()
        return START_STICKY
    }

    private fun requestUpdates() {
        if (ContextCompat.checkSelfPermission(this, Manifest.permission.ACCESS_FINE_LOCATION)
            != PackageManager.PERMISSION_GRANTED
        ) {
            Log.w(TAG, "Location permission missing in requestUpdates")
            stopSelf()
            return
        }

        Log.d(TAG, "Requesting location updates (interval: ${INTERVAL_MS}ms)")
        val request = LocationRequest.Builder(Priority.PRIORITY_HIGH_ACCURACY, INTERVAL_MS)
            .setMinUpdateIntervalMillis(INTERVAL_MS / 2)
            .setMinUpdateDistanceMeters(0f)
            .setWaitForAccurateLocation(false)
            .build()

        try {
            fused.requestLocationUpdates(request, callback, Looper.getMainLooper())
        } catch (e: SecurityException) {
            Log.e(TAG, "SecurityException requesting location updates", e)
            stopSelf()
        }
    }

    private fun handleFix(location: Location) {
        val ts = if (location.time > 0) location.time else System.currentTimeMillis()
        val speedKmh = if (location.hasSpeed()) location.speed * 3.6f else 0f
        val bearing = if (location.hasBearing()) location.bearing else 0f

        db.insert(ts, location.latitude, location.longitude, speedKmh, bearing, location.accuracy)
        Log.d(TAG, "Location fix buffered. speed=${speedKmh}km/h, acc=${location.accuracy}m, pending=${db.pendingCount()}")

        val online = isOnline()
        if (!online) {
            Log.d(TAG, "Device offline. Attempting SMS fallback.")
            // Signal but no data: try the SMS path, rate-limited inside SmsFallback.
            SmsFallback.maybeSend(
                this,
                prefs,
                Fix(0, ts, location.latitude, location.longitude, speedKmh, bearing, location.accuracy)
            )
        }

        sinceFlush++
        if (sinceFlush >= GPSpoint || !online) {
            sinceFlush = 0
            Log.d(TAG, "Enqueuing FlushWorker (online=$online, pending=${db.pendingCount()})")
            FlushWorker.enqueue(this)
        } 

        updateNotification(db.pendingCount())
    }

    private fun isOnline(): Boolean {
        val cm = getSystemService(ConnectivityManager::class.java) ?: return false
        val network = cm.activeNetwork ?: return false
        val caps = cm.getNetworkCapabilities(network) ?: return false
        val connected = caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
        Log.d(TAG, "isOnline check: $connected")
        return connected
    }

    override fun onDestroy() {
        Log.d(TAG, "TrackingService onDestroy")
        try {
            fused.removeLocationUpdates(callback)
        } catch (e: Exception) {
            // Nothing left to clean up.
        }
        super.onDestroy()
    }

    override fun onBind(intent: Intent?): IBinder? = null

    // ------------------------------------------------------------ notification

    private fun createChannel() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return
        val channel = NotificationChannel(
            CHANNEL_ID,
            "Location tracking",
            NotificationManager.IMPORTANCE_LOW
        ).apply {
            description = "Shown while the vehicle is being tracked"
            setShowBadge(false)
        }
        getSystemService(NotificationManager::class.java)?.createNotificationChannel(channel)
    }

    private fun buildNotification(pending: Int): Notification {
        val open = PendingIntent.getActivity(
            this,
            0,
            Intent(this, MainActivity::class.java),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

        return NotificationCompat.Builder(this, CHANNEL_ID)
            .setContentTitle("Tracking active")
            .setContentText("$pending point(s) waiting to upload")
            .setSmallIcon(android.R.drawable.ic_menu_mylocation)
            .setOngoing(true)
            .setContentIntent(open)
            .setPriority(NotificationCompat.PRIORITY_LOW)
            .build()
    }

    private fun updateNotification(pending: Int) {
        try {
            getSystemService(NotificationManager::class.java)
                ?.notify(NOTIFICATION_ID, buildNotification(pending))
        } catch (e: Exception) {
            // A notification update failing is not worth crashing the service.
        }
    }

    companion object {
        private const val TAG = "MapplsTracker.Service"
        private const val CHANNEL_ID = "tracking"
        private const val NOTIFICATION_ID = 1001
        private const val INTERVAL_MS = 5_000L

        private const val GPSpoint = 1
    }
}
