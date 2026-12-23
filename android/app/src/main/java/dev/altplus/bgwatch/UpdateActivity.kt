package dev.altplus.bgwatch

import android.app.Activity
import android.content.Intent
import android.content.res.ColorStateList
import android.content.res.Configuration
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.RectF
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import android.util.TypedValue
import android.view.Gravity
import android.view.View
import android.view.WindowInsets
import android.view.WindowInsetsController
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView

/**
 * Grand écran « Mise à jour » : proposition, autorisation d'installer (la première fois), réception depuis le PC,
 * confirmation d'Android, puis « BgWatch est à jour » ou l'échec. Dessiné d'après la planche « Mise à jour de l'appli ».
 */
class UpdateActivity : Activity() {

    companion object {
        private const val EXTRA_DONE = "done"
        fun done(ctx: android.content.Context) = Intent(ctx, UpdateActivity::class.java).putExtra(EXTRA_DONE, true)
    }

    private lateinit var body: LinearLayout
    private lateinit var foot: LinearLayout
    private val onChange: () -> Unit = { render() }
    private val medium: Typeface = Typeface.create("sans-serif-medium", Typeface.NORMAL)
    private var doneScreen = false

    private fun dp(v: Int) = TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_DIP, v.toFloat(), resources.displayMetrics).toInt()
    private fun c(id: Int) = getColor(id)
    private fun isNight() = (resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK) == Configuration.UI_MODE_NIGHT_YES

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        doneScreen = intent.getBooleanExtra(EXTRA_DONE, false)
        if (Build.VERSION.SDK_INT >= 30 && !isNight()) {
            val bits = WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS or WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS
            window.decorView.post { window.insetsController?.setSystemBarsAppearance(bits, bits) }
        }
        body = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER_HORIZONTAL; setPadding(dp(24), dp(56), dp(24), dp(16)) }
        foot = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setPadding(dp(24), dp(8), dp(24), dp(20)) }
        val scroll = ScrollView(this).apply { isFillViewport = false; addView(body) }
        val root = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setBackgroundColor(c(R.color.bg))
            addView(scroll, LinearLayout.LayoutParams(-1, 0, 1f))
            addView(foot, LinearLayout.LayoutParams(-1, -2))
        }
        root.setOnApplyWindowInsetsListener { v, insets ->
            val bars = insets.getInsets(WindowInsets.Type.systemBars() or WindowInsets.Type.displayCutout())
            v.setPadding(bars.left, bars.top, bars.right, bars.bottom)
            insets
        }
        setContentView(root)
    }

    override fun onResume() {
        super.onResume()
        AppUpdate.autoShownFor = AppUpdate.offer?.version
        AppUpdate.listen(onChange)
        // De retour des réglages Android : l'autorisation vient peut-être d'être donnée, la réception reprend.
        if (!doneScreen && AppUpdate.phase == AppUpdate.Phase.NeedPermission && packageManager.canRequestPackageInstalls()) AppUpdate.start(this)
        render()
    }

    override fun onPause() {
        AppUpdate.unlisten(onChange)
        super.onPause()
    }

    @Deprecated("Deprecated in Java")
    override fun onBackPressed() {
        if (!doneScreen && AppUpdate.phase == AppUpdate.Phase.Receiving) AppUpdate.cancel()
        if (!doneScreen) AppUpdate.later()
        @Suppress("DEPRECATION") super.onBackPressed()
    }

    // ── Dessin ──────────────────────────────────────────────────────────────────────────────────

    private fun render() {
        body.removeAllViews(); foot.removeAllViews()
        val pc = Status.pcName.ifBlank { Pairing.load(this)?.name ?: "" }
        val offer = AppUpdate.offer
        when {
            doneScreen -> {
                hero(glyph("✓", R.color.ok), getString(R.string.upd_done_title), getString(R.string.upd_done_sub, AppUpdate.currentVersion(this)))
                if (Status.state == Status.State.Connected) body.addView(connected(pc))
                primary(getString(R.string.upd_continue)) { finish() }
            }
            offer == null || AppUpdate.phase == AppUpdate.Phase.None -> finish()
            else -> when (AppUpdate.phase) {
                AppUpdate.Phase.Offered -> {
                    hero(glyph("↓", R.color.accent, filled = true), getString(R.string.upd_title, offer.version),
                        getString(R.string.upd_sub, AppUpdate.currentVersion(this)))
                    if (offer.notes.isNotBlank()) notes(offer.notes)
                    primary(getString(R.string.upd_install)) { AppUpdate.start(this) }
                    quiet(getString(R.string.upd_later)) { AppUpdate.later(); finish() }
                }
                AppUpdate.Phase.NeedPermission -> {
                    hero(glyph("!", R.color.warn), getString(R.string.upd_perm_title), getString(R.string.upd_perm_sub))
                    steps(listOf(R.string.upd_perm_1, R.string.upd_perm_2, R.string.upd_perm_3))
                    primary(getString(R.string.upd_open_settings)) {
                        startActivity(Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:$packageName")))
                    }
                    quiet(getString(R.string.upd_cancel)) { AppUpdate.cancel() }
                }
                AppUpdate.Phase.Receiving -> {
                    val pct = if (offer.size > 0) (AppUpdate.received * 100 / offer.size).toInt().coerceIn(0, 100) else 0
                    hero(Ring(this, pct), getString(R.string.upd_recv_title),
                        getString(R.string.upd_recv_sub, size(AppUpdate.received), size(offer.size), pc))
                    body.addView(small(getString(R.string.upd_verified)))
                    quiet(getString(R.string.upd_cancel)) { AppUpdate.cancel() }
                }
                AppUpdate.Phase.Installing -> {
                    hero(Ring(this, 100), getString(R.string.upd_ready_title), getString(R.string.upd_ready_sub))
                    body.addView(small(getString(R.string.upd_ready_note)))
                }
                AppUpdate.Phase.Failed -> {
                    val text = when (AppUpdate.problem) {
                        AppUpdate.Problem.Corrupt -> getString(R.string.upd_fail_corrupt)
                        AppUpdate.Problem.Install -> getString(R.string.upd_fail_install, AppUpdate.problemDetail.ifBlank { "?" })
                        else -> getString(R.string.upd_fail_pc)
                    }
                    hero(glyph("!", R.color.warn), getString(R.string.upd_fail_title), text)
                    primary(getString(R.string.upd_retry)) { AppUpdate.start(this) }
                    quiet(getString(R.string.upd_later)) { AppUpdate.cancel(); AppUpdate.later(); finish() }
                }
                else -> finish()
            }
        }
    }

    private fun hero(visual: View, title: String, sub: String) {
        body.addView(visual, LinearLayout.LayoutParams(dp(112), dp(112)))
        body.addView(text(title, 24f, R.color.text, medium).apply { gravity = Gravity.CENTER; setPadding(0, dp(22), 0, dp(6)) })
        body.addView(text(sub, 15f, R.color.sub).apply { gravity = Gravity.CENTER; setLineSpacing(0f, 1.2f) })
    }

    private fun text(s: String, size: Float, color: Int, face: Typeface = Typeface.DEFAULT) = TextView(this).apply {
        this.text = s
        setTextSize(TypedValue.COMPLEX_UNIT_SP, size)
        setTextColor(c(color))
        typeface = face
    }

    private fun small(s: String) = text(s, 13.5f, R.color.sub).apply { gravity = Gravity.CENTER; setPadding(0, dp(22), 0, 0) }

    private fun glyph(g: String, color: Int, filled: Boolean = false): View = TextView(this).apply {
        text = g
        gravity = Gravity.CENTER
        setTextSize(TypedValue.COMPLEX_UNIT_SP, 52f)
        setTextColor(c(if (filled) R.color.on_accent else color))
        background = GradientDrawable().apply {
            shape = GradientDrawable.OVAL
            setColor(if (filled) c(color) else (c(color) and 0x00FFFFFF) or 0x2B000000)
        }
    }

    private fun divider() = View(this).apply { setBackgroundColor(c(R.color.border)) }

    private fun notes(t: String) {
        body.addView(divider(), LinearLayout.LayoutParams(-1, dp(1)).apply { topMargin = dp(26); bottomMargin = dp(16) })
        body.addView(text(getString(R.string.upd_notes), 14f, R.color.sub, medium).apply { setPadding(0, 0, 0, dp(8)) }, LinearLayout.LayoutParams(-1, -2))
        body.addView(text(t, 15f, R.color.text).apply { setLineSpacing(0f, 1.15f) }, LinearLayout.LayoutParams(-1, -2))
    }

    private fun steps(ids: List<Int>) {
        body.addView(divider(), LinearLayout.LayoutParams(-1, dp(1)).apply { topMargin = dp(26); bottomMargin = dp(18) })
        ids.forEachIndexed { i, id ->
            body.addView(LinearLayout(this).apply {
                gravity = Gravity.CENTER_VERTICAL
                addView(text("${i + 1}", 14f, R.color.accent, medium).apply {
                    gravity = Gravity.CENTER
                    background = GradientDrawable().apply { shape = GradientDrawable.OVAL; setStroke(dp(2), c(R.color.accent)) }
                }, LinearLayout.LayoutParams(dp(28), dp(28)).apply { rightMargin = dp(14) })
                addView(text(getString(id), 15f, R.color.text))
            }, LinearLayout.LayoutParams(-1, -2).apply { bottomMargin = dp(14) })
        }
    }

    private fun connected(pc: String): View = LinearLayout(this).apply {
        gravity = Gravity.CENTER_VERTICAL
        setPadding(0, dp(26), 0, 0)
        addView(View(this@UpdateActivity).apply { background = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor(c(R.color.ok)) } },
            LinearLayout.LayoutParams(dp(10), dp(10)).apply { rightMargin = dp(12) })
        addView(text(getString(R.string.status_connected, pc), 15f, R.color.text))
    }

    private fun button(label: String, fill: Int?, textColor: Int, click: () -> Unit) = TextView(this).apply {
        text = label
        setTextSize(TypedValue.COMPLEX_UNIT_SP, 16f)
        typeface = medium
        gravity = Gravity.CENTER
        minHeight = dp(52)
        setTextColor(c(textColor))
        isClickable = true; isFocusable = true
        setOnClickListener { click() }
        val shape = GradientDrawable().apply { cornerRadius = dp(12).toFloat(); if (fill != null) setColor(c(fill)) }
        background = RippleDrawable(ColorStateList.valueOf(c(R.color.border)), shape, null)
    }

    private fun primary(label: String, click: () -> Unit) =
        foot.addView(button(label, R.color.accent, R.color.on_accent, click), LinearLayout.LayoutParams(-1, -2).apply { bottomMargin = dp(6) })

    private fun quiet(label: String, click: () -> Unit) =
        foot.addView(button(label, null, R.color.sub, click), LinearLayout.LayoutParams(-1, dp(48)))

    private fun size(bytes: Long) = if (bytes >= 1_000_000) "%.1f Mo".format(bytes / 1_000_000.0) else "${bytes / 1000} Ko"

    /** Anneau de progression réel (le pourcentage vient des octets reçus). */
    private class Ring(ctx: android.content.Context, private val pct: Int) : View(ctx) {
        private val track = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE; color = ctx.getColor(R.color.border) }
        private val arc = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE; strokeCap = Paint.Cap.ROUND; color = ctx.getColor(R.color.accent) }
        private val label = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = ctx.getColor(R.color.text); textAlign = Paint.Align.CENTER; typeface = Typeface.create("sans-serif-medium", Typeface.NORMAL) }
        override fun onDraw(canvas: Canvas) {
            val d = resources.displayMetrics.density
            track.strokeWidth = 9 * d; arc.strokeWidth = 9 * d
            val m = 6 * d
            val r = RectF(m, m, width - m, height - m)
            canvas.drawArc(r, 0f, 360f, false, track)
            canvas.drawArc(r, -90f, 360f * pct / 100f, false, arc)
            label.textSize = 26 * d
            canvas.drawText("$pct %", width / 2f, height / 2f + 9 * d, label)
        }
    }
}
