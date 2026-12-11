package in.ac.mite.tracker

import android.content.Context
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
        val prefs = Prefs(applicationContext)
        if (!prefs.enrolled) return Result.success()

        val db = FixDb(applicationContext)
        var rounds = 0

        while (rounds < 20) {
            val batch = db.pending(500)
            if (batch.isEmpty()) break

            if (!Api.postFixes(prefs, batch)) return Result.retry()

            db.markSynced(batch.map { it.id })
            rounds++
        }

        db.prune(20_000)
        return Result.success()
    }

    companion object {
        private const val WORK_NAME = "flush-fixes"

        fun enqueue(context: Context) {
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
