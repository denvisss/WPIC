using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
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

        var bloat = new BuiltinAppsTab();
        var health = new HealthTab();
        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "bloat", Content = bloat });
        tabs.Items.Add(new TabItem { Header = "health", Content = health });

        var window = new Window
        {
            Content = tabs, Width = 1100, Height = 780,
            Left = -20000, Top = 0, ShowActivated = false, Title = "WPIC bloat+health verification"
        };

        window.Loaded += async (_, _) =>
        {
            try
            {
                List<BuiltinAppVm> Items() => (List<BuiltinAppVm>)Get(bloat, "_items");
                await Until(() => Items().Count > 0, 90);
                var items = Items();
                Console.WriteLine($"PASS built-in apps loaded: {items.Count}");

                // ---------- каталог: уровни ----------
                var riskyItems = items.Where(i => i.NeedsPermission).ToList();
                var systemItems = items.Where(i => i.IsBlocked).ToList();
                Check(riskyItems.Count > 0, $"caution entries visible in the list: {riskyItems.Count}");
                Check(riskyItems.All(i => !i.CanSelect), "no risky app can be selected by default");
                Check(riskyItems.All(i => i.HasImpact), "every risky app explains what breaks");

                var safeItems = items.Where(i => !i.NeedsPermission && !i.IsBlocked).ToList();
                Check(safeItems.Count > 0, $"recommended/optional entries present: {safeItems.Count}");

                // галочка не ставится на опасном
                var store = items.FirstOrDefault(i => i.PackageName == "Microsoft.WindowsStore");
                if (store != null)
                {
                    store.IsSelected = true;
                    Check(!store.IsSelected, "selecting the Store is refused");
                }

                // ---------- каталог: фильтр категорий ----------
                var combo = (ComboBox)bloat.FindName("CmbCategory")!;
                Check(combo.Items.Count > 1, $"category filter populated: {combo.Items.Count}");
                var oemOption = combo.Items.Cast<object>()
                    .FirstOrDefault(o => o.GetType().GetProperty("Key")?.GetValue(o) as string == "oem");
                Check(oemOption != null, "OEM category present in the filter");
                Check(oemOption!.GetType().GetProperty("Name")!.GetValue(oemOption) as string != "oem",
                    "OEM category name is localized");
                combo.SelectedItem = oemOption;
                await Task.Delay(450);
                var view = (ListCollectionView)CollectionViewSource.GetDefaultView(items);
                var visible = view.Cast<BuiltinAppVm>().ToList();
                // На серверной Windows (CI) OEM-приложений нет: проверяем тогда
                // логику фильтра на другой категории, где приложения точно есть.
                var oemTotal = items.Count(i => i.Category == "oem");
                if (oemTotal > 0)
                {
                    Check(visible.Count > 0 && visible.All(i => i.Category == "oem"),
                        $"OEM filter shows only OEM apps: {visible.Count}");
                }
                else
                {
                    Console.WriteLine("SKIP  OEM-приложений на этой машине нет");
                    // Проверяем логику фильтра на той категории, где элементы точно есть
                    var anyCategory = items.GroupBy(i => i.Category)
                        .OrderByDescending(g => g.Count())
                        .Select(g => g.Key)
                        .FirstOrDefault();
                    Check(anyCategory != null, "есть хотя бы одна категория с приложениями");
                    var option = combo.Items.Cast<object>()
                        .FirstOrDefault(o => o.GetType().GetProperty("Key")?.GetValue(o) as string == anyCategory);
                    combo.SelectedItem = option;
                    await Task.Delay(450);
                    var filtered = view.Cast<BuiltinAppVm>().ToList();
                    Check(filtered.Count > 0 && filtered.All(i => i.Category == anyCategory),
                        $"category filter narrows the list: {filtered.Count}");
                    combo.SelectedItem = oemOption;
                    await Task.Delay(450);
                    Check(view.Cast<BuiltinAppVm>().All(i => i.Category == "oem"),
                        "empty category yields no rows");
                }
                await Capture(window, "bloat-oem-filter.png");
                combo.SelectedIndex = 0;
                await Task.Delay(100);

                // ---------- пресеты ----------
                var presetCombo = (ComboBox)bloat.FindName("CmbPreset")!;
                Check(presetCombo.Items.Count >= 6, $"presets listed: {presetCombo.Items.Count}");
                Check(presetCombo.DisplayMemberPath == "Name", "preset combo renders the Name property");
                await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.Render);
                var presetText = Descendants(presetCombo).OfType<TextBlock>()
                    .Select(t => t.Text).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t)) ?? "";
                Check(!presetText.Contains("PresetOption", StringComparison.Ordinal) && presetText.Length > 0,
                    "preset combo shows a readable name: " + presetText);

                // ---------- разрешение рискованного ----------
                var allow = (CheckBox)bloat.FindName("ChkAllowUnsafe")!;
                foreach (var item in items) item.AllowUnsafe = true;
                // NonRemovable пакеты остаются недоступными всегда — это отдельная защита системы.
                Check(items.Where(i => i.NeedsPermission && i.IsSelectable).All(i => i.CanSelect),
                    "risky apps become selectable when the mode is on");
                Check(items.Where(i => !i.IsSelectable).All(i => !i.CanSelect),
                    "non-removable packages stay blocked even in permission mode");
                // Системные приложения не открываются даже разрешением: после них Windows не восстановить.
                Check(systemItems.Count == 0 || systemItems.All(i => !i.CanSelect),
                    "system apps stay blocked even with permission");
                foreach (var item in items) item.AllowUnsafe = false;
                Check(items.Where(i => i.NeedsPermission).All(i => !i.CanSelect), "mode off blocks them again");

                // ---------- состояние системы ----------
                tabs.SelectedIndex = 1;
                var checks = (ItemsControl)health.FindName("ItemsChecks")!;
                await Until(() => checks.ItemsSource != null, 90);
                var rows = ((IEnumerable<HealthCheckVm>)checks.ItemsSource!).ToList();
                Check(rows.Count == 5, $"health checks rendered: {rows.Count}");
                Check(rows.All(r => !string.IsNullOrWhiteSpace(r.Title) && !string.IsNullOrWhiteSpace(r.Detail)),
                    "every health row has a title and a detail");
                Check(rows.All(r => r.Title != r.GetType().Name), "health titles localized");
                var status = ((TextBlock)health.FindName("TxtStatus")!).Text;
                Check(!string.IsNullOrWhiteSpace(status), "health summary shown: " + status);

                // Кнопка «Установить» появляется только у проверок, для которых есть
                // готовая запись каталога: у остальных её не должно быть вовсе.
                var fixButtons = Descendants(checks).OfType<Button>()
                    .Where(b => b.Tag is string tag && tag.Length > 0).ToList();
                var rowsWithFix = rows.Where(r => r.HasFix).ToList();
                Check(fixButtons.Count == rowsWithFix.Count,
                    $"fix button per actionable check: {fixButtons.Count}/{rowsWithFix.Count}");
                Check(rows.Where(r => !r.HasFix).All(r => r.FixVisibility != Visibility.Visible),
                    "checks without a known fix show no button");
                Check(fixButtons.All(b => b.Content is string text && text.Length > 0),
                    "fix button is labelled");
                await Capture(window, "health-tab.png");

                Console.WriteLine("UI_CHECK_PASSED: bloat tiers, system blocking, descriptions, category filter, presets, health checks");
            }
            catch (Exception ex)
            {
                Environment.ExitCode = 1;
                Console.WriteLine(ex);
            }
            finally
            {
                window.Close();
                app.Shutdown();
            }
        };

        app.Run(window);
    }

    private static async Task Until(Func<bool> condition, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            await Task.Delay(100);
        }
    }

    private static object Get(object target, string field) =>
        target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static async Task Capture(Window window, string name)
    {
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.Render);
        await Task.Delay(150);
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
