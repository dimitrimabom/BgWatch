package dev.altplus.bgwatch

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.net.wifi.WifiManager
import android.os.Build
import android.os.IBinder
import android.provider.Settings
import org.json.JSONObject
import java.io.BufferedInputStream
import java.io.DataInputStream
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetSocketAddress
import java.net.Socket
import java.net.SocketTimeoutException

/**
 * Reste connecté au PC associé tant que le téléphone est sur le Wi-Fi, et affiche ses notifications.
 * Service au premier plan (Android l'exige pour garder une connexion) avec une notification discrète.
 */
class LinkService : Service() {

    companion object {
        const val CH_TASKS = "tasks"
        const val CH_STATUS = "status"
        private const val ID_STATUS = 1
        private const val BEACON_PORT = 47822
        private val DELAYS = longArrayOf(2_000, 5_000, 10_000, 20_000, 30_000)

        fun start(ctx: Context) {
            if (Pairing.load(ctx) == null) return
            ctx.startForegroundService(Intent(ctx, LinkService::class.java))
        }

        fun stop(ctx: Context) = ctx.stopService(Intent(ctx, LinkService::class.java))

        private class Link(val out: java.io.OutputStream, val key: ByteArray)
        @Volatile private var link: Link? = null
        private val writeLock = Any()

        /** Envoie un message au PC depuis n'importe quel fil (hors fil principal : l'envoi se fait dans un fil à part). */
        fun sendToPc(json: String): Boolean {
            val l = link ?: return false
            Thread { runCatching { synchronized(writeLock) { Crypto.write(l.out, l.key, json) } } }.start()
            return true
        }

        fun createChannels(ctx: Context) {
            val nm = ctx.getSystemService(NotificationManager::class.java)
            nm.createNotificationChannel(NotificationChannel(CH_TASKS, ctx.getString(R.string.channel_tasks), NotificationManager.IMPORTANCE_HIGH))
            nm.createNotificationChannel(NotificationChannel(CH_STATUS, ctx.getString(R.string.channel_status), NotificationManager.IMPORTANCE_MIN).apply {
                setShowBadge(false)
            })
        }
    }

    @Volatile private var running = false
    @Volatile private var socket: Socket? = null
    @Volatile private var wifi: Network? = null
    @Volatile private var beaconHost: String? = null
    private val wake = Object()
    private var nextId = 100
    private var mainThread: Thread? = null
    private var beaconThread: Thread? = null
    private var beaconSocket: DatagramSocket? = null
    private var multicastLock: WifiManager.MulticastLock? = null
    private lateinit var cm: ConnectivityManager

    private val netCallback = object : ConnectivityManager.NetworkCallback() {
        override fun onAvailable(network: Network) { wifi = network; wakeUp() }
        override fun onLost(network: Network) {
            if (wifi == network) { wifi = null; runCatching { socket?.close() } }
        }
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        createChannels(this)
        cm = getSystemService(ConnectivityManager::class.java)
        val p = Pairing.load(this)
        showStatus(if (p == null) Status.State.Unpaired else Status.State.Searching, p?.name ?: "")
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (Pairing.load(this) == null) { stopSelf(); return START_NOT_STICKY }
        if (!running) {
            running = true
            wifi = currentWifi()
            cm.registerNetworkCallback(
                NetworkRequest.Builder().addTransportType(NetworkCapabilities.TRANSPORT_WIFI).build(), netCallback)
            beaconThread = Thread(::beaconLoop, "bgwatch-beacon").apply { isDaemon = true; start() }
            mainThread = Thread(::connectLoop, "bgwatch-link").apply { isDaemon = true; start() }
        } else wakeUp()
        return START_STICKY
    }

    override fun onDestroy() {
        running = false
        runCatching { cm.unregisterNetworkCallback(netCallback) }
        runCatching { socket?.close() }
        runCatching { beaconSocket?.close() }
        runCatching { multicastLock?.release() }
        mainThread?.interrupt()
        Status.set(if (Pairing.load(this) == null) Status.State.Unpaired else Status.State.Searching, Pairing.load(this)?.name ?: "")
        super.onDestroy()
    }

    private var woken = false

    /** Réveille la boucle ; un réveil arrivé avant l'attente n'est pas perdu. */
    private fun wakeUp() = synchronized(wake) { woken = true; wake.notifyAll() }

    private fun pause(ms: Long) = synchronized(wake) {
        if (!woken) runCatching { wake.wait(ms) }
        woken = false
    }

    /** Le Wi-Fi déjà connecté au démarrage (le rappel du système peut arriver après le premier tour de boucle). */
    @Suppress("DEPRECATION")
    private fun currentWifi(): Network? = cm.allNetworks.firstOrNull {
        cm.getNetworkCapabilities(it)?.let { c ->
            c.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) && c.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
        } == true
    }

    // ── Connexion ──────────────────────────────────────────────────────────────────────────────────

    private fun connectLoop() {
        var attempt = 0
        while (running) {
            val p = Pairing.load(this) ?: break
            val net = wifi
            if (net == null) {
                showStatus(Status.State.NoWifi, p.name)
                pause(60_000)
                continue
            }
            showStatus(Status.State.Searching, p.name)
            val hosts = (listOfNotNull(beaconHost) + p.hosts).distinct()
            var wasConnected = false
            for (host in hosts) {
                if (!running) return
                wasConnected = session(p, host, net)
                if (wasConnected) break
            }
            if (wasConnected) attempt = 0
            pause(DELAYS[minOf(attempt++, DELAYS.size - 1)])
        }
    }

    /** Une connexion complète à une adresse ; vrai si le PC l'a acceptée (même si elle s'est coupée ensuite). */
    private fun session(p: Pairing, host: String, net: Network): Boolean {
        var accepted = false
        try {
            Socket().use { s ->
                net.bindSocket(s) // passer par le Wi-Fi même si les données mobiles sont le réseau par défaut
                s.connect(InetSocketAddress(host, p.port), 3_000)
                s.tcpNoDelay = true
                s.keepAlive = true
                s.soTimeout = 10_000
                socket = s
                val out = s.getOutputStream()
                val input = DataInputStream(BufferedInputStream(s.getInputStream()))
                Crypto.write(out, p.key, JSONObject()
                    .put("t", "hello").put("v", 1).put("name", deviceName()).put("app", appVersion()).toString())
                val welcome = Crypto.read(input, p.key)?.let { JSONObject(it) } ?: return false
                if (welcome.optString("t") != "welcome") return false
                accepted = true
                link = Link(out, p.key)
                if (p.hosts.firstOrNull() != host) p.withFirstHost(host).save(this)
                val pcName = welcome.optString("pc").ifBlank { p.name }
                showStatus(Status.State.Connected, pcName)
                s.soTimeout = 75_000 // le PC envoie un « ping » toutes les 30 s
                while (running) {
                    val msg = Crypto.read(input, p.key)?.let { JSONObject(it) } ?: break
                    when (msg.optString("t")) {
                        "ping" -> synchronized(writeLock) { Crypto.write(out, p.key, "{\"t\":\"pong\"}") }
                        "notify" -> notifyTask(msg.optString("title"), msg.optString("text"), msg.optBoolean("failed"))
                        "state" -> Live.update(msg)
                        "update" -> if (AppUpdate.onOffer(applicationContext, msg)) notifyUpdate(msg.optString("v"))
                        "chunk" -> AppUpdate.onChunk(applicationContext, msg)
                    }
                }
            }
        } catch (_: SocketTimeoutException) {
        } catch (_: Exception) {
        } finally {
            socket = null
            link = null
            Live.clear()
            AppUpdate.onLinkLost()
        }
        return accepted
    }

    private fun beaconLoop() {
        try {
            val wm = applicationContext.getSystemService(WifiManager::class.java)
            multicastLock = wm.createMulticastLock("bgwatch").apply { setReferenceCounted(false); acquire() }
            DatagramSocket(null).use { ds ->
                beaconSocket = ds
                ds.reuseAddress = true
                ds.broadcast = true
                ds.bind(InetSocketAddress(BEACON_PORT))
                val buf = ByteArray(128)
                while (running) {
                    val pkt = DatagramPacket(buf, buf.size)
                    ds.receive(pkt)
                    val parts = String(pkt.data, 0, pkt.length, Charsets.US_ASCII).split(' ')
                    val p = Pairing.load(this) ?: continue
                    if (parts.size == 3 && parts[0] == "BGW1" && parts[1] == p.id) {
                        val host = pkt.address.hostAddress ?: continue
                        if (host != beaconHost) {
                            beaconHost = host
                            if (socket == null) wakeUp()
                        }
                    }
                }
            }
        } catch (_: Exception) {
        }
    }

    // ── Notifications ──────────────────────────────────────────────────────────────────────────────

    private fun openApp(): PendingIntent = PendingIntent.getActivity(
        this, 0, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)

    private fun showStatus(state: Status.State, name: String) {
        Status.set(state, name)
        val text = when (state) {
            Status.State.Connected -> getString(R.string.status_connected, name)
            Status.State.NoWifi -> getString(R.string.status_no_wifi, name)
            else -> getString(R.string.status_searching, name)
        }
        val n = Notification.Builder(this, CH_STATUS)
            .setSmallIcon(R.drawable.ic_notify)
            .setContentTitle(text)
            .setOngoing(true)
            .setContentIntent(openApp())
            .build()
        if (Build.VERSION.SDK_INT >= 34) startForeground(ID_STATUS, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_REMOTE_MESSAGING)
        else startForeground(ID_STATUS, n)
    }

    private fun notifyTask(title: String, text: String, failed: Boolean) {
        val n = Notification.Builder(this, CH_TASKS)
            .setSmallIcon(R.drawable.ic_notify)
            .setColor(getColor(if (failed) R.color.err else R.color.accent))
            .setContentTitle(title.take(120))
            .setContentText(text.take(300))
            .setStyle(Notification.BigTextStyle().bigText(text.take(300)))
            .setAutoCancel(true)
            .setCategory(Notification.CATEGORY_STATUS)
            .setContentIntent(openApp())
            .build()
        runCatching { getSystemService(NotificationManager::class.java).notify(nextId++, n) }
    }

    /** Une version plus récente est disponible sur le PC : la notification ouvre l'écran de mise à jour. */
    private fun notifyUpdate(version: String) {
        val open = PendingIntent.getActivity(this, 1, Intent(this, UpdateActivity::class.java),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        val n = Notification.Builder(this, CH_TASKS)
            .setSmallIcon(R.drawable.ic_notify)
            .setColor(getColor(R.color.accent))
            .setContentTitle(getString(R.string.upd_notif_title, version))
            .setContentText(getString(R.string.upd_notif_text))
            .setAutoCancel(true)
            .setCategory(Notification.CATEGORY_STATUS)
            .setContentIntent(open)
            .build()
        runCatching { getSystemService(NotificationManager::class.java).notify(2, n) }
    }

    private fun deviceName(): String =
        (Settings.Global.getString(contentResolver, Settings.Global.DEVICE_NAME) ?: Build.MODEL).take(40)

    private fun appVersion(): String =
        runCatching { packageManager.getPackageInfo(packageName, 0).versionName }.getOrNull() ?: "?"
}
