package `in`.ac.mite.tracker

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.PowerManager
import android.provider.Settings
import android.util.Log
import android.widget.Button
import android.widget.EditText
import android.widget.TextView
import android.widget.Toast
import androidx.appcompat.app.AppCompatActivity
import androidx.core.app.ActivityCompat
import androidx.core.content.ContextCompat

class MainActivity : AppCompatActivity() {

    private lateinit var prefs: Prefs
    private lateinit var db: FixDb

    private lateinit var tvStatus: TextView
    private lateinit var etServer: EditText
    private lateinit var etName: EditText
    private lateinit var etSms: EditText

    private val handler = Handler(Looper.getMainLooper())
    private val ticker = object : Runnable {
        override fun run() {
            refreshStatus()
            handler.postDelayed(this, 3000)
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        Log.d(TAG, "MainActivity onCreate")
        setContentView(R.layout.activity_main)

        prefs = Prefs(this)
        db = FixDb(this)

        tvStatus = findViewById(R.id.tvStatus)
        etServer = findViewById(R.id.etServer)
        etName = findViewById(R.id.etName)
        etSms = findViewById(R.id.etSms)

        etServer.setText(prefs.serverUrl)
        etName.setText(prefs.deviceName)
        etSms.setText(prefs.smsGateway)

        findViewById<Button>(R.id.btnEnroll).setOnClickListener { enroll() }
        findViewById<Button>(R.id.btnPermissions).setOnClickListener { askPermissions() }
        findViewById<Button>(R.id.btnBattery).setOnClickListener { askBatteryExemption() }
        findViewById<Button>(R.id.btnStart).setOnClickListener { startTracking() }
        findViewById<Button>(R.id.btnStop).setOnClickListener { stopTracking() }
        findViewById<Button>(R.id.btnFlush).setOnClickListener {
            Log.d(TAG, "Manual flush requested via UI button")
            FlushWorker.enqueue(this)
            toast("Upload queued")
        }

        refreshStatus()
    }

    override fun onResume() {
        super.onResume()
        Log.d(TAG, "MainActivity onResume")
        handler.post(ticker)
    }

    override fun onPause() {
        super.onPause()
        Log.d(TAG, "MainActivity onPause")
        handler.removeCallbacks(ticker)
    }

    // ------------------------------------------------------------------ actions

    private fun enroll() {
        val server = etServer.text.toString().trim().trimEnd('/')
        val name = etName.text.toString().trim()

        Log.d(TAG, "Enroll initiated for server: $server, name: $name")
        if (!server.startsWith("http")) { toast("Server URL must start with http:// or https://"); return }
        if (name.isEmpty()) { toast("Enter a vehicle or driver name"); return }

        prefs.smsGateway = etSms.text.toString()

        Thread {
            try {
                val result = Api.enroll(server, name)
                prefs.serverUrl = server
                prefs.deviceId = result.deviceId
                prefs.token = result.token
                prefs.deviceName = result.name
                runOnUiThread {
                    Log.d(TAG, "Enrollment successful")
                    toast("Enrolled as ${result.name}")
                    refreshStatus()
                }
            } catch (e: Exception) {
                Log.e(TAG, "Enrollment failed: ${e.message}")
                runOnUiThread { toast("Enrol failed: ${e.message}") }
            }
        }.start()
    }

    private fun startTracking() {
        Log.d(TAG, "Start tracking requested")
        if (!prefs.enrolled) { toast("Enrol this device first"); return }
        if (ContextCompat.checkSelfPermission(this, Manifest.permission.ACCESS_FINE_LOCATION)
            != PackageManager.PERMISSION_GRANTED
        ) {
            Log.w(TAG, "Location permission missing when starting tracking")
            toast("Grant location permission first")
            askPermissions()
            return
        }

        prefs.smsGateway = etSms.text.toString()
        val service = Intent(this, TrackingService::class.java)
        ContextCompat.startForegroundService(this, service)
        prefs.tracking = true
        toast("Tracking started")
        refreshStatus()
    }

    private fun stopTracking() {
        Log.d(TAG, "Stop tracking requested")
        stopService(Intent(this, TrackingService::class.java))
        prefs.tracking = false
        toast("Tracking stopped")
        refreshStatus()
    }

    private fun askBatteryExemption() {
        Log.d(TAG, "Battery exemption requested")
        val pm = getSystemService(PowerManager::class.java)
        if (pm != null && pm.isIgnoringBatteryOptimizations(packageName)) {
            toast("Already exempt from battery optimisation")
            return
        }
        try {
            startActivity(
                Intent(
                    Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS,
                    Uri.parse("package:$packageName")
                )
            )
        } catch (e: Exception) {
            startActivity(Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS))
        }
    }

    // ------------------------------------------------------------------ permissions

    private fun askPermissions() {
        Log.d(TAG, "Asking permissions")
        val wanted = mutableListOf(
            Manifest.permission.ACCESS_FINE_LOCATION,
            Manifest.permission.ACCESS_COARSE_LOCATION,
            Manifest.permission.SEND_SMS
        )
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            wanted.add(Manifest.permission.POST_NOTIFICATIONS)
        }

        val missing = wanted.filter {
            ContextCompat.checkSelfPermission(this, it) != PackageManager.PERMISSION_GRANTED
        }

        if (missing.isEmpty()) {
            askBackgroundLocation()
            return
        }
        ActivityCompat.requestPermissions(this, missing.toTypedArray(), REQUEST_CODE)
    }

    /**
     * Android 11+ requires background location to be requested in a second, separate
     * prompt after foreground location is granted. Asking for both at once silently
     * fails and the service dies the moment the screen goes off.
     */
    private fun askBackgroundLocation() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q) return
        if (ContextCompat.checkSelfPermission(this, Manifest.permission.ACCESS_BACKGROUND_LOCATION)
            == PackageManager.PERMISSION_GRANTED
        ) return

        Log.d(TAG, "Asking background location permission")
        ActivityCompat.requestPermissions(
            this,
            arrayOf(Manifest.permission.ACCESS_BACKGROUND_LOCATION),
            REQUEST_CODE_BACKGROUND
        )
    }

    override fun onRequestPermissionsResult(
        requestCode: Int,
        permissions: Array<out String>,
        grantResults: IntArray
    ) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        Log.d(TAG, "onRequestPermissionsResult: requestCode=$requestCode")
        if (requestCode == REQUEST_CODE) {
            val fineGranted = ContextCompat.checkSelfPermission(
                this, Manifest.permission.ACCESS_FINE_LOCATION
            ) == PackageManager.PERMISSION_GRANTED

            if (fineGranted) askBackgroundLocation() else toast("Location permission is required")
        }
        refreshStatus()
    }

    // ------------------------------------------------------------------ status

    private fun refreshStatus() {
        val batteryOk = getSystemService(PowerManager::class.java)
            ?.isIgnoringBatteryOptimizations(packageName) == true
        val fine = ContextCompat.checkSelfPermission(this, Manifest.permission.ACCESS_FINE_LOCATION) ==
            PackageManager.PERMISSION_GRANTED
        val background = Build.VERSION.SDK_INT < Build.VERSION_CODES.Q ||
            ContextCompat.checkSelfPermission(this, Manifest.permission.ACCESS_BACKGROUND_LOCATION) ==
            PackageManager.PERMISSION_GRANTED
        val sms = ContextCompat.checkSelfPermission(this, Manifest.permission.SEND_SMS) ==
            PackageManager.PERMISSION_GRANTED

        val enrolledAs = if (prefs.enrolled) prefs.deviceName else "NOT ENROLLED"

        tvStatus.text = buildString {
            appendLine("device    : $enrolledAs")
            appendLine("id        : ${prefs.deviceId.take(8).ifEmpty { "-" }}")
            appendLine("tracking  : ${if (prefs.tracking) "ON" else "OFF"}")
            appendLine("buffered  : ${db.pendingCount()} pending / ${db.totalCount()} stored")
            appendLine("location  : ${if (fine) "granted" else "MISSING"}")
            appendLine("background: ${if (background) "granted" else "MISSING"}")
            appendLine("sms       : ${if (sms) "granted" else "missing"}${if (prefs.smsGateway.isEmpty()) " (no number set)" else ""}")
            appendLine("battery   : ${if (batteryOk) "unrestricted" else "OPTIMISED - may be killed"}")
            append("server    : ${prefs.serverUrl.ifEmpty { "-" }}")
        }
    }

    private fun toast(message: String) {
        Toast.makeText(this, message, Toast.LENGTH_SHORT).show()
    }

    companion object {
        private const val TAG = "MapplsTracker.Main"
        private const val REQUEST_CODE = 2001
        private const val REQUEST_CODE_BACKGROUND = 2002
    }
}
