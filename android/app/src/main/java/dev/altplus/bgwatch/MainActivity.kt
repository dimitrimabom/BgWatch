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
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.RectF
import android.graphics.Typeface
import android.graphics.drawable.ColorDrawable
import android.text.TextUtils
import android.view.ViewGroup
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
 * Un seul écran, d'après les planches « En direct » et « Association » : l'état de la connexion en tête, puis ce qui tourne
 * sur le PC en lignes à plat séparées par des filets (bandeau de réponse attendue, tâches, jauges de quota), et en bas
 * la ligne « Association ». Sans association : l'écran d'accueil avec les deux étapes et les deux boutons.
 */
class MainActivity : Activity() {

    private lateinit var homeBox: LinearLayout      // écran associé
    private lateinit var welcomeBox: LinearLayout   // écran « Pas encore associé »
    private lateinit var statusDot: View
    private lateinit var statusTitle: TextView
    private lateinit var statusSub: TextView
    private lateinit var assocSub: TextView
    private lateinit var assocChevron: TextView
    private lateinit var pairBox: LinearLayout
    private lateinit var permBox: LinearLayout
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

        val col = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setPadding(0, dp(12), 0, dp(24)) }
        col.addView(header())

        // ── Écran associé ──
        homeBox = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }

        statusDot = View(this).apply { background = GradientDrawable().apply { shape = GradientDrawable.OVAL } }
        statusTitle = label("", 15f, R.color.text, medium)
        statusSub = label("", 13f, R.color.sub)
        homeBox.addView(LinearLayout(this).apply {
            gravity = Gravity.CENTER_VERTICAL
            setPadding(dp(20), dp(8), dp(20), dp(14))
            addView(statusDot, LinearLayout.LayoutParams(dp(10), dp(10)).apply { rightMargin = dp(14) })
            addView(LinearLayout(this@MainActivity).apply {
                orientation = LinearLayout.VERTICAL
                addView(statusTitle); addView(statusSub)
            }, LinearLayout.LayoutParams(0, -2, 1f))
        })
        homeBox.addView(divider())

        // Mise à jour de l'appli proposée par le PC : rouvre l'écran « Mise à jour » après un « Plus tard ».
        updateSub = sub("")
        updateRow = row(getString(R.string.upd_row_title), updateSub, button(getString(R.string.upd_install)) {
            AppUpdate.dismissedFor = null
            startActivity(Intent(this, UpdateActivity::class.java))
        }).apply { visibility = View.GONE }
        homeBox.addView(updateRow)

        // Ce qui tourne sur le PC : rempli par renderLive().
        liveBox = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        homeBox.addView(liveBox, LinearLayout.LayoutParams(-1, -2))

        // Autorisations à régler (seulement si besoin).
        permBox = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        notifRow = row(getString(R.string.notif_title), sub(getString(R.string.notifications_off)), button(getString(R.string.allow), ::askNotifications))
        batteryRow = row(getString(R.string.battery_title), sub(getString(R.string.battery_hint)), button(getString(R.string.allow)) {
            startActivity(Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:$packageName")))
        })
        permBox.addView(heading(getString(R.string.section_permissions)))
        permBox.addView(notifRow); permBox.addView(batteryRow)
        homeBox.addView(permBox)

        // Pied : « Association », qui déplie les actions.
        homeBox.addView(divider(), LinearLayout.LayoutParams(-1, dp(1)).apply { topMargin = dp(20) })
        assocSub = label("", 12.5f, R.color.sub)
        assocChevron = label("›", 22f, R.color.sub)
        homeBox.addView(LinearLayout(this).apply {
            gravity = Gravity.CENTER_VERTICAL
            setPadding(dp(20), dp(14), dp(20), dp(14))
            isClickable = true
            background = RippleDrawable(ColorStateList.valueOf(c(R.color.border)), null, ColorDrawable(0xFFFFFFFF.toInt()))
            setOnClickListener { togglePair() }
            addView(LinearLayout(this@MainActivity).apply {
                orientation = LinearLayout.VERTICAL
                addView(label(getString(R.string.section_pairing), 15f, R.color.text, medium)); addView(assocSub)
            }, LinearLayout.LayoutParams(0, -2, 1f))
            addView(assocChevron)
        })
        pairBox = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; visibility = View.GONE }
        pairBox.addView(row(getString(R.string.scan_title), sub(getString(R.string.scan_sub)), button(getString(R.string.scan), ::scan)))
        pairBox.addView(row(getString(R.string.paste_title), sub(getString(R.string.paste_sub)), button(getString(R.string.paste), ::paste)))
        pairBox.addView(row(getString(R.string.unpair_title), sub(""), button(getString(R.string.unpair), ::confirmUnpair)).also { unpairSubOf = it })
        homeBox.addView(pairBox)
        col.addView(homeBox)

        // ── Écran « Pas encore associé » ──
        welcomeBox = welcome()
        col.addView(welcomeBox)

        val version = runCatching { packageManager.getPackageInfo(packageName, 0).versionName }.getOrNull() ?: "?"
        col.addView(label(getString(R.string.version, version), 12f, R.color.dim).apply { setPadding(dp(20), dp(20), dp(20), 0) })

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

    private var unpairSubOf: View? = null

    // ── Briques visuelles ──────────────────────────────────────────────────────────────────────────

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

    private fun divider() = View(this).apply { setBackgroundColor(c(R.color.border)); layoutParams = LinearLayout.LayoutParams(-1, dp(1)) }

    private fun header() = LinearLayout(this).apply {
        gravity = Gravity.CENTER_VERTICAL
        setPadding(dp(20), dp(8), dp(20), dp(8))
        addView(View(this@MainActivity).apply {
            background = getDrawable(R.drawable.ic_notify)?.mutate()?.apply { setTint(c(R.color.accent)) }
        }, LinearLayout.LayoutParams(dp(34), dp(34)).apply { rightMargin = dp(12) })
        addView(label("BgWatch", 20f, R.color.text, medium))
    }

    private fun heading(s: String) = label(s, 13f, R.color.sub, medium).apply { setPadding(dp(20), dp(18), dp(20), dp(8)) }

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

    private fun styleButton(b: TextView, primary: Boolean, radius: Int = 8) {
        val shape = if (primary) rounded(c(R.color.accent), radius = radius) else rounded(c(R.color.button), c(R.color.border), radius)
        b.background = RippleDrawable(ColorStateList.valueOf(c(R.color.border)), shape, null)
        b.setTextColor(c(if (primary) R.color.on_accent else R.color.text))
    }

    /** Ligne à plat : titre, explication, action à droite ; un filet dessous. */
    private fun row(title: String, sub: TextView, action: View) = LinearLayout(this).apply {
        orientation = LinearLayout.VERTICAL
        addView(LinearLayout(this@MainActivity).apply {
            gravity = Gravity.CENTER_VERTICAL
            setPadding(dp(20), dp(14), dp(20), dp(14))
            addView(LinearLayout(this@MainActivity).apply {
                orientation = LinearLayout.VERTICAL
                addView(label(title, 15f, R.color.text, medium))
                addView(sub)
            }, LinearLayout.LayoutParams(0, -2, 1f).apply { rightMargin = dp(12) })
            addView(action)
        })
        addView(divider())
    }

    /** Grand bouton de l'écran d'accueil. */
    private fun bigButton(s: String, primary: Boolean, click: () -> Unit) = TextView(this).apply {
        text = s
        setTextSize(TypedValue.COMPLEX_UNIT_SP, 15f)
        typeface = medium
        gravity = Gravity.CENTER
        minHeight = dp(52)
        isClickable = true; isFocusable = true
        setOnClickListener { click() }
        styleButton(this, primary, radius = 12)
    }

    /** Anneau de l'écran d'accueil : un cercle vide avec un point en haut, comme le logo. */
    private inner class BigRing : View(this@MainActivity) {
        private val track = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE; color = c(R.color.border) }
        private val dot = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = c(R.color.accent) }
        override fun onDraw(canvas: Canvas) {
            val d = resources.displayMetrics.density
            track.strokeWidth = 5 * d
            val m = 6 * d
            canvas.drawArc(RectF(m, m, width - m, height - m), 0f, 360f, false, track)
            canvas.drawCircle(width / 2f, m, 3.2f * d, dot)
        }
    }

    private fun step(n: Int, title: String, sub: String) = LinearLayout(this).apply {
        gravity = Gravity.CENTER_VERTICAL
        setPadding(0, dp(12), 0, dp(12))
        addView(label("$n", 12f, R.color.accent, medium).apply {
            gravity = Gravity.CENTER
            background = GradientDrawable().apply { shape = GradientDrawable.OVAL; setStroke(dp(1), c(R.color.accent)) }
        }, LinearLayout.LayoutParams(dp(24), dp(24)).apply { rightMargin = dp(12) })
        addView(LinearLayout(this@MainActivity).apply {
            orientation = LinearLayout.VERTICAL
            addView(label(title, 14f, R.color.text, medium)); addView(label(sub, 12.5f, R.color.sub))
        })
    }

    private fun welcome() = LinearLayout(this).apply {
        orientation = LinearLayout.VERTICAL
        gravity = Gravity.CENTER_HORIZONTAL
        setPadding(dp(24), dp(40), dp(24), 0)
        addView(BigRing(), LinearLayout.LayoutParams(dp(88), dp(88)))
        addView(label(getString(R.string.not_paired), 20f, R.color.text, medium).apply { gravity = Gravity.CENTER; setPadding(0, dp(20), 0, dp(6)) })
        addView(label(getString(R.string.not_paired_sub), 14f, R.color.sub).apply { gravity = Gravity.CENTER })
        addView(divider(), LinearLayout.LayoutParams(-1, dp(1)).apply { topMargin = dp(24) })
        addView(step(1, getString(R.string.step1_title), getString(R.string.step1_sub)), LinearLayout.LayoutParams(-1, -2))
        addView(step(2, getString(R.string.step2_title), getString(R.string.step2_sub)), LinearLayout.LayoutParams(-1, -2))
        addView(divider())
        addView(bigButton(getString(R.string.scan_big), true, ::scan), LinearLayout.LayoutParams(-1, -2).apply { topMargin = dp(40); bottomMargin = dp(8) })
        addView(bigButton(getString(R.string.paste_big), false, ::paste), LinearLayout.LayoutParams(-1, -2))
        addView(label(getString(R.string.footer), 12f, R.color.dim).apply { gravity = Gravity.CENTER; setPadding(dp(8), dp(16), dp(8), 0) })
    }

    private fun togglePair() {
        val open = pairBox.visibility != View.VISIBLE
        pairBox.visibility = if (open) View.VISIBLE else View.GONE
        assocChevron.text = if (open) "⌄" else "›"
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
        welcomeBox.visibility = if (p == null) View.VISIBLE else View.GONE
        homeBox.visibility = if (p == null) View.GONE else View.VISIBLE
        if (p == null) return
        val name = Status.pcName.ifBlank { p.name }
        val (title, sub, dot) = when {
            Status.state == Status.State.Connected ->
                Triple(getString(R.string.status_connected, name), getString(R.string.status_connected_sub), R.color.ok)
            Status.state == Status.State.NoWifi ->
                Triple(getString(R.string.status_no_wifi), getString(R.string.status_no_wifi_sub, p.name), R.color.dim)
            else -> Triple(getString(R.string.status_searching, p.name), getString(R.string.status_searching_sub), R.color.warn)
        }
        statusTitle.text = title
        statusSub.text = sub
        (statusDot.background as GradientDrawable).setColor(c(dot))
        assocSub.text = getString(R.string.assoc_sub, p.name)
        ((unpairSubOf as ViewGroup).getChildAt(0) as ViewGroup).let { ((it.getChildAt(0) as ViewGroup).getChildAt(0) as ViewGroup).getChildAt(1) as TextView }
            .text = getString(R.string.unpair_sub, p.name)
        val notifOff = !notificationsAllowed()
        val batteryOff = !getSystemService(PowerManager::class.java).isIgnoringBatteryOptimizations(packageName)
        notifRow.visibility = if (notifOff) View.VISIBLE else View.GONE
        batteryRow.visibility = if (batteryOff) View.VISIBLE else View.GONE
        permBox.visibility = if (notifOff || batteryOff) View.VISIBLE else View.GONE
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

    /** « 2 min », « 1 h 05 » : depuis combien de temps (pour le bandeau et le dernier état connu). */
    private fun ago(ms: Long) = until(ms).let { if (it == "0 min") "1 min" else it }

    /** Barre fine : une part remplie (pourcentage réel) ou un segment au milieu quand on ne connaît pas l'avancement. */
    private fun bar(percent: Int?, color: Int, height: Int = 4): View = LinearLayout(this).apply {
        weightSum = 100f
        background = rounded(c(R.color.track), radius = height)
        val a = percent?.coerceIn(0, 100) ?: 35
        if (percent == null) addView(View(context), LinearLayout.LayoutParams(0, -1, 35f))
        val fill = if (percent == null) 30 else a
        addView(View(context).apply { background = rounded(c(color), radius = height) }, LinearLayout.LayoutParams(0, -1, fill.toFloat()))
        layoutParams = LinearLayout.LayoutParams(-1, dp(height))
    }

    private fun taskRow(t: Live.Task, now: Long): View {
        val stuck = t.stuck
        val icon = label(if (stuck) "⏸" else "◐", 17f, if (stuck) R.color.warn else R.color.accent)
        val detail = listOfNotNull(t.percent?.let { "$it %" }, t.project).joinToString(", ")
        return LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            addView(LinearLayout(this@MainActivity).apply {
                setPadding(dp(20), dp(14), dp(20), dp(14))
                addView(icon, LinearLayout.LayoutParams(dp(28), -2).apply { rightMargin = dp(2) })
                addView(LinearLayout(this@MainActivity).apply {
                    orientation = LinearLayout.VERTICAL
                    addView(LinearLayout(this@MainActivity).apply {
                        addView(label(t.title, 15f, R.color.text, medium).apply { maxLines = 1; ellipsize = TextUtils.TruncateAt.END }, LinearLayout.LayoutParams(0, -2, 1f))
                        addView(label(clock(now - t.startMs), 13f, R.color.sub))
                    })
                    addView(label(if (stuck) getString(R.string.live_stuck) else detail, 13f, if (stuck) R.color.warn else R.color.sub).apply { setPadding(0, dp(2), 0, dp(8)); maxLines = 1 })
                    addView(bar(t.percent, if (stuck) R.color.warn else R.color.accent))
                }, LinearLayout.LayoutParams(0, -2, 1f))
            })
            addView(divider())
        }
    }

    private fun waitingBanner(w: Live.Waiting, now: Long): View {
        val head = getString(R.string.live_waiting, w.agent) + (w.project?.let { " · $it" } ?: "")
        return LinearLayout(this).apply {
            background = ColorDrawable((c(R.color.accent) and 0x00FFFFFF) or 0x1F000000)
            addView(View(context).apply { setBackgroundColor(c(R.color.accent)) }, LinearLayout.LayoutParams(dp(3), -1))
            addView(LinearLayout(this@MainActivity).apply {
                orientation = LinearLayout.VERTICAL
                setPadding(dp(17), dp(14), dp(20), dp(14))
                addView(LinearLayout(this@MainActivity).apply {
                    addView(label(head, 15f, R.color.text, medium), LinearLayout.LayoutParams(0, -2, 1f))
                    addView(label(ago(now - w.sinceMs), 12.5f, R.color.sub))
                })
                addView(label(w.text, 13f, R.color.sub).apply { setPadding(0, dp(3), 0, 0) })
            }, LinearLayout.LayoutParams(0, -2, 1f))
        }
    }

    private fun gauge(name: String, percent: Int, reset: Long?, now: Long): View {
        val color = when { percent >= 95 -> R.color.err; percent >= 80 -> R.color.warn; else -> R.color.accent }
        return LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(20), dp(8), dp(20), dp(8))
            addView(LinearLayout(this@MainActivity).apply {
                addView(label(name, 13f, R.color.text, medium), LinearLayout.LayoutParams(0, -2, 1f))
                addView(label("$percent %", 13f, if (percent >= 80) color else R.color.text, medium))
            })
            addView(bar(percent, color, 6), LinearLayout.LayoutParams(-1, dp(6)).apply { topMargin = dp(6); bottomMargin = dp(6) })
            if (reset != null) addView(label(getString(R.string.live_reset, until(reset - now)), 12.5f, R.color.sub))
        }
    }

    private fun message(title: String, sub: String) = LinearLayout(this).apply {
        orientation = LinearLayout.VERTICAL
        setPadding(dp(20), dp(24), dp(20), dp(8))
        if (title.isNotEmpty()) addView(label(title, 17f, R.color.text, medium))
        addView(label(sub, 13.5f, R.color.sub).apply { setPadding(0, dp(4), 0, 0) })
    }

    private fun renderLive() {
        liveBox.removeAllViews()
        if (Pairing.load(this) == null) return
        if (Status.state == Status.State.NoWifi) { liveBox.addView(message("", getString(R.string.live_no_wifi))); return }
        val connected = Status.state == Status.State.Connected
        val st = if (connected) Live.state else Live.held
        if (st == null) {
            if (connected) {
                liveBox.addView(heading(getString(R.string.section_live)))
                liveBox.addView(message(getString(R.string.live_none), getString(R.string.live_none_sub)))
            }
            return
        }
        val now = if (connected) st.pcNow() else System.currentTimeMillis() + st.clockOffsetMs - (System.currentTimeMillis() - Live.heldAt)
        val body = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        if (!connected) {
            liveBox.addView(label(getString(R.string.live_last_known, ago(System.currentTimeMillis() - Live.heldAt)), 13f, R.color.sub).apply { setPadding(dp(20), dp(18), dp(20), dp(4)) })
            body.alpha = 0.55f
        }
        for (w in st.waiting) body.addView(waitingBanner(w, now))
        body.addView(heading(getString(R.string.section_live)))
        if (st.tasks.isEmpty() && st.waiting.isEmpty()) body.addView(message(getString(R.string.live_none), getString(R.string.live_none_sub)))
        for (t in st.tasks) body.addView(taskRow(t, now))
        if (st.quotas.isNotEmpty()) body.addView(View(this), LinearLayout.LayoutParams(-1, dp(10)))
        for (q in st.quotas) {
            q.fiveHour?.let { body.addView(gauge("${q.name}, ${getString(R.string.live_h5)}", it, q.fiveHourReset, now)) }
            q.week?.let { body.addView(gauge("${q.name}, ${getString(if (q.monthly) R.string.live_month else R.string.live_week)}", it, q.weekReset, now)) }
        }
        liveBox.addView(body)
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
