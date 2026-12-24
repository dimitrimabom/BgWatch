package dev.altplus.bgwatch

import android.os.Handler
import android.os.Looper
import org.json.JSONObject

/**
 * Ce qui tourne en ce moment sur le PC (message « state » de BgWatch 2.21) : tâches, réponses attendues, quotas.
 * Les durées se calculent ici depuis l'heure de départ et l'heure du PC jointe au message, donc sans renvoi à chaque seconde.
 */
object Live {
    data class Task(val title: String, val project: String?, val startMs: Long, val percent: Int?, val stuck: Boolean, val agent: Boolean)
    data class Waiting(val agent: String, val project: String?, val text: String, val sinceMs: Long)
    data class Quota(val name: String, val fiveHour: Int?, val fiveHourReset: Long?, val week: Int?, val weekReset: Long?, val monthly: Boolean)
    data class State(val tasks: List<Task>, val waiting: List<Waiting>, val quotas: List<Quota>, val clockOffsetMs: Long) {
        /** L'heure qu'il est sur le PC. */
        fun pcNow() = System.currentTimeMillis() + clockOffsetMs
    }

    @Volatile var state: State? = null
        private set

    /** Dernier état reçu, gardé quand la connexion tombe : l'écran le montre grisé (« dernier état connu »). */
    @Volatile var held: State? = null
        private set
    @Volatile var heldAt = 0L
        private set

    private val main = Handler(Looper.getMainLooper())
    private val listeners = mutableSetOf<() -> Unit>()

    fun update(msg: JSONObject) {
        val now = msg.optLong("now", System.currentTimeMillis())
        val tasks = msg.optJSONArray("tasks")?.let { a ->
            (0 until a.length()).map { a.getJSONObject(it) }.map {
                Task(it.optString("title"), it.optStringOrNull("project"), it.optLong("start"),
                    if (it.has("pct") && !it.isNull("pct")) it.optInt("pct") else null, it.optBoolean("stuck"), it.optBoolean("agent"))
            }
        } ?: emptyList()
        val waiting = msg.optJSONArray("waiting")?.let { a ->
            (0 until a.length()).map { a.getJSONObject(it) }.map {
                Waiting(it.optString("agent", "Claude"), it.optStringOrNull("project"), it.optString("text"), it.optLong("since"))
            }
        } ?: emptyList()
        val quotas = msg.optJSONArray("quotas")?.let { a ->
            (0 until a.length()).map { a.getJSONObject(it) }.map {
                Quota(it.optString("name"), it.optIntOrNull("h5"), it.optLongOrNull("r5"), it.optIntOrNull("wk"), it.optLongOrNull("rw"), it.optBoolean("monthly"))
            }
        } ?: emptyList()
        publish(State(tasks, waiting, quotas, now - System.currentTimeMillis()))
    }

    /** Plus de connexion (ou le PC n'envoie plus rien) : l'écran se vide plutôt que de montrer un état périmé. */
    fun clear() = publish(null)

    private fun publish(s: State?) {
        state = s
        if (s != null) { held = s; heldAt = System.currentTimeMillis() }
        main.post { listeners.toList().forEach { it() } }
    }

    fun listen(l: () -> Unit) { listeners += l }
    fun unlisten(l: () -> Unit) { listeners -= l }

    private fun JSONObject.optStringOrNull(k: String): String? = if (has(k) && !isNull(k)) optString(k).ifBlank { null } else null
    private fun JSONObject.optIntOrNull(k: String): Int? = if (has(k) && !isNull(k)) optInt(k) else null
    private fun JSONObject.optLongOrNull(k: String): Long? = if (has(k) && !isNull(k)) optLong(k) else null
}
