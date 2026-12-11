<#
.SYNOPSIS
    Готовит catalog\drivers.json — удалённый каталог паков драйверов.

.DESCRIPTION
    Приложение по HWID определяет, какой пак закрывает устройство без драйвера,
    и предлагает его скачать. Здесь собирается манифест: имя пака, ссылка на архив,
    его SHA-256 и ссылка на текстовый индекс (TSV: HWID, путь INF, секция, дата/версия,
    производитель, класс, имя устройства).

    Индекс пака — тот же формат, что читает DriverPackIndex. Если индекс лежит внутри
    архива, укажите -IndexSource как папку с заранее извлечёнными index.tsv.

.EXAMPLE
    .\make-driver-index.ps1 -PacksDir D:\packs -BaseUrl https://example.org/drivers
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PacksDir,
    [Parameter(Mandatory)][string]$BaseUrl,
    [string]$RepoRoot = (Split-Path $PSScriptRoot -Parent),
    [string]$Version = (Get-Date -Format 'yyyy.MM')
)

$ErrorActionPreference = 'Stop'
$catalog = Join-Path $RepoRoot 'catalog'
New-Item -ItemType Directory -Force -Path $catalog | Out-Null

if (-not (Test-Path $PacksDir)) { throw "нет папки с паками: $PacksDir" }

$packs = @()
foreach ($archive in Get-ChildItem $PacksDir -Filter *.7z -File) {
    $name = $archive.BaseName
    $hash = (Get-FileHash $archive.FullName -Algorithm SHA256).Hash.ToLowerInvariant()

    # Индекс рядом с архивом: <имя>.index.tsv или index.tsv внутри папки пака.
    $index = Join-Path $PacksDir "$name.index.tsv"
    if (-not (Test-Path $index)) {
        Write-Warning "нет индекса для $name — пак будет пропущен (нужен $index)"
        continue
    }
    $rows = (Get-Content $index | Where-Object { $_ -match "`t" } | Measure-Object).Count
    if ($rows -eq 0) { Write-Warning "индекс пуст: $index"; continue }

    $packs += [ordered]@{
        name      = $name
        title     = $name
        url       = "$($BaseUrl.TrimEnd('/'))/$($archive.Name)"
        sha256    = $hash
        sizeBytes = $archive.Length
        indexUrl  = "$($BaseUrl.TrimEnd('/'))/$name.index.tsv"
    }
    Write-Output ("  {0,-28} {1,8:N1} MiB  {2} строк" -f $name, ($archive.Length / 1MB), $rows)
}

if ($packs.Count -eq 0) { throw 'ни одного пака с индексом не найдено' }

$manifest = [ordered]@{ version = $Version; packs = $packs }
$path = Join-Path $catalog 'drivers.json'
[IO.File]::WriteAllText($path, ($manifest | ConvertTo-Json -Depth 5) + "`n", (New-Object System.Text.UTF8Encoding $false))
Write-Output "Манифест: $path"
