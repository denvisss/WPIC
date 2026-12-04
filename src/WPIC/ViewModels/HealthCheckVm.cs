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
    }

    /// <summary>Ok | Warning | Problem | Unknown — по нему выбирается цвет индикатора.</summary>
    public string State { get; }
    public string Title { get; }
    public string Detail { get; }
}
