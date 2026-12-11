using System.Windows;
using WPIC.Services;

namespace WPIC.ViewModels;

/// <summary>Строка панели состояния системы.</summary>
public class HealthCheckVm : ObservableObject
{
    public HealthCheckVm(HealthCheck check)
    {
        State = check.State.ToString();
        Title = SystemHealthService.TitleOf(check.Key);
        Detail = check.Detail;
        FixAppId = check.FixAppId;
    }

    /// <summary>Ok | Warning | Problem | Unknown — по нему выбирается цвет индикатора.</summary>
    public string State { get; }
    public string Title { get; }
    public string Detail { get; }

    /// <summary>Запись каталога, которая устраняет проблему; null — подсказать нечего.</summary>
    public string? FixAppId { get; }

    public bool HasFix => !string.IsNullOrEmpty(FixAppId);

    /// <summary>Кнопка «Установить» показывается только там, где есть что установить.</summary>
    public Visibility FixVisibility => HasFix ? Visibility.Visible : Visibility.Collapsed;
}
