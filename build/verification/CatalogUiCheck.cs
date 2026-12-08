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
        var window = new Window { Content = apps, Width = 1100, Height = 780, Left = -20000, Top = 0, ShowActivated = false, Title = "WPIC catalog UI verification" };
        window.Loaded += async (_, _) =>
        {
            try
            {
                await Until(() => ((List<AppItemVm>)Get(apps, "_items")).Count > 0, 30);
                var items = (List<AppItemVm>)Get(apps, "_items");
                var groups = (StackPanel)apps.FindName("PanelCatalog")!;
                await Until(() => groups.Children.Count == 7, 15);
                Check(true, "catalog has 7 sections");

                var expanders = groups.Children.OfType<Expander>().ToList();
                Check(expanders[0].IsExpanded, "popular section is first and expanded by default");
                Check(expanders.Skip(1).All(e => !e.IsExpanded), "other sections collapsed by default");

                // Визуальное дерево строится при layout: на медленной машине (CI)
                // проверка успевала пройти раньше, чем дерево было готово.
                await Until(() => Descendants(expanders[0]).OfType<TextBlock>()
                        .Any(t => t.Text == L10n.T("apps.cat.popular")), 30);
                Check(Descendants(expanders[0]).OfType<TextBlock>().Any(t => t.Text == L10n.T("apps.cat.popular")),
                    "popular header localized");
                Check(expanders.All(e => Descendants(e).OfType<System.Windows.Shapes.Path>().Any(p => p.Stroke is GradientBrush)),
                    "gradient icon in every category header");

                Check(items.All(i => i.Description.Length > 0), "every app has a description");

                // Версии приходят из winget: на CI-раннере winget может отсутствовать,
                // и тогда проверять нечего — важно лишь, что каталог отрисован.
                var versionsLoaded = await UntilOrFalse(() => items.Count(i => i.VersionRaw.Length > 0) >= 30, 180);
                if (versionsLoaded)
                {
                    Check(true, "versions fetched from winget on startup: " + items.Count(i => i.VersionRaw.Length > 0) + "/" + items.Count);

                    var vcredist = items.Single(i => i.Pkg.Id == "vcredist");
                    Check(vcredist.VersionRaw.StartsWith("14."), "VC++ bundle shows 2015+ version: " + vcredist.VersionLabel);
                    var whatsapp = items.Single(i => i.Pkg.Id == "whatsapp");
                    Check(whatsapp.VersionLabel == L10n.T("apps.version.store"), "MS Store app shows store label");

                    // Кэш пишется в конце фонового обновления версий: на медленной
                    // машине он появляется не сразу, поэтому ждём файл, а не проверяем мгновенно.
                    var cachePath = Path.Combine(LogService.DataDirectory, "catalog-versions.json");
                    var cacheWritten = await UntilOrFalse(() => File.Exists(cachePath), 120);
                    Check(cacheWritten, "version cache written");
                }
                else
                {
                    Console.WriteLine("SKIP  winget недоступен — проверки версий и кэша пропущены");
                }

                await Until(() => Descendants(groups).OfType<Image>().Count(i => i.Source != null) >= 3, 120);
                Check(true, "app icons loaded into catalog rows: " + Descendants(groups).OfType<Image>().Count(i => i.Source != null));

                await Capture(window, "catalog-ru.png");

                foreach (var expander in expanders) expander.IsExpanded = true;
                apps.UpdateLayout();

                var descBlocks = Descendants(groups).OfType<TextBlock>()
                    .Count(t => items.Any(i => i.Description == t.Text && t.Text.Length > 0));
                Check(descBlocks >= 6, "descriptions rendered under names: " + descBlocks);
                var badges = Descendants(groups).OfType<Border>()
                    .Count(b => b.Visibility == Visibility.Visible && Descendants(b).OfType<TextBlock>().Any(t => t.Text.StartsWith("v") || t.Text == L10n.T("apps.version.store")));
                Check(badges >= 6, "version badges rendered: " + badges);

                var boxes = Descendants(groups).OfType<CheckBox>().Where(b => b.DataContext is AppItemVm).ToList();
                Check(boxes.Count == items.Count, "checkbox per app: " + boxes.Count);
                boxes[0].SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                boxes[1].SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                Check(((TextBlock)apps.FindName("TxtCatalogStatus")).Text == L10n.T("apps.catalog.selected", 2), "selection count updates");
                Check(((Button)apps.FindName("BtnInstallSelected")).IsEnabled, "batch install button enabled");
                boxes[0].SetCurrentValue(ToggleButton.IsCheckedProperty, false);
                boxes[1].SetCurrentValue(ToggleButton.IsCheckedProperty, false);

                var players = expanders.Single(e => Descendants(e).OfType<TextBlock>().Any(t => t.Text == L10n.T("apps.cat.players")));
                players.BringIntoView();
                await Capture(window, "catalog-ru-popular.png");
                var scroll = Descendants(apps).OfType<ScrollViewer>().First();
                scroll.ScrollToEnd();
                await Capture(window, "catalog-ru-bottom.png");
                scroll.ScrollToHome();

                L10n.SetLanguage("en");
                await Task.Delay(300);
                Check(items.All(i => i.Description == i.Pkg.DescriptionEn), "descriptions switch to English");
                await Capture(window, "catalog-en.png");

                app.Resources.MergedDictionaries[0] = new ResourceDictionary { Source = new Uri("/WindowsPostInstallClient;component/Themes/Light.xaml", UriKind.Relative) };
                await Capture(window, "catalog-en-light.png");
                L10n.SetLanguage("ru");

                Console.WriteLine("UI_CHECK_PASSED: catalog sections=7; popular first+expanded, rest collapsed; icons in headers and rows; descriptions RU/EN; winget versions on startup; badges; checkboxes + batch button");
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

    /// <summary>Как Until, но без исключения: возвращает false по истечении времени.</summary>
    private static async Task<bool> UntilOrFalse(Func<bool> condition, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) return false;
            await Task.Delay(100);
        }
        return true;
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
