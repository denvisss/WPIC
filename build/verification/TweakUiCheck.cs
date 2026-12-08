using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using WPIC.Models;
using WPIC.Services;
using WPIC.ViewModels;
using WPIC.Views;

internal static class Program
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../"));
    private static readonly string Data = Path.Combine(Root, "ui-data-" + Guid.NewGuid().ToString("N"));
    private static readonly string SubKey = @"Software\WPIC.UiTests\" + Guid.NewGuid().ToString("N");

    [STAThread]
    public static void Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/WindowsPostInstallClient;component/Themes/Dark.xaml", UriKind.Relative) });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/WindowsPostInstallClient;component/Themes/Icons.xaml", UriKind.Relative) });
        L10n.Initialize("ru");
        var view = new TweaksTab();
        typeof(TweaksTab).GetField("_service", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(view, new TweakService(Data));
        var window = new Window { Content = view, Width = 1100, Height = 780, Left = -20000, Top = 0, ShowActivated = false, Title = "WPIC isolated UI verification" };
        window.Loaded += async (_, _) =>
        {
            try
            {
                await Until(() => ((List<TweakVm>)Get(view, "_items")).Count == 65);
                var items = (List<TweakVm>)Get(view, "_items");
                await Until(() => items.All(v => v.Status.Length > 0));
                // Проверка не должна зависеть от языка системы: префикс берётся из L10n.
                var errorPrefix = L10n.T("tweaks.status.error").Split('{')[0].Trim();
                Check(items.All(v => !v.Status.StartsWith(errorPrefix, StringComparison.CurrentCultureIgnoreCase)),
                    "all native statuses readable");
                var groups = (StackPanel)view.FindName("PanelGroups")!;
                await Until(() => groups.Children.Count == 6);
                view.UpdateLayout();
                Check(groups.Children.OfType<Expander>().All(e => !e.IsExpanded), "all six categories collapsed by default");
                Check(groups.Children.OfType<Expander>().All(e => Descendants(e).OfType<System.Windows.Shapes.Path>().Any(p => p.Stroke is GradientBrush)), "gradient icon in every category header");
                // Визуальное дерево строится при layout: на медленной машине (CI)
                // проверка могла пройти раньше, чем дерево было готово.
                await Until(() => Descendants(groups).OfType<TextBlock>().Any(t => t.Text == L10n.T("tweak.cat.gaming")));
                Check(Descendants(groups).OfType<TextBlock>().Any(t => t.Text == L10n.T("tweak.cat.gaming")), "gaming category header localized");
                foreach (var expander in groups.Children.OfType<Expander>()) expander.IsExpanded = true;
                view.UpdateLayout();
                view.UpdateLayout();
                var expected = new Dictionary<string, Color>
                {
                    ["green"] = ((SolidColorBrush)app.Resources["Brush.Success"]).Color,
                    ["yellow"] = ((SolidColorBrush)app.Resources["Brush.Warning"]).Color,
                    ["red"] = ((SolidColorBrush)app.Resources["Brush.Danger"]).Color
                };
                Check(items.All(v => DotColor(view, v) == expected[v.Risk]), "risk dots colored per risk");
                var all = groups.Children.OfType<Expander>().ToList();
                var first = all.First();
                foreach (var expander in all) expander.IsExpanded = false;
                view.UpdateLayout();
                Check(RowsOf(first).Any() && RowsOf(first).All(b => !b.IsVisible), "collapsed category hides its rows");
                await Capture(window, "tweaks-ru-collapsed.png");
                first.IsExpanded = true;
                view.UpdateLayout();
                Check(RowsOf(first).All(b => b.IsVisible), "expanded category shows its rows");
                await Capture(window, "tweaks-ru-top.png");
                var scroll = Descendants(view).OfType<ScrollViewer>().First();
                scroll.ScrollToEnd();
                await Capture(window, "tweaks-ru-bottom.png");
                var explorerSelectAll = SelectAllOf(groups.Children.OfType<Expander>().First());
                explorerSelectAll.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                view.UpdateLayout();
                var selectedCount = items.Count(v => v.IsSelected);
                Check(selectedCount == 13, "select all picks supported rows of the category");
                Check(((TextBlock)view.FindName("TxtSelected")).Text == L10n.T("tweaks.selected", selectedCount), "selected counter updated");
                await Capture(window, "tweaks-select-all.png");
                explorerSelectAll.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(items.All(v => !v.IsSelected), "second click clears the category");
                Check(explorerSelectAll.IsChecked == false, "select-all unchecked after clear");
                L10n.SetLanguage("en");
                await Task.Delay(250);
                Check(items.All(v => !v.Name.Any(c => c >= 'А' && c <= 'я')), "all names localized");
                Check(SelectAllOf(groups.Children.OfType<Expander>().First()).Content.ToString() == L10n.T("tweaks.selectAll"), "select-all label localized");
                view.UpdateLayout();
                await Capture(window, "tweaks-en-bottom.png");
                window.Width = 740;
                app.Resources.MergedDictionaries[0] = new ResourceDictionary { Source = new Uri("/WindowsPostInstallClient;component/Themes/Light.xaml", UriKind.Relative) };
                await Capture(window, "tweaks-en-narrow-light.png");
                L10n.SetLanguage("ru");
                window.Width = 1100;
                app.Resources.MergedDictionaries[0] = new ResourceDictionary { Source = new Uri("/WindowsPostInstallClient;component/Themes/Dark.xaml", UriKind.Relative) };
                var fixture = new TweakVm(new Tweak
                {
                    Id = "ui-fixture", Name = "Изолированная проверка применения и отката",
                    Description = "Только временный тестовый ключ; системные настройки не меняются.",
                    Actions = [new TweakAction { Type = "registry", Key = "HKCU\\" + SubKey, ValueName = "Setting", Value = "1" }]
                });
                var unavailable = new TweakVm(new Tweak
                {
                    Id = "unsupported", Name = "Недоступный твик", MinBuild = int.MaxValue,
                    Actions = [new TweakAction { Type = "registry", Key = "HKCU\\" + SubKey, ValueName = "NeverWrite", Value = "1" }]
                });
                var list = new List<TweakVm> { fixture, unavailable };
                SetField(view, "_items", list);
                Invoke(view, "BuildGroups");
                foreach (var expander in groups.Children.OfType<Expander>()) expander.IsExpanded = true;
                view.UpdateLayout();
                await Click(view, "BtnRefresh");
                await Until(() => fixture.Status.Length > 0);
                var boxes = Descendants(view).OfType<CheckBox>().Where(b => b.DataContext is TweakVm).ToList();
                Check(boxes.Count == 2, "fixture checkboxes present");
                Check(!boxes.Single(b => ReferenceEquals(b.DataContext, unavailable)).IsEnabled, "unsupported selection disabled");
                await Click(view, "BtnApply", "msg.ok");
                Check(ReadValue() == null, "empty selection changes nothing");
                var selected = boxes.Single(b => ReferenceEquals(b.DataContext, fixture));
                selected.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                Check(fixture.IsSelected, "checkbox two-way binding");
                await Click(view, "BtnApply", "msg.no");
                Check(ReadValue() == null && !Directory.Exists(Data), "cancel changes nothing");
                await Click(view, "BtnApply", "msg.yes");
                Check(Equals(ReadValue(), 1), "apply writes only fixture");
                Check(fixture.Status == L10n.T("tweaks.status.applied"), "applied status refreshed");
                Check(Directory.GetFiles(Data, "registry-backup.json", SearchOption.AllDirectories).Length == 1, "UI writes isolated backup");
                await Capture(window, "tweaks-ui-applied.png");
                await Click(view, "BtnUndo", "msg.yes");
                Check(ReadValue() == null, "undo restores absence");
                Check(fixture.Status == L10n.T("tweaks.status.notApplied"), "undo status refreshed");
                Check(((Button)view.FindName("BtnApply")).IsEnabled && groups.IsEnabled, "controls reenabled");
                await Capture(window, "tweaks-ui-undone.png");
                Console.WriteLine("UI_CHECK_PASSED: catalog=65; 6 expanders with icons, collapsed by default; collapse/expand; select-all + counter; RU/EN; dark/light; narrow layout; apply/undo isolated; unsupported");

                // --- баннер winget на вкладке поиска ---
                var apps = new AppsTab();
                var appsWindow = new Window { Content = apps, Width = 1100, Height = 780, Left = -20000, Top = 0, ShowActivated = false, Title = "winget banner check" };
                appsWindow.Show();
                // Проверяется поведение интерфейса, а не наличие winget в системе:
                // на CI-раннере его может не быть, поэтому состояние задаётся вручную.
                await Until(() => !(bool)Get(apps, "_wingetChecking"));
                SetField(apps, "_wingetInstalled", true);
                Invoke(apps, "UpdateWingetUi");
                Check(((TextBlock)apps.FindName("TxtWingetBadge")).Visibility == Visibility.Collapsed, "badge hidden when winget installed");
                SetField(apps, "_wingetInstalled", false);
                Invoke(apps, "UpdateWingetUi");
                var subTabs = (TabControl)apps.FindName("SubTabs");
                subTabs.SelectedItem = subTabs.Items.Cast<TabItem>().Single(t => t.Name == "TabSearch");
                await Capture(appsWindow, "winget-banner-missing.png");
                Check(((TextBlock)apps.FindName("TxtWingetBadge")).Visibility == Visibility.Visible, "badge visible when winget missing");
                Check(((Border)apps.FindName("WingetBanner")).Visibility == Visibility.Visible, "banner visible when winget missing");
                Check(((Button)apps.FindName("BtnWingetInstall")).Visibility == Visibility.Visible, "install button offered when winget missing");
                SetField(apps, "_wingetInstalled", true);
                Invoke(apps, "UpdateWingetUi");
                Check(((Border)apps.FindName("WingetBanner")).Visibility == Visibility.Collapsed, "banner hidden when winget installed");
                await Capture(appsWindow, "winget-banner-ok.png");
                appsWindow.Close();

                // --- drag&drop пака драйверов на главное окно ---
                var settingsPath = Path.Combine(LogService.DataDirectory, "settings.json");
                var settingsBackup = File.Exists(settingsPath) ? File.ReadAllBytes(settingsPath) : null;
                var dropPack = Path.Combine(Data, "drop-pack");
                Directory.CreateDirectory(dropPack);
                File.WriteAllText(Path.Combine(dropPack, "index.tsv"),
                    string.Join("\t", @"PCI\VEN_8086&DEV_15B8", @"Intel\LAN\10x64\23.0\e1d.inf", "Intel", "02/13/2024,23.0", "Intel", "0", "Ethernet"));
                File.WriteAllText(Path.Combine(dropPack, "WPIC-Drivers.7z"), "");
                var main = new WPIC.MainWindow { Left = -20000, Top = 0, ShowActivated = false, Width = 1100, Height = 780 };
                main.Show();
                await Task.Delay(600);
                await main.HandlePackDropAsync(new[] { dropPack });
                await Until(() => ((TabControl)main.FindName("MainTabs")).SelectedIndex == 3);
                var drivers = (DriversTab)main.FindName("TabDrivers");
                var packStatus = (TextBlock)drivers.FindName("TxtPackStatus");
                await Until(() => packStatus.Text.Contains(dropPack));
                Check(true, "drop switches to drivers tab and loads the pack");
                await Capture(main, "drop-pack.png");
                main.Close();
                if (settingsBackup != null) File.WriteAllBytes(settingsPath, settingsBackup);
                else if (File.Exists(settingsPath)) File.Delete(settingsPath);
            }
            catch (Exception ex)
            {
                Environment.ExitCode = 1;
                Console.WriteLine(ex);
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(SubKey, false);
                if (Directory.Exists(Data)) Directory.Delete(Data, true);
                window.Close();
                app.Shutdown();
            }
        };
        app.Run(window);
    }

    private static object? ReadValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(SubKey);
        return key?.GetValue("Setting");
    }

    private static IEnumerable<Border> RowsOf(DependencyObject root) =>
        Descendants(root).OfType<Border>().Where(b => b.DataContext is TweakVm);

    private static CheckBox SelectAllOf(Expander expander) =>
        Descendants(expander).OfType<CheckBox>().Single(c => Equals(c.Content, L10n.T("tweaks.selectAll")));

    private static async Task Click(TweaksTab view, string name, string? answer = null)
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
                var button = Descendants(dialog).OfType<Button>().SingleOrDefault(b => Equals(b.Content, L10n.T(answer)));
                if (button == null) { dialog.Close(); return; }
                answered = true;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            timer.Start();
        }
        ((Button)view.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => !((bool)typeof(TweaksTab).GetField("_busy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!));
        timer?.Stop();
        if (answer != null) Check(answered, "expected dialog answered");
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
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

    private static Color DotColor(DependencyObject root, object vm)
    {
        var row = Descendants(root).OfType<Border>().First(b => ReferenceEquals(b.DataContext, vm));
        return ((SolidColorBrush)Descendants(row).OfType<System.Windows.Shapes.Ellipse>().First().Fill).Color;
    }

    private static object Get(object target, string field) =>
        target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static void SetField(object target, string field, object value) =>
        target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    private static object? Invoke(object target, string method) =>
        target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, null);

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
