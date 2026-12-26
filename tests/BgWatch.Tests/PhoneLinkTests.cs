using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Xunit;

namespace BgWatch.Tests;

public class PhoneLinkTests
{
    [Fact]
    public void A_frame_opens_only_with_the_same_key_and_direction()
    {
        var key = PhoneCrypto.NewKey();
        var frame = PhoneCrypto.Seal(key, PhoneCrypto.ToPhone, "{\"t\":\"notify\",\"title\":\"Échec : npm test\"}");
        Assert.Equal(frame.Length - 4, BinaryPrimitives.ReadInt32BigEndian(frame));
        var body = frame.AsSpan(4).ToArray();
        Assert.Equal("{\"t\":\"notify\",\"title\":\"Échec : npm test\"}", PhoneCrypto.Open(key, PhoneCrypto.ToPhone, body));
        Assert.Null(PhoneCrypto.Open(key, PhoneCrypto.ToPc, body));                // renvoyée dans l'autre sens
        Assert.Null(PhoneCrypto.Open(PhoneCrypto.NewKey(), PhoneCrypto.ToPhone, body)); // autre clé
        body[20] ^= 1;
        Assert.Null(PhoneCrypto.Open(key, PhoneCrypto.ToPhone, body));             // modifiée
        Assert.Null(PhoneCrypto.Open(key, PhoneCrypto.ToPhone, new byte[10]));
    }

    [Fact]
    public void Two_frames_of_the_same_text_differ() // nonce aléatoire
    {
        var key = PhoneCrypto.NewKey();
        Assert.NotEqual(PhoneCrypto.Seal(key, PhoneCrypto.ToPhone, "x"), PhoneCrypto.Seal(key, PhoneCrypto.ToPhone, "x"));
    }

    [Fact]
    public void Pairing_link_carries_port_hosts_and_a_url_safe_key()
    {
        var key = Enumerable.Range(0, 32).Select(i => (byte)(i * 8 + 3)).ToArray();
        var link = PhonePairing.Link("a1b2c3", "PC de Rina", 47821, ["192.168.1.20", "10.0.0.5"], key);
        Assert.StartsWith("https://bgwatch.vercel.app/pair#v=1&id=a1b2c3&n=PC%20de%20Rina&p=47821&h=192.168.1.20,10.0.0.5&k=", link);
        var k = link[(link.IndexOf("&k=") + 3)..];
        Assert.DoesNotContain('+', k); Assert.DoesNotContain('/', k); Assert.DoesNotContain('=', k);
        var b64 = k.Replace('-', '+').Replace('_', '/');
        Assert.Equal(key, Convert.FromBase64String(b64 + new string('=', (4 - b64.Length % 4) % 4)));
    }

    static async Task<string?> Read(NetworkStream s, byte[] key)
    {
        var len = new byte[4];
        await s.ReadExactlyAsync(len);
        var body = new byte[BinaryPrimitives.ReadInt32BigEndian(len)];
        await s.ReadExactlyAsync(body);
        return PhoneCrypto.Open(key, PhoneCrypto.ToPhone, body);
    }

    static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    [Fact]
    public async Task A_phone_with_the_key_is_welcomed_and_receives_notifications()
    {
        var key = PhoneCrypto.NewKey();
        int port = FreePort();
        using var link = new PhoneLink(key, port, "test");
        var connected = new TaskCompletionSource();
        link.Changed += () => { if (link.Connected.Count > 0) connected.TrySetResult(); };
        link.Start();

        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        var s = tcp.GetStream();
        await s.WriteAsync(PhoneCrypto.Seal(key, PhoneCrypto.ToPc, "{\"t\":\"hello\",\"v\":1,\"name\":\"Pixel 7\"}"));
        using var welcome = JsonDocument.Parse((await Read(s, key))!);
        Assert.Equal("welcome", welcome.RootElement.GetProperty("t").GetString());
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["Pixel 7"], link.Connected);

        Assert.Equal(1, link.Send("Échec : npm test", "échec (code 1)", true));
        using var note = JsonDocument.Parse((await Read(s, key))!);
        Assert.Equal("notify", note.RootElement.GetProperty("t").GetString());
        Assert.Equal("Échec : npm test", note.RootElement.GetProperty("title").GetString());
        Assert.True(note.RootElement.GetProperty("failed").GetBoolean());
    }

    [Fact]
    public async Task A_phone_gets_the_current_state_on_connect_and_every_change_after()
    {
        var key = PhoneCrypto.NewKey();
        int port = FreePort();
        using var link = new PhoneLink(key, port, "test");
        link.Start();
        link.SetState("{\"t\":\"state\",\"n\":1}"); // avant toute connexion : gardé pour le premier téléphone

        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        var s = tcp.GetStream();
        await s.WriteAsync(PhoneCrypto.Seal(key, PhoneCrypto.ToPc, "{\"t\":\"hello\",\"v\":1,\"name\":\"Pixel 7\"}"));
        Assert.Equal("welcome", JsonDocument.Parse((await Read(s, key))!).RootElement.GetProperty("t").GetString());
        using var first = JsonDocument.Parse((await Read(s, key))!);
        Assert.Equal(1, first.RootElement.GetProperty("n").GetInt32());

        link.SetState("{\"t\":\"state\",\"n\":2}");
        using var second = JsonDocument.Parse((await Read(s, key))!);
        Assert.Equal(2, second.RootElement.GetProperty("n").GetInt32());
    }

    [Fact]
    public async Task A_phone_without_the_key_is_dropped()
    {
        int port = FreePort();
        using var link = new PhoneLink(PhoneCrypto.NewKey(), port, "test");
        link.Start();
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        var s = tcp.GetStream();
        await s.WriteAsync(PhoneCrypto.Seal(PhoneCrypto.NewKey(), PhoneCrypto.ToPc, "{\"t\":\"hello\"}"));
        var buf = new byte[4];
        int n = await s.ReadAsync(buf).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, n); // connexion fermée sans réponse
        Assert.Empty(link.Connected);
        Assert.Equal(0, link.Send("x", "y", false));
    }
}
