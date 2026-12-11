using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace WPIC.Services;

/// <summary>
/// Установка winget: пакеты скачиваются из официальных источников Microsoft во время работы
/// (в exe они больше не встроены), проверяются по SHA-256 и ставятся через Add-AppxPackage.
/// </summary>
public static class WingetBootstrapService
{
    public const string PayloadDirName = "winget";

    // Официальные пакеты winget 1.7.10861 (x64). Размер и SHA-256 фиксируют содержимое на момент скачивания.
    public static readonly (string File, long Size, string Sha256)[] PayloadFiles =
    {
        ("AppInstaller_x64.msix", 60247360,
            "0E69BF5F2BCB014ADC1688F0036BC6E9BCEF779831BF6E4FC2435CB062099D85"),
        ("Microsoft.VCLibs.x64.14.00.Desktop.appx", 6764349,
            "B56A9101F706F9D95F815F5B7FA6EFBAC972E86573D378B96A07CFF5540C5961"),
        ("Microsoft.UI.Xaml.2.8.x64.appx", 5121145,
            "249D2AFB41CC009494841372BD6DD2DF46F87386D535DDF8D9F32C97226D2E46")
    };
    private static readonly string[] PackageFiles = PayloadFiles.Select(p => p.File).ToArray();

    public const string BundleUrl =
        "https://github.com/microsoft/winget-cli/releases/download/v1.7.10861/Microsoft.DesktopAppInstaller_8wekyb3d8bbwe.msixbundle";
    public const string VclibsUrl = "https://aka.ms/Microsoft.VCLibs.x64.14.00.Desktop.appx";
    public const string UiXamlUrl =
        "https://github.com/microsoft/microsoft-ui-xaml/releases/download/v2.8.6/Microsoft.UI.Xaml.2.8.x64.appx";

    private static bool? _cacheValid;

    public static string CacheDir => Path.Combine(LogService.DataDirectory, PayloadDirName);

    /// <summary>
    /// Готовый набор пакетов в %LOCALAPPDATA%\WPIC\winget; null, если он ещё не скачан
    /// или повреждён. Сверяется не только размер, но и SHA-256: раньше достаточно было
    /// подменить файл того же размера, и битый пакет устанавливался как есть.
    /// </summary>
    public static string? FindPayload()
    {
        if (_cacheValid == true) return CacheDir;
        var dir = CacheDir;
        foreach (var payload in PayloadFiles)
        {
            var path = Path.Combine(dir, payload.File);
            if (!File.Exists(path)) return null;
            if (new FileInfo(path).Length != payload.Size) return null;
            if (!HasExpectedHash(path, payload.Sha256)) return null;
        }
        _cacheValid = true;
        return dir;
    }

    /// <summary>Сверяет SHA-256 файла с ожидаемым.</summary>
    private static bool HasExpectedHash(string path, string expected)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var actual = Convert.ToHexString(SHA256.HashData(stream));
            return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Скачивает пакеты winget (интернет обязателен) и устанавливает их.</summary>
    public static async Task<bool> InstallAsync(IProgress<string>? log, CancellationToken ct = default)
    {
        var payload = await EnsurePayloadAsync(log, ct);
        return payload != null && await InstallOfflineAsync(payload, log, ct);
    }

    public static async Task<string?> EnsurePayloadAsync(IProgress<string>? log, CancellationToken ct = default)
    {
        var payload = FindPayload();
        if (payload != null) return payload;
        var dir = CacheDir;
        Directory.CreateDirectory(dir);
        try
        {
            await DownloadAsync(VclibsUrl, Path.Combine(dir, PackageFiles[1]), log, ct);
            Verify(dir, PayloadFiles[1]);
            await DownloadAsync(UiXamlUrl, Path.Combine(dir, PackageFiles[2]), log, ct);
            Verify(dir, PayloadFiles[2]);
            log?.Report(L10n.T("winget.dl.bundle"));
            var bundle = Path.Combine(Path.GetTempPath(), "wpic-winget-" + Guid.NewGuid().ToString("N") + ".msixbundle");
            try
            {
                await DownloadAsync(BundleUrl, bundle, log, ct);
                var seven = DriverPackService.FindExtractor();
                var (extractCode, extractOut) = await RunToolAsync(
                    seven, new[] { "e", "-y", "-o" + dir, bundle, PackageFiles[0] }, ct);
                if (extractCode != 0)
                    throw new InvalidOperationException(L10n.T("winget.dl.extractError", extractOut.Trim()));
            }
            finally
            {
                try { File.Delete(bundle); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            Verify(dir, PayloadFiles[0]);
            _cacheValid = true;
            log?.Report(L10n.T("winget.dl.done"));
            return dir;
        }
        catch
        {
            _cacheValid = null;
            throw;
        }
    }

    private static async Task DownloadAsync(string url, string dest, IProgress<string>? log, CancellationToken ct)
    {
        log?.Report(L10n.T("winget.dl.file", Path.GetFileName(dest)));
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                long nextReport = 0;
                var ok = await Net.DownloadFileAsync(url, dest, TimeSpan.FromSeconds(60), ct, (read, total) =>
                {
                    if (total <= 0 || read < nextReport) return;
                    nextReport = read + 8_000_000;
                    log?.Report(L10n.T("winget.dl.progress", read / 1048576, total / 1048576));
                });
                if (!ok) throw new InvalidOperationException(L10n.T("winget.dl.verifyFailed", Path.GetFileName(dest)));
                return;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (attempt < 3)
            {
                log?.Report(L10n.T("winget.dl.retry", attempt, ex.Message));
                await Task.Delay(2000, ct);
            }
        }
    }

    private static void Verify(string dir, (string File, long Size, string Sha256) expected)
    {
        var path = Path.Combine(dir, expected.File);
        if (!File.Exists(path)) throw new InvalidOperationException(L10n.T("winget.dl.verifyFailed", expected.File));
        using var stream = File.OpenRead(path);
        if (stream.Length != expected.Size ||
            !string.Equals(Convert.ToHexString(SHA256.HashData(stream)), expected.Sha256, StringComparison.Ordinal))
            throw new InvalidOperationException(L10n.T("winget.dl.verifyFailed", expected.File));
    }

    // ---------- Microsoft Store ----------

    /// <summary>Установлен ли Microsoft Store (пакет Microsoft.WindowsStore).</summary>
    /// <summary>Магазин может быть зарегистрирован на другого пользователя, а приложение всегда elevated:
    /// сначала -AllUsers, при ошибке — per-user. Итог кодируется кодом выхода, шум stderr не влияет.</summary>
    public static async Task<bool> IsStoreInstalledAsync(CancellationToken ct = default)
    {
        try
        {
            const string script = "$found=$false; " +
                "try { if (Get-AppxPackage -AllUsers -Name Microsoft.WindowsStore -ErrorAction Stop) { $found=$true } } catch { } " +
                "if (-not $found) { try { if (Get-AppxPackage -Name Microsoft.WindowsStore -ErrorAction Stop) { $found=$true } } catch { } } " +
                "if ($found) { exit 0 } else { exit 1 }";
            return (await RunPowerShellAsync(script, ct)).Code == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Штатное восстановление Microsoft Store (`wsreset -i`, Windows 10 1809+): запускает установку,
    /// система завершает её в фоне — требуется интернет.</summary>
    public static async Task<bool> RestoreStoreAsync(IProgress<string>? log, CancellationToken ct = default)
    {
        log?.Report(L10n.T("winget.store.restoring"));
        var (code, output) = await RunToolAsync(
            Path.Combine(Environment.SystemDirectory, "wsreset.exe"), new[] { "-i" }, ct);
        if (code == 0)
        {
            log?.Report(L10n.T("winget.store.triggered"));
            return true;
        }
        log?.Report(L10n.T("winget.store.failed", code, output.Trim()));
        return false;
    }

    // ---------- обновление winget ----------

    /// <summary>Обновляет winget штатным механизмом: `winget upgrade Microsoft.AppInstaller`.</summary>
    public static async Task<bool> SelfUpdateAsync(IProgress<string>? log, CancellationToken ct = default)
    {
        log?.Report(L10n.T("winget.update.start"));
        await WingetService.RunAsync(
            "upgrade Microsoft.AppInstaller -e --silent --accept-package-agreements --accept-source-agreements --disable-interactivity",
            log, ct);
        var available = await WingetService.IsAvailableAsync();
        log?.Report(available ? L10n.T("winget.update.done") : L10n.T("winget.update.failed"));
        return available;
    }

    // ---------- установка из готового набора ----------

    public static string BuildInstallScript(string payloadDir)
    {
        var main = Escape(Path.Combine(payloadDir, PackageFiles[0]));
        var deps = string.Join(",", PackageFiles.Skip(1).Select(f => "'" + Escape(Path.Combine(payloadDir, f)) + "'"));
        return $$"""
            $ErrorActionPreference = 'Stop'
            [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            function Read-Identity($path) {
                $zip = [System.IO.Compression.ZipFile]::OpenRead($path)
                try {
                    $reader = [System.IO.StreamReader]::new($zip.GetEntry('AppxManifest.xml').Open())
                    try { return ([xml]$reader.ReadToEnd()).Package.Identity }
                    finally { $reader.Dispose() }
                } finally { $zip.Dispose() }
            }
            function Find-Installed($identity) {
                Get-AppxPackage -Name $identity.Name | Where-Object {
                    $_.Publisher -eq $identity.Publisher -and
                    $_.Architecture.ToString() -eq $identity.ProcessorArchitecture -and
                    [version]$_.Version -ge [version]$identity.Version
                } | Sort-Object Version -Descending | Select-Object -First 1
            }
            try {
                $main = '{{main}}'
                $existing = Find-Installed (Read-Identity $main)
                if ($existing) {
                    Add-AppxPackage -Register (Join-Path $existing.InstallLocation 'AppxManifest.xml') -DisableDevelopmentMode
                } else {
                    $dependencies = @({{deps}} | Where-Object { -not (Find-Installed (Read-Identity $_)) })
                    $params = @{ Path = $main; ErrorAction = 'Stop' }
                    if ($dependencies.Count -gt 0) { $params.DependencyPath = $dependencies }
                    Add-AppxPackage @params
                }
                Write-Output 'WPIC-BOOTSTRAP-OK'
            } catch {
                [Console]::Error.WriteLine($_.Exception.ToString())
                exit 1
            }
            """;
    }

    public static async Task<bool> InstallOfflineAsync(string payloadDir, IProgress<string>? log, CancellationToken ct = default)
    {
        if (!PackageFiles.All(f => File.Exists(Path.Combine(payloadDir, f)))) return false;
        log?.Report(L10n.T("winget.boot.installing"));
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(BuildInstallScript(payloadDir)));
        var result = await ProcessRunner.RunAsync(
            Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded },
            ct,
            log is null ? null : log.Report,
            Encoding.UTF8,
            errorPrefix: "  [!] ",
            // Установка пакетов winget на медленном канале идёт дольше обычного запроса.
            timeout: ProcessRunner.InstallTimeout,
            idleTimeout: ProcessRunner.InstallIdleTimeout);
        var ok = result.ExitCode == 0 &&
                 result.Lines.Any(l => l.Contains("WPIC-BOOTSTRAP-OK", StringComparison.Ordinal)) &&
                 await WingetService.IsAvailableAsync();
        log?.Report(ok ? L10n.T("winget.boot.done") : L10n.T("winget.boot.failed", result.ExitCode));
        return ok;
    }

    private static async Task<(int Code, string Output)> RunPowerShellAsync(string script, CancellationToken ct)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        return await RunToolAsync(
            Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded }, ct);
    }

    private static async Task<(int Code, string Output)> RunToolAsync(string exe, string[] args, CancellationToken ct)
    {
        var result = await ProcessRunner.RunAsync(exe, args, ct);
        return (result.ExitCode, result.Output);
    }

    private static string Escape(string path) => path.Replace("'", "''");
}
