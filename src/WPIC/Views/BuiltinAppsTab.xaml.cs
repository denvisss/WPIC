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
            var key = "bloat.cat." + entry.Category;
            var text = L10n.T(key);
            categories.Add(new CategoryOption(entry.Category, text == key ? entry.Category : text));
        }

        CmbCategory.DisplayMemberPath = nameof(CategoryOption.Name);
        CmbCategory.ItemsSource = categories;
        CmbCategory.SelectedIndex = 0;

        var presets = new List<PresetOption> { new("", L10n.T("bloat.preset.none")) };
        foreach (var key in new[] { "news", "xbox", "games", "oem", "thirdparty" })
        {
            var text = L10n.T("bloat.preset." + key);
            presets.Add(new PresetOption(key, text == "bloat.preset." + key ? key : text));
        }
        // DisplayMemberPath задаётся до ItemsSource: иначе ComboBox успевает показать ToString().
        CmbPreset.DisplayMemberPath = nameof(PresetOption.Name);
        CmbPreset.ItemsSource = presets;
        CmbPreset.SelectedIndex = 0;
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

        // Отмечаем только то, что разрешено; опасное перечисляем отдельно.
        foreach (var item in _items) item.IsSelected = false;
        foreach (var item in selectable) item.IsSelected = true;

        var blocked = affected.Where(i => !i.CanSelect).Select(i => "• " + i.Name).ToList();
        var text = L10n.T("bloat.preset.selected", preset.Name, selectable.Count);
        if (blocked.Count > 0)
            text += "\n\n" + L10n.T("bloat.preset.blocked", blocked.Count) + "\n" + string.Join("\n", blocked.Take(8));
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
            var installedFamilies = new HashSet<string>(apps.Select(a => a.PackageFamilyName), StringComparer.OrdinalIgnoreCase);
            var removed = BuiltinAppService.LoadRemoved()
                .Where(r => BuiltinAppService.InCatalog(r.Name) && !installedFamilies.Contains(r.PackageFamilyName))
                .ToList();
            _items = apps.Select(a => new BuiltinAppVm(a))
                .Concat(removed.Select(r => new BuiltinAppVm(r)))
                .ToList();
            var allowUnsafe = ChkAllowUnsafe.IsChecked == true;
            foreach (var item in _items) item.AllowUnsafe = allowUnsafe;

            // Приложения вне каталога показываем как «небезопасные»: мы не знаем, что это.
            foreach (var unknown in _items.Where(i => i.Entry == null))
                LogService.Log(L10n.T("bloat.log.uncatalogued", unknown.PackageName));

            ApplyView();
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
        view.Filter = o =>
        {
            var vm = (BuiltinAppVm)o;
            if (category != AllCategories && vm.Category != category) return false;
            if (search.Length == 0) return true;
            return vm.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
                   vm.PackageName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                   vm.CategoryName.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
                   vm.Warning.Contains(search, StringComparison.CurrentCultureIgnoreCase);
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

        // Опасные пакеты перечисляем ещё раз прямо перед удалением.
        var unsafePicked = selected.Where(i => i.IsUnsafe).Select(i => "• " + i.Name).ToList();
        if (unsafePicked.Count > 0 &&
            ThemedMessageBox.Show(L10n.T("bloat.unsafe.finalConfirm",
                    unsafePicked.Count, string.Join("\n", unsafePicked.Take(10))),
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