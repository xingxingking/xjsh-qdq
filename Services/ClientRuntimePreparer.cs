using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HxsyLauncher.Services;

internal sealed class ClientPreparationException(string message) : Exception(message);

// ASTA12 runs in the selected client directory. Resource folders and game.bin are
// used in place; only SDK/connection files are installed, with verified backups.
internal static class ClientRuntimePreparer
{
    private const string ClientSha = "1c7af17d386ab3a50db1c8bbbdc047c5fe55449a9493954ed5a3216c691d1143";
    private const string BridgeResourceName = "HxsyLauncher.XLSDKWinLibR.dll";

    public static async Task<(Process Process, string RuntimeDir)> PrepareAndLaunchAsync(
        string clientSourceDir, string serverHost, int loginPort, string account, string oneUseToken,
        Action<string> reportProgress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(clientSourceDir.Trim()));
        var game = Path.Combine(source, "game.bin");
        if (!File.Exists(game))
            throw new ClientPreparationException("所选客户端目录中缺少 game.bin。");
        if (source.Any(c => c > 127) || source.Length >= 220)
            throw new ClientPreparationException("ASTA12 SDK 需要较短的英文客户端路径，请重新选择客户端目录。");
        using var gameLock = new FileStream(game, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (Hash(gameLock) != ClientSha)
            throw new ClientPreparationException("请选择 ASTA 12.0.2.91 客户端目录。");
        EnsureNotRunning(game);

        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(BridgeResourceName)
            ?? throw new ClientPreparationException("登录器内嵌 SDK 桥接模块缺失。");
        using var bridge = new MemoryStream();
        resource.CopyTo(bridge);
        var bridgeBytes = bridge.ToArray();
        var sourceKey = Hash(Encoding.UTF8.GetBytes(source.ToUpperInvariant()))[..12];
        var backupRoot = Path.Combine(@"Z:\xjshre\work\client-backups", "asta12-" + sourceKey);
        Directory.CreateDirectory(backupRoot);
        using var preparationLock = new FileStream(Path.Combine(backupRoot, "prepare.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        await Task.Run(() => PrepareFiles(source, bridgeBytes, serverHost, loginPort, account,
            backupRoot, reportProgress, ct), ct);
        ct.ThrowIfCancellationRequested();
        reportProgress("正在从客户端目录启动幻想神域…");
        var process = Process.Start(CreateStartInfo(source, serverHost, loginPort, account, oneUseToken))
            ?? throw new ClientPreparationException("游戏进程启动失败。");
        return (process, source);
    }

    // Kept separate from Process.Start for checking file preparation without running the game.
    internal static void PrepareFiles(string source, byte[] bridgeBytes, string serverHost,
        int loginPort, string account, string backupRoot, Action<string> reportProgress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        reportProgress("使用客户端原目录资源，无需复制或挂载…");
        Directory.CreateDirectory(backupRoot);
        var changes = new List<object>();

        void Install(string relative, byte[] bytes)
        {
            ct.ThrowIfCancellationRequested();
            var destination = Path.Combine(source, relative);
            var intended = Hash(bytes);
            string? before = null, backup = null;
            if (File.Exists(destination))
            {
                var existing = File.ReadAllBytes(destination);
                before = Hash(existing);
                if (before == intended) return;
                backup = Path.Combine(backupRoot, before + ".bak");
                if (!File.Exists(backup)) File.WriteAllBytes(backup, existing);
                using var check = File.OpenRead(backup);
                if (Hash(check) != before) throw new IOException("客户端配置备份校验失败。");
            }
            var record = new { file = relative, originalSha256 = before, backup, installedSha256 = intended };
            var receipt = Path.Combine(backupRoot, Hash(Encoding.UTF8.GetBytes(relative)) + ".json");
            if (!File.Exists(receipt))
                File.WriteAllText(receipt, JsonSerializer.Serialize(record), Encoding.UTF8);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var temporary = destination + ".hxsy-" + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, bytes);
                File.Move(temporary, destination, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            changes.Add(record);
        }

        reportProgress("安装 SDK 与连接配置（保留原文件备份）…");
        Install(Path.Combine("sysapi", "XLSDKWinLibR.dll"), bridgeBytes);
        var endpoint = $"{serverHost},{loginPort}";
        Install("connect.ini", Encoding.ASCII.GetBytes($"Server={endpoint}\r\n"));
        Install("connects.ini", Encoding.ASCII.GetBytes(
            $"[Connect]\r\nStream01={endpoint}\r\nStream02={endpoint}\r\nStream03={endpoint}\r\nStream04={endpoint}\r\n"));
        Install("impact-local.ini", Encoding.ASCII.GetBytes($"[Local]\r\nAccount={account}\r\nRuntime={source}\r\n"));
        var meta = new { source, runtime = source, bridgeSha256 = Hash(bridgeBytes), endpoint,
            clientSha256 = ClientSha, resourceMode = "in-place", executableModified = false };
        Install("local-client.json", Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true })));
        File.WriteAllText(Path.Combine(backupRoot, "latest.json"),
            JsonSerializer.Serialize(new { source, endpoint, changes, executableModified = false }), Encoding.UTF8);
    }

    internal static ProcessStartInfo CreateStartInfo(string source, string host, int port, string account, string token)
    {
        var psi = new ProcessStartInfo(Path.Combine(source, "game.bin"))
            { WorkingDirectory = source, UseShellExecute = false };
        psi.Environment["IMPACT_LOCAL_ACCOUNT"] = account;
        psi.Environment["IMPACT_LOCAL_TOKEN"] = token;
        psi.Environment["IMPACT_LOCAL_ROOT"] = source;
        psi.Environment["IMPACT_SERVER_ENDPOINT"] = $"{host},{port}";
        psi.Environment["ASTA_LOCAL_AUTOLOGIN"] = "1";
        psi.ArgumentList.Add("EasyFun");
        return psi;
    }

    private static string Hash(Stream stream) => Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static void EnsureNotRunning(string game)
    {
        foreach (var process in Process.GetProcessesByName("game"))
        {
            using (process)
            {
                bool matches;
                try { matches = string.Equals(process.MainModule?.FileName, game, StringComparison.OrdinalIgnoreCase); }
                catch { continue; }
                if (matches) throw new ClientPreparationException("客户端已在运行，请先关闭游戏再启动。");
            }
        }
    }

    // Retained upstream helper; ASTA12 in-place startup does not call it.
    private static void ApplyXigncodeBypassIfMatched(string runtimeGamePath)
    {
        const long patchOffset = 0x22aef8;
        using var fs = new FileStream(runtimeGamePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        if (fs.Length <= patchOffset + 5) return;
        fs.Seek(patchOffset, SeekOrigin.Begin);
        Span<byte> buf = stackalloc byte[5];
        if (fs.Read(buf) != 5) return;
        if (buf[0] == 0xe8 && buf[1] == 0x03 && buf[2] == 0xb0 && buf[3] == 0x0c && buf[4] == 0x00)
        {
            fs.Seek(patchOffset, SeekOrigin.Begin);
            fs.Write([0xb8, 0x01, 0x00, 0x00, 0x00]);
            fs.Flush();
        }
    }
}
