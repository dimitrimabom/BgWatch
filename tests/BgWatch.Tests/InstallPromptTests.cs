using Xunit;

namespace BgWatch.Tests;

[Collection("Language")]
public class InstallPromptTests
{
    [Fact]
    public void Prompt_follows_the_language_and_keeps_the_commands()
    {
        bool old = L.Fr;
        try
        {
            L.Fr = true;
            var fr = TrayApp.InstallPrompt();
            Assert.Contains("Installe BgWatch pour toi", fr);
            Assert.Contains("--mcp", fr);
            L.Fr = false;
            var en = TrayApp.InstallPrompt();
            Assert.Contains("Install BgWatch for yourself", en);
            Assert.Contains("claude mcp add --scope user bgwatch", en);
            Assert.Contains("task_start", en);
        }
        finally { L.Fr = old; }
    }
}

[CollectionDefinition("Language", DisableParallelization = true)]
public class LanguageCollection { }
