# xjsh-qdq

幻想神域 WPF 启动器，基于 [Ann-Charles/hxsy-impact-server](https://github.com/Ann-Charles/hxsy-impact-server/tree/daef7cb377f7678316087d11351959d6df9af2c5/src/launcher-wpf) 的原版界面和代码，保留 ASTA12 账号格式、SDK 回调及启动参数适配。

## 当前行为

- 启动前检查 `game.bin` 是否存在，不校验客户端固定哈希或版本；SDK 按 ASTA12 接口适配。游戏本体和资源不包含在仓库中。
- 在选定的客户端目录直接启动，不创建资源链接、不复制资源目录。
- 安装 SDK 和连接配置前备份原文件；账号密码由原版 DPAPI 配置流程处理，登录票据仅通过子进程环境传递。
- 原版 `ApplyXigncodeBypassIfMatched` 函数保留在源码中，当前启动流程没有调用它。

## 构建

需要 Windows x64、支持 `net10.0-windows` 的 .NET 10 SDK 和 Zig 0.15.2。本机使用 .NET SDK 10.0.405 完成构建；项目指定自包含运行时版本 10.0.15。

在仓库目录执行 PowerShell 命令，先编译项目所需的原生 SDK DLL：

```powershell
zig cc -target x86_64-windows-gnu -shared -O2 NativeSource/local_platform.c -o Assets/XLSDKWinLibR.dll -luser32 -lgdi32 -lkernel32 -lbcrypt
dotnet publish HxsyLauncher.csproj -c Release -r win-x64 --self-contained true -o publish
```

生成文件为 `publish/幻想神域登录器.exe`。如果工具不在 PATH 中，使用其完整路径执行。生成的 DLL、符号、构建目录和 EXE 不提交到版本库。

`ClientRuntimePreparer.cs` 将客户端配置备份保存在 `%LocalAppData%\HxsyLauncher\client-backups\asta12-<客户端路径哈希>`，覆盖前校验原文件备份。映射网络盘和带空格的英文客户端路径可直接使用，无需创建资源目录链接。

## 来源和许可

上游固定提交：`daef7cb377f7678316087d11351959d6df9af2c5`。保留上游 MIT [LICENSE](LICENSE)，来源与适配记录见 [ORIGIN.md](ORIGIN.md)。

此仓库保存当前源码快照；构建通过，未完成游戏登录联测。
