using System.Diagnostics;
using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using HxsyLauncher.Services;
using Microsoft.Win32;

namespace HxsyLauncher;

public partial class MainWindow : Window
{
    private readonly LauncherConfigStore configStore = new();
    private readonly ServerAuthClient authClient = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer slideshowTimer = new() { Interval = TimeSpan.FromSeconds(9) };
    private readonly DispatcherTimer particleTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Random rng = new();
    private readonly List<StarMote> motes = [];

    private static readonly (string Uri, string Quote)[] Scenes =
    [
        ("pack://application:,,,/Assets/bg_01_skandia.jpg", "斯坎地渔港 · 乘风启航，与源神缔结永恒契约"),
        ("pack://application:,,,/Assets/bg_02_navea.jpg",   "圣城纳维亚 · 辉光圣殿庇佑每一位启源使者"),
        ("pack://application:,,,/Assets/bg_03_impact.jpg",  "源神启航 · 唤醒羁绊之力，踏入崭新冒险篇章"),
        ("pack://application:,,,/Assets/bg_04_eidolon.jpg", "源神幻境 · 星辰交汇之地，传奇由此展开"),
    ];

    private int currentSceneIndex;
    private bool showingImageA = true;
    private bool loadingUi;
    private bool isBusy;
    private bool showPasswordPlain;
    private string? lastRuntimeDir;

    private sealed class StarMote
    {
        public required Ellipse Visual { get; init; }
        public double X { get; set; }
        public double Y { get; set; }
        public double SpeedY { get; set; }
        public double DriftX { get; set; }
        public double Phase { get; set; }
    }

    public MainWindow()
    {
        InitializeComponent();
        Loaded += MainWindow_Loaded;
        Closed += MainWindow_Closed;
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        LoadConfigToUi();
        InitStarlightParticles();
        slideshowTimer.Tick += (_, _) => SwitchScene((currentSceneIndex + 1) % Scenes.Length);
        slideshowTimer.Start();
        particleTimer.Tick += ParticleTimer_Tick;
        particleTimer.Start();

        AppendLog("幻想神域 · 源神启动登录器已就绪。");
        _ = RefreshServerHealthAsync();
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        slideshowTimer.Stop();
        particleTimer.Stop();
        lifetime.Cancel();
        authClient.Dispose();
        lifetime.Dispose();
    }

    private void LoadConfigToUi()
    {
        loadingUi = true;
        try
        {
            var (cfg, savedPassword) = configStore.Load();
            TxtClientPath.Text = cfg.ClientPath;
            TxtAccount.Text = cfg.Account;

            CmbServer.SelectedIndex = cfg.ServerPreset == "local" ? 1 : 0;

            ChkRemember.IsChecked = cfg.RememberPassword && !string.IsNullOrEmpty(savedPassword);
            if (!string.IsNullOrEmpty(savedPassword))
            {
                PwdLogin.Password = savedPassword;
                TxtLoginPasswordPlain.Text = savedPassword;
            }

            UpdateClientPathIndicator();
        }
        finally
        {
            loadingUi = false;
        }
    }

    private (string Preset, string Host, int AuthPort, int LoginPort) GetSelectedServer()
    {
        return CmbServer.SelectedIndex switch
        {
            1 => ("local", "127.0.0.1", 6545, 6546),
            _ => ("official", "127.0.0.1", 6545, 6546),
        };
    }

    private void SaveCurrentConfig(string? plaintextPasswordOverride = null)
    {
        var (preset, host, authPort, loginPort) = GetSelectedServer();
        var remember = ChkRemember.IsChecked == true;
        var pwd = plaintextPasswordOverride ?? GetLoginPassword();
        var cfg = new LauncherConfig
        {
            ServerPreset = preset,
            ServerHost = host,
            AuthPort = authPort,
            LoginPort = loginPort,
            ClientPath = TxtClientPath.Text.Trim(),
            Account = TxtAccount.Text.Trim(),
            RememberPassword = remember,
        };
        try
        {
            configStore.Save(cfg, remember ? pwd : null);
        }
        catch (Exception ex)
        {
            AppendLog($"配置保存提示：{ex.Message}");
        }
    }

    private string GetLoginPassword() => showPasswordPlain ? TxtLoginPasswordPlain.Text : PwdLogin.Password;

    private void SetLoginPassword(string value)
    {
        PwdLogin.Password = value;
        TxtLoginPasswordPlain.Text = value;
    }

    private async Task RefreshServerHealthAsync()
    {
        var (_, host, authPort, _) = GetSelectedServer();
        SetServerDot("#F5C044", "正在检测服务器连通性…");

        var result = await authClient.CheckHealthAsync(host, authPort, lifetime.Token);
        if (lifetime.IsCancellationRequested) return;

        if (result.IsOnline)
        {
            SetServerDot("#39E59B", $"服务器在线 · 延迟 {result.LatencyMs} ms");
            AppendLog($"连通检测成功（延迟 {result.LatencyMs} ms，网关就绪）。");
        }
        else
        {
            SetServerDot("#F25C69", result.StatusText);
            AppendLog($"连通检测：{result.StatusText}。");
        }
    }

    private void SetServerDot(string hexColor, string statusText)
    {
        var color = (Color)ColorConverter.ConvertFromString(hexColor);
        StatusDot.Fill = new SolidColorBrush(color);
        StatusDotGlow.Color = color;
        TxtServerStatus.Text = statusText;
    }

    private void UpdateClientPathIndicator()
    {
        var dir = TxtClientPath.Text.Trim();
        var valid = !string.IsNullOrEmpty(dir) && File.Exists(System.IO.Path.Combine(dir, "game.bin"));
        if (valid)
        {
            TxtClientValid.Text = "✔ 已检测到 game.bin";
            TxtClientValid.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#49E5A5"));
        }
        else
        {
            TxtClientValid.Text = "⚠ 请选择含 game.bin 的目录";
            TxtClientValid.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F6C553"));
        }
    }

    private void SetBusy(bool busy, string? statusMessage = null)
    {
        isBusy = busy;
        BtnLaunch.IsEnabled = !busy;
        BtnRegister.IsEnabled = !busy;
        BtnBrowse.IsEnabled = !busy;
        CmbServer.IsEnabled = !busy;
        TabLogin.IsEnabled = !busy;
        TabRegister.IsEnabled = !busy;
        TxtAccount.IsEnabled = !busy;
        PwdLogin.IsEnabled = !busy;
        TxtLoginPasswordPlain.IsEnabled = !busy;
        BtnTogglePwd.IsEnabled = !busy;
        ChkRemember.IsEnabled = !busy;
        TxtClientPath.IsEnabled = !busy;

        BtnLaunch.Content = busy ? "正在启航连接…" : "✦  进入幻想神域  ✦";
        BtnRegister.Content = busy ? "正在创建账号…" : "✦  创建启源账号  ✦";
        BusyBar.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
        if (statusMessage is not null) SetActivity(statusMessage, isError: false);
    }

    private void SetActivity(string message, bool isError)
    {
        TxtActivity.Text = message;
        TxtActivity.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(isError ? "#FF8A95" : "#A9D4FF"));
    }

    private void AppendLog(string message)
    {
        TxtLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        TxtLog.ScrollToEnd();
    }

    private async void BtnLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (isBusy) return;
        var account = TxtAccount.Text.Trim();
        var password = GetLoginPassword();
        var clientDir = TxtClientPath.Text.Trim();
        var (_, host, authPort, loginPort) = GetSelectedServer();

        try
        {
            ServerAuthClient.ValidateCredentials(account, password);
            if (!IPAddress.TryParse(host, out _) && Uri.CheckHostName(host) == UriHostNameType.Unknown)
                throw new ServerAuthException("服务器地址格式无效。");
            if (string.IsNullOrWhiteSpace(clientDir) || !File.Exists(System.IO.Path.Combine(clientDir, "game.bin")))
                throw new ClientPreparationException("请先选择包含 game.bin 的 AuraKingdomImpact 客户端目录。");

            SetBusy(true, "正在连接启源认证网关…");
            AppendLog($"正在验证启源账号 [{account}]…");

            var token = await authClient.LoginAsync(host, authPort, account, password, lifetime.Token);
            SaveCurrentConfig(password);
            AppendLog("账号鉴权通过，已获取一次性登录票据。");

            var (proc, runtimeDir) = await ClientRuntimePreparer.PrepareAndLaunchAsync(
                clientDir, host, loginPort, account, token,
                progress => Dispatcher.Invoke(() =>
                {
                    SetActivity(progress, isError: false);
                    AppendLog(progress);
                }),
                lifetime.Token);

            lastRuntimeDir = runtimeDir;
            if (ChkRemember.IsChecked != true) SetLoginPassword(string.Empty);

            var okMsg = $"启航成功！游戏进程 PID={proc.Id}，请在标题页点击 Click Start 进入世界。";
            SetActivity(okMsg, isError: false);
            AppendLog($"{okMsg}（运行目录：{runtimeDir}）");

            await Task.Delay(2500, lifetime.Token);
            if (proc.HasExited)
            {
                var exitMsg = $"游戏进程已退出（退出码 {proc.ExitCode}），可打开运行目录查看日志。";
                SetActivity(exitMsg, isError: true);
                AppendLog(exitMsg);
            }
            proc.Dispose();
        }
        catch (Exception ex) when (ex is ServerAuthException or ClientPreparationException)
        {
            SetActivity(ex.Message, isError: true);
            AppendLog("失败：" + ex.Message);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            var msg = $"启动失败（{ex.GetType().Name}）：{ex.Message}";
            SetActivity(msg, isError: true);
            AppendLog(msg);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void BtnRegister_Click(object sender, RoutedEventArgs e)
    {
        if (isBusy) return;
        var account = TxtRegAccount.Text.Trim();
        var password = PwdReg.Password;
        var confirm = PwdRegConfirm.Password;
        var (_, host, authPort, _) = GetSelectedServer();

        try
        {
            ServerAuthClient.ValidateCredentials(account, password);
            if (!string.Equals(password, confirm, StringComparison.Ordinal))
                throw new ServerAuthException("两次输入的密码不一致，请重新确认。");

            SetBusy(true, "正在注册启源账号…");
            AppendLog($"正在注册启源账号 [{account}]…");

            var existing = await authClient.RegisterAsync(host, authPort, account, password, lifetime.Token);

            loadingUi = true;
            TxtAccount.Text = account;
            SetLoginPassword(password);
            loadingUi = false;
            SaveCurrentConfig(password);

            PwdReg.Password = string.Empty;
            PwdRegConfirm.Password = string.Empty;
            TabLogin.IsChecked = true;

            var msg = existing
                ? "已为原有免密账号绑定密码（角色数据保留），点击「进入幻想神域」即可启航！"
                : "启源账号创建成功！已自动填入，点击「进入幻想神域」即可启航！";
            SetActivity(msg, isError: false);
            AppendLog(msg);
        }
        catch (ServerAuthException ex)
        {
            SetActivity(ex.Message, isError: true);
            AppendLog("注册失败：" + ex.Message);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            var msg = $"注册异常（{ex.GetType().Name}）：{ex.Message}";
            SetActivity(msg, isError: true);
            AppendLog(msg);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SwitchScene(int index)
    {
        if (index < 0 || index >= Scenes.Length || index == currentSceneIndex) return;
        currentSceneIndex = index;

        var bitmap = new BitmapImage(new Uri(Scenes[index].Uri, UriKind.Absolute));
        var fadeIn = showingImageA ? BgImageB : BgImageA;
        var fadeOut = showingImageA ? BgImageA : BgImageB;
        showingImageA = !showingImageA;

        fadeIn.Source = bitmap;
        var dur = TimeSpan.FromMilliseconds(750);
        fadeIn.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur));
        fadeOut.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, dur));

        TxtSceneQuote.Text = Scenes[index].Quote;
        var pills = new[] { Scene0, Scene1, Scene2, Scene3 };
        if (pills[index].IsChecked != true) pills[index].IsChecked = true;
    }

    private void InitStarlightParticles()
    {
        StarlightCanvas.Children.Clear();
        motes.Clear();
        for (var i = 0; i < 24; i++)
        {
            var size = rng.NextDouble() * 3.8 + 1.8;
            var isGold = i % 3 == 0;
            var color = isGold ? Color.FromArgb(200, 248, 224, 148) : Color.FromArgb(190, 128, 232, 255);
            var ellipse = new Ellipse
            {
                Width = size,
                Height = size,
                Fill = new SolidColorBrush(color),
                Opacity = rng.NextDouble() * 0.65 + 0.2,
            };
            var mote = new StarMote
            {
                Visual = ellipse,
                X = rng.NextDouble() * 640,
                Y = rng.NextDouble() * 600,
                SpeedY = rng.NextDouble() * 0.55 + 0.22,
                DriftX = rng.NextDouble() * 0.35 + 0.1,
                Phase = rng.NextDouble() * Math.PI * 2,
            };
            Canvas.SetLeft(ellipse, mote.X);
            Canvas.SetTop(ellipse, mote.Y);
            StarlightCanvas.Children.Add(ellipse);
            motes.Add(mote);
        }
    }

    private void ParticleTimer_Tick(object? sender, EventArgs e)
    {
        foreach (var m in motes)
        {
            m.Y -= m.SpeedY;
            m.Phase += 0.04;
            m.X += Math.Sin(m.Phase) * m.DriftX;
            if (m.Y < -10)
            {
                m.Y = 635;
                m.X = rng.NextDouble() * 640;
            }
            Canvas.SetLeft(m.Visual, m.X);
            Canvas.SetTop(m.Visual, m.Y);
            m.Visual.Opacity = 0.25 + 0.55 * (0.5 + 0.5 * Math.Sin(m.Phase * 1.4));
        }
    }

    // --- UI Event Handlers ---
    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void AuthTab_Changed(object sender, RoutedEventArgs e)
    {
        if (PanelLogin is null || PanelRegister is null) return;
        var isLogin = TabLogin.IsChecked == true;
        PanelLogin.Visibility = isLogin ? Visibility.Visible : Visibility.Collapsed;
        PanelRegister.Visibility = isLogin ? Visibility.Collapsed : Visibility.Visible;
        if (!isLogin && string.IsNullOrWhiteSpace(TxtRegAccount.Text))
            TxtRegAccount.Text = TxtAccount.Text.Trim();
    }

    private void BtnSwitchToRegister_Click(object sender, RoutedEventArgs e) => TabRegister.IsChecked = true;

    private void CmbServer_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!loadingUi)
        {
            SaveCurrentConfig();
            _ = RefreshServerHealthAsync();
        }
    }

    private void BtnRefreshStatus_Click(object sender, RoutedEventArgs e) => _ = RefreshServerHealthAsync();

    private void ScenePill_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && int.TryParse(rb.Tag?.ToString(), out var idx))
        {
            slideshowTimer.Stop();
            SwitchScene(idx);
            slideshowTimer.Start();
        }
    }

    private void BtnTogglePwd_Click(object sender, RoutedEventArgs e)
    {
        showPasswordPlain = !showPasswordPlain;
        if (showPasswordPlain)
        {
            TxtLoginPasswordPlain.Text = PwdLogin.Password;
            PwdLogin.Visibility = Visibility.Collapsed;
            TxtLoginPasswordPlain.Visibility = Visibility.Visible;
            BtnTogglePwd.Content = "隐藏";
        }
        else
        {
            PwdLogin.Password = TxtLoginPasswordPlain.Text;
            TxtLoginPasswordPlain.Visibility = Visibility.Collapsed;
            PwdLogin.Visibility = Visibility.Visible;
            BtnTogglePwd.Content = "显示";
        }
    }

    private void TxtAccount_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (loadingUi) return;
        SetLoginPassword(string.Empty);
        ChkRemember.IsChecked = false;
    }

    private void ChkRemember_Unchecked(object sender, RoutedEventArgs e)
    {
        if (!loadingUi) SaveCurrentConfig(plaintextPasswordOverride: string.Empty);
    }

    private void LoginInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) BtnLaunch_Click(sender, e);
    }

    private void TxtClientPath_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TxtClientValid is not null) UpdateClientPathIndicator();
    }

    private void BtnBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择 AuraKingdomImpact 客户端根目录（含 game.bin）",
            InitialDirectory = Directory.Exists(TxtClientPath.Text.Trim()) ? TxtClientPath.Text.Trim() : null,
        };
        if (dialog.ShowDialog(this) == true)
        {
            TxtClientPath.Text = dialog.FolderName;
            SaveCurrentConfig();
        }
    }

    private void BtnToggleLog_Click(object sender, RoutedEventArgs e)
    {
        LogDrawer.Visibility = LogDrawer.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    private void BtnClearLog_Click(object sender, RoutedEventArgs e) => TxtLog.Clear();

    private void BtnOpenRuntime_Click(object sender, RoutedEventArgs e)
    {
        var target = lastRuntimeDir ?? System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HxsyLauncher", "runtime");
        Directory.CreateDirectory(target);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{target}\"") { UseShellExecute = true });
    }
}
