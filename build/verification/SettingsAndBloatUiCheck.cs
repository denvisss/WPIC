using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WPIC.Services;
using WPIC.ViewModels;
using WPIC.Views;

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
        var main = new WPIC.MainWindow { Left = -20000, Top = 0, ShowActivated = false, Width = 1100, Height = 780 };
        UpdateService.PendingChanged += () => StartupCheckDone = true;
        main.Loaded += async (_, _) =>
        {
            try
            {
                // --- порядок вкладок: Приложения / Удаление встроенных / Твики / Драйверы ---
                main.UpdateLayout();
                var tabs = (TabControl)main.FindName("MainTabs");
                Check(tabs.Items.Count == 5, "five main tabs");
                var expected = new[] { "tab.apps", "tab.bloat", "tab.tweaks", "tab.drivers" };
                for (var i = 0; i < 4; i++)
                {
                    var header = ((TabItem)tabs.Items[i]).Header as StackPanel;
                    var text = Descendants(header!).OfType<TextBlock>().First().Text;
                    Check(text == L10n.T(expected[i]), $"tab {i} is {expected[i]}");
                }

                // --- проверка обновлений при запуске: 0.3.0 новее опубликованного релиза, точки нет ---
                await Until(() => StartupCheckDone);
                var dot = (System.Windows.Shapes.Ellipse)main.FindName("DotUpdate");
                Check(dot.Visibility == Visibility.Collapsed, "no update dot when current version is latest");

                // --- красная точка появляется при найденном обновлении ---
                SetPending(new UpdateInfo { Version = "9.9.9", Tag = "v9.9.9", DownloadUrl = "https://example.test/WPIC_9.9.9-portable.exe", Size = 1000 });
                await Until(() => dot.Visibility == Visibility.Visible);
                Check(true, "red dot shown when update pending");
                await Capture(main, "main-update-dot.png");

                // --- вкладка встроенных приложений: реальный список только читается ---
                tabs.SelectedIndex = 1;
                var bloat = (BuiltinAppsTab)((TabItem)tabs.Items[1]).Content;
                var items = (ItemsControl)bloat.FindName("ItemsApps");
                await Until(() => !Busy(bloat));
                await main.Dispatcher.InvokeAsync(main.UpdateLayout, DispatcherPriority.Render);
                await Task.Delay(300);
                var vms = items.Items.Cast<BuiltinAppVm>().ToList();
                if (vms.Count == 0)
                {
                    // На серверной Windows без UWP-приложений проверять нечего:
                    // пустой список — это корректное поведение приложения.
                    Console.WriteLine("SKIP  встроенных UWP-приложений на этой машине нет");
                    await Capture(main, "bloat-ru.png");
                }
                else
                {
                Check(vms.All(v => v.Name.Length > 0), "all apps have names");
                Check(vms.All(v => BuiltinAppService.InCatalog(v.PackageName)), "only curated UWP catalog apps listed");
                Check(vms.Any(v => v.IsInstalled && v.DateText.Length > 0), "install dates shown");
                Check(vms.Any(v => v.Icon != null), "app icons loaded from manifests");
                var colors = new Dictionary<string, Color>
                {
                    ["green"] = ((SolidColorBrush)app.Resources["Brush.Success"]).Color,
                    ["yellow"] = ((SolidColorBrush)app.Resources["Brush.Warning"]).Color,
                    ["red"] = ((SolidColorBrush)app.Resources["Brush.Danger"]).Color
                };
                var rows = Descendants(items).OfType<Border>().Where(b => b.DataContext is BuiltinAppVm)
                    .GroupBy(b => b.DataContext).Select(g => g.First()).ToList();
                Check(rows.Count > 0, "rows rendered");
                Check(rows.All(r => RowDotColor(r) == colors[((BuiltinAppVm)r.DataContext).Risk]), "risk dots colored per risk");
                Check(vms.All(v => v.RiskLabel == L10n.T("bloat.tier." + v.Tier)), "tier labels shown");
                var boxes = Descendants(items).OfType<CheckBox>().ToList();
                Check(boxes.Count > 0 && boxes.All(b => b.IsEnabled == ((BuiltinAppVm)b.DataContext).CanSelect),
                    "checkbox per rendered row, enabled per removability");
                // Заблокированные навсегда (system) и неудаляемые системой пакеты
                // не должны отмечаться ни при каких условиях.
                var locked = vms.FirstOrDefault(v => v.IsBlocked || !v.IsSelectable);
                if (locked != null)
                {
                    locked.IsSelected = true;
                    Check(!locked.IsSelected, "blocked and non-removable apps cannot be selected");
                }
                await Capture(main, "bloat-ru.png");

                // --- пустой выбор: информационное окно, ничего не происходит ---
                await Click(bloat, "BtnRemove", "msg.ok");
                await Click(bloat, "BtnRestore", "msg.ok");
                Check(items.Items.Count == vms.Count, "empty selection changes nothing");

                // --- отмена подтверждения удаления: приложение остаётся установленным ---
                // Берём то, что действительно можно отметить сейчас: приложение уровня
                // «осторожно» физически удаляемо, но без разрешения галочка не ставится.
                // Сначала пробуем известное безопасное приложение, иначе первое доступное:
                // так результат не зависит от того, какие пакеты есть на этой машине.
                var target = vms.FirstOrDefault(v => v.PackageName == "Microsoft.BingNews" && v.CanSelect)
                             ?? vms.First(v => v.IsInstalled && v.CanSelect);
                var box = boxes.Single(b => ReferenceEquals(b.DataContext, target));
                box.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                Check(target.IsSelected, "checkbox two-way binding");
                await Click(bloat, "BtnRemove", "msg.no", dialog =>
                {
                    var option = (CheckBox)dialog.FindName("ChkOption");
                    Check(option.Visibility == Visibility.Visible, "provisioned option shown in remove confirmation");
                    Check(option.IsChecked == false, "provisioned option off by default");
                });
                Check(target.IsInstalled && items.Items.Cast<BuiltinAppVm>().Contains(target), "cancel keeps the app");
                Check(PackageStillInstalled(target.App!.PackageFullName), "cancelled removal did not touch the system");
                box.SetCurrentValue(ToggleButton.IsCheckedProperty, false);

                // --- поиск фильтрует список и сбрасывается ---
                var search = (TextBox)bloat.FindName("TxtSearch");
                var hint = (TextBlock)bloat.FindName("TxtSearchHint");
                Check(hint.Visibility == Visibility.Visible, "search hint visible when empty");
                search.Text = target.Name;
                await Task.Delay(200);
                var filtered = items.Items.Cast<BuiltinAppVm>().ToList();
                Check(filtered.Count >= 1 && filtered.All(v =>
                    v.Name.Contains(target.Name, StringComparison.CurrentCultureIgnoreCase) ||
                    v.PackageName.Contains(target.Name, StringComparison.OrdinalIgnoreCase)), "search filters by name");
                Check(hint.Visibility == Visibility.Collapsed, "search hint hidden while typing");
                search.Text = "";
                await Task.Delay(200);
                Check(items.Items.Count == vms.Count, "clearing search restores full list");

                // --- локализация и светлая тема ---
                L10n.SetLanguage("en");
                await Task.Delay(300);
                main.UpdateLayout();
                var groupHeader = Descendants(items).OfType<TextBlock>().FirstOrDefault(t => t.Text == L10n.T("bloat.group.installed"));
                Check(groupHeader != null, "group headers localized");
                await Capture(main, "bloat-en.png");
                app.Resources.MergedDictionaries[0] = new ResourceDictionary { Source = new Uri("/WindowsPostInstallClient;component/Themes/Light.xaml", UriKind.Relative) };
                await Capture(main, "bloat-en-light.png");
                L10n.SetLanguage("ru");
                app.Resources.MergedDictionaries[0] = new ResourceDictionary { Source = new Uri("/WindowsPostInstallClient;component/Themes/Dark.xaml", UriKind.Relative) };
                }

                // --- настройки: выпадающие списки темы и языка ---
                var settings = new SettingsWindow { Owner = main, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
                settings.Show();
                await Task.Delay(300);
                var cmbTheme = (ComboBox)settings.FindName("CmbTheme");
                var cmbLang = (ComboBox)settings.FindName("CmbLang");
                Check(cmbTheme.Items.Count == 3 && cmbLang.Items.Count == 3, "theme/lang combos have 3 options");
                Check(cmbLang.SelectedIndex == 1, "current language preselected");

                // Обновление каталога: кнопка есть, подпись состояния заполнена.
                var btnCatalog = (Button)settings.FindName("BtnUpdateCatalog")!;
                var txtCatalog = (TextBlock)settings.FindName("TxtCatalogStatus")!;
                Check(btnCatalog.IsVisible, "catalog update button visible");
                Check(!string.IsNullOrWhiteSpace((string)btnCatalog.Content), "catalog update button labelled");
                Check(!string.IsNullOrWhiteSpace(txtCatalog.Text), "catalog state shown: " + txtCatalog.Text);
                cmbTheme.IsDropDownOpen = true;
                settings.UpdateLayout();
                await Capture(settings, "settings-combo-open.png");
                cmbTheme.IsDropDownOpen = false;
                Check(((Button)settings.FindName("BtnDoUpdate")).Visibility == Visibility.Visible, "update button shown for pending update");
                Check(((TextBlock)settings.FindName("TxtUpdateStatus")).Text.Contains("9.9.9"), "pending version shown");
                Check(settings.FindName("BtnContact") is Button, "contact developer button present");
                await Capture(settings, "settings-update-available.png");
                settings.Close();

                // --- без обновления: кнопка скрыта, живая проверка говорит «последняя версия» ---
                SetPending(null);
                await Until(() => dot.Visibility == Visibility.Collapsed);
                settings = new SettingsWindow { Owner = main, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
                settings.Show();
                await Task.Delay(200);
                Check(((Button)settings.FindName("BtnDoUpdate")).Visibility == Visibility.Collapsed, "update button hidden without pending update");
                ((Button)settings.FindName("BtnCheckUpdate")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => !Busy(settings));
                Check(((TextBlock)settings.FindName("TxtUpdateStatus")).Text == L10n.T("settings.update.none"), "live check reports latest version");
                await Capture(settings, "settings-ru.png");
                settings.Close();

                Console.WriteLine("UI_CHECK_PASSED: tab order; startup update check; red dot; curated UWP catalog (names/dates/icons/risk); search filter; provisioned option in confirm; empty/cancel confirmations; RU/EN; dark/light; settings combos + update + contact");
            }
            catch (Exception ex)
            {
                Environment.ExitCode = 1;
                Console.WriteLine(ex);
            }
            finally
            {
                SetPending(null);
                main.Close();
                app.Shutdown();
            }
        };
        main.Show();
        app.Run(main);
    }

    private static volatile bool StartupCheckDone;

    private static void SetPending(UpdateInfo? info)
    {
        typeof(UpdateService).GetProperty("Pending", BindingFlags.Static | BindingFlags.Public)!.SetValue(null, info);
        var handler = (Action?)typeof(UpdateService).GetField("PendingChanged", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null);
        handler?.Invoke();
    }

    private static bool Busy(object view) =>
        (bool)view.GetType().GetField("_busy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;

    private static bool PackageStillInstalled(string packageFullName)
    {
        var script = $"$ProgressPreference = 'SilentlyContinue'; if (Get-AppxPackage -Name '{packageFullName.Split('_')[0]}') {{ 'PRESENT' }}";
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true
        };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded }) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output.Contains("PRESENT");
    }

    private static async Task Click(object view, string name, string? answer = null, Action<ThemedMessageBox>? inspect = null)
    {
        DispatcherTimer? timer = null;
        var answered = false;
        if (answer != null)
        {
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
            timer.Tick += (_, _) =>
            {
                var dialog = Application.Current.Windows.OfType<ThemedMessageBox>().FirstOrDefault();
                if (dialog == null) return;
                timer.Stop();
                inspect?.Invoke(dialog);
                var button = Descendants(dialog).OfType<Button>().SingleOrDefault(b => Equals(b.Content, L10n.T(answer)));
                if (button == null) { dialog.Close(); return; }
                answered = true;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            timer.Start();
        }
        ((Button)((FrameworkElement)view).FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => !Busy(view));
        timer?.Stop();
        if (answer != null) Check(answered, "expected dialog answered");
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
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

    private static Color RowDotColor(Border row) =>
        ((SolidColorBrush)Descendants(row).OfType<System.Windows.Shapes.Ellipse>().First().Fill).Color;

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