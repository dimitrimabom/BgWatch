using BgWatch;
using Xunit;

namespace BgWatch.Tests;

[Collection("history")]
public class SecretsTests
{
    const string S = "Zz9SecretValue123";   // valeur factice

    [Theory]
    [InlineData("git clone https://me:" + S + "@github.com/a/b.git")]
    [InlineData("git clone https://ghp_" + S + "abcdef@github.com/a/b")]
    [InlineData("curl -H \"Authorization: Bearer " + S + "\" https://api.example.com")]
    [InlineData("curl -H 'X-Api-Key: " + S + "' https://api.example.com")]
    [InlineData("curl -u admin:" + S + " https://example.com")]
    [InlineData("curl \"https://example.com/x?access_token=" + S + "&n=2\"")]
    [InlineData("$env:GITHUB_TOKEN = '" + S + "'; gh release list")]
    [InlineData("set API_KEY=" + S)]
    [InlineData("PGPASSWORD=" + S + " psql -h localhost")]
    [InlineData("docker login -u me -p " + S)]
    [InlineData("sshpass -p " + S + " ssh me@host")]
    [InlineData("mysql -u root -p" + S + " base")]
    [InlineData("tool --password " + S)]
    [InlineData("tool --api-key=" + S)]
    [InlineData("Connect-Thing -Token \"" + S + "\"")]
    [InlineData("ConvertTo-SecureString \"" + S + "\" -AsPlainText -Force")]
    [InlineData("sqlcmd \"Server=x;User Id=sa;Pwd=" + S + ";\"")]
    [InlineData("echo sk-ant-" + S)]
    public void Secrets_are_masked(string command)
    {
        var red = Secrets.Redact(command);
        Assert.DoesNotContain(S, red);
        Assert.Contains(Secrets.Mask, red);
        Assert.Equal(red, Secrets.Redact(red)); // repasser ne change plus rien
    }

    [Theory]
    [InlineData("git clone https://github.com/dimitrimabom/BgWatch.git")]
    [InlineData("git clone git@github.com:a/b.git")]
    [InlineData("python -u C:\\Users\\me\\app.py")]
    [InlineData("git push -u origin main:main")]
    [InlineData("docker run -u 1000:1000 alpine")]
    [InlineData("npm install jsonwebtoken")]
    [InlineData("pip install python-secrets-manager tokenizers==0.19")]
    [InlineData("docker run -p 8080:80 nginx")]
    [InlineData("docker login --password-stdin -u me")]
    [InlineData("flutter build apk --release")]
    [InlineData("gh auth token")]
    [InlineData("$env:GITHUB_TOKEN = $secret")]
    [InlineData("tool --token %MY_TOKEN%")]
    [InlineData("mkdir -p src/tokens")]
    [InlineData("ssh -p 22 me@host")]
    [InlineData("Receiving objects: 45% (1234/2742), 12.30 MiB | 4.10 MiB/s")]
    [InlineData("python train.py --max-tokens 4096")]
    public void Ordinary_commands_are_untouched(string command) => Assert.Equal(command, Secrets.Redact(command));

    [Fact]
    public void A_whole_task_is_masked_and_old_history_is_cleaned()
    {
        var job = new JobSnapshot
        {
            Key = "k", Title = "tool --password " + S, CommandLine = "tool --password " + S, ExeName = "tool", ShellName = "PowerShell",
            StartedAt = DateTime.Now.AddMinutes(-1), EndedAt = DateTime.Now, ExitCode = 1, State = JobState.Failed,
            LastLines = ["error: token=" + S + " refused"],
        };
        var old = HistoryStore.Dir;
        var tmp = Path.Combine(Path.GetTempPath(), "bgwatch-sec-" + Guid.NewGuid().ToString("N"));
        HistoryStore.Dir = tmp;
        try
        {
            HistoryStore.Save([job]); // comme l'écrivait une version précédente
            var back = HistoryStore.Load(7);
            Assert.DoesNotContain(S, back[0].Title + back[0].CommandLine + string.Join(' ', back[0].LastLines!));
            Assert.DoesNotContain(S, File.ReadAllText(Path.Combine(tmp, "history.json")));
        }
        finally
        {
            HistoryStore.Dir = old;
            try { Directory.Delete(tmp, true); } catch { }
        }
    }
}
