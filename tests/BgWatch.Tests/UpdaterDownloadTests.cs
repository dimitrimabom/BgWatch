using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using BgWatch;
using Xunit;

namespace BgWatch.Tests;

/// <summary>
/// Ce test mesure le temps (une connexion « bloquée » au bout de quelques secondes) : il tourne seul, après les autres.
/// En parallèle, le runner Windows de GitHub, très chargé, pouvait mettre plus d'une seconde à servir la première
/// requête : le client abandonnait avant d'avoir reçu un octet, repartait de zéro sans en-tête Range, et le test échouait
/// (« Expected: bytes=100000- / Actual: null »), une fois sur quelques exécutions.
/// </summary>
[CollectionDefinition("updater", DisableParallelization = true)]
public class UpdaterCollection { }

/// <summary>
/// Le téléchargement de mise à jour doit survivre à une connexion qui se bloque en plein milieu
/// (constaté en vrai : GitHub qui n'envoie plus rien après 2,7 Mo).
/// Un petit serveur HTTP local simule ce blocage.
/// </summary>
[Collection("updater")]
public class UpdaterDownloadTests : IDisposable
{
    readonly byte[] _payload = RandomNumberGenerator.GetBytes(300_000);
    readonly HttpListener _http = new();
    readonly string _url;
    readonly string _file = Path.Combine(Path.GetTempPath(), "bgwatch-dl-test-" + Guid.NewGuid().ToString("N"));
    int _requests;
    readonly List<string?> _ranges = new();

    public UpdaterDownloadTests()
    {
        int port;
        using (var l = new TcpListener(IPAddress.Loopback, 0)) { l.Start(); port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); }
        _url = $"http://127.0.0.1:{port}/setup.exe";
        _http.Prefixes.Add($"http://127.0.0.1:{port}/");
        _http.Start();
        Updater.StallTimeout = TimeSpan.FromSeconds(3); // marge pour un runner lent : 1 s ne suffisait pas toujours
        Updater.RetryPause = TimeSpan.FromMilliseconds(50);
    }

    public void Dispose()
    {
        Updater.StallTimeout = TimeSpan.FromSeconds(30);
        Updater.RetryPause = TimeSpan.FromSeconds(2);
        _http.Close();
        try { File.Delete(_file); } catch { }
    }

    /// <summary>1re requête : envoie le début puis se bloque. Requêtes suivantes : honorent l'en-tête Range.</summary>
    async Task ServeAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _http.GetContextAsync(); } catch { return; }
            int n = Interlocked.Increment(ref _requests);
            string? range = ctx.Request.Headers["Range"];
            lock (_ranges) _ranges.Add(range);
            _ = Task.Run(async () =>
            {
                try
                {
                    int from = range != null ? int.Parse(range.Replace("bytes=", "").TrimEnd('-')) : 0;
                    ctx.Response.StatusCode = from > 0 ? 206 : 200;
                    ctx.Response.ContentLength64 = _payload.Length - from;
                    var output = ctx.Response.OutputStream;
                    if (n == 1)
                    {
                        await output.WriteAsync(_payload.AsMemory(0, 100_000));
                        await output.FlushAsync();
                        await Task.Delay(Timeout.Infinite, stop); // blocage : plus rien n'arrive
                    }
                    await output.WriteAsync(_payload.AsMemory(from));
                    ctx.Response.Close();
                }
                catch { try { ctx.Response.Abort(); } catch { } }
            });
        }
    }

    [Fact]
    public async Task Stalled_download_resumes_and_completes_intact()
    {
        using var stop = new CancellationTokenSource();
        var server = ServeAsync(stop.Token);
        var retries = new List<int>();

        await Updater.DownloadFileAsync(_url, _file, retrying: (n, _) => retries.Add(n));
        stop.Cancel();

        Assert.Equal(_payload, await File.ReadAllBytesAsync(_file)); // fichier complet et identique
        Assert.Equal([2], retries);                                  // un seul nouvel essai
        Assert.Null(_ranges[0]);
        Assert.Equal("bytes=100000-", _ranges[1]);                   // reprise, pas tout depuis le début
    }
}
