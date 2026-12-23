package dev.altplus.bgwatch

import android.Manifest
import android.app.Activity
import android.app.AlertDialog
import android.app.NotificationManager
import android.content.ClipboardManager
import android.content.Intent
import android.content.pm.PackageManager
import android.content.res.ColorStateList
import android.content.res.Configuration
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.PowerManager
import android.provider.Settings
import android.util.TypedValue
import android.view.Gravity
import android.view.View
import android.view.WindowInsets
import android.view.WindowInsetsController
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import android.widget.Toast
import com.google.mlkit.vision.barcode.common.Barcode
import com.google.mlkit.vision.codescanner.GmsBarcodeScannerOptions
import com.google.mlkit.vision.codescanner.GmsBarcodeScanning

/**
 * Un seul écran, dans le style des réglages de BgWatch sur le PC : l'état de la connexion en tête, puis des cartes
 * (titre, explication, bouton à droite) pour l'association et les autorisations utiles.
 */
class MainActivity : Activity() {

    private lateinit var statusDot: View
    private lateinit var statusTitle: TextView
    private lateinit var statusSub: TextView
    private lateinit var scanButton: TextView
    private lateinit var unpairRow: View
    private lateinit var unpairSub: TextView
    private lateinit var permHeading: View
    private lateinit var notifRow: View
    private lateinit var batteryRow: View
    private lateinit var liveBox: LinearLayout
    private lateinit var updateRow: View
    private lateinit var updateSub: TextView
    private val onUpdate: () -> Unit = { refreshUpdate() }
    private val onStatus: () -> Unit = { refresh() }
    private val onLive: () -> Unit = { renderLive() }
    private val tick = Handler(Looper.getMainLooper())
    private val tickRun = object : Runnable {
        override fun run() { renderLive(); tick.postDelayed(this, 1_000) }
    }
    private val medium: Typeface = Typeface.create("sans-serif-medium", Typeface.NORMAL)

    private fun dp(v: Int) = TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_DIP, v.toFloat(), resources.displayMetrics).toInt()
    private fun c(id: Int) = getColor(id)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        LinkService.createChannels(this)
        lightBars()

        val col = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(16), dp(20), dp(16), dp(24))
        }

        // En-tête : icône et nom.
        col.addView(LinearLayout(this).apply {
            gravity = Gravity.CENTER_VERTICAL
            setPadding(dp(4), 0, 0, dp(4))
            addView(View(this@MainActivity).apply { background = getDrawable(R.mipmap.ic_launcher) }, LinearLayout.LayoutParams(dp(44), dp(44)))
            addView(LinearLayout(this@MainActivity).apply {
                orientation = LinearLayout.VERTICAL
                setPadding(dp(12), 0, 0, 0)
                addView(label("BgWatch", 22f, R.color.text, medium))
                addView(label(getString(R.string.tagline), 13f, R.color.sub))
            })
        })

        // État de la connexion.
        val status = card().apply { setPadding(dp(18), dp(16), dp(18), dp(16)) }
        statusDot = View(this).apply { background = GradientDrawable().apply { shape = GradientDrawable.OVAL } }
        statusTitle = label("", 17f, R.color.text, medium)
        statusSub = label("", 13f, R.color.sub)
        status.addView(statusDot, LinearLayout.LayoutParams(dp(12), dp(12)).apply { rightMargin = dp(14) })
        status.addView(LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            addView(statusTitle); addView(statusSub)
        }, LinearLayout.LayoutParams(0, -2, 1f))
        col.addView(status, rowParams().apply { topMargin = dp(16) })

        // Mise à jour de l'appli proposée par le PC (2.22) : rouvre l'écran « Mise à jour » après un « Plus tard ».
        updateSub = sub("")
        updateRow = row(getString(R.string.upd_row_title), updateSub, button(getString(R.string.upd_install)) {
            AppUpdate.dismissedFor = null
            startActivity(Intent(this, UpdateActivity::class.java))
        }).apply { visibility = View.GONE }
        col.addView(updateRow)

        // Ce qui tourne sur le PC (message « state », 2.21) : rempli par renderLive().
        liveBox = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; visibility = View.GONE }
        col.addView(liveBox, LinearLayout.LayoutParams(-1, -2))

        col.addView(heading(getString(R.string.section_pairing)))
        scanButton = button(getString(R.string.scan), ::scan)
        col.addView(row(getString(R.string.scan_title), sub(getString(R.string.scan_sub)), scanButton))
        col.addView(row(getString(R.string.paste_title), sub(getString(R.string.paste_sub)), button(getString(R.string.paste), ::paste)))
        unpairSub = sub("")
        unpairRow = row(getString(R.string.unpair_title), unpairSub, button(getString(R.string.unpair), ::confirmUnpair))
        col.addView(unpairRow)

        permHeading = heading(getString(R.string.section_permissions))
        col.addView(permHeading)
        notifRow = row(getString(R.string.notif_title), sub(getString(R.string.notifications_off)), button(getString(R.string.allow), ::askNotifications))
        col.addView(notifRow)
        batteryRow = row(getString(R.string.battery_title), sub(getString(R.string.battery_hint)), button(getString(R.string.allow)) {
            startActivity(Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:$packageName")))
        })
        col.addView(batteryRow)

        col.addView(label(getString(R.string.footer), 12f, R.color.dim).apply { setPadding(dp(4), dp(24), dp(4), dp(4)) })
        val version = runCatching { packageManager.getPackageInfo(packageName, 0).versionName }.getOrNull() ?: "?"
        col.addView(label(getString(R.string.version, version), 12f, R.color.dim).apply { setPadding(dp(4), 0, dp(4), 0) })

        val scroll = ScrollView(this).apply { setBackgroundColor(c(R.color.bg)); addView(col) }
        // Android 15+ dessine sous les barres système : on décale le contenu de leur hauteur.
        scroll.setOnApplyWindowInsetsListener { v, insets ->
            val bars = insets.getInsets(WindowInsets.Type.systemBars() or WindowInsets.Type.displayCutout())
            v.setPadding(bars.left, bars.top, bars.right, bars.bottom)
            insets
        }
        setContentView(scroll)
        handleLink(intent)
        if (Build.VERSION.SDK_INT >= 33 && !notificationsAllowed()) askNotifications()
    }

    // ── Briques visuelles (mêmes proportions que les lignes des réglages du PC) ─────────────────────────

    private fun label(s: String, size: Float, color: Int, face: Typeface = Typeface.DEFAULT) = TextView(this).apply {
        text = s
        setTextSize(TypedValue.COMPLEX_UNIT_SP, size)
        setTextColor(c(color))
        typeface = face
    }

    private fun sub(s: String) = label(s, 13f, R.color.sub).apply { setPadding(0, dp(2), 0, 0) }

    private fun rounded(fill: Int, stroke: Int? = null, radius: Int = 8) = GradientDrawable().apply {
        cornerRadius = dp(radius).toFloat()
        setColor(fill)
        if (stroke != null) setStroke(dp(1), stroke)
    }

    private fun card() = LinearLayout(this).apply {
        orientation = LinearLayout.HORIZONTAL
        gravity = Gravity.CENTER_VERTICAL
        background = rounded(c(R.color.card), if (isNight()) null else c(R.color.border))
        setPadding(dp(18), dp(14), dp(14), dp(14))
    }

    private fun rowParams() = LinearLayout.LayoutParams(-1, -2).apply { bottomMargin = dp(6) }

    private fun heading(s: String) = label(s, 14f, R.color.sub).apply { setPadding(dp(4), dp(18), 0, dp(8)) }

    private fun button(s: String, click: () -> Unit) = TextView(this).apply {
        text = s
        setTextSize(TypedValue.COMPLEX_UNIT_SP, 14f)
        typeface = medium
        gravity = Gravity.CENTER
        minWidth = dp(88)
        setPadding(dp(16), dp(9), dp(16), dp(9))
        isClickable = true
        isFocusable = true
        setOnClickListener { click() }
        styleButton(this, primary = false)
    }

    private fun styleButton(b: TextView, primary: Boolean) {
        val shape = if (primary) rounded(c(R.color.accent), radius = 6) else rounded(c(R.color.button), c(R.color.border), 6)
        b.background = RippleDrawable(ColorStateList.valueOf(c(R.color.border)), shape, null)
        b.setTextColor(c(if (primary) R.color.on_accent else R.color.text))
    }

    private fun row(title: String, sub: TextView, action: View) = card().apply {
        addView(LinearLayout(this@MainActivity).apply {
            orientation = LinearLayout.VERTICAL
            addView(label(title, 15f, R.color.text))
            addView(sub)
        }, LinearLayout.LayoutParams(0, -2, 1f).apply { rightMargin = dp(12) })
        addView(action)
        layoutParams = rowParams()
    }

    private fun isNight() = (resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK) == Configuration.UI_MODE_NIGHT_YES

    private fun lightBars() {
        if (Build.VERSION.SDK_INT >= 30 && !isNight()) {
            val bits = WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS or WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS
            window.decorView.post { window.insetsController?.setSystemBarsAppearance(bits, bits) }
        }
    }

    // ── État ─────────────────────────────────────────────────────────────────────────────────────

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handleLink(intent)
    }

    override fun onResume() {
        super.onResume()
        Status.listen(onStatus)
        Live.listen(onLive)
        AppUpdate.listen(onUpdate)
        LinkService.start(this)
        refresh()
        if (AppUpdate.consumeDone(this)) startActivity(UpdateActivity.done(this)) // juste après une mise à jour réussie
        refreshUpdate()
        tick.post(tickRun)
    }

    override fun onPause() {
        tick.removeCallbacks(tickRun)
        AppUpdate.unlisten(onUpdate)
        Live.unlisten(onLive)
        Status.unlisten(onStatus)
        super.onPause()
    }

    /** La ligne « Mise à jour disponible » ; l'écran s'ouvre tout seul une fois par version (sauf « Plus tard »). */
    private fun refreshUpdate() {
        val o = AppUpdate.offer
        val active = o != null && AppUpdate.active()
        updateRow.visibility = if (active) View.VISIBLE else View.GONE
        if (o != null) updateSub.text = getString(R.string.upd_row_sub, o.version)
        if (AppUpdate.shouldAutoShow()) {
            AppUpdate.autoShownFor = o?.version
            startActivity(Intent(this, UpdateActivity::class.java))
        }
    }

    private fun notificationsAllowed() = getSystemService(NotificationManager::class.java).areNotificationsEnabled()

    private fun refresh() {
        val p = Pairing.load(this)
        val name = Status.pcName.ifBlank { p?.name ?: "" }
        val (title, sub, dot) = when {
            p == null -> Triple(getString(R.string.not_paired), getString(R.string.not_paired_sub), R.color.dim)
            Status.state == Status.State.Connected ->
                Triple(getString(R.string.status_connected, name), getString(R.string.status_connected_sub), R.color.ok)
            Status.state == Status.State.NoWifi ->
                Triple(getString(R.string.status_no_wifi), getString(R.string.status_no_wifi_sub, p.name), R.color.warn)
            else -> Triple(getString(R.string.status_searching, p.name), getString(R.string.status_searching_sub), R.color.warn)
        }
        statusTitle.text = title
        statusSub.text = sub
        (statusDot.background as GradientDrawable).setColor(c(dot))
        styleButton(scanButton, primary = p == null)
        unpairRow.visibility = if (p == null) View.GONE else View.VISIBLE
        unpairSub.text = getString(R.string.unpair_sub, p?.name ?: "")
        val notifOff = !notificationsAllowed()
        val batteryOff = p != null && !getSystemService(PowerManager::class.java).isIgnoringBatteryOptimizations(packageName)
        notifRow.visibility = if (notifOff) View.VISIBLE else View.GONE
        batteryRow.visibility = if (batteryOff) View.VISIBLE else View.GONE
        permHeading.visibility = if (notifOff || batteryOff) View.VISIBLE else View.GONE
        renderLive()
    }

    // ── En direct ────────────────────────────────────────────────────────────────────────────────

    /** « 3:42 » ou « 1:05:09 », comme sur le PC. */
    private fun clock(ms: Long): String {
        val s = (ms / 1000).coerceAtLeast(0)
        return if (s >= 3600) "%d:%02d:%02d".format(s / 3600, s % 3600 / 60, s % 60) else "%d:%02d".format(s / 60, s % 60)
    }

    /** Délai avant une remise à zéro : « 40 min », « 2 h 10 », « 3 j ». */
    private fun until(ms: Long): String {
        val min = (ms / 60_000).coerceAtLeast(0)
        return when {
            min >= 2880 -> "${min / 1440} j"
            min >= 60 -> "${min / 60} h %02d".format(min % 60)
            else -> "$min min"
        }
    }

    private fun liveCard(title: String, sub: String, titleColor: Int = R.color.text, subColor: Int = R.color.sub) = card().apply {
        addView(LinearLayout(this@MainActivity).apply {
            orientation = LinearLayout.VERTICAL
            addView(label(title, 15f, titleColor))
            if (sub.isNotEmpty()) addView(label(sub, 13f, subColor).apply { setPadding(0, dp(2), 0, 0) })
        }, LinearLayout.LayoutParams(0, -2, 1f))
        layoutParams = rowParams()
    }

    private fun renderLive() {
        val st = Live.state
        if (st == null || Status.state != Status.State.Connected) { liveBox.visibility = View.GONE; liveBox.removeAllViews(); return }
        liveBox.removeAllViews()
        liveBox.visibility = View.VISIBLE
        liveBox.addView(heading(getString(R.string.section_live)))
        val now = st.pcNow()
        for (w in st.waiting) {
            val head = getString(R.string.live_waiting, w.agent) + (w.project?.let { " · $it" } ?: "")
            liveBox.addView(liveCard(head, w.text, R.color.accent))
        }
        if (st.tasks.isEmpty() && st.waiting.isEmpty()) liveBox.addView(liveCard(getString(R.string.live_none), ""))
        for (t in st.tasks) {
            val parts = listOfNotNull(t.project, clock(now - t.startMs), t.percent?.let { "$it %" }, if (t.stuck) getString(R.string.live_stuck) else null)
            liveBox.addView(liveCard(t.title, parts.joinToString(" · "), subColor = if (t.stuck) R.color.warn else R.color.sub))
        }
        for (q in st.quotas) {
            val bits = mutableListOf<String>()
            q.fiveHour?.let { bits += getString(R.string.live_quota_5h, it) }
            q.week?.let { bits += getString(if (q.monthly) R.string.live_quota_month else R.string.live_quota_week, it) }
            (q.fiveHourReset ?: q.weekReset)?.let { bits += getString(R.string.live_reset, until(it - now)) }
            if (bits.isNotEmpty()) liveBox.addView(liveCard(q.name, bits.joinToString(" · ")))
        }
    }

    private fun askNotifications() {
        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
            requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), 1)
        else startActivity(Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, packageName))
    }

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        refresh()
    }

    private fun scan() {
        val options = GmsBarcodeScannerOptions.Builder().setBarcodeFormats(Barcode.FORMAT_QR_CODE).build()
        GmsBarcodeScanning.getClient(this, options).startScan()
            .addOnSuccessListener { pair(it.rawValue) }
            .addOnFailureListener { toast(getString(R.string.scan_failed)) }
    }

    private fun paste() {
        val clip = getSystemService(ClipboardManager::class.java).primaryClip
        pair(clip?.takeIf { it.itemCount > 0 }?.getItemAt(0)?.coerceToText(this)?.toString())
    }

    private fun handleLink(intent: Intent?) {
        val data = intent?.data ?: return
        if (data.scheme == "bgwatch") pair(data.toString())
    }

    private fun pair(text: String?) {
        val p = Pairing.parse(text) ?: return toast(getString(R.string.bad_link))
        LinkService.stop(this)
        p.save(this)
        Status.set(Status.State.Searching, p.name)
        LinkService.start(this)
        toast(getString(R.string.paired, p.name))
        refresh()
    }

    private fun confirmUnpair() {
        val p = Pairing.load(this) ?: return
        AlertDialog.Builder(this)
            .setMessage(getString(R.string.unpair_confirm, p.name))
            .setPositiveButton(R.string.yes) { _, _ ->
                LinkService.stop(this)
                Pairing.clear(this)
                Status.set(Status.State.Unpaired, "")
                refresh()
            }
            .setNegativeButton(R.string.no, null)
            .show()
    }

    private fun toast(s: String) = Toast.makeText(this, s, Toast.LENGTH_LONG).show()
}
