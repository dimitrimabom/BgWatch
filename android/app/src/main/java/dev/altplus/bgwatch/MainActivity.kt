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
    private val onStatus: () -> Unit = { refresh() }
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
        LinkService.start(this)
        refresh()
    }

    override fun onPause() {
        Status.unlisten(onStatus)
        super.onPause()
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
