package dev.altplus.bgwatch

import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller
import android.os.Handler
import android.os.Looper
import android.util.Base64
import org.json.JSONObject
import java.io.File
import java.io.FileOutputStream
import java.security.MessageDigest

/**
 * Mise à jour de l'appli reçue depuis le PC (BgWatch 2.22) : le PC annonce une version plus récente (« update »), le téléphone
 * la demande (« update_get »), reçoit l'APK en morceaux chiffrés (« chunk »), vérifie son empreinte SHA-256, puis laisse
 * Android l'installer. Rien ne passe par Internet.
 */
object AppUpdate {
    enum class Phase { None, Offered, NeedPermission, Receiving, Installing, Failed }
    enum class Problem { PcLost, Corrupt, Install }

    data class Offer(val version: String, val size: Long, val sha: String, val notes: String)

    @Volatile var phase = Phase.None
        private set
    @Volatile var offer: Offer? = null
        private set
    @Volatile var received = 0L
        private set
    @Volatile var problem: Problem? = null
        private set
    @Volatile var problemDetail = ""
        private set
    /** « Plus tard » : l'écran ne se rouvre pas tout seul pour cette version. */
    @Volatile var dismissedFor: String? = null
    /** Dernière version dont l'écran s'est ouvert tout seul (une fois par version). */
    @Volatile var autoShownFor: String? = null

    private const val PREFS = "update"
    private const val KEY_PENDING = "pending_version"
    private val main = Handler(Looper.getMainLooper())
    private val listeners = mutableSetOf<() -> Unit>()
    private var out: FileOutputStream? = null
    private var digest: MessageDigest? = null
    private var file: File? = null

    fun listen(l: () -> Unit) { listeners += l }
    fun unlisten(l: () -> Unit) { listeners -= l }
    private fun publish() { main.post { listeners.toList().forEach { it() } } }

    fun currentVersion(ctx: Context): String =
        runCatching { ctx.packageManager.getPackageInfo(ctx.packageName, 0).versionName }.getOrNull() ?: "?"

    /** Écran à ouvrir tout seul ? Une proposition non reportée, pas encore montrée. */
    fun shouldAutoShow(): Boolean {
        val o = offer ?: return false
        return phase != Phase.None && dismissedFor != o.version && autoShownFor != o.version
    }

    fun active() = offer != null && phase != Phase.None

    // ── Messages du PC ───────────────────────────────────────────────────────────────────────────

    /** « update » : une version plus récente est disponible sur le PC. Renvoie vrai si c'est une proposition nouvelle. */
    fun onOffer(ctx: Context, msg: JSONObject): Boolean {
        val o = Offer(msg.optString("v"), msg.optLong("size"), msg.optString("sha").lowercase(), msg.optString("notes"))
        if (o.version.isBlank() || o.size <= 0 || o.sha.length != 64 || o.version == currentVersion(ctx)) return false
        val current = offer
        if (current?.version == o.version && phase in listOf(Phase.Receiving, Phase.Installing)) return false
        val fresh = current?.version != o.version
        offer = o
        if (fresh || phase == Phase.None) { phase = Phase.Offered; problem = null }
        publish()
        return fresh
    }

    /** « chunk » : un morceau de l'APK, dans l'ordre. */
    fun onChunk(ctx: Context, msg: JSONObject) {
        if (phase != Phase.Receiving) return
        val o = offer ?: return
        val stream = out ?: return
        try {
            if (msg.optLong("o", -1) != received) return fail(Problem.Corrupt)
            val data = Base64.decode(msg.optString("d"), Base64.DEFAULT)
            stream.write(data)
            digest?.update(data)
            received += data.size
            if (received < o.size) return publish()
            if (received > o.size) return fail(Problem.Corrupt)
            stream.close(); out = null
            val actual = digest?.digest()?.joinToString("") { "%02x".format(it) }
            if (actual != o.sha) { file?.delete(); return fail(Problem.Corrupt) }
            install(ctx)
        } catch (e: Exception) {
            fail(Problem.Corrupt)
        }
    }

    /** La connexion au PC s'est coupée : une réception en cours est abandonnée. */
    fun onLinkLost() { if (phase == Phase.Receiving) fail(Problem.PcLost) }

    // ── Actions de l'écran ───────────────────────────────────────────────────────────────────────

    /** « Mettre à jour » : demande l'autorisation d'installer au besoin, puis la réception. */
    fun start(ctx: Context) {
        val o = offer ?: return
        if (!ctx.packageManager.canRequestPackageInstalls()) { phase = Phase.NeedPermission; publish(); return }
        runCatching {
            val dir = File(ctx.cacheDir, "update").apply { deleteRecursively(); mkdirs() }
            file = File(dir, "BgWatch-${o.version}.apk")
            out = FileOutputStream(file)
            digest = MessageDigest.getInstance("SHA-256")
        }.onFailure { return fail(Problem.Install, it.message ?: "") }
        received = 0
        problem = null
        phase = Phase.Receiving
        publish()
        if (!LinkService.sendToPc("{\"t\":\"update_get\"}")) fail(Problem.PcLost)
    }

    fun cancel() {
        runCatching { out?.close() }
        out = null
        file?.delete()
        if (phase != Phase.None) phase = Phase.Offered
        problem = null
        publish()
    }

    fun later() { dismissedFor = offer?.version; publish() }

    private fun fail(p: Problem, detail: String = "") {
        runCatching { out?.close() }
        out = null
        problem = p
        problemDetail = detail
        phase = Phase.Failed
        publish()
    }

    // ── Installation par Android ─────────────────────────────────────────────────────────────────

    private fun install(ctx: Context) {
        val f = file ?: return fail(Problem.Install)
        val o = offer ?: return fail(Problem.Install)
        try {
            val installer = ctx.packageManager.packageInstaller
            val id = installer.createSession(PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL))
            installer.openSession(id).use { s ->
                f.inputStream().use { input ->
                    s.openWrite("bgwatch.apk", 0, f.length()).use { w -> input.copyTo(w); s.fsync(w) }
                }
                val intent = Intent(ctx, InstallReceiver::class.java).setAction(InstallReceiver.ACTION)
                val pending = PendingIntent.getBroadcast(ctx, id, intent, PendingIntent.FLAG_MUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
                // Après l'installation, l'appli redémarre : cette version sert à afficher « BgWatch est à jour ».
                ctx.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().putString(KEY_PENDING, o.version).apply()
                phase = Phase.Installing
                publish()
                s.commit(pending.intentSender)
            }
        } catch (e: Exception) {
            fail(Problem.Install, e.message ?: "")
        }
    }

    /** Résultat d'Android (voir InstallReceiver) : l'utilisateur a refusé ou l'installation a échoué. */
    fun onInstallFailed(aborted: Boolean, detail: String) {
        if (aborted) { phase = Phase.Offered; problem = null; publish() } else fail(Problem.Install, detail)
    }

    /** Vrai une seule fois juste après une mise à jour réussie : l'écran « BgWatch est à jour » peut s'afficher. */
    fun consumeDone(ctx: Context): Boolean {
        val prefs = ctx.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        val pending = prefs.getString(KEY_PENDING, null) ?: return false
        if (pending != currentVersion(ctx)) return false
        prefs.edit().remove(KEY_PENDING).apply()
        File(ctx.cacheDir, "update").deleteRecursively()
        offer = null; phase = Phase.None
        return true
    }
}
