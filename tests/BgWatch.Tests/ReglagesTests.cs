using System.Text.Json;
using Xunit;

namespace BgWatch.Tests;

/// <summary>2.7.2 : abonnement par agent, menu de l'icône allégé.</summary>
public class ReglagesTests
{
    [Fact]
    public void Plan_falls_back_to_the_single_plan_of_older_versions()
    {
        // Fichier de réglages d'une 2.7.1 : un seul abonnement, pas encore de dictionnaire par agent.
        var s = JsonSerializer.Deserialize<Settings>("""{ "QuotaPlan": "Max 5x" }""")!;
        Assert.Equal("Max 5x", s.PlanFor("claude"));

        s.SetPlan("claude", "Free");
        s.SetPlan("gemini", "Pro");
        var back = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(s))!;
        Assert.Equal("Free", back.PlanFor("claude"));
        Assert.Equal("Pro", back.PlanFor("gemini"));
        Assert.Equal("Max 5x", back.PlanFor("autre"));
    }

    [Fact]
    public void Tray_menu_is_short_and_keeps_help_in_a_submenu()
    {
        using var menu = TrayApp.BuildMenu(() => { }, () => { }, () => { }, () => { }, out var update);
        var top = menu.Items.OfType<ToolStripMenuItem>().ToList();
        Assert.Equal(5, top.Count); // ouvrir, réglages, mise à jour, aide, quitter
        Assert.Same(update, top[2]);
        var help = top.Single(i => i.HasDropDownItems);
        Assert.Equal(4, help.DropDownItems.OfType<ToolStripMenuItem>().Count());
    }
}
