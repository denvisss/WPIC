using System.IO;
using System.Reflection;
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

        var apps = new AppsTab();
        var tweaks = new TweaksTab();
        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "apps", Content = apps });
        tabs.Items.Add(new TabItem { Header = "tweaks", Content = tweaks });

        var window = new Window
        {
            Content = tabs, Width = 1100, Height = 780,
            Left = -20000, Top = 0, ShowActivated = false, Title = "WPIC features verification"
        };

        window.Loaded += async (_, _) =>
        {
            try
            {
                // ---------- каталог: фильтр ----------
                // _items пересоздаётся при загрузке каталога, поэтому читаем поле каждый раз заново.
                List<AppItemVm> Items() => (List<AppItemVm>)Get(apps, "_items");
                await Until(() => Items().Count > 0, 60);
                var items = Items();
                var panel = (StackPanel)apps.FindName("PanelCatalog")!;
                var filterBox = (TextBox)apps.FindName("TxtCatalogFilter")!;
                var filterHint = (TextBlock)apps.FindName("TxtCatalogFilterHint")!;
                Check(filterHint.Visibility == Visibility.Visible, "catalog filter hint visible while empty");

                var fullCount = VisibleRows(panel);
                Check(fullCount > 10, "catalog shows apps without filter: " + fullCount);

                filterBox.Text = "firefox";
                await Task.Delay(450);
                var filtered = VisibleRows(panel);
                Check(filterHint.Visibility == Visibility.Collapsed, "filter hint hidden while typing");
                Check(filtered > 0 && filtered < fullCount, $"filter narrows the list: {filtered} < {fullCount}");
                var expanders = panel.Children.OfType<Expander>().ToList();
                Check(expanders.All(e => e.IsExpanded), "groups expand automatically while filtering");
                Check(Descendants(panel).OfType<TextBlock>()
                        .Where(t => t.DataContext is AppItemVm)
                        .All(t => !t.Text.Contains("VLC", StringComparison.OrdinalIgnoreCase) || t.Text.Contains("firefox", StringComparison.OrdinalIgnoreCase)),
                    "only matching apps remain");
                await Capture(window, "features-catalog-filter.png");

                filterBox.Text = "zzz-no-such-app";
                await Task.Delay(450);
                Check(panel.Children.Count == 0, "no sections when nothing matches");

                filterBox.Text = "";
                await Task.Delay(450);
                Check(VisibleRows(panel) == fullCount, "clearing the filter restores the list");

                // ---------- каталог: профиль ----------
                // В каталоге приложение из «Популярного» повторяется в своей категории,
                // поэтому берём первое совпадение, а не единственное.
                items.First(i => i.Pkg.Id == "firefox").IsSelected = true;
                items.First(i => i.Pkg.Id == "vlc").IsSelected = true;
                var selectedIds = apps.SelectedAppIds;
                Check(selectedIds.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 2,
                    "selected app ids exposed: " + string.Join(",", selectedIds));

                apps.ApplyAppSelection(new[] { "vlc" });
                Check(apps.SelectedAppIds.Distinct(StringComparer.OrdinalIgnoreCase).SequenceEqual(new[] { "vlc" }),
                    "applying a profile replaces the selection");

                apps.ApplyAppSelection(Array.Empty<string>());
                Check(apps.SelectedAppIds.Count == 0, "empty profile clears the selection");

                // ---------- каталог: обновить всё ----------
                Check(apps.FindName("BtnUpgradeAll") is Button, "update-all button present");
                Check(((Button)apps.FindName("BtnUpgradeAll")!).IsEnabled, "update-all button enabled");

                // ---------- твики: фильтр ----------
                tabs.SelectedIndex = 1;
                List<TweakVm> TweakItems() => (List<TweakVm>)Get(tweaks, "_items");
                await Until(() => TweakItems().Count > 0, 60);
                var tweakItems = TweakItems();
                var groupsPanel = (StackPanel)tweaks.FindName("PanelGroups")!;
                var tweakFilter = (TextBox)tweaks.FindName("TxtTweakFilter")!;
                var tweakHint = (TextBlock)tweaks.FindName("TxtTweakFilterHint")!;
                Check(tweakHint.Visibility == Visibility.Visible, "tweak filter hint visible while empty");

                var allTweakRows = VisibleTweakRows(groupsPanel);
                Check(allTweakRows == tweakItems.Count, $"all tweaks listed: {allTweakRows}");

                tweakFilter.Text = "проводник";
                await Task.Delay(450);
                var filteredTweaks = VisibleTweakRows(groupsPanel);
                Check(tweakHint.Visibility == Visibility.Collapsed, "tweak filter hint hidden while typing");
                Check(filteredTweaks > 0 && filteredTweaks < allTweakRows,
                    $"tweak filter narrows the list: {filteredTweaks} < {allTweakRows}");
                Check(groupsPanel.Children.OfType<Expander>().All(e => e.IsExpanded),
                    "tweak groups expand automatically while filtering");
                await Capture(window, "features-tweaks-filter.png");

                tweakFilter.Text = "";
                await Task.Delay(450);
                Check(VisibleTweakRows(groupsPanel) == allTweakRows, "clearing the tweak filter restores the list");

                // ---------- твики: профиль ----------
                var first = tweakItems.First(t => t.IsSupported);
                first.IsSelected = true;
                Check(tweaks.SelectedTweakIds.Count == 1, "selected tweak ids exposed");

                await tweaks.ApplyTweakSelectionAsync(Array.Empty<string>());
                Check(tweaks.SelectedTweakIds.Count == 0, "empty profile clears tweak selection");

                await tweaks.ApplyTweakSelectionAsync(new[] { first.T.Id, "no-such-tweak" });
                Check(tweaks.SelectedTweakIds.Count == 1 && tweaks.SelectedTweakIds[0] == first.T.Id,
                    "unknown tweak ids in a profile are ignored");

                // ---------- профиль на диске ----------
                var path = Path.Combine(Path.GetTempPath(), "wpic-features-" + Guid.NewGuid().ToString("N") + ".json");
                try
                {
                    ProfileService.Save(path, ProfileService.Capture(new[] { "vlc" }, new[] { first.T.Id }, "check"));
                    var loaded = ProfileService.Load(path);
                    Check(loaded != null && loaded.Apps.SequenceEqual(new[] { "vlc" }) && loaded.Tweaks.SequenceEqual(new[] { first.T.Id }),
                        "profile round-trips through the file system");
                }
                finally
                {
                    if (File.Exists(path)) File.Delete(path);
                }

                Console.WriteLine("UI_CHECK_PASSED: catalog filter, tweak filter, profile selection, update-all button");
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

    private static int VisibleRows(StackPanel panel) =>
        panel.Children.OfType<Expander>()
            .Sum(e => (e.Content as ItemsControl)?.Items.Count ?? 0);

    private static int VisibleTweakRows(StackPanel panel) =>
        panel.Children.OfType<Expander>()
            .Sum(e => (e.Content as ItemsControl)?.Items.Count ?? 0);

    private static async Task Until(Func<bool> condition, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            await Task.Delay(100);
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

    private static object Get(object target, string field) =>
        target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static async Task Capture(Window window, string name)
    {
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.Render);
        await Task.Delay(450);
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
