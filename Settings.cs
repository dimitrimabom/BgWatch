using System.Text.Json;
using Microsoft.Win32;

namespace BgWatch;

internal sealed class Settings
{
    public bool IncludeNonInteractive { get; set; }
    public bool ShowClaude { get; set; } = true;
    public bool WelcomeShown { get; set; }
    public bool AutoUpdate { get; set; } = true;
    public DateTime? LastUpdateCheck { get; set; }
    /// <summary>Version d'avant la mise à jour automatique (pour afficher « mis à jour en x »).</summary>
    public string? UpdatedFrom { get; set; }
    /// <summary>Dernière alerte « Claude a changé » déjà affichée (version:problème), pour ne pas répéter.</summary>
    public string? CompatWarnedFor { get; set; }
    public bool Notify { get; set; } = true;
    public int NotifyMinSeconds { get; set; } = 10;

    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".bgwatch");
    static string FilePath => Path.Combine(Dir, "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch (Exception ex) { Log.Error(ex); }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log.Error(ex); }
    }
}

internal static class Startup
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "BgWatch";

    public static bool IsEnabled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue(Name) is string;
    }

    public static void Set(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue(Name, $"\"{Environment.ProcessPath}\" --autostart");
        else k.DeleteValue(Name, false);
    }
}

internal static class Log
{
    public static void Error(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Settings.Dir);
            File.AppendAllText(Path.Combine(Settings.Dir, "bgwatch.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n");
        }
        catch { }
    }
}
