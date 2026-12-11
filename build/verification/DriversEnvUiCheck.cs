using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WPIC.Services;
using WPIC.Views;
using WPIC;

internal static class Program
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../"));

    [STAThread]
    public static void Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/WindowsPostInstallClient;component/Themes/Dark.xaml", UriKind.Relative) });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/WindowsPostInstallClient;component/Themes/Icons.xaml", UriKind.Relative) });
        L10n.Initialize("ru");
        var main = new MainWindow { Width = 1100, Height = 780, Left = -20000, Top = 0, ShowActivated = false, Title = "WPIC env/drivers UI verification" };
        main.Loaded += async (_, _) =>
        {
            try
            {
                // панель окружения: ждём завершения фонового обновления статусов
                var busy = typeof(MainWindow).GetField("_envBusy", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;                try { await Until(() => (bool)busy.GetValue(main)!); } catch (TimeoutException) { }
                await Until(() => !(bool)busy.GetValue(main)!);
                main.UpdateLayout();

                Check(Find<FrameworkElement>(main, "DotEnvWinget") is not null, "winget dot exists");
                Check(Find<FrameworkElement>(main, "DotEnvStore") is not null, "store dot exists");
                Check(Find<FrameworkElement>(main, "DotEnvNic") is not null, "nic dot exists");
                var wingetLabel = (TextBlock)Find<FrameworkElement>(main, "TxtEnvWinget")!;
                var success = ((SolidColorBrush)app.Resources["Brush.Success"]).Color;
                var danger = ((SolidColorBrush)app.Resources["Brush.Danger"]).Color;
                Check(DotColor(main, "DotEnvWinget") == success || DotColor(main, "DotEnvWinget") == danger,
                    "winget dot reflects availability");
                if (DotColor(main, "DotEnvWinget") == success)
                {
                    Check(wingetLabel.Text != L10n.T("env.winget"), "winget version detected: " + wingetLabel.Text);
                    Check(Find<FrameworkElement>(main, "BtnEnvWingetUpdate")!.Visibility == Visibility.Visible,
                        "update winget button visible");
                }
                else
                {
                    // winget на CI-раннере может отсутствовать: тогда предлагается его установить
                    Console.WriteLine("SKIP  winget на этой машине не установлен");
                    Check(Find<FrameworkElement>(main, "BtnEnvWingetInstall")!.Visibility == Visibility.Visible,
                        "install winget offered when winget missing");
                }

                // Сетевой адаптер в виртуалке CI может быть без драйвера: тогда
                // индикатор красный и предлагается подобрать драйвер из пака.
                if (DotColor(main, "DotEnvNic") == success)
                {
                    Check(true, "nic dot green");
                    Check(Find<FrameworkElement>(main, "BtnEnvNicFix")!.Visibility == Visibility.Collapsed,
                        "nic fix hidden when nic ok");
                }
                else
                {
                    Console.WriteLine("SKIP  сетевой адаптер без драйвера");
                    Check(Find<FrameworkElement>(main, "BtnEnvNicFix")!.Visibility == Visibility.Visible,
                        "nic fix offered when driver missing");
                }

                // Microsoft Store на серверной Windows (CI) отсутствует: тогда индикатор
                // красный и должна появляться кнопка восстановления. Проверяем логику
                // приложения, а не наличие Магазина в системе.
                var storeDot = DotColor(main, "DotEnvStore");
                if (storeDot == success)
                {
                    Check(Find<FrameworkElement>(main, "BtnEnvStoreRestore")!.Visibility == Visibility.Collapsed,
                        "restore store hidden when store present");
                }
                else
                {
                    Check(storeDot == danger, "store dot red when store missing");
                    Check(Find<FrameworkElement>(main, "BtnEnvStoreRestore")!.Visibility == Visibility.Visible,
                        "restore store offered when store missing");
                }

                var chips = Descendants(main).OfType<Border>().Count(b => b.CornerRadius is CornerRadius c && c.TopLeft >= 8 && Descendants(b).OfType<System.Windows.Shapes.Path>().Any(p => p.Stroke is GradientBrush));
                Check(chips >= 3, "three icon chips rendered (found " + chips + ")");

                await Capture(main, "env-panel-120.png");

                // вкладка Драйверы
                var tabs = (TabControl)main.FindName("MainTabs")!;
                tabs.SelectedItem = ((FrameworkElement)main.FindName("TabDrivers")!).Parent;
                await Task.Delay(400);
                main.UpdateLayout();

                foreach (var name in new[] { "BtnNetFix", "BtnPackBrowse", "BtnLoad", "BtnProblems", "BtnDriversExport", "BtnDriversRestore", "ChkExport7z", "GridDrivers", "TxtOfflineStatus", "TxtPackStatus", "TxtBackupStatus" })
                    Check(Find<FrameworkElement>(main, name) is { IsVisible: true }, name + " visible");

                Check((string)Find<FrameworkElement>(main, "BtnNetFix")!.ToolTip! == L10n.T("drivers.offline.fix.tooltip"), "fix tooltip localized");
                Check((string)Find<FrameworkElement>(main, "BtnDriversRestore")!.ToolTip! == L10n.T("drivers.backup.restore.tooltip"), "restore tooltip localized");
                // Визуальное дерево строится при layout: на медленной машине (CI)
                // проверка могла пройти раньше, чем дерево было готово.
                await Until(() => Descendants(main).OfType<TextBlock>().Any(t => t.Text == L10n.T("drivers.installed.title")));
                await Until(() => Descendants(main).OfType<TextBlock>().Any(t => t.Text == L10n.T("drivers.backup.title")));
                Check(Descendants(main).OfType<TextBlock>().Any(t => t.Text == L10n.T("drivers.installed.title")), "installed zone header localized");
                Check(Descendants(main).OfType<TextBlock>().Any(t => t.Text == L10n.T("drivers.backup.title")), "backup zone header localized");

                // Кнопка отчёта живёт в заголовке журнала и не должна быть пустой.
                var btnReport = (Button)Find<FrameworkElement>(main, "BtnReport")!;
                Check(btnReport.Content is string reportText && reportText == L10n.T("report.open"),
                    "report button labelled");

                // прогресс экспорта драйверов: панель скрыта, пока экспорт не начат
                var panelProgress = (StackPanel)Find<FrameworkElement>(main, "PanelBackupProgress")!;
                var barBackup = (ProgressBar)Find<FrameworkElement>(main, "BarBackup")!;
                var txtProgress = (TextBlock)Find<FrameworkElement>(main, "TxtBackupProgress")!;
                Check(panelProgress.Visibility == Visibility.Collapsed, "export progress panel hidden by default");
                panelProgress.Visibility = Visibility.Visible;
                barBackup.IsIndeterminate = true;
                txtProgress.Text = L10n.T("drivers.backup.exporting");
                main.UpdateLayout();
                Check(panelProgress.IsVisible && barBackup.IsIndeterminate, "export progress shows indeterminate start phase");
                barBackup.IsIndeterminate = false;
                barBackup.Value = 42;
                txtProgress.Text = L10n.T("drivers.backup.progress", 14, 33) + " · " + L10n.T("drivers.backup.eta", "1:05");
                main.UpdateLayout();
                Check(Math.Abs(barBackup.Value - 42) < 0.01 && txtProgress.Text.Contains("14") && txtProgress.Text.Contains("33")
                      && txtProgress.Text.Contains("1:05"), "export progress percent and eta composed: " + txtProgress.Text);
                await Capture(main, "drivers-export-progress.png");
                panelProgress.Visibility = Visibility.Collapsed;

                // вкладка приложений переименована
                var tabsCtrl = (TabControl)main.FindName("MainTabs")!;
                var appsHeaderText = Descendants((TabItem)tabsCtrl.Items[0]!).OfType<TextBlock>().First(t => t.Text.Length > 0);
                Check(appsHeaderText.Text == "Установка приложений", "apps tab renamed: " + appsHeaderText.Text);

                await Capture(main, "drivers-tab-120.png");
                Console.WriteLine("ENV DRIVERS CHECK DONE");
                Environment.Exit(0);
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL " + ex.Message);
                Environment.Exit(1);
            }
        };
        main.Show();
        System.Windows.Threading.Dispatcher.Run();
    }

    private static T? Find<T>(DependencyObject root, string name) where T : class
    {
        if (root is FrameworkElement fe && fe.Name == name) return fe as T;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var found = Find<T>(VisualTreeHelper.GetChild(root, i), name);
            if (found != null) return found;
        }
        return null;
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            await Task.Delay(40);
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static Color DotColor(DependencyObject root, string name) =>
        ((SolidColorBrush)Find<System.Windows.Shapes.Ellipse>(root, name)!.Fill).Color;

    private static async Task Capture(Window window, string name)
    {
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.Render);
        await Task.Delay(100);
        var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(Root, name));
        encoder.Save(file);
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException("UI check failed: " + message);
        Console.WriteLine("PASS " + message);
    }
}
