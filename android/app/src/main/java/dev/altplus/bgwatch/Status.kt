package dev.altplus.bgwatch

import android.os.Handler
import android.os.Looper

/** État de la connexion, affiché par l'écran principal (mis à jour par le service). */
object Status {
    enum class State { Unpaired, Searching, NoWifi, Connected }

    @Volatile var state = State.Unpaired
        private set
    @Volatile var pcName = ""
        private set

    private val main = Handler(Looper.getMainLooper())
    private val listeners = mutableSetOf<() -> Unit>()

    fun set(s: State, name: String) {
        state = s; pcName = name
        main.post { listeners.toList().forEach { it() } }
    }

    fun listen(l: () -> Unit) { listeners += l }
    fun unlisten(l: () -> Unit) { listeners -= l }
}
