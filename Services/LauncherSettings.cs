using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HxsyLauncher.Services;

internal sealed record LauncherConfig
{
    public string ServerPreset { get; init; } = "official";
    public string ServerHost { get; init; } = "127.0.0.1";
    public int AuthPort { get; init; } = 6545;
    public int LoginPort { get; init; } = 6546;
    public string ClientPath { get; init; } = "";
    public string Account { get; init; } = "";
    public bool RememberPassword { get; init; }
    public string? ProtectedPassword { get; init; }
}

internal sealed class LauncherConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public string ConfigPath { get; }

    public LauncherConfigStore()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HxsyLauncher");
        ConfigPath = Path.Combine(dir, "config.json");
    }

    public (LauncherConfig Config, string? Password) Load()
    {
        LauncherConfig cfg;
        try
        {
            cfg = File.Exists(ConfigPath)
                ? JsonSerializer.Deserialize<LauncherConfig>(File.ReadAllText(ConfigPath), JsonOptions) ?? new LauncherConfig()
                : new LauncherConfig();
        }
        catch
        {
            cfg = new LauncherConfig();
        }

        if (string.IsNullOrWhiteSpace(cfg.ClientPath) || !File.Exists(Path.Combine(cfg.ClientPath, "game.bin")))
        {
            var detected = DetectClientDirectory();
            if (!string.IsNullOrEmpty(detected))
                cfg = cfg with { ClientPath = detected };
        }

        string? password = null;
        if (cfg.RememberPassword && !string.IsNullOrWhiteSpace(cfg.Account))
        {
            password = DpapiProtector.TryUnprotect(cfg.ProtectedPassword, cfg.Account);
            if (password is null && cfg.ProtectedPassword is not null)
                cfg = cfg with { RememberPassword = false, ProtectedPassword = null };
        }

        return (cfg, password);
    }

    public void Save(LauncherConfig config, string? plaintextPassword)
    {
        string? protectedPwd = null;
        if (config.RememberPassword && !string.IsNullOrWhiteSpace(config.Account) && !string.IsNullOrEmpty(plaintextPassword))
        {
            protectedPwd = DpapiProtector.Protect(plaintextPassword, config.Account);
        }

        var toWrite = config with { ProtectedPassword = protectedPwd };
        var dir = Path.GetDirectoryName(ConfigPath)!;
        Directory.CreateDirectory(dir);
        var tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(toWrite, JsonOptions));
        File.Move(tmp, ConfigPath, overwrite: true);
    }

    public static string? DetectClientDirectory()
    {
        var candidates = new[]
        {
            @"D:\SteamLibrary\steamapps\common\AuraKingdomImpact",
            @"C:\Program Files (x86)\Steam\steamapps\common\AuraKingdomImpact",
            @"E:\SteamLibrary\steamapps\common\AuraKingdomImpact",
            @"F:\GAME\hxsy\AuraKingdom_Impact",
            Path.Combine(AppContext.BaseDirectory, "AuraKingdomImpact"),
        };
        return candidates.FirstOrDefault(dir => Directory.Exists(dir) && File.Exists(Path.Combine(dir, "game.bin")));
    }
}
