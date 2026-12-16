package `in`.ac.mite.tracker

import android.content.Context
import android.util.Log
import androidx.work.Constraints
import androidx.work.ExistingWorkPolicy
import androidx.work.NetworkType
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.Worker
import androidx.work.WorkerParameters

/**
 * Drains the offline buffer. WorkManager only runs it when the phone reports a
 * connection, and retries with backoff when the POST fails.
 */
class FlushWorker(context: Context, params: WorkerParameters) : Worker(context, params) {

    override fun doWork(): Result {
        Log.d(TAG, "FlushWorker doWork started")
        val prefs = Prefs(applicationContext)
        if (!prefs.enrolled) {
            Log.d(TAG, "Device not enrolled. FlushWorker exiting success.")
            return Result.success()
        }

        val db = FixDb(applicationContext)
        var rounds = 0

        while (rounds < 20) {
            val batch = db.pending(500)
            if (batch.isEmpty()) {
                Log.d(TAG, "No pending fixes in DB. FlushWorker complete.")
                break
            }

            Log.d(TAG, "Posting batch of ${batch.size} fixes (round $rounds, pending count: ${db.pendingCount()})")
            if (!Api.postFixes(prefs, batch)) {
                Log.w(TAG, "Api.postFixes failed. Returning Result.retry()")
                return Result.retry()
            }

            db.markSynced(batch.map { it.id })
            rounds++
        }

        db.prune(20_000)
        Log.d(TAG, "FlushWorker completed successfully after $rounds round(s).")
        return Result.success()
    }

    companion object {
        private const val TAG = "MapplsTracker.Worker"
        private const val WORK_NAME = "flush-fixes"

        fun enqueue(context: Context) {
            Log.d(TAG, "Enqueuing FlushWorker work request")
            val request = OneTimeWorkRequestBuilder<FlushWorker>()
                .setConstraints(
                    Constraints.Builder()
                        .setRequiredNetworkType(NetworkType.CONNECTED)
                        .build()
                )
                .build()

            WorkManager.getInstance(context)
                .enqueueUniqueWork(WORK_NAME, ExistingWorkPolicy.KEEP, request)
        }
    }
}
