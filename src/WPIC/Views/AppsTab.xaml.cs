using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WPIC.Models;
using WPIC.Services;
using WPIC.ViewModels;

namespace WPIC.Views;

public partial class AppsTab : UserControl
{
    private static readonly Dictionary<string, (string Geometry, string Gradient)> CategoryIcons = new()
    {
        ["popular"] = ("M12 2.8 L14.7 8.3 L20.8 9.2 L16.4 13.5 L17.5 19.6 L12 16.7 L6.5 19.6 L7.6 13.5 L3.2 9.2 L9.3 8.3 Z", "Grad.Pink"),
        ["system"] = ("M12 2 L20 7 V17 L12 22 L4 17 V7 Z M4 7 L12 12 L20 7 M12 12 V21", "Grad.Blue"),
        ["browsers"] = ("M12 3 A9 9 0 1 0 12 21 A9 9 0 1 0 12 3 M3 12 H21 M12 3 C15.6 6.6 15.6 17.4 12 21 M12 3 C8.4 6.6 8.4 17.4 12 21", "Grad.Cyan"),
        ["utilities"] = ("M4 8 H20 V19 H4 Z M9 8 V5 H15 V8 M4 13 H20", "Grad.Orange"),
        ["communication"] = ("M21 15 A2 2 0 0 1 19 17 H7 L3 21 V5 A2 2 0 0 1 5 3 H19 A2 2 0 0 1 21 5 Z M8 9 H16 M8 12 H13", "Grad.Violet"),
        ["media"] = ("M4 4 H20 V20 H4 Z M4 9 H20 M4 15 H20 M8 4 V9 M16 4 V9 M8 15 V20 M16 15 V20", "Grad.Green"),
        ["players"] = ("M12 3 A9 9 0 1 0 12 21 A9 9 0 1 0 12 3 M10 8.5 L15.5 12 L10 15.5 Z", "Grad.Blue")
    };

    private List<AppItemVm> _items = new();
    private Task? _catalogTask;
    private AppCatalog? _catalog;
    private Dictionary<AppPackage, AppItemVm> _vmByApp = new();
    private List<UpgradeItemVm> _upgrades = new();
    private readonly Dictionary<string, bool> _catalogExpanded = new();
    private bool _loaded;
    private bool _updatesChecked;
    private bool _updatesChecking;
    private bool _busy;
    private readonly SemaphoreSlim _bootstrapGate = new(1, 1);
    private bool _wingetInstalled;
    private bool _wingetChecking;
    private bool _wingetInstalling;
    private CancellationTokenSource? _searchCts;

    private readonly Progress<string> _progress;
    private readonly IDisposable _languageSubscription;
    private DispatcherTimer? _catalogRebuildTimer;

    public AppsTab()
    {
        InitializeComponent();
        _progress = new Progress<string>(LogService.Log);
        TxtSearch.TextChanged += (_, _) =>
            TxtSearchHint.Visibility = string.IsNullOrEmpty(TxtSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
        _languageSubscription = L10n.SubscribeLanguageChanged(this, ApplyLanguage);
        Loaded += async (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;
            await EnsureCatalogAsync();
            BuildCatalog();
            UpdateCatalogSelectionCount();

            var cache = CatalogVersionService.LoadCache();
            foreach (var item in _items)
                if (item.Pkg.WingetId.Length > 0 && cache.TryGetValue(item.Pkg.WingetId, out var version))
                    item.VersionRaw = version;

            await RefreshStatusesAsync();
            _ = EnrichCatalogIconsAsync();

            await RefreshWingetStateAsync();
            if (_wingetInstalled) _ = RefreshCatalogVersionsAsync();
            await CheckUpdatesAsync(auto: true);

            if (!string.IsNullOrEmpty(AppArgs.SearchQuery))
            {
                SubTabs.SelectedItem = TabSearch;
                TxtSearch.Text = AppArgs.SearchQuery;
                DoSearch();
            }
        };
    }

    // ---------- каталог ----------

    /// <summary>Перерисовывает каталог и подписи при смене языка интерфейса.</summary>
    private void ApplyLanguage()
    {
        if (_catalog == null) return;
        BuildCatalog();
        foreach (var item in _items)
        {
            item.Status = item.Installed ? L10n.T("apps.state.installed") : L10n.T("apps.state.notInstalled");
            item.RefreshLocalization();
        }
        UpdateCatalogSelectionCount();
        if (_updatesChecked)
            TxtUpdatesHeader.Text = _upgrades.Count > 0
                ? $"{L10n.T("apps.tab.updates")} ({_upgrades.Count})"
                : L10n.T("apps.tab.updates");
    }

    private async Task EnsureCatalogAsync() => await (_catalogTask ??= LoadCatalogDataAsync());

    /// <summary>Читает каталог с диска. Не трогает интерфейс: может выполниться до его создания.</summary>
    private async Task LoadCatalogDataAsync()
    {
        try
        {
            _catalog = await ConfigService.LoadAppsAsync();
            foreach (var category in _catalog.Categories)
            foreach (var app in category.Apps)
                _vmByApp[app] = new AppItemVm(app);

            _items = _vmByApp.Values.ToList();
            foreach (var vm in _items)
                vm.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(AppItemVm.IsSelected)) UpdateCatalogSelectionCount();
                };

            // Профиль мог быть загружен до того, как каталог прочитался с диска.
            if (_pendingAppSelection != null)
            {
                var ids = new HashSet<string>(_pendingAppSelection, StringComparer.OrdinalIgnoreCase);
                _pendingAppSelection = null;
                ApplySelectionCore(ids);
            }
        }
        catch (Exception ex)
        {
            LogService.Log(L10n.T("apps.log.loadError", ex.Message));
        }
    }

    private async Task RefreshStatusesAsync()
    {
        try
        {
            // Два независимых источника (winget и реестр Uninstall) читались по очереди:
            // ожидание складывалось, хотя запросы друг от друга не зависят.
            var idsTask = WingetService.GetInstalledIdsAsync();
            var namesTask = Task.Run(WingetService.GetInstalledDisplayNames);
            await Task.WhenAll(idsTask, namesTask);

            var installedIds = await idsTask;
            var installedNames = await namesTask;
            foreach (var item in _items)
            {
                item.Installed = WingetService.IsInstalled(item.Pkg, installedIds, installedNames);
                item.Status = item.Installed ? L10n.T("apps.state.installed") : L10n.T("apps.state.notInstalled");
            }
        }
        catch (Exception ex)
        {
            LogService.Log(L10n.T("apps.log.statusError", ex.Message));
        }
    }

    private async Task RefreshCatalogVersionsAsync()
    {
        // Свежий кэш — не тратим десятки запусков winget на каждый старт
        if (CatalogVersionService.IsCacheFresh()) return;
        try
        {
            var ids = _items.Select(i => i.Pkg.WingetId).Where(id => id.Length > 0).ToList();
            await CatalogVersionService.RefreshAsync(ids, (id, version) =>
                Dispatcher.BeginInvoke(() =>
                {
                    foreach (var item in _items.Where(i =>
                        string.Equals(i.Pkg.WingetId, id, StringComparison.OrdinalIgnoreCase)))
                        item.VersionRaw = version;
                }));
        }
        catch (Exception ex)
        {
            LogService.Log(L10n.T("apps.log.versionsError", ex.Message));
        }
    }

    private void BuildCatalog()
    {
        if (_catalog == null) return;
        PanelCatalog.Children.Clear();
        var template = (DataTemplate)Resources["CatalogRowTemplate"];
        var filter = TxtCatalogFilter.Text.Trim();
        var groups = _catalog.Categories
            .Select(c => new CategoryGroup(
                string.IsNullOrEmpty(c.Key) ? c.Name : c.Key,
                string.IsNullOrEmpty(c.Key) ? c.Name : L10n.T("apps.cat." + c.Key),
                c.Apps.Select(a => _vmByApp[a]).Where(vm => MatchesFilter(vm, filter)).ToList()))
            .Where(g => g.Apps.Count > 0)
            .OrderByDescending(g => g.Key == "popular")
            .ToList();

        foreach (var group in groups)
        {
            var (geometry, gradient) = CategoryIcons.TryGetValue(group.Key, out var icon)
                ? icon
                : CategoryIcons["system"];

            var expander = new Expander
            {
                Header = CategoryHeader.Create(geometry, gradient, group.Name, group.Apps.Count.ToString()),
                Content = new ItemsControl { ItemsSource = group.Apps, ItemTemplate = template },
                Margin = new Thickness(0, 0, 0, 10),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            expander.Expanded += (_, _) => _catalogExpanded[group.Key] = true;
            expander.Collapsed += (_, _) => _catalogExpanded[group.Key] = false;
            // при активном фильтре группы раскрыты, иначе совпадения остались бы скрытыми
            expander.IsExpanded = filter.Length > 0 ||
                                  (_catalogExpanded.TryGetValue(group.Key, out var open) ? open : group.Key == "popular");
            PanelCatalog.Children.Add(expander);
        }
    }

    private static bool MatchesFilter(AppItemVm item, string filter) =>
        filter.Length == 0 ||
        item.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ||
        item.Description.Contains(filter, StringComparison.CurrentCultureIgnoreCase);

    private void TxtCatalogFilter_TextChanged(object sender, TextChangedEventArgs e)
    {
        TxtCatalogFilterHint.Visibility =
            string.IsNullOrEmpty(TxtCatalogFilter.Text) ? Visibility.Visible : Visibility.Collapsed;
        ScheduleCatalogRebuild();
    }

    /// <summary>
    /// Перестроение каталога откладывается на паузу после ввода: раньше дерево
    /// пересоздавалось на каждый символ, из-за чего ввод подтормаживал
    /// и терялась позиция прокрутки.
    /// </summary>
    private void ScheduleCatalogRebuild()
    {
        if (_catalogRebuildTimer == null)
        {
            _catalogRebuildTimer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) =>
                {
                    _catalogRebuildTimer?.Stop();
                    BuildCatalog();
                }, Dispatcher);
        }
        _catalogRebuildTimer.Stop();
        _catalogRebuildTimer.Start();
    }

    // ---------- профиль ----------

    /// <summary>Дожидается готовности каталога: без этого профиль сохранился бы пустым.</summary>
    public async Task EnsureReadyAsync()
    {
        await EnsureCatalogAsync();
        if (_catalog == null) return;
        BuildCatalog();
        UpdateCatalogSelectionCount();
    }

    /// <summary>Идентификаторы отмеченных приложений — для сохранения профиля.</summary>
    public IReadOnlyList<string> SelectedAppIds =>
        _items.Where(i => i.IsSelected).Select(i => i.Pkg.Id).ToList();

    /// <summary>
    /// Открывает каталог с отмеченным приложением — так панель состояния
    /// превращает «не хватает .NET 8» в готовое действие.
    /// </summary>
    public async Task SelectCatalogAppAsync(string appId)
    {
        await EnsureReadyAsync();
        var item = _items.FirstOrDefault(i =>
            string.Equals(i.Pkg.Id, appId, StringComparison.OrdinalIgnoreCase));
        if (item == null) return;

        SubTabs.SelectedItem = TabCatalog;
        TxtCatalogFilter.Text = "";
        BuildCatalog();

        foreach (var vm in _items) vm.IsSelected = false;
        item.IsSelected = true;
        UpdateCatalogSelectionCount();

        // Раскрываем категорию с найденным приложением и подводим строку к экрану.
        foreach (var expander in PanelCatalog.Children.OfType<Expander>())
        {
            if (expander.Content is not ItemsControl list ||
                !list.Items.Cast<object>().Any(o => ReferenceEquals(o, item))) continue;
            expander.IsExpanded = true;
            expander.UpdateLayout();
            if (list.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement row)
                row.BringIntoView();
            break;
        }
    }

    private string[]? _pendingAppSelection;

    /// <summary>Отмечает приложения из профиля. До загрузки каталога выбор запоминается.</summary>
    public void ApplyAppSelection(IEnumerable<string> appIds)
    {
        var ids = new HashSet<string>(appIds, StringComparer.OrdinalIgnoreCase);
        if (_catalog == null || _items.Count == 0)
        {
            _pendingAppSelection = ids.ToArray();
            return;
        }
        ApplySelectionCore(ids);
    }

    private void ApplySelectionCore(HashSet<string> ids)
    {
        foreach (var item in _items) item.IsSelected = ids.Contains(item.Pkg.Id);
        UpdateCatalogSelectionCount();
    }

    private async Task EnrichCatalogIconsAsync()
    {
        var dispatcher = Application.Current.Dispatcher;
        var entries = _items
            .Where(i => i.Pkg.InstallTargets.Count > 0)
            .GroupBy(i => i.Pkg.InstallTargets[0], StringComparer.OrdinalIgnoreCase)
            .Select(g => (Id: g.Key, Vms: g.ToList()))
            .Take(40)
            .ToList();

        await IconService.ForEachBoundedAsync(entries, 6, async entry =>
        {
            try
            {
                var source = await IconService.LoadForPackageAsync(entry.Id);
                if (source == null) return;
                await dispatcher.InvokeAsync(() =>
                {
                    foreach (var vm in entry.Vms) vm.Icon = source;
                });
            }
            catch
            {
                // иконка не критична — останется цветная плитка
            }
        });
    }

    private void UpdateCatalogSelectionCount()
    {
        // Каталог может читаться в фоне — обновляем подпись только в потоке интерфейса.
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(UpdateCatalogSelectionCount);
            return;
        }
        TxtCatalogStatus.Text = L10n.T("apps.catalog.selected", _items.Count(i => i.IsSelected));
    }

    private async void BtnInstallSelected_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var selected = _items.Where(i => i.IsSelected && !i.Installed).ToList();
        if (selected.Count == 0)
        {
            ThemedMessageBox.Show(L10n.T("apps.err.noneSelected"), L10n.T("apps.info.title"),
                MessageBoxButton.OK, MessageBoxImage.Information, Window.GetWindow(this));
            return;
        }
        var installable = selected.Where(i =>
            i.Pkg.InstallTargets.Count > 0 || !string.IsNullOrWhiteSpace(i.Pkg.WindowsFeature)).ToList();
        if (installable.Count == 0)
        {
            ThemedMessageBox.Show(L10n.T("apps.err.noWinget"), L10n.T("apps.info.title"),
                MessageBoxButton.OK, MessageBoxImage.Information, Window.GetWindow(this));
            return;
        }

        if (!await EnsureWingetAsync()) return;
        if (!Confirm(L10n.T("apps.confirm.install", installable.Count,
                     string.Join("\n", installable.Select(i => "• " + i.Pkg.Name))))) return;

        _busy = true;
        BtnInstallSelected.IsEnabled = false;
        try
        {
            var installedIds = await WingetService.GetInstalledIdsAsync();
            foreach (var item in installable)
            {
                item.Status = L10n.T("apps.state.installing");
                foreach (var id in item.Pkg.InstallTargets)
                {
                    if (installedIds.Contains(id))
                    {
                        LogService.Log(L10n.T("winget.log.skipInstalled", item.Pkg.Name, id));
                        continue;
                    }
                    await WingetService.InstallByIdAsync(item.Pkg.Name, id, _progress);
                }
                if (!string.IsNullOrWhiteSpace(item.Pkg.WindowsFeature))
                    await WingetService.EnableWindowsFeatureAsync(item.Pkg.WindowsFeature!, _progress);
            }
        }
        catch (Exception ex)
        {
            LogService.Log(L10n.T("apps.log.installError", ex.Message));
        }
        finally
        {
            _busy = false;
            BtnInstallSelected.IsEnabled = true;
            await RefreshStatusesAsync();
        }
    }

    // ---------- обновления ----------

    private async Task CheckUpdatesAsync(bool auto)
    {
        if (_updatesChecking) return;
        if (auto && _updatesChecked) return;
        _updatesChecking = true;
        BtnCheckUpdates.IsEnabled = false;
        TxtUpdatesStatus.Text = L10n.T("apps.updates.checking");
        try
        {
            if (auto && !await WingetService.IsAvailableAsync())
            {
                TxtUpdatesStatus.Text = L10n.T("winget.boot.available");
                return;
            }
            if (!auto && !await EnsureWingetAsync())
            {
                TxtUpdatesStatus.Text = L10n.T("winget.boot.available");
                return;
            }
            var entries = await Task.Run(() => WingetService.ListUpgradesAsync());
            _upgrades = entries.Select(e => new UpgradeItemVm(e)).ToList();
            ItemsUpdates.ItemsSource = _upgrades;
            TxtUpdatesHeader.Text = _upgrades.Count > 0
                ? $"{L10n.T("apps.tab.updates")} ({_upgrades.Count})"
                : L10n.T("apps.tab.updates");
            TxtUpdatesStatus.Text = _upgrades.Count == 0
                ? L10n.T("apps.updates.upToDate")
                : L10n.T("apps.updates.available", _upgrades.Count);
            _updatesChecked = true;
            LogService.Log(L10n.T("apps.log.updatesChecked", _upgrades.Count));
            if (_upgrades.Count > 0) _ = EnrichUpgradeIconsAsync(_upgrades);
        }
        catch (Exception ex)
        {
            TxtUpdatesStatus.Text = L10n.T("apps.updates.error");
            LogService.Log(L10n.T("apps.log.updatesError", ex.Message));
        }
        finally
        {
            _updatesChecking = false;
            BtnCheckUpdates.IsEnabled = true;
        }
    }

    private async Task EnrichUpgradeIconsAsync(List<UpgradeItemVm> vms)
    {
        var dispatcher = Application.Current.Dispatcher;
        await IconService.ForEachBoundedAsync(vms.Take(40), 6, async vm =>
        {
            try
            {
                var source = await IconService.LoadForPackageAsync(vm.Id);
                if (source == null) return;
                await dispatcher.InvokeAsync(() => vm.Icon = source);
            }
            catch
            {
                // иконка не критична — останется цветная плитка
            }
        });
    }

    private async void BtnCheckUpdates_Click(object sender, RoutedEventArgs e) =>
        await CheckUpdatesAsync(auto: false);

    private async void BtnUpgradeSelected_Click(object sender, RoutedEventArgs e) =>
        await UpgradeAsync(_upgrades.Where(u => u.IsSelected).ToList());

    private async void BtnUpgradeAll_Click(object sender, RoutedEventArgs e) =>
        await UpgradeAsync(_upgrades.ToList());

    private async Task UpgradeAsync(List<UpgradeItemVm> selected)
    {
        if (_busy) return;
        if (selected.Count == 0)
        {
            ThemedMessageBox.Show(L10n.T("apps.err.noneSelectedUpd"), L10n.T("apps.upgrade.title"),
                MessageBoxButton.OK, MessageBoxImage.Information, Window.GetWindow(this));
            return;
        }
        if (!Confirm(L10n.T("apps.confirm.upgrade", selected.Count,
                     string.Join("\n", selected.Select(i => $"• {i.Name}  {i.VersionLabel} → {i.AvailableLabel}"))))) return;

        _busy = true;
        BtnUpgradeSelected.IsEnabled = false;
        BtnUpgradeAll.IsEnabled = false;
        try
        {
            foreach (var item in selected)
                await WingetService.UpgradeAsync(item.Source, _progress);
        }
        catch (Exception ex)
        {
            LogService.Log(L10n.T("apps.log.upgradeError", ex.Message));
        }
        finally
        {
            _busy = false;
            BtnUpgradeSelected.IsEnabled = true;
            BtnUpgradeAll.IsEnabled = true;
            await RefreshStatusesAsync();
            await CheckUpdatesAsync(auto: false);
        }
    }

    private void BtnUpSelAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var u in _upgrades) u.IsSelected = true;
    }

    private void BtnUpSelNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var u in _upgrades) u.IsSelected = false;
    }

    // ---------- поиск ----------

    private void TxtSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) DoSearch();
    }

    private void BtnSearch_Click(object sender, RoutedEventArgs e) => DoSearch();

    private async void DoSearch()
    {
        var query = TxtSearch.Text.Trim();
        if (query.Length == 0) return;

        SubTabs.SelectedItem = TabSearch;

        _searchCts?.Cancel();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;

        TxtSearchStatus.Text = L10n.T("apps.searching");
        ItemsSearchResults.ItemsSource = null;
        try
        {
            if (!await EnsureWingetAsync())
            {
                TxtSearchStatus.Text = L10n.T("winget.boot.available");
                return;
            }
            ct.ThrowIfCancellationRequested();
            var results = await Task.Run(() => WingetService.SearchAsync(query, ct), ct);
            ct.ThrowIfCancellationRequested();

            var vms = results.Select(r => new SearchResultVm(r)).ToList();
            ItemsSearchResults.ItemsSource = vms;
            TxtSearchStatus.Text = vms.Count == 0
                ? L10n.T("apps.search.none")
                : L10n.T("apps.search.found.loading", vms.Count);

            if (vms.Count > 0) _ = EnrichResultsAsync(vms, ct);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            TxtSearchStatus.Text = L10n.T("apps.search.error");
            LogService.Log(L10n.T("apps.log.searchError", ex.Message));
        }
    }

    private async Task EnrichResultsAsync(List<SearchResultVm> vms, CancellationToken ct)
    {
        var dispatcher = Application.Current.Dispatcher;
        var uiLang = L10n.CurrentLanguage;

        await IconService.ForEachBoundedAsync(vms.Take(25), 6, async vm =>
        {
            // 1) Локализованный манифест из winget-pkgs
            ManifestInfo? info = null;
            try { info = await PackageMetaService.GetAsync(vm.Id, ct); } catch { }

            var description = info?.Description;
            var homepage = info?.Homepage;
            var descLang = LocaleToLang(info?.Locale);

            // 2) Fallback: `winget show` (описание на языке ОС)
            if (string.IsNullOrWhiteSpace(description) || string.IsNullOrWhiteSpace(homepage))
            {
                PackageDetails? fallback = null;
                try { fallback = await WingetService.ShowDetailsAsync(vm.Id, ct); } catch { }
                if (string.IsNullOrWhiteSpace(description))
                {
                    description = fallback?.Description;
                    descLang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
                }
                homepage ??= fallback?.Homepage;
            }

            // 3) Описание на языке интерфейса: при несовпадении — перевод
            if (!string.IsNullOrWhiteSpace(description) && descLang != null && descLang != uiLang)
            {
                try { description = await TranslationService.TranslateAsync(description!, descLang, uiLang, ct); }
                catch { }
            }

            byte[]? iconBytes = null;
            try { iconBytes = await IconService.FetchIconBytesAsync(homepage, ct, vm.Id); } catch { }

            await dispatcher.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested) return;
                vm.Description = string.IsNullOrWhiteSpace(description)
                    ? L10n.T("apps.desc.unavailable")
                    : description!;
                vm.Icon = IconService.ToImageSource(iconBytes);
            });
        }, ct);

        if (!ct.IsCancellationRequested)
            _ = dispatcher.BeginInvoke(() =>
            {
                if (ReferenceEquals(ItemsSearchResults.ItemsSource, vms))
                    TxtSearchStatus.Text = L10n.T("apps.search.found", vms.Count);
            });
    }

    private static string? LocaleToLang(string? locale)
    {
        if (string.IsNullOrWhiteSpace(locale)) return null;
        var dash = locale.IndexOf('-');
        return (dash > 0 ? locale[..dash] : locale).ToLowerInvariant();
    }

    private async void BtnInstallSearch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not SearchResultVm vm) return;
        if (!vm.CanInstall || _busy) return;

        if (!await EnsureWingetAsync()) return;

        vm.CanInstall = false;
        vm.InstallText = L10n.T("apps.btn.installing");
        // _busy раньше только проверялся, но не выставлялся: пакетная установка
        // и поштучная шли одновременно, и winget отвечал «другая установка уже идёт».
        _busy = true;
        try
        {
            var code = await WingetService.InstallByIdAsync(vm.Name, vm.Id, _progress);
            if (code == 0)
            {
                vm.InstallText = L10n.T("apps.btn.installed");
            }
            else
            {
                vm.InstallText = L10n.T("apps.btn.retryCode", code);
                vm.CanInstall = true;
            }
        }
        catch (Exception ex)
        {
            LogService.Log(L10n.T("apps.log.installError", ex.Message));
            vm.InstallText = L10n.T("apps.btn.retry");
            vm.CanInstall = true;
        }
        finally
        {
            _busy = false;
        }
        await RefreshStatusesAsync();
    }

    /// <summary>Удаление найденного пакета через winget.</summary>
    private async void BtnUninstallSearch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not SearchResultVm vm) return;
        if (!vm.CanInstall || _busy) return;

        if (!Confirm(L10n.T("apps.confirm.uninstall", vm.Name, vm.Id))) return;
        if (!await EnsureWingetAsync()) return;

        vm.CanInstall = false;
        _busy = true;
        try
        {
            var code = await WingetService.UninstallAsync(vm.Name, vm.Id, _progress);
            if (code != 0)
            {
                LogService.Log(L10n.T("apps.log.uninstallError", vm.Name, code));
                ThemedMessageBox.Show(L10n.T("apps.err.uninstall", vm.Name, code), L10n.T("apps.err.title"),
                    MessageBoxButton.OK, MessageBoxImage.Warning, Window.GetWindow(this));
            }
        }
        catch (Exception ex)
        {
            LogService.Log(L10n.T("apps.log.uninstallError", vm.Name, ex.Message));
        }
        finally
        {
            _busy = false;
            vm.CanInstall = true;
        }
        await RefreshStatusesAsync();
    }

    // ---------- winget ----------

    private async Task RefreshWingetStateAsync()
    {
        if (_wingetChecking) return;
        _wingetChecking = true;
        try
        {
            _wingetInstalled = await WingetService.IsAvailableAsync();
        }
        finally
        {
            _wingetChecking = false;
        }
        UpdateWingetUi();
    }

    private void UpdateWingetUi()
    {
        var missing = !_wingetInstalled;
        TxtWingetBadge.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
        WingetBanner.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
        WingetProgressPanel.Visibility = Visibility.Collapsed;
        BtnWingetInstall.Visibility = missing && !_wingetInstalling ? Visibility.Visible : Visibility.Collapsed;
        BtnWingetInstall.IsEnabled = !_wingetInstalling;
    }

    private async void BtnWingetInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_wingetInstalling) return;

        _wingetInstalling = true;
        BtnWingetInstall.IsEnabled = false;
        BtnWingetInstall.Visibility = Visibility.Collapsed;
        WingetProgressPanel.Visibility = Visibility.Visible;
        TxtWingetProgress.Text = L10n.T("winget.ui.installing");
        var progress = new Progress<string>(line =>
        {
            LogService.Log(line);
            TxtWingetProgress.Text = line.Length > 110 ? line[..110] + "…" : line;
        });
        try
        {
            if (await WingetBootstrapService.InstallAsync(progress))
            {
                _wingetInstalled = true;
                TxtWingetProgress.Text = L10n.T("winget.ui.done");
                LogService.Log(L10n.T("winget.ui.done"));
                await Task.Delay(2500);
            }
            else
            {
                TxtWingetProgress.Text = L10n.T("winget.ui.failed");
            }
        }
        catch (Exception ex)
        {
            TxtWingetProgress.Text = L10n.T("winget.ui.failed");
            LogService.Log(ex.Message);
        }
        finally
        {
            _wingetInstalling = false;
            UpdateWingetUi();
        }
    }

    // ---------- прочее ----------

    private async Task<bool> EnsureWingetAsync()
    {
        // Семафор вместо флага: второй вызывающий дожидается первой установки,
        // а не получает молчаливое «winget недоступен».
        await _bootstrapGate.WaitAsync();
        try
        {
            if (await WingetService.IsAvailableAsync()) return true;
            if (ThemedMessageBox.Show(L10n.T("winget.boot.confirm"), L10n.T("winget.boot.title"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question, Window.GetWindow(this)) != MessageBoxResult.Yes)
                return false;
            if (await WingetBootstrapService.InstallAsync(_progress)) return true;
        }
        catch (Exception ex) { LogService.Log(ex.Message); }
        finally { _bootstrapGate.Release(); }
        ThemedMessageBox.Show(L10n.T("apps.err.wingetMissing"), L10n.T("apps.err.title"),
            MessageBoxButton.OK, MessageBoxImage.Warning, Window.GetWindow(this));
        return false;
    }

    private bool Confirm(string message) =>
        ThemedMessageBox.Show(message, L10n.T("apps.confirm.title"),
            MessageBoxButton.YesNo, MessageBoxImage.Question, Window.GetWindow(this)) == MessageBoxResult.Yes;
}