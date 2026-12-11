using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WPIC.Services;
using WPIC.Views;

namespace WPIC;

public partial class MainWindow : Window
{
    /// <summary>Сколько последних строк журнала держим в интерфейсе (файл на диске хранит всё).</summary>
    private const int MaxLogLines = 2000;

    private readonly Queue<string> _pendingLogLines = new();
    private readonly DispatcherTimer _logFlushTimer;
    private bool _envBusy;

    public MainWindow()
    {
        InitializeComponent();
        // Строки копятся в очереди и вставляются пачкой: при установке winget пишет
        // десятки строк в секунду, и по одной вставке интерфейс заметно тормозит.
        _logFlushTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Background,
            (_, _) => FlushLog(), Dispatcher);
        _logFlushTimer.Start();

        LogService.EntryAdded += OnLogEntry;
        LogService.Log(L10n.T("main.log.started"));
        LogService.Log(L10n.T("main.log.configDir", ConfigService.ConfigDirectory));
        LogService.Log(L10n.T("main.log.dataDir", LogService.DataDirectory));
        SourceInitialized += (_, _) => ThemeService.ApplyTitleBar(this, ThemeService.Resolved == ThemeService.Dark);
        UpdateService.PendingChanged += OnPendingChanged;
        TabHealth.FixRequested += OnHealthFixRequested;
        Closed += OnClosed;
        Loaded += async (_, _) =>
        {
            UpdateService.CleanupOldPortable();
            // проверка обновлений только при запуске; результат — красная точка на «Настройках»
            await UpdateService.CheckAsync();
            await RefreshEnvironmentAsync();
            if (AppArgs.AutoRun) await RunAutoAsync();
        };
    }

    // ---------- автоматический прогон по профилю ----------

    /// <summary>
    /// Прогон по профилю: WPIC.exe --profile=office.json [--dry-run].
    /// В обычном режиме применяет набор, в --dry-run только показывает план.
    /// </summary>
    private async Task RunAutoAsync()
    {
        var path = AppArgs.ProfilePath!;
        try
        {
            LogService.Log(L10n.T("autorun.started", Path.GetFileName(path)));
            var plan = await AutoRunService.BuildPlanAsync(path);

            if (AppArgs.DryRun)
            {
                var text = L10n.T("autorun.dryRun") + "\n\n" + plan.Describe();
                LogService.Log(text);
                ThemedMessageBox.Show(text, L10n.T("autorun.title"),
                    MessageBoxButton.OK, MessageBoxImage.Information, this);
                return;
            }

            if (plan.IsEmpty)
            {
                var empty = L10n.T("autorun.empty") + "\n\n" + plan.Describe();
                LogService.Log(empty);
                ThemedMessageBox.Show(empty, L10n.T("autorun.title"),
                    MessageBoxButton.OK, MessageBoxImage.Warning, this);
                return;
            }

            var confirm = ThemedMessageBox.Show(L10n.T("autorun.confirm", plan.Apps.Count, plan.Tweaks.Count) +
                                                 "\n\n" + plan.Describe(),
                L10n.T("autorun.title"), MessageBoxButton.YesNo, MessageBoxImage.Question, this);
            if (confirm != MessageBoxResult.Yes) return;

            var progress = new Progress<string>(LogService.Log);
            var ok = await AutoRunService.ExecuteAsync(plan, progress);
            var done = ok ? L10n.T("autorun.done") : L10n.T("autorun.doneWithErrors");
            LogService.Log(done);
            ThemedMessageBox.Show(done, L10n.T("autorun.title"), MessageBoxButton.OK,
                ok ? MessageBoxImage.Information : MessageBoxImage.Warning, this);
        }
        catch (Exception ex)
        {
            LogService.Log(L10n.T("autorun.failed", ex.Message));
            ThemedMessageBox.Show(L10n.T("autorun.failed", ex.Message), L10n.T("autorun.title"),
                MessageBoxButton.OK, MessageBoxImage.Error, this);
        }
    }

    private void OnPendingChanged()
    {
        if (Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(() =>
            DotUpdate.Visibility = UpdateService.Pending != null ? Visibility.Visible : Visibility.Collapsed);
    }

    /// <summary>
    /// Отписка от статических событий и остановка таймера: иначе LogService и UpdateService
    /// держали окно в памяти до конца работы программы.
    /// </summary>
    private void OnClosed(object? sender, EventArgs e)
    {
        LogService.EntryAdded -= OnLogEntry;
        UpdateService.PendingChanged -= OnPendingChanged;
        TabHealth.FixRequested -= OnHealthFixRequested;
        _logFlushTimer.Stop();
    }

    // ---------- панель окружения ----------

    private void SetDot(System.Windows.Shapes.Ellipse dot, bool ok) =>
        dot.Fill = (Brush)FindResource(ok ? "Brush.Success" : "Brush.Danger");

    private void SetEnvButtonsEnabled(bool enabled)
    {
        BtnEnvWingetInstall.IsEnabled = enabled;
        BtnEnvWingetStore.IsEnabled = enabled;
        BtnEnvWingetUpdate.IsEnabled = enabled;
        BtnEnvStoreRestore.IsEnabled = enabled;
        BtnEnvNicFix.IsEnabled = enabled;
    }

    /// <summary>Определяет winget, Microsoft Store и драйвер сетевой карты; показывает кнопки для недостающего.</summary>
    private async Task RefreshEnvironmentAsync()
    {
        if (_envBusy) return;
        _envBusy = true;
        SetEnvButtonsEnabled(false);
        try
        {
            // один запуск winget --version даёт и доступность, и номер версии
            var (wingetOk, wingetVersion) = await WingetService.ProbeAsync();
            var storeOk = await WingetBootstrapService.IsStoreInstalledAsync();
            var nicOk = await Task.Run(() =>
                DriverPackService.FindProblemNetDevices(
                    DriverPackService.GetNetworkDevices(), new DriverPackIndex(), DriverPackService.IsWindows11).Count == 0);
            SetDot(DotEnvWinget, wingetOk);
            TxtEnvWinget.Text = wingetOk && wingetVersion != null
                ? L10n.T("env.wingetVersion", wingetVersion) : L10n.T("env.winget");
            SetDot(DotEnvStore, storeOk);
            SetDot(DotEnvNic, nicOk);
            BtnEnvWingetInstall.Visibility = !wingetOk ? Visibility.Visible : Visibility.Collapsed;
            BtnEnvWingetStore.Visibility = !wingetOk ? Visibility.Visible : Visibility.Collapsed;
            BtnEnvWingetUpdate.Visibility = wingetOk ? Visibility.Visible : Visibility.Collapsed;
            BtnEnvStoreRestore.Visibility = !storeOk ? Visibility.Visible : Visibility.Collapsed;
            BtnEnvNicFix.Visibility = !nicOk ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            LogService.Log(ex.Message);
        }
        finally
        {
            _envBusy = false;
            SetEnvButtonsEnabled(true);
        }
    }

    private async void BtnEnvWingetInstall_Click(object sender, RoutedEventArgs e) => await EnvWingetInstallAsync(false);

    private async void BtnEnvWingetStore_Click(object sender, RoutedEventArgs e) => await EnvWingetInstallAsync(true);

    private async Task EnvWingetInstallAsync(bool withStore)
    {
        if (_envBusy) return;
        _envBusy = true;
        SetEnvButtonsEnabled(false);
        var progress = new Progress<string>(LogService.Log);
        try
        {
            if (withStore) await WingetBootstrapService.RestoreStoreAsync(progress);
            var ok = await WingetBootstrapService.InstallAsync(progress);
            LogService.Log(L10n.T(ok ? "winget.ui.done" : "winget.ui.failed"));
            if (withStore && ok)
                ThemedMessageBox.Show(L10n.T("winget.store.triggered"), L10n.T("env.title"),
                    MessageBoxButton.OK, MessageBoxImage.Information, this);
        }
        catch (Exception ex)
        {
            LogService.Log(ex.Message);
            ThemedMessageBox.Show(L10n.T("env.downloadFailed"), L10n.T("env.title"),
                MessageBoxButton.OK, MessageBoxImage.Warning, this);
        }
        finally
        {
            _envBusy = false;
            await RefreshEnvironmentAsync();
        }
    }

    private async void BtnEnvStoreRestore_Click(object sender, RoutedEventArgs e)
    {
        if (_envBusy) return;
        _envBusy = true;
        SetEnvButtonsEnabled(false);
        try
        {
            await WingetBootstrapService.RestoreStoreAsync(new Progress<string>(LogService.Log));
            ThemedMessageBox.Show(L10n.T("winget.store.triggered"), L10n.T("env.title"),
                MessageBoxButton.OK, MessageBoxImage.Information, this);
        }
        finally
        {
            _envBusy = false;
            await RefreshEnvironmentAsync();
        }
    }

    private async void BtnEnvWingetUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_envBusy) return;
        _envBusy = true;
        SetEnvButtonsEnabled(false);
        try
        {
            await WingetBootstrapService.SelfUpdateAsync(new Progress<string>(LogService.Log));
        }
        finally
        {
            _envBusy = false;
            await RefreshEnvironmentAsync();
        }
    }

    private async void BtnEnvNicFix_Click(object sender, RoutedEventArgs e)
    {
        if (_envBusy) return;
        _envBusy = true;
        SetEnvButtonsEnabled(false);
        try
        {
            MainTabs.SelectedItem = TabDrivers.Parent;
            await TabDrivers.FixNetAsync();
        }
        finally
        {
            _envBusy = false;
            await RefreshEnvironmentAsync();
        }
    }

    private void BtnSettings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow { Owner = this };
        dialog.ShowDialog();
    }

    // ---------- профиль ----------

    private void BtnProfile_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (Button)sender, Placement = PlacementMode.Bottom };
        var save = new MenuItem { Header = L10n.T("profile.save") };
        save.Click += (_, _) => SaveProfile();
        var load = new MenuItem { Header = L10n.T("profile.load") };
        load.Click += async (_, _) => await LoadProfileAsync();
        var export = new MenuItem { Header = L10n.T("profile.export.winget") };
        export.Click += async (_, _) => await ExportWingetConfigurationAsync();
        menu.Items.Add(save);
        menu.Items.Add(load);
        menu.Items.Add(new Separator());
        menu.Items.Add(export);
        menu.IsOpen = true;
    }

    /// <summary>
    /// Профиль в формате winget configuration: набор приложений можно применить
    /// командой `winget configure`, не запуская это приложение.
    /// </summary>
    private async Task ExportWingetConfigurationAsync()
    {
        await TabApps.EnsureReadyAsync();
        var profile = ProfileService.Capture(TabApps.SelectedAppIds, TabTweaks.SelectedTweakIds,
            TabBloat.SelectedBloatIds, L10n.T("profile.export.defaultName"));

        if (profile.Apps.Count == 0)
        {
            ThemedMessageBox.Show(L10n.T("profile.export.empty"), L10n.T("profile.title"),
                MessageBoxButton.OK, MessageBoxImage.Information, this);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = L10n.T("profile.export.winget"),
            Filter = L10n.T("profile.export.filter"),
            InitialDirectory = ProfileService.DefaultDirectory,
            FileName = "configuration.dsc.yaml"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var catalog = await ConfigService.LoadAppsAsync();
            var byId = catalog.Categories.SelectMany(c => c.Apps)
                .GroupBy(a => a.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().WingetId, StringComparer.OrdinalIgnoreCase);
            var text = ProfileService.ToWingetConfiguration(profile, id => byId.TryGetValue(id, out var w) ? w : null);

            Directory.CreateDirectory(ProfileService.DefaultDirectory);
            await File.WriteAllTextAsync(dialog.FileName, text);
            LogService.Log(L10n.T("profile.export.done", Path.GetFileName(dialog.FileName), profile.Apps.Count));
            ThemedMessageBox.Show(L10n.T("profile.export.done", Path.GetFileName(dialog.FileName), profile.Apps.Count),
                L10n.T("profile.title"), MessageBoxButton.OK, MessageBoxImage.Information, this);
        }
        catch (Exception ex)
        {
            LogService.Log(L10n.T("profile.error", ex.Message));
            ThemedMessageBox.Show(L10n.T("profile.error", ex.Message), L10n.T("profile.title"),
                MessageBoxButton.OK, MessageBoxImage.Error, this);
        }
    }

    private async void SaveProfile()
    {
        // Каталог читается в фоне: без ожидания профиль сохранился бы пустым.
        await TabApps.EnsureReadyAsync();

        Directory.CreateDirectory(ProfileService.DefaultDirectory);
        var dialog = new SaveFileDialog
        {
            Title = L10n.T("profile.save"),
            Filter = ProfileService.FileFilter,
            InitialDirectory = ProfileService.DefaultDirectory,
            FileName = ProfileService.SuggestedFileName()
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var profile = ProfileService.Capture(TabApps.SelectedAppIds, TabTweaks.SelectedTweakIds,
                TabBloat.SelectedBloatIds, Path.GetFileNameWithoutExtension(dialog.FileName));
            ProfileService.Save(dialog.FileName, profile);
            var summary = L10n.T("profile.saved", profile.Apps.Count, profile.Tweaks.Count, profile.Bloat.Count);
            LogService.Log(summary);
            ThemedMessageBox.Show(summary, L10n.T("profile.title"),
                MessageBoxButton.OK, MessageBoxImage.Information, this);
        }
        catch (Exception ex)
        {
            LogService.Log(ex.Message);
            ThemedMessageBox.Show(L10n.T("profile.error", ex.Message), L10n.T("profile.title"),
                MessageBoxButton.OK, MessageBoxImage.Error, this);
        }
    }

    private async Task LoadProfileAsync()
    {
        Directory.CreateDirectory(ProfileService.DefaultDirectory);
        var dialog = new OpenFileDialog
        {
            Title = L10n.T("profile.load"),
            Filter = ProfileService.FileFilter,
            InitialDirectory = ProfileService.DefaultDirectory
        };
        if (dialog.ShowDialog(this) != true) return;

        var profile = ProfileService.Load(dialog.FileName);
        if (profile == null)
        {
            ThemedMessageBox.Show(L10n.T("profile.error", Path.GetFileName(dialog.FileName)),
                L10n.T("profile.title"), MessageBoxButton.OK, MessageBoxImage.Warning, this);
            return;
        }

        TabApps.ApplyAppSelection(profile.Apps);
        await TabTweaks.ApplyTweakSelectionAsync(profile.Tweaks);
        TabBloat.ApplyBloatSelection(profile.Bloat);

        var summary = L10n.T("profile.loaded", profile.Apps.Count, profile.Tweaks.Count, profile.Bloat.Count);
        LogService.Log(summary);
        ThemedMessageBox.Show(summary, L10n.T("profile.title"),
            MessageBoxButton.OK, MessageBoxImage.Information, this);
    }

    /// <summary>Открывает каталог с приложением, которое устраняет найденную проблему.</summary>
    private async void OnHealthFixRequested(string appId)
    {
        MainTabs.SelectedItem = TabApps.Parent;
        await TabApps.SelectCatalogAppAsync(appId);
    }

    /// <summary>Отчёт о работе за сеанс: пишется в HTML и открывается в браузере.</summary>
    private void BtnReport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = ReportService.WriteHtml();
            LogService.Log(L10n.T("report.saved", path));
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            LogService.Log(L10n.T("report.error", ex.Message));
            ThemedMessageBox.Show(L10n.T("report.error", ex.Message), L10n.T("report.title"),
                MessageBoxButton.OK, MessageBoxImage.Error, this);
        }
    }

    private void BtnOpenLog_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(LogService.LogDirectory);
        Process.Start(new ProcessStartInfo(LogService.LogDirectory) { UseShellExecute = true });
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) await HandlePackDropAsync(paths);
    }

    public async Task HandlePackDropAsync(string[] paths)
    {
        if (paths.Length == 0) return;
        var dir = ResolvePackDrop(paths[0]);
        if (dir == null)
        {
            ThemedMessageBox.Show(L10n.T("drivers.offline.packInvalid"), L10n.T("drivers.offline.title"),
                MessageBoxButton.OK, MessageBoxImage.Warning, this);
            return;
        }
        MainTabs.SelectedItem = TabDrivers.Parent;
        await TabDrivers.UsePackAsync(dir);
    }

    /// <summary>Папка или файл внутри пака; допускается вложенная папка DriverPack.</summary>
    public static string? ResolvePackDrop(string path)
    {
        var dir = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        if (dir == null) return null;
        if (DriverPackService.IsPack(dir)) return dir;
        var nested = Path.Combine(dir, DriverPackService.PackDirName);
        return DriverPackService.IsPack(nested) ? nested : null;
    }

    private void OnLogEntry(string line)
    {
        if (Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(() =>
        {
            _pendingLogLines.Enqueue(line);
            StatusText.Content = line.Length > 140 ? line[..140] + "…" : line;
        });
    }

    /// <summary>Вставляет накопленные строки одной операцией и обрезает журнал до последних строк.</summary>
    private void FlushLog()
    {
        if (_pendingLogLines.Count == 0) return;
        var batch = new System.Text.StringBuilder();
        while (_pendingLogLines.Count > 0) batch.Append(_pendingLogLines.Dequeue()).Append(Environment.NewLine);
        TxtLog.AppendText(batch.ToString());

        var excess = TxtLog.LineCount - MaxLogLines;
        if (excess > 0)
        {
            // TextBox индексирует строки с нуля; первая строка начинается со смещения 0.
            var cut = TxtLog.GetCharacterIndexFromLineIndex(excess);
            if (cut > 0) TxtLog.Text = TxtLog.Text[cut..];
        }
        TxtLog.ScrollToEnd();
    }
}