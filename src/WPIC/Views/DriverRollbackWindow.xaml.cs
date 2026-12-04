using System.Windows;
using WPIC.Services;

namespace WPIC.Views;

/// <summary>
/// Откат драйвера: список сторонних (OEM) драйверов из хранилища и удаление выбранных.
/// Нужно, когда только что установленный драйвер сломал сеть или звук.
/// </summary>
public partial class DriverRollbackWindow : Window
{
    public DriverRollbackWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        TxtStatus.Text = L10n.T("drivers.rollback.loading");
        BtnDelete.IsEnabled = false;
        try
        {
            var drivers = await DriverPackService.ListOemDriversAsync();
            ListDrivers.ItemsSource = drivers;
            TxtStatus.Text = drivers.Count == 0
                ? L10n.T("drivers.rollback.none")
                : L10n.T("drivers.rollback.count", drivers.Count);
            BtnDelete.IsEnabled = drivers.Count > 0;
        }
        catch (Exception ex)
        {
            TxtStatus.Text = ex.Message;
            LogService.Log(ex.Message);
        }
    }

    private async void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        var selected = ListDrivers.SelectedItems.OfType<DriverPackService.OemDriver>().ToList();
        if (selected.Count == 0)
        {
            ThemedMessageBox.Show(L10n.T("drivers.rollback.noneSelected"), L10n.T("drivers.rollback.title"),
                MessageBoxButton.OK, MessageBoxImage.Information, this);
            return;
        }

        var names = string.Join("\n", selected.Select(d => "• " + d.PublishedName));
        if (ThemedMessageBox.Show(L10n.T("drivers.rollback.confirm", selected.Count, names),
                L10n.T("drivers.rollback.title"), MessageBoxButton.YesNo, MessageBoxImage.Warning, this)
            != MessageBoxResult.Yes) return;

        BtnDelete.IsEnabled = false;
        IProgress<string> progress = new Progress<string>(LogService.Log);
        try
        {
            foreach (var driver in selected)
            {
                var (code, output) = await DriverPackService.RemoveOemDriverAsync(driver.PublishedName);
                if (code == 0) progress.Report(L10n.T("drivers.rollback.removed", driver.PublishedName));
                else progress.Report(L10n.T("drivers.rollback.failed", driver.PublishedName, code, output.Trim()));
            }
        }
        finally
        {
            await LoadAsync();
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
}
