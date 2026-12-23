package dev.altplus.bgwatch

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller

/** Reçoit les réponses d'Android pendant l'installation de la mise à jour (fenêtre de confirmation, échec, abandon). */
class InstallReceiver : BroadcastReceiver() {
    companion object { const val ACTION = "dev.altplus.bgwatch.INSTALL_RESULT" }

    override fun onReceive(context: Context, intent: Intent) {
        when (intent.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE)) {
            PackageInstaller.STATUS_PENDING_USER_ACTION -> {
                @Suppress("DEPRECATION")
                val confirm = intent.getParcelableExtra<Intent>(Intent.EXTRA_INTENT) ?: return
                runCatching { context.startActivity(confirm.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) }
            }
            PackageInstaller.STATUS_SUCCESS -> Unit // l'appli est remplacée puis relancée (BootReceiver)
            PackageInstaller.STATUS_FAILURE_ABORTED -> AppUpdate.onInstallFailed(true, "")
            else -> AppUpdate.onInstallFailed(false, intent.getStringExtra(PackageInstaller.EXTRA_STATUS_MESSAGE) ?: "")
        }
    }
}
