using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace BgWatch.Tests;

public class PhoneApkTests
{
    static string NewDir() => Path.Combine(Path.GetTempPath(), "bgw-tests-apk-" + Guid.NewGuid().ToString("N"));

    static PhoneApk.Kept Fake(string version, byte[] bytes)
    {
        var dir = NewDir();
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "a.apk");
        File.WriteAllBytes(path, bytes);
        return new PhoneApk.Kept(Version.Parse(version), path, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), bytes.Length, "Nouveautés");
    }

    [Theory]
    [InlineData("2.21.0", true)]
    [InlineData("2.20.2", true)]
    [InlineData("2.22.0", false)]
    [InlineData("2.23.0", false)]
    [InlineData("?", false)]
    [InlineData(null, false)]
    public void A_phone_is_outdated_only_with_a_known_older_version(string? phone, bool outdated) =>
        Assert.Equal(outdated, PhoneApk.IsOutdated(phone, Fake("2.22.0", [1])));

    [Fact]
    public void The_newest_kept_apk_is_found_with_its_checksum()
    {
        var old = PhoneApk.DirOverride;
        PhoneApk.DirOverride = NewDir();
        try
        {
            Assert.Null(PhoneApk.Current());
            Directory.CreateDirectory(PhoneApk.Dir);
            File.WriteAllBytes(Path.Combine(PhoneApk.Dir, "BgWatch-Android-2.21.0.apk"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(PhoneApk.Dir, "BgWatch-Android-2.22.0.apk"), [4, 5, 6, 7]);
            File.WriteAllText(Path.Combine(PhoneApk.Dir, "BgWatch-Android-2.22.0.txt"), "Mise à jour reçue depuis le PC");
            var k = PhoneApk.Current()!;
            Assert.Equal(new Version(2, 22, 0), k.Version);
            Assert.Equal(4, k.Size);
            Assert.Equal(Convert.ToHexString(SHA256.HashData([4, 5, 6, 7])).ToLowerInvariant(), k.Sha);
            Assert.Equal("Mise à jour reçue depuis le PC", k.Notes);
        }
        finally { PhoneApk.DirOverride = old; }
    }

    static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    static async Task<JsonDocument> Read(NetworkStream s, byte[] key)
    {
        var len = new byte[4];
        await s.ReadExactlyAsync(len).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        var body = new byte[System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(len)];
        await s.ReadExactlyAsync(body).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        return JsonDocument.Parse(PhoneCrypto.Open(key, PhoneCrypto.ToPhone, body)!);
    }

    static async Task<(TcpClient, NetworkStream)> Connect(int port, byte[] key, string appVersion)
    {
        var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        var s = tcp.GetStream();
        await s.WriteAsync(PhoneCrypto.Seal(key, PhoneCrypto.ToPc, $"{{\"t\":\"hello\",\"v\":1,\"name\":\"Pixel 7\",\"app\":\"{appVersion}\"}}"));
        using var welcome = await Read(s, key);
        Assert.Equal("welcome", welcome.RootElement.GetProperty("t").GetString());
        return (tcp, s);
    }

    [Fact]
    public async Task An_older_phone_is_offered_the_update_and_receives_the_exact_file()
    {
        var key = PhoneCrypto.NewKey();
        var bytes = RandomNumberGenerator.GetBytes(PhoneLink.ChunkBytes * 3 + 123); // plusieurs morceaux, le dernier plus court
        var apk = Fake("2.22.0", bytes);
        using var link = new PhoneLink(key, FreePort(), "test") { ApkSource = () => apk };
        link.Start();
        var (tcp, s) = await Connect(link.Port, key, "2.21.0");
        using var _ = tcp;

        using var offer = await Read(s, key);
        Assert.Equal("update", offer.RootElement.GetProperty("t").GetString());
        Assert.Equal("2.22.0", offer.RootElement.GetProperty("v").GetString());
        Assert.Equal(bytes.Length, offer.RootElement.GetProperty("size").GetInt64());
        Assert.Equal(apk.Sha, offer.RootElement.GetProperty("sha").GetString());
        Assert.Equal("Nouveautés", offer.RootElement.GetProperty("notes").GetString());

        await s.WriteAsync(PhoneCrypto.Seal(key, PhoneCrypto.ToPc, "{\"t\":\"update_get\"}"));
        var got = new MemoryStream();
        while (got.Length < bytes.Length)
        {
            using var chunk = await Read(s, key);
            Assert.Equal("chunk", chunk.RootElement.GetProperty("t").GetString());
            Assert.Equal(got.Length, chunk.RootElement.GetProperty("o").GetInt64());
            got.Write(Convert.FromBase64String(chunk.RootElement.GetProperty("d").GetString()!));
        }
        Assert.Equal(bytes, got.ToArray());
    }

    [Fact]
    public async Task A_phone_already_up_to_date_is_offered_nothing()
    {
        var key = PhoneCrypto.NewKey();
        using var link = new PhoneLink(key, FreePort(), "test") { ApkSource = () => Fake("2.22.0", [1, 2, 3]) };
        link.Start();
        var (tcp, s) = await Connect(link.Port, key, "2.22.0");
        using var _ = tcp;
        link.SetState("{\"t\":\"state\",\"n\":1}");
        using var next = await Read(s, key);
        Assert.Equal("state", next.RootElement.GetProperty("t").GetString()); // pas de « update » avant
        // Même en le demandant, rien n'est envoyé.
        await s.WriteAsync(PhoneCrypto.Seal(key, PhoneCrypto.ToPc, "{\"t\":\"update_get\"}"));
        link.SetState("{\"t\":\"state\",\"n\":2}");
        using var after = await Read(s, key);
        Assert.Equal(2, after.RootElement.GetProperty("n").GetInt32());
    }

    [Fact]
    public async Task A_new_apk_is_offered_to_phones_already_connected_and_missing_apk_is_reported()
    {
        var key = PhoneCrypto.NewKey();
        PhoneApk.Kept? kept = null;
        using var link = new PhoneLink(key, FreePort(), "test") { ApkSource = () => kept };
        var missing = new TaskCompletionSource();
        link.ApkMissing += () => missing.TrySetResult();
        link.Start();
        var (tcp, s) = await Connect(link.Port, key, "2.21.0");
        using var _ = tcp;
        await missing.Task.WaitAsync(TimeSpan.FromSeconds(5)); // aucune APK gardée : le PC va la chercher

        kept = Fake("2.22.0", [9, 9, 9]);
        link.OfferUpdateToAll();
        using var offer = await Read(s, key);
        Assert.Equal("update", offer.RootElement.GetProperty("t").GetString());
        Assert.Equal(3, offer.RootElement.GetProperty("size").GetInt64());
    }
}
