package `in`.ac.mite.tracker

import android.util.Log
import org.json.JSONArray
import org.json.JSONObject
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL

/** Plain HttpURLConnection so the app needs no networking library. */
object Api {

    private const val TAG = "MapplsTracker.Api"

    data class EnrollResult(val deviceId: String, val token: String, val name: String)

    fun enroll(serverUrl: String, name: String): EnrollResult {
        Log.d(TAG, "Enrolling device name: $name at server: $serverUrl")
        val conn = open("$serverUrl/api/devices")
        try {
            val body = JSONObject().put("name", name).toString()
            conn.outputStream.use { it.write(body.toByteArray(Charsets.UTF_8)) }

            val code = conn.responseCode
            val text = readBody(conn)
            Log.d(TAG, "Enroll response HTTP code: $code")
            if (code !in 200..299) throw IOException("HTTP $code: $text")

            val json = JSONObject(text)
            val deviceId = json.getString("deviceId")
            Log.d(TAG, "Enrollment successful for deviceId prefix: ${deviceId.take(8)}")
            return EnrollResult(
                deviceId = deviceId,
                token = json.getString("token"),
                name = json.getString("name")
            )
        } catch (e: Exception) {
            Log.e(TAG, "Enrollment failed: ${e.message}", e)
            throw e
        } finally {
            conn.disconnect()
        }
    }

    /** Returns true when the server accepted the batch. False means: keep it buffered. */
    fun postFixes(prefs: Prefs, fixes: List<Fix>): Boolean {
        if (fixes.isEmpty()) return true

        Log.d(TAG, "Posting batch of ${fixes.size} fixes to server")
        val conn = open("${prefs.serverUrl}/api/fixes")
        conn.setRequestProperty("X-Device-Id", prefs.deviceId)
        conn.setRequestProperty("X-Device-Token", prefs.token)

        return try {
            val array = JSONArray()
            for (f in fixes) {
                array.put(
                    JSONObject()
                        .put("ts", f.ts)
                        .put("lat", f.lat)
                        .put("lon", f.lon)
                        .put("speed", f.speed.toDouble())
                        .put("bearing", f.bearing.toDouble())
                        .put("acc", f.acc.toDouble())
                )
            }
            val body = JSONObject().put("fixes", array).toString()
            conn.outputStream.use { it.write(body.toByteArray(Charsets.UTF_8)) }

            val code = conn.responseCode
            readBody(conn)
            Log.d(TAG, "Post fixes HTTP response code: $code for batch size ${fixes.size}")
            code in 200..299
        } catch (e: IOException) {
            Log.e(TAG, "Post fixes network error: ${e.message}")
            false
        } finally {
            conn.disconnect()
        }
    }

    private fun open(url: String): HttpURLConnection {
        val conn = URL(url).openConnection() as HttpURLConnection
        conn.requestMethod = "POST"
        conn.doOutput = true
        conn.connectTimeout = 15_000
        conn.readTimeout = 30_000
        conn.setRequestProperty("Content-Type", "application/json; charset=utf-8")
        return conn
    }

    private fun readBody(conn: HttpURLConnection): String =
        try {
            val stream = if (conn.responseCode in 200..299) conn.inputStream else conn.errorStream
            stream?.bufferedReader()?.use { it.readText() } ?: ""
        } catch (e: Exception) {
            ""
        }
}
