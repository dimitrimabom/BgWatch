using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BgWatch;

/// <summary>
/// Chiffrement des échanges avec l'appli Android (2.10). Une trame = longueur (4 octets, gros-boutiste),
/// nonce aléatoire (12 octets), texte chiffré AES-256-GCM, étiquette (16 octets). Le sens de la trame
/// (« pc>phone » ou « phone>pc ») est authentifié avec elle : une trame renvoyée dans l'autre sens est refusée.
/// </summary>
internal static class PhoneCrypto
{
    public const string ToPhone = "pc>phone", ToPc = "phone>pc";
    /// <summary>Taille maximale d'une trame acceptée (une notification fait moins de 1 Ko).</summary>
    public const int MaxFrame = 16 * 1024;

    public static byte[] NewKey() => RandomNumberGenerator.GetBytes(32);

    /// <summary>Trame complète, longueur comprise, prête à écrire sur la connexion.</summary>
    public static byte[] Seal(byte[] key, string direction, string json)
    {
        var plain = Encoding.UTF8.GetBytes(json);
        var frame = new byte[4 + 12 + plain.Length + 16];
        BinaryPrimitives.WriteInt32BigEndian(frame, frame.Length - 4);
        var nonce = frame.AsSpan(4, 12);
        RandomNumberGenerator.Fill(nonce);
        using var gcm = new AesGcm(key, 16);
        gcm.Encrypt(nonce, plain, frame.AsSpan(16, plain.Length), frame.AsSpan(16 + plain.Length, 16), Encoding.ASCII.GetBytes(direction));
        return frame;
    }

    /// <summary>Déchiffre le corps d'une trame (sans sa longueur) ; null si la clé, le sens ou le contenu ne vont pas.</summary>
    public static string? Open(byte[] key, string direction, ReadOnlySpan<byte> body)
    {
        if (body.Length < 12 + 16) return null;
        var plain = new byte[body.Length - 28];
        try
        {
            using var gcm = new AesGcm(key, 16);
            gcm.Decrypt(body[..12], body[12..^16], body[^16..], plain, Encoding.ASCII.GetBytes(direction));
            return Encoding.UTF8.GetString(plain);
        }
        catch (CryptographicException) { return null; }
    }
}

/// <summary>Lien d'association lu par l'appli Android dans le QR code.</summary>
internal static class PhonePairing
{
    /// <summary>Adresse stable de la dernière APK (le nom du fichier ne change pas d'une version à l'autre).</summary>
    public static string ApkUrl => $"https://github.com/{AppInfo.Repo}/releases/latest/download/BgWatch-Android.apk";

    /// <summary>Page de jumelage : elle ouvre l'appli si elle est installée, sinon propose de la télécharger.</summary>
    public const string WebPair = "https://bgwatch.vercel.app/pair";

    /// <summary>
    /// « https://bgwatch.vercel.app/pair#v=1&amp;id=…&amp;n=…&amp;p=…&amp;h=ip1,ip2&amp;k=… » (clé en base64url). Les données sont après
    /// le « # » : le navigateur ne les envoie jamais à un serveur.
    /// </summary>
    public static string Link(string pcId, string pcName, int port, IEnumerable<string> hosts, byte[] key) =>
        $"{WebPair}#v=1&id={pcId}&n={Uri.EscapeDataString(pcName)}&p={port}&h={string.Join(",", hosts)}&k={Base64Url(key)}";

    public static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string NewId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();

    /// <summary>Adresses IPv4 de ce PC sur un réseau local (cartes actives avec passerelle : Wi-Fi, Ethernet).</summary>
    public static List<(IPAddress Address, IPAddress Broadcast)> LocalAddresses()
    {
        var list = new List<(IPAddress, IPAddress, int)>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var props = ni.GetIPProperties();
                bool gateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                if (!gateway) continue; // cartes virtuelles (WSL, Hyper-V…) : pas de passerelle
                int rank = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 0 : 1;
                foreach (var u in props.UnicastAddresses)
                {
                    if (u.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(u.Address)) continue;
                    var ip = u.Address.GetAddressBytes();
                    var mask = u.IPv4Mask.GetAddressBytes();
                    var bc = new byte[4];
                    for (int i = 0; i < 4; i++) bc[i] = (byte)(ip[i] | ~mask[i]);
                    list.Add((u.Address, new IPAddress(bc), rank));
                }
            }
        }
        catch (NetworkInformationException ex) { Log.Error(ex); }
        return list.OrderBy(x => x.Item3).Select(x => (x.Item1, x.Item2)).ToList();
    }
}

/// <summary>
/// Serveur local pour l'appli Android : écoute sur le réseau local, n'accepte qu'un téléphone qui prouve connaître la clé
/// (premier message « hello » chiffré), puis lui pousse les notifications. Une balise UDP annonce le PC toutes les 5 s
/// (« BGW1 &lt;id&gt; &lt;port&gt; », sans secret) pour que le téléphone le retrouve si son adresse change.
/// Rien ne passe par Internet.
/// </summary>
internal sealed class PhoneLink : IDisposable
{
    public const int DefaultPort = 47821, BeaconPort = 47822;
    static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(10), PingEvery = TimeSpan.FromSeconds(30);

    readonly byte[] _key;
    readonly int _port;
    readonly string _pcId;
    readonly CancellationTokenSource _cts = new();
    readonly List<Client> _clients = new();
    TcpListener? _listener;
    string? _lastState;

    sealed record Client(TcpClient Tcp, NetworkStream Stream, string Name, SemaphoreSlim WriteLock, string? AppVersion)
    {
        public int Sending; // 1 pendant l'envoi de l'APK
    }

    /// <summary>Appelé quand un téléphone se connecte et qu'aucune APK n'est gardée sur ce PC (hors du fil de l'interface).</summary>
    public event Action? ApkMissing;

    /// <summary>L'APK à proposer (remplaçable par les tests).</summary>
    internal Func<PhoneApk.Kept?> ApkSource { get; set; } = PhoneApk.Current;
    internal const int ChunkBytes = 8 * 1024;

    /// <summary>Le nombre de téléphones connectés a changé (appelé hors du fil de l'interface).</summary>
    public event Action? Changed;
    public string? Error { get; private set; }

    public PhoneLink(byte[] key, int port, string pcId)
    {
        _key = key;
        _port = port;
        _pcId = pcId;
    }

    public int Port => _port;

    public IReadOnlyList<string> Connected { get { lock (_clients) return _clients.Select(c => c.Name).ToList(); } }

    public void Start()
    {
        try
        {
            _listener = new TcpListener(IPAddress.Any, _port);
            _listener.Start();
        }
        catch (SocketException ex)
        {
            Error = L.T($"Port {_port} déjà utilisé", $"Port {_port} already in use");
            Log.Info("PhoneLink : " + ex.Message);
            return;
        }
        _ = Task.Run(AcceptLoop);
        _ = Task.Run(BeaconLoop);
        _ = Task.Run(PingLoop);
    }

    async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await _listener!.AcceptTcpClientAsync(_cts.Token); }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException ex) { Log.Info("PhoneLink accept : " + ex.Message); continue; }
            _ = Task.Run(() => Serve(tcp));
        }
    }

    async Task Serve(TcpClient tcp)
    {
        Client? client = null;
        try
        {
            tcp.NoDelay = true;
            var stream = tcp.GetStream();
            using var helloCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            helloCts.CancelAfter(HelloTimeout);
            // Premier message : « hello » chiffré avec la clé. Sinon, on raccroche sans rien dire.
            var hello = await ReadFrame(stream, helloCts.Token);
            if (hello == null) return;
            using var doc = JsonDocument.Parse(hello);
            if (doc.RootElement.GetProperty("t").GetString() != "hello") return;
            string name = doc.RootElement.TryGetProperty("name", out var n) ? (n.GetString() ?? "Android") : "Android";
            string? app = doc.RootElement.TryGetProperty("app", out var av) && av.ValueKind == JsonValueKind.String ? av.GetString() : null;
            client = new Client(tcp, stream, name.Length > 40 ? name[..40] : name, new SemaphoreSlim(1, 1), app);
            await Write(client, JsonSerializer.Serialize(new { t = "welcome", pc = Environment.MachineName, v = AppInfo.VersionText }));
            lock (_clients) _clients.Add(client);
            Changed?.Invoke();
            // Le téléphone qui vient de se connecter reçoit tout de suite l'état courant (sinon il attendrait le prochain changement).
            if (_lastState is string st) await Write(client, st);
            await OfferUpdate(client, announceMissing: true);
            // Ensuite le téléphone répond aux « ping » et peut demander l'APK : on lit jusqu'à la déconnexion.
            while (!_cts.IsCancellationRequested && await ReadFrame(stream, _cts.Token) is { } msg)
            {
                if (IsType(msg, "update_get")) _ = Task.Run(() => SendApk(client));
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException) { }
        finally
        {
            if (client != null)
            {
                lock (_clients) _clients.Remove(client);
                Changed?.Invoke();
            }
            tcp.Dispose();
        }
    }

    static bool IsType(string json, string type)
    {
        try { using var d = JsonDocument.Parse(json); return d.RootElement.TryGetProperty("t", out var t) && t.GetString() == type; }
        catch (JsonException) { return false; }
    }

    /// <summary>Annonce l'APK gardée à un téléphone dont la version est plus ancienne (message « update », sans le fichier).</summary>
    async Task OfferUpdate(Client c, bool announceMissing = false)
    {
        var apk = ApkSource();
        if (apk == null) { if (announceMissing) ApkMissing?.Invoke(); return; }
        if (!PhoneApk.IsOutdated(c.AppVersion, apk)) return;
        await Write(c, JsonSerializer.Serialize(new { t = "update", v = apk.Version.ToString(3), size = apk.Size, sha = apk.Sha, notes = apk.Notes }));
    }

    /// <summary>Une nouvelle APK est arrivée sur ce PC : les téléphones connectés qui en ont besoin sont prévenus.</summary>
    public void OfferUpdateToAll()
    {
        Client[] all;
        lock (_clients) all = _clients.ToArray();
        foreach (var c in all)
            _ = Task.Run(async () => { try { await OfferUpdate(c); } catch (Exception) { c.Tcp.Dispose(); } });
    }

    /// <summary>Envoie l'APK en morceaux chiffrés ; le téléphone vérifie l'empreinte annoncée avant d'installer.</summary>
    async Task SendApk(Client c)
    {
        if (Interlocked.Exchange(ref c.Sending, 1) == 1) return;
        try
        {
            var apk = ApkSource();
            if (apk == null || !PhoneApk.IsOutdated(c.AppVersion, apk)) return;
            await using var f = File.OpenRead(apk.Path);
            var buf = new byte[ChunkBytes];
            long offset = 0;
            int n;
            while ((n = await f.ReadAsync(buf, _cts.Token)) > 0)
            {
                await Write(c, JsonSerializer.Serialize(new { t = "chunk", o = offset, d = Convert.ToBase64String(buf, 0, n) }));
                offset += n;
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { c.Tcp.Dispose(); }
        finally { Interlocked.Exchange(ref c.Sending, 0); }
    }

    /// <summary>Lit une trame et la déchiffre ; null à la fermeture ou si elle n'est pas valable.</summary>
    async Task<string?> ReadFrame(NetworkStream s, CancellationToken ct)
    {
        var len = new byte[4];
        if (!await ReadExactly(s, len, ct)) return null;
        int n = BinaryPrimitives.ReadInt32BigEndian(len);
        if (n < 28 || n > PhoneCrypto.MaxFrame) return null;
        var body = new byte[n];
        if (!await ReadExactly(s, body, ct)) return null;
        return PhoneCrypto.Open(_key, PhoneCrypto.ToPc, body);
    }

    static async Task<bool> ReadExactly(NetworkStream s, byte[] buf, CancellationToken ct)
    {
        try { await s.ReadExactlyAsync(buf, ct); return true; }
        catch (EndOfStreamException) { return false; }
    }

    async Task Write(Client c, string json)
    {
        var frame = PhoneCrypto.Seal(_key, PhoneCrypto.ToPhone, json);
        await c.WriteLock.WaitAsync(_cts.Token);
        try
        {
            using var t = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            t.CancelAfter(TimeSpan.FromSeconds(10));
            await c.Stream.WriteAsync(frame, t.Token);
        }
        finally { c.WriteLock.Release(); }
    }

    async Task Broadcast(string json)
    {
        Client[] all;
        lock (_clients) all = _clients.ToArray();
        foreach (var c in all)
        {
            try { await Write(c, json); }
            catch (Exception) { c.Tcp.Dispose(); } // la boucle de lecture la retirera
        }
    }

    /// <summary>Envoie une notification à tous les téléphones connectés ; renvoie leur nombre.</summary>
    public int Send(string title, string text, bool failed)
    {
        int count;
        lock (_clients) count = _clients.Count;
        if (count == 0) return 0;
        string json = JsonSerializer.Serialize(new { t = "notify", title = Clip(title, 120), text = Clip(text, 300), failed });
        _ = Task.Run(() => Broadcast(json));
        return count;
    }

    /// <summary>
    /// État en direct (tâches, réponses attendues, quotas) : envoyé à tous les téléphones connectés et gardé pour ceux qui se
    /// connecteront ensuite. Null : plus rien à montrer (le téléphone vide son écran).
    /// </summary>
    public void SetState(string? json)
    {
        _lastState = json;
        if (json == null) return;
        lock (_clients) if (_clients.Count == 0) return;
        _ = Task.Run(() => Broadcast(json));
    }

    static string Clip(string s, int n) => s.Length > n ? s[..(n - 1)] + "…" : s;

    async Task PingLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            try { await Task.Delay(PingEvery, _cts.Token); } catch (OperationCanceledException) { return; }
            await Broadcast("{\"t\":\"ping\"}");
        }
    }

    async Task BeaconLoop()
    {
        using var udp = new UdpClient { EnableBroadcast = true };
        var msg = Encoding.ASCII.GetBytes($"BGW1 {_pcId} {_port}");
        while (!_cts.IsCancellationRequested)
        {
            foreach (var (_, bc) in PhonePairing.LocalAddresses())
            {
                try { await udp.SendAsync(msg, new IPEndPoint(bc, BeaconPort), _cts.Token); }
                catch (OperationCanceledException) { return; }
                catch (SocketException) { }
            }
            try { await Task.Delay(TimeSpan.FromSeconds(5), _cts.Token); } catch (OperationCanceledException) { return; }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener?.Stop(); } catch { }
        lock (_clients) foreach (var c in _clients) c.Tcp.Dispose();
    }
}
