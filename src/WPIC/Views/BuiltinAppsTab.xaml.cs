using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using WPIC.Services;
using WPIC.ViewModels;

namespace WPIC.Views;

public partial class BuiltinAppsTab : UserControl
{
    private List<BuiltinAppVm> _items = new();
    private bool _loaded;
    private bool _busy;

    /// <summary>Значение «все категории» в списке фильтра.</summary>
    private const string AllCategories = "*";
    private readonly IDisposable _languageSubscription;

    /// <summary>Выбор из профиля, пришедший до загрузки списка приложений.</summary>
    private HashSet<string>? _pendingBloatSelection;

    public BuiltinAppsTab()
    {
        InitializeComponent();
        _languageSubscription = L10n.SubscribeLanguageChanged(this, ApplyLanguage);
        Loaded += async (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;
            BuildControls();
            await LoadAsync();
        };
    }

    /// <summary>Пакеты отмеченных к удалению приложений — для сохранения профиля.</summary>
    public IReadOnlyList<string> SelectedBloatIds =>
        _items.Where(i => i.IsSelected && i.IsInstalled && i.CanSelect)
              .Select(i => i.PackageName)
              .ToList();

    /// <summary>
    /// Отмечает приложения из профиля. До загрузки списка выбор запоминается:
    /// профиль можно загрузить раньше, чем вкладка успела прочитать пакеты.
    /// </summary>
    public void ApplyBloatSelection(IEnumerable<string> packageNames)
    {
        var ids = new HashSet<string>(packageNames, StringComparer.OrdinalIgnoreCase);
        if (!_loaded || _items.Count == 0)
        {
            _pendingBloatSelection = ids;
            return;
        }
        ApplyBloatSelectionCore(ids);
    }

    private void ApplyBloatSelectionCore(HashSet<string> ids)
    {
        foreach (var item in _items)
            item.IsSelected = item.IsInstalled && item.CanSelect && ids.Contains(item.PackageName);
    }

    /// <summary>Обновляет подписи и группировку при смене языка интерфейса.</summary>
    private void ApplyLanguage()
    {
        foreach (var item in _items) item.RefreshLanguage();
        ApplyView();
    }

    /// <summary>Заполняет фильтр категорий и список пресетов один раз.</summary>
    private void BuildControls()
    {
        var categories = new List<CategoryOption> { new(AllCategories, L10n.T("bloat.cat.all")) };
        foreach (var entry in BuiltinAppService.Catalog
                     .Select(BuiltinAppService.EntryOf)
                     .OfType<Models.BloatEntry>())
        {
            if (categories.Any(c => c.Key == entry.Category)) continue;
            categories.Add(new CategoryOption(entry.Category, CategoryTitle(entry.Category)));
        }

        // Категории по алфавиту: список длинный, искать глазами в случайном порядке неудобно.
        var ordered = categories.Skip(1)
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        ordered.Insert(0, categories[0]);

        CmbCategory.DisplayMemberPath = nameof(CategoryOption.Name);
        CmbCategory.ItemsSource = ordered;
        CmbCategory.SelectedIndex = 0;

        // Наборы берутся из каталога: список в интерфейсе не должен расходиться с файлом.
        var presets = new List<PresetOption> { new("", L10n.T("bloat.preset.none")) };
        foreach (var preset in BuiltinAppService.Presets)
        {
            var key = "bloat.preset." + preset.Key;
            var text = L10n.T(key);
            presets.Add(new PresetOption(preset.Key, text == key ? preset.Key : text));
        }
        // DisplayMemberPath задаётся до ItemsSource: иначе ComboBox успевает показать ToString().
        CmbPreset.DisplayMemberPath = nameof(PresetOption.Name);
        CmbPreset.ItemsSource = presets;
        CmbPreset.SelectedIndex = 0;
    }

    private static string CategoryTitle(string category)
    {
        var key = "bloat.cat." + category;
        var text = L10n.T(key);
        return text == key ? category : text;
    }

    private sealed record CategoryOption(string Key, string Name)
    {
        public override string ToString() => Name;
    }

    private sealed record PresetOption(string Key, string Name)
    {
        public override string ToString() => Name;
    }

    private void ChkAllowUnsafe_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loaded) return;
        var allow = ChkAllowUnsafe.IsChecked == true;
        if (allow)
        {
            // Включение режима — само по себе осознанное действие, но говорим прямо, что произойдёт.
            if (ThemedMessageBox.Show(L10n.T("bloat.unsafe.confirm"), L10n.T("bloat.unsafe.title"),
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, Window.GetWindow(this)) != MessageBoxResult.Yes)
            {
                ChkAllowUnsafe.IsChecked = false;
                return;
            }
            LogService.Log(L10n.T("bloat.log.unsafeEnabled"));
        }
        foreach (var item in _items) item.AllowUnsafe = allow;
        ApplyView();
    }

    private void ChkUncatalogued_Changed(object sender, RoutedEventArgs e)
    {
        if (_loaded) ApplyView();
    }

    /// <summary>Сколько приложений на машине не описано в каталоге — счётчик на фильтре.</summary>
    private void UpdateUncataloguedCount()
    {
        var count = _items.Count(i => i.IsUncatalogued);
        ChkUncatalogued.Content = L10n.T("bloat.uncatalogued", count);
        ChkUncatalogued.IsEnabled = count > 0;
        ChkUncatalogued.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void BtnApplyPreset_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (CmbPreset.SelectedItem is not PresetOption { Key.Length: > 0 } preset)
        {
            ThemedMessageBox.Show(L10n.T("bloat.preset.choose"), L10n.T("bloat.title"),
                MessageBoxButton.OK, MessageBoxImage.Information, Window.GetWindow(this));
            return;
        }

        var ids = new HashSet<string>(BuiltinAppService.PresetIds(preset.Key), StringComparer.OrdinalIgnoreCase);
        var affected = _items.Where(i => i.IsInstalled && ids.Contains(i.PackageName)).ToList();
        var selectable = affected.Where(i => i.CanSelect).ToList();

        if (affected.Count == 0)
        {
            ThemedMessageBox.Show(L10n.T("bloat.preset.empty", preset.Name), L10n.T("bloat.title"),
                MessageBoxButton.OK, MessageBoxImage.Information, Window.GetWindow(this));
            return;
        }

        // Отмечаем только то, что разрешено; системное и рискованное перечисляем отдельно.
        foreach (var item in _items) item.IsSelected = false;
        foreach (var item in selectable) item.IsSelected = true;

        var blocked = affected.Where(i => i.IsBlocked).Select(i => "• " + i.Name).ToList();
        var risky = affected.Where(i => i.NeedsPermission).Select(i => "• " + i.Name).ToList();
        var text = L10n.T("bloat.preset.selected", preset.Name, selectable.Count);
        if (blocked.Count > 0)
            text += "\n\n" + L10n.T("bloat.preset.systemBlocked", blocked.Count) + "\n" + string.Join("\n", blocked.Take(8));
        if (risky.Count > 0)
            text += "\n\n" + L10n.T("bloat.preset.riskySkipped", risky.Count) + "\n" + string.Join("\n", risky.Take(8));
        LogService.Log(L10n.T("bloat.log.preset", preset.Key, selectable.Count));
        ThemedMessageBox.Show(text, L10n.T("bloat.title"), MessageBoxButton.OK, MessageBoxImage.Information,
            Window.GetWindow(this));
        await Task.CompletedTask;
    }

    private void CmbCategory_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loaded) ApplyView();
    }

    private async Task LoadAsync()
    {
        SetBusy(true);
        try
        {
            var apps = await Task.Run(() => BuiltinAppService.ListAsync());
            // Программы вне Store не имеют семейства пакетов: их присутствие
            // сопоставляется по идентификатору, иначе удалённые записи не отличались бы от установленных.
            var installedFamilies = new HashSet<string>(
                apps.Where(a => !a.IsWinget).Select(a => a.PackageFamilyName), StringComparer.OrdinalIgnoreCase);
            var installedDesktop = new HashSet<string>(
                apps.Where(a => a.IsWinget).Select(a => a.Name), StringComparer.OrdinalIgnoreCase);
            var removed = BuiltinAppService.LoadRemoved()
                .Where(r => BuiltinAppService.InCatalog(r.Name) &&
                            (r.IsWinget
                                ? !installedDesktop.Contains(r.Name)
                                : !installedFamilies.Contains(r.PackageFamilyName)))
                .ToList();
            _items = apps.Select(a => new BuiltinAppVm(a))
                .Concat(removed.Select(r => new BuiltinAppVm(r)))
                .ToList();
            var allowUnsafe = ChkAllowUnsafe.IsChecked == true;
            foreach (var item in _items) item.AllowUnsafe = allowUnsafe;

            // Приложения вне каталога не удаляем: мы не знаем, что это и чем грозит удаление.
            foreach (var unknown in _items.Where(i => i.IsUncatalogued))
                LogService.Log(L10n.T("bloat.log.uncatalogued", unknown.PackageName));

            ApplyView();
            UpdateUncataloguedCount();
            // Профиль мог быть загружен до того, как список приложений прочитался.
            if (_pendingBloatSelection != null)
            {
                var pending = _pendingBloatSelection;
                _pendingBloatSelection = null;
                ApplyBloatSelectionCore(pending);
            }
            LogService.Log(L10n.T("bloat.log.loaded", apps.Count, removed.Count));
        }
        catch (Exception ex)
        {
            LogService.Log(L10n.T("bloat.log.loadError", ex.Message));
            ThemedMessageBox.Show(L10n.T("bloat.err.load", ex.Message), L10n.T("bloat.title"),
                MessageBoxButton.OK, MessageBoxImage.Error, Window.GetWindow(this));
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void ApplyView()
    {
        var view = (ListCollectionView)CollectionViewSource.GetDefaultView(_items);
        var search = TxtSearch.Text.Trim();
        var category = (CmbCategory.SelectedItem as CategoryOption)?.Key ?? AllCategories;
        var onlyUncatalogued = ChkUncatalogued.IsChecked == true;
        view.Filter = o =>
        {
            var vm = (BuiltinAppVm)o;
            if (onlyUncatalogued && !vm.IsUncatalogued) return false;
            if (category != AllCategories && vm.Category != category) return false;
            if (search.Length == 0) return true;
            // Ищем и по описанию: пользователь помнит «новости» или «игры», а не имя пакета.
            return vm.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
                   vm.PackageName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                   vm.CategoryName.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
                   vm.About.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
                   vm.Impact.Contains(search, StringComparison.CurrentCultureIgnoreCase);
        };
        view.GroupDescriptions.Clear();
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(BuiltinAppVm.Group)));
        ItemsApps.ItemsSource = view;
    }

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        TxtSearchHint.Visibility = string.IsNullOrEmpty(TxtSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (_loaded) ApplyView();
    }

    private async void BtnRemove_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var selected = _items.Where(i => i.IsSelected && i.IsInstalled && i.CanSelect).ToList();
        if (selected.Count == 0)
        {
            ThemedMessageBox.Show(L10n.T("bloat.err.noneRemove"), L10n.T("bloat.title"),
                MessageBoxButton.OK, MessageBoxImage.Information, Window.GetWindow(this));
            return;
        }

        var confirm = ThemedMessageBox.ShowWithOption(L10n.T("bloat.confirm.remove", selected.Count),
            L10n.T("bloat.title.remove"), MessageBoxButton.YesNo, MessageBoxImage.Warning, Window.GetWindow(this),
            L10n.T("bloat.provisioned.option"), out var removeProvisioned);
        if (confirm != MessageBoxResult.Yes) return;

        // Рискованные пакеты перечисляем ещё раз прямо перед удалением, вместе с последствием.
        var riskyPicked = selected.Where(i => i.NeedsPermission)
            .Select(i => "• " + i.Name + (i.HasImpact ? " — " + i.Impact : ""))
            .ToList();
        if (riskyPicked.Count > 0 &&
            ThemedMessageBox.Show(L10n.T("bloat.unsafe.finalConfirm",
                    riskyPicked.Count, string.Join("\n", riskyPicked.Take(10))),
                L10n.T("bloat.unsafe.title"), MessageBoxButton.YesNo, MessageBoxImage.Stop, Window.GetWindow(this))
            != MessageBoxResult.Yes) return;

        SetBusy(true);
        try
        {
            var progress = new Progress<string>(LogService.Log);
            foreach (var item in selected)
            {
                try
                {
                    await Task.Run(() => BuiltinAppService.RemoveAsync(item.App!, progress, removeProvisioned));
                }
                catch (Exception ex)
                {
                    LogService.Log(L10n.T("bloat.log.removeError", item.Name, ex.Message));
                }
            }
        }
        finally
        {
            await LoadAsync();
        }
    }

    private async void BtnRestore_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var selected = _items.Where(i => i.IsSelected && !i.IsInstalled).ToList();
        if (selected.Count == 0)
        {
            ThemedMessageBox.Show(L10n.T("bloat.err.noneRestore"), L10n.T("bloat.title"),
                MessageBoxButton.OK, MessageBoxImage.Information, Window.GetWindow(this));
            return;
        }

        var confirm = ThemedMessageBox.Show(L10n.T("bloat.confirm.restore", selected.Count),
            L10n.T("bloat.title.restore"), MessageBoxButton.YesNo, MessageBoxImage.Question, Window.GetWindow(this));
        if (confirm != MessageBoxResult.Yes) return;

        SetBusy(true);
        try
        {
            var progress = new Progress<string>(LogService.Log);
            foreach (var item in selected)
            {
                try
                {
                    await Task.Run(() => BuiltinAppService.RestoreAsync(item.Record!, progress));
                }
                catch (Exception ex)
                {
                    LogService.Log(L10n.T("bloat.log.restoreError", item.Name, ex.Message));
                }
            }
        }
        finally
        {
            await LoadAsync();
        }
    }

    private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        await LoadAsync();
    }

    private async void BtnRestorePoint_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var confirm = ThemedMessageBox.Show(L10n.T("tweaks.confirm.rp"), L10n.T("tweaks.title.rp"),
            MessageBoxButton.YesNo, MessageBoxImage.Question, Window.GetWindow(this));
        if (confirm != MessageBoxResult.Yes) return;

        SetBusy(true);
        try
        {
            var progress = new Progress<string>(LogService.Log);
            await RestorePointService.CreateAsync(progress);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        BtnRemove.IsEnabled = BtnRestore.IsEnabled = BtnRefresh.IsEnabled = BtnRestorePoint.IsEnabled = !busy;
        ItemsApps.IsEnabled = !busy;
    }
}