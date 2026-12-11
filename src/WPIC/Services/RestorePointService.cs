namespace WPIC.Services;

/// <summary>Создание точки восстановления системы перед опасными операциями.</summary>
public static class RestorePointService
{
    public static async Task<bool> CreateAsync(IProgress<string>? log)
    {
        log?.Report(L10n.T("rp.log.creating"));
        ProcessRunner.Result result;
        try
        {
            result = await ProcessRunner.RunAsync("powershell.exe", new[]
            {
                "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command",
                "Checkpoint-Computer -Description 'WPIC backup' -RestorePointType MODIFY_SETTINGS"
            },
            // Создание точки восстановления на медленном диске идёт дольше обычного запроса.
            timeout: ProcessRunner.InstallTimeout,
            idleTimeout: ProcessRunner.InstallIdleTimeout);
        }
        catch (Exception ex)
        {
            log?.Report(L10n.T("rp.err.start") + " " + ex.Message);
            return false;
        }

        if (result.StandardOutput.Trim().Length > 0) log?.Report(result.StandardOutput.Trim());
        if (result.ExitCode == 0)
        {
            log?.Report(L10n.T("rp.log.created"));
            return true;
        }

        log?.Report(L10n.T("rp.log.failed", result.ExitCode));
        if (result.ErrorOutput.Trim().Length > 0) log?.Report("  " + result.ErrorOutput.Trim());
        log?.Report(L10n.T("rp.log.hint"));
        return false;
    }
}
