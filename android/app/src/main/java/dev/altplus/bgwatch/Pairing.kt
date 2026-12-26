package dev.altplus.bgwatch

import android.content.Context
import android.net.Uri
import android.util.Base64

/** Ce que le QR code de BgWatch donne : le PC (identifiant, nom), son port, ses adresses connues et la clé partagée. */
data class Pairing(val id: String, val name: String, val port: Int, val hosts: List<String>, val key: ByteArray) {

    companion object {
        private const val PREFS = "pairing"

        /** Lien du QR code unique : les mêmes données que « bgwatch:// », placées après le « # » (jamais envoyées à un serveur). */
        const val WEB_PAIR = "https://bgwatch.vercel.app/pair"

        /**
         * « https://bgwatch.vercel.app/pair#v=1&id=…&n=…&p=…&h=ip1,ip2&k=… » (QR code unique)
         * ou « bgwatch://pair?v=1&… » (ancien lien) ; null si ce n'est pas un lien valable.
         */
        fun parse(text: String?): Pairing? {
            var uri = runCatching { Uri.parse(text?.trim() ?: return null) }.getOrNull() ?: return null
            if (uri.scheme == "https" && uri.host == "bgwatch.vercel.app" && uri.path == "/pair") {
                // Les données sont dans le fragment : on les relit comme une chaîne de paramètres.
                uri = Uri.parse("bgwatch://pair?" + (uri.encodedFragment ?: return null))
            }
            if (uri.scheme != "bgwatch" || uri.host != "pair" || uri.getQueryParameter("v") != "1") return null
            val id = uri.getQueryParameter("id")?.takeIf { it.matches(Regex("[0-9a-f]{4,32}")) } ?: return null
            val port = uri.getQueryParameter("p")?.toIntOrNull()?.takeIf { it in 1..65535 } ?: return null
            val key = runCatching { Base64.decode(uri.getQueryParameter("k"), Base64.URL_SAFE or Base64.NO_PADDING or Base64.NO_WRAP) }
                .getOrNull()?.takeIf { it.size == 32 } ?: return null
            val hosts = uri.getQueryParameter("h").orEmpty().split(',').map { it.trim() }
                .filter { it.matches(Regex("\\d{1,3}(\\.\\d{1,3}){3}")) }
            val name = uri.getQueryParameter("n")?.take(40)?.ifBlank { null } ?: "PC"
            return Pairing(id, name, port, hosts, key)
        }

        fun load(ctx: Context): Pairing? {
            val p = ctx.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
            val key = p.getString("key", null) ?: return null
            return Pairing(
                p.getString("id", "") ?: "", p.getString("name", "PC") ?: "PC", p.getInt("port", 47821),
                (p.getString("hosts", "") ?: "").split(',').filter { it.isNotBlank() },
                Base64.decode(key, Base64.NO_WRAP),
            )
        }

        fun clear(ctx: Context) = ctx.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().clear().apply()
    }

    fun save(ctx: Context) = ctx.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit()
        .putString("id", id).putString("name", name).putInt("port", port)
        .putString("hosts", hosts.joinToString(",")).putString("key", Base64.encodeToString(key, Base64.NO_WRAP))
        .apply()

    /** Garde en tête l'adresse qui a marché (le PC peut en changer : la balise du Wi-Fi la retrouvera). */
    fun withFirstHost(host: String) = copy(hosts = listOf(host) + hosts.filter { it != host })
}
