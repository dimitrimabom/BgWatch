using System.Runtime.CompilerServices;

namespace BgWatch.Tests;

/// <summary>
/// Les tests ne doivent jamais écrire dans les vrais dossiers de BgWatch (%USERPROFILE%\.bgwatch) : un BgWatch ouvert sur ce PC
/// lirait leurs messages d'essai et les afficherait comme de vraies tâches.
/// </summary>
internal static class TestIsolation
{
    internal static readonly string AgentsDir = Path.Combine(Path.GetTempPath(), "bgw-tests-agents-" + Guid.NewGuid().ToString("N"));

    [ModuleInitializer]
    internal static void Init() => AgentInbox.DirOverride = AgentsDir;
}
