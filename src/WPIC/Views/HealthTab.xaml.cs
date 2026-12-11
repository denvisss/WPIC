using System.Windows;
using System.Windows.Controls;
using WPIC.Services;
using WPIC.ViewModels;

namespace WPIC.Views;

/// <summary>Панель состояния системы: активация, место на диске, перезагрузка, .NET, драйверы.</summary>
public partial class HealthTab : UserControl
{
    private bool _busy;
    private readonly IDisposable _languageSubscription;

    /// <summary>
    /// Просьба открыть приложение в каталоге: сама вкладка не знает про другие вкладки,
    /// поэтому решение принимает главное окно.
    /// </summary>
    public event Action<string>? FixRequested;

    public HealthTab()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (ItemsChecks.ItemsSource != null) return;
            await RefreshAsync();
        };
        _languageSubscription = L10n.SubscribeLanguageChanged(this, () =>
        {
            if (!_busy && ItemsChecks.ItemsSource != null) _ = RefreshAsync();
        });
    }

    private async void BtnRefresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    /// <summary>Открывает каталог с отмеченным приложением, которое устраняет проблему.</summary>
    private void BtnFix_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string appId && appId.Length > 0)
            FixRequested?.Invoke(appId);
    }

    private async Task RefreshAsync()
    {
        if (_busy) return;
        _busy = true;
        BtnRefresh.IsEnabled = false;
        TxtStatus.Text = L10n.T("health.checking");
        try
        {
            var checks = await SystemHealthService.RunAllAsync();
            ItemsChecks.ItemsSource = checks.Select(c => new HealthCheckVm(c)).ToList();

            var problems = checks.Count(c => c.State == HealthState.Problem);
            var warnings = checks.Count(c => c.State == HealthState.Warning);
            TxtStatus.Text = problems > 0
                ? L10n.T("health.summary.problems", problems, warnings)
                : warnings > 0
                    ? L10n.T("health.summary.warnings", warnings)
                    : L10n.T("health.summary.ok");
            LogService.Log(TxtStatus.Text);
        }
        catch (Exception ex)
        {
            TxtStatus.Text = L10n.T("health.error", ex.Message);
            LogService.Log(L10n.T("health.error", ex.Message));
        }
        finally
        {
            _busy = false;
            BtnRefresh.IsEnabled = true;
        }
    }

    private async void BtnRestorePoint_Click(object sender, RoutedEventArgs e)
    {
        var confirm = ThemedMessageBox.Show(L10n.T("tweaks.confirm.rp"), L10n.T("tweaks.title.rp"),
            MessageBoxButton.YesNo, MessageBoxImage.Question, Window.GetWindow(this));
        if (confirm != MessageBoxResult.Yes) return;

        BtnRestorePoint.IsEnabled = false;
        try
        {
            await RestorePointService.CreateAsync(new Progress<string>(LogService.Log));
        }
        finally
        {
            BtnRestorePoint.IsEnabled = true;
        }
    }
}
