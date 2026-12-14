using System.Globalization;
using BgWatch;
using Xunit;

namespace BgWatch.Tests;

/// <summary>Étiquettes explicites : l'action ET son objet. Testées en français (langue de l'auteur).</summary>
[Collection("culture")]
public class LabelerTests : IDisposable
{
    readonly CultureInfo _old = CultureInfo.CurrentUICulture;
    public LabelerTests() => CultureInfo.CurrentUICulture = new CultureInfo("fr-FR");
    public void Dispose() => CultureInfo.CurrentUICulture = _old;

    const string Proj = @"C:\Users\me\Dev\bgwatch";

    [Theory]
    [InlineData("pip install torch", "Installation de torch")]
    [InlineData("pip install torch==2.5.1 numpy>=2", "Installation de torch, numpy")]
    [InlineData("pip install -r requirements.txt", "Installation des dépendances de bgwatch")]
    [InlineData("python -m pip install requests[socks]", "Installation de requests")]
    [InlineData("npm install", "Installation des dépendances de bgwatch")]
    [InlineData("npm install react react-dom", "Installation de react, react-dom")]
    [InlineData("npm i @types/node@20", "Installation de @types/node")]
    [InlineData("npm ci", "Installation des dépendances de bgwatch")]
    [InlineData("npm run build", "Compilation de bgwatch")]
    [InlineData("npm test", "Tests de bgwatch")]
    [InlineData("npm run dev", "Serveur de développement de bgwatch")]
    [InlineData("npm run storybook", "Script « storybook » de bgwatch")]
    [InlineData("yarn", "Installation des dépendances de bgwatch")]
    [InlineData("git clone https://github.com/dimitrimabom/BgWatch.git", "Téléchargement du dépôt BgWatch")]
    [InlineData("git clone git@github.com:a/my-repo.git", "Téléchargement du dépôt my-repo")]
    [InlineData("git pull", "Mise à jour du dépôt bgwatch")]
    [InlineData("git push origin main", "Envoi du dépôt bgwatch")]
    [InlineData("docker pull postgres:16", "Téléchargement de l'image postgres:16")]
    [InlineData("docker build -t monapp:latest .", "Construction de l'image monapp:latest")]
    [InlineData("docker compose up -d", "Démarrage des conteneurs de bgwatch")]
    [InlineData("docker run -p 8080:80 --name web nginx", "Exécution du conteneur nginx")]
    [InlineData("flutter build apk --release", "Compilation de l'APK Android de bgwatch (release)")]
    [InlineData("flutter build appbundle", "Compilation de l'App Bundle Android de bgwatch (release)")]
    [InlineData("flutter build web --debug", "Compilation de la version web de bgwatch (debug)")]
    [InlineData("flutter pub get", "Installation des dépendances de bgwatch")]
    [InlineData("dotnet publish -c Release", "Publication de bgwatch")]
    [InlineData("dotnet test", "Tests de bgwatch")]
    [InlineData("cargo build --release", "Compilation de bgwatch")]
    [InlineData("gradlew assembleDebug", "Compilation de bgwatch (debug)")]
    [InlineData("pytest tests/", "Tests de bgwatch")]
    [InlineData("curl -L -o setup.zip https://example.com/dl", "Téléchargement de setup.zip")]
    [InlineData("Invoke-WebRequest https://example.com/files/data.tar.gz -OutFile x.tgz", "Téléchargement de x.tgz")]
    [InlineData("wget https://example.com/files/model.bin", "Téléchargement de model.bin")]
    [InlineData("winget install Git.Git", "Installation de Git.Git")]
    [InlineData("Expand-Archive .\\pack.zip -DestinationPath out", "Extraction de pack.zip")]
    [InlineData("cd /c/x && npm run build 2>&1 | tail -5", "Compilation de bgwatch")]
    public void Commands_get_explicit_labels(string command, string expected) =>
        Assert.Equal(expected, Labeler.Label(command, Proj).Label);

    [Theory]
    [InlineData("python train.py")]
    [InlineData("node server.js")]
    [InlineData("git status")]
    [InlineData("monoutil --go")]
    public void Unknown_commands_get_no_label(string command) =>
        Assert.Null(Labeler.Label(command, Proj).Label);

    [Fact]
    public void Without_a_project_folder_the_label_stays_correct()
    {
        Assert.Equal("Installation des dépendances", Labeler.Label("npm install", null).Label);
        Assert.Equal("Compilation", Labeler.Label("cargo build", @"C:\").Label);
    }

    [Fact]
    public void A_dev_server_is_recognized_from_its_output()
    {
        var r = Labeler.Label("node server.js", Proj, ["Starting...", "Server running at http://0.0.0.0:3000/"]);
        Assert.Equal("Serveur de développement de bgwatch", r.Label);
        Assert.Equal("http://localhost:3000", r.ServerUrl);

        var vite = Labeler.Label("npm run dev", Proj, ["  VITE v5.0.0  ready in 300 ms", "  ➜  Local:   http://localhost:5173/"]);
        Assert.Equal("http://localhost:5173", vite.ServerUrl);
    }

    [Fact]
    public void An_url_in_ordinary_output_is_not_a_server() =>
        Assert.Null(Labeler.Label("curl https://example.com:8443/x", Proj, ["Fetched https://example.com:8443/x"]).ServerUrl);
}

[Collection("culture")]
public class ToolProgressTests : IDisposable
{
    readonly CultureInfo _old = CultureInfo.CurrentUICulture;
    public ToolProgressTests() => CultureInfo.CurrentUICulture = new CultureInfo("fr-FR");
    public void Dispose() => CultureInfo.CurrentUICulture = _old;

    [Fact]
    public void Git_phases_give_one_percentage_that_never_goes_back()
    {
        var counting = ProgressParser.ParseGit(["Cloning into 'x'...", "remote: Counting objects: 100% (500/500), done."])!;
        var receiving = ProgressParser.ParseGit(["remote: Counting objects: 100% (500/500), done.", "Receiving objects:  10% (50/500), 1.2 MiB | 3 MiB/s"])!;
        var resolving = ProgressParser.ParseGit(["Receiving objects: 100% (500/500), done.", "Resolving deltas:   0% (0/300)"])!;
        Assert.True(counting.Percent < receiving.Percent);
        Assert.True(receiving.Percent < resolving.Percent);           // 100 % d'une étape puis 0 % de la suivante : on avance quand même
        Assert.Equal(85, resolving.Percent);
        Assert.StartsWith("Réception des objets", receiving.Line);
        Assert.Equal("3 MiB/s", receiving.Speed);
    }

    [Fact]
    public void Docker_pull_averages_all_layers_not_the_last_line()
    {
        var p = ProgressParser.ParseDocker([
            "16: Pulling from library/postgres",
            "aaaaaaaaaaaa: Pull complete",
            "bbbbbbbbbbbb: Already exists",
            "cccccccccccc: Downloading [====================>   ]  90MB/100MB",
            "dddddddddddd: Waiting",
        ])!;
        // Dernière couche à 0 %, une à 90 % (téléchargement = 70 % du travail d'une couche), deux finies.
        Assert.InRange(p.Percent!.Value, 65, 67);
        Assert.Equal("2 / 4 couches terminées", p.Line);
    }

    [Fact]
    public void Flutter_shows_the_step_then_the_built_file()
    {
        Assert.Equal("Gradle : assembleRelease", ProgressParser.ParseFlutter(["Running Gradle task 'assembleRelease'...   "])!.Line);
        var done = ProgressParser.ParseFlutter(["Running Gradle task 'assembleRelease'... 85,2s", "√ Built build\\app\\outputs\\flutter-apk\\app-release.apk (21.3MB)"])!;
        Assert.Equal("app-release.apk · 21.3MB", done.Line);
        Assert.Equal(100, done.Percent);
    }

    [Fact]
    public void Tool_rules_only_apply_to_their_tool()
    {
        var t = new ConsoleTail(["Receiving objects:  10% (50/500)"], 0, []);
        Assert.Equal(10, ProgressParser.Parse(t, null).Percent);    // lecture générique
        Assert.Equal(17.5, ProgressParser.Parse(t, "git").Percent); // règle git : 10 % + 10 % de 75
    }
}

public class ServerUrlTests
{
    [Fact]
    public void Url_in_parentheses_is_cleaned() =>
        Assert.Equal("http://localhost:8765", Labeler.ServerUrl(["Serving HTTP on :: port 8765 (http://[::]:8765/) ..."]));
}
