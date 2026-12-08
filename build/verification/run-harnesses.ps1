<#
.SYNOPSIS
    Прогоняет все офскрин-харнесы WPF (реальные вкладки без интерактивного ввода).

.DESCRIPTION
    Каждый харнес — отдельный проект в build\verification с общей папкой,
    поэтому запускаются они по очереди: иначе сборки перетирают друг друга.
    Скриншоты сохраняются рядом с исходниками.

.PARAMETER Filter
    Подстрока в имени харнеса: Catalog, Tweak, Settings, Drivers, Features, Bloat, External.

.PARAMETER Configuration
    Конфигурация сборки, по умолчанию Debug.
#>
[CmdletBinding()]
param(
    [string]$Filter = '',
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
# Скрипт лежит рядом с харнесами, поэтому путь к ним — это сам PSScriptRoot.
$verification = $PSScriptRoot

# ExternalPackCheck требует исходного пака драйверов, которого в репозитории нет:
# он готовится скриптом build\run-curate.ps1 из внешних списков.
$harnesses = @(
    @{ Name = 'CatalogUiCheck';         NeedsPack = $false }
    @{ Name = 'TweakUiCheck';           NeedsPack = $false }
    @{ Name = 'SettingsAndBloatUiCheck'; NeedsPack = $false }
    @{ Name = 'DriversEnvUiCheck';      NeedsPack = $false }
    @{ Name = 'FeaturesUiCheck';        NeedsPack = $false }
    @{ Name = 'BloatHealthUiCheck';     NeedsPack = $false }
    @{ Name = 'ExternalPackCheck';      NeedsPack = $true }
)

$failed = @()
$skipped = @()

foreach ($harness in $harnesses) {
    if ($Filter -and $harness.Name -notlike "*$Filter*") { continue }

    $project = Join-Path $verification ($harness.Name + '.csproj')
    if (-not (Test-Path $project)) {
        Write-Output ("SKIP  {0}: нет файла проекта" -f $harness.Name)
        $skipped += $harness.Name
        continue
    }
    if ($harness.NeedsPack -and -not (Test-Path (Join-Path $verification 'Drivers_26.8_LAN'))) {
        Write-Output ("SKIP  {0}: нет исходного пака драйверов (build\run-curate.ps1)" -f $harness.Name)
        $skipped += $harness.Name
        continue
    }

    Write-Output ("RUN   {0}" -f $harness.Name)
    & dotnet run --project $project -c $Configuration
    if ($LASTEXITCODE -ne 0) {
        Write-Output ("FAIL  {0} (код {1})" -f $harness.Name, $LASTEXITCODE)
        $failed += $harness.Name
    }
    else {
        Write-Output ("OK    {0}" -f $harness.Name)
    }
}

Write-Output ''
if ($failed.Count -gt 0) {
    Write-Output ("ПРОВАЛЕНО: {0}" -f ($failed -join ', '))
    exit 1
}
if ($skipped.Count -gt 0) {
    Write-Output ("Пропущено (нет данных): {0}" -f ($skipped -join ', '))
}
Write-Output 'Все харнесы прошли.'
exit 0
