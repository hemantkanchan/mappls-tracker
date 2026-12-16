package `in`.ac.mite.tracker

import android.content.ContentValues
import android.content.Context
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper

data class Fix(
    val id: Long,
    val ts: Long,
    val lat: Double,
    val lon: Double,
    val speed: Float,
    val bearing: Float,
    val acc: Float
)

/**
 * The offline buffer. Every fix is written here before anything is sent, so a
 * dead network, a killed process or a flat battery costs nothing but time.
 */
class FixDb(context: Context) : SQLiteOpenHelper(context.applicationContext, "fixes.db", null, 1) {

    override fun onCreate(db: SQLiteDatabase) {
        db.execSQL(
            """
            CREATE TABLE fixes (
                id      INTEGER PRIMARY KEY AUTOINCREMENT,
                ts      INTEGER NOT NULL,
                lat     REAL NOT NULL,
                lon     REAL NOT NULL,
                speed   REAL NOT NULL,
                bearing REAL NOT NULL,
                acc     REAL NOT NULL,
                synced  INTEGER NOT NULL DEFAULT 0
            )
            """.trimIndent()
        )
        db.execSQL("CREATE INDEX ix_fixes_synced ON fixes (synced)")
    }

    override fun onUpgrade(db: SQLiteDatabase, oldVersion: Int, newVersion: Int) {
        // Schema v1. Add migrations here when the columns change.
    }

    fun insert(ts: Long, lat: Double, lon: Double, speed: Float, bearing: Float, acc: Float): Long {
        val values = ContentValues().apply {
            put("ts", ts)
            put("lat", lat)
            put("lon", lon)
            put("speed", speed)
            put("bearing", bearing)
            put("acc", acc)
            put("synced", 0)
        }
        return writableDatabase.insert("fixes", null, values)
    }

    /** Oldest-first, so a backlog drains in the order it happened. */
    fun pending(limit: Int): List<Fix> {
        val out = ArrayList<Fix>()
        readableDatabase.rawQuery(
            "SELECT id, ts, lat, lon, speed, bearing, acc FROM fixes " +
                "WHERE synced = 0 ORDER BY ts ASC LIMIT ?",
            arrayOf(limit.toString())
        ).use { c ->
            while (c.moveToNext()) {
                out.add(
                    Fix(
                        id = c.getLong(0),
                        ts = c.getLong(1),
                        lat = c.getDouble(2),
                        lon = c.getDouble(3),
                        speed = c.getFloat(4),
                        bearing = c.getFloat(5),
                        acc = c.getFloat(6)
                    )
                )
            }
        }
        return out
    }

    fun markSynced(ids: List<Long>) {
        if (ids.isEmpty()) return
        writableDatabase.execSQL("UPDATE fixes SET synced = 1 WHERE id IN (${ids.joinToString(",")})")
    }

    fun pendingCount(): Int = count("SELECT COUNT(*) FROM fixes WHERE synced = 0")

    fun totalCount(): Int = count("SELECT COUNT(*) FROM fixes")

    /** Keeps the buffer bounded so a phone offline for a week cannot fill its storage. */
    fun prune(maxRows: Int) {
        writableDatabase.execSQL(
            "DELETE FROM fixes WHERE synced = 1 AND id NOT IN " +
                "(SELECT id FROM fixes ORDER BY ts DESC LIMIT $maxRows)"
        )
    }

    private fun count(sql: String): Int =
        readableDatabase.rawQuery(sql, null).use { c -> if (c.moveToFirst()) c.getInt(0) else 0 }
}
