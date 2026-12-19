package dev.altplus.bgwatch

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent

/** Reprend la connexion au démarrage du téléphone et après une mise à jour de l'appli. */
class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action == Intent.ACTION_BOOT_COMPLETED || intent.action == Intent.ACTION_MY_PACKAGE_REPLACED)
            LinkService.start(context)
    }
}
