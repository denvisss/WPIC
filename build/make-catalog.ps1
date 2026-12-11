<#
.SYNOPSIS
    Готовит папку catalog для обновления каталогов без выпуска новой версии программы.

.DESCRIPTION
    Копирует configs\*.json в catalog\ и пересобирает catalog\manifest.json
    с контрольными суммами SHA-256. Приложение скачивает манифест, проверяет
    суммы и только после этого заменяет свои файлы каталога.

    Запускать после правки configs\apps.json, configs\tweaks.json, configs\bloat.json.
#>
[CmdletBinding()]
param(
    [string]$RepoRoot = (Split-Path $PSScriptRoot -Parent),
    # Версия берётся из csproj: иначе манифест менялся бы каждый день из-за даты,
    # и проверка «catalog совпадает с configs» в CI всегда падала бы.
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$configs = Join-Path $RepoRoot 'src\WPIC\configs'
$catalog = Join-Path $RepoRoot 'catalog'
New-Item -ItemType Directory -Force -Path $catalog | Out-Null

if (-not $Version) {
    $csproj = Join-Path $RepoRoot 'src\WPIC\WPIC.csproj'
    $match = Select-String -Path $csproj -Pattern '<Version>([^<]+)</Version>'
    if (-not $match) { throw "не удалось прочитать версию из $csproj" }
    $Version = $match.Matches[0].Groups[1].Value
}

# Переводы строк приводятся к LF до подсчёта хэша. Иначе на машине с core.autocrlf=true
# файл в рабочей копии имеет CRLF, SHA-256 получается другим, и проверка «каталог
# совпадает с конфигами» в CI падает на пустом месте.
function Read-Normalized([string]$path) {
    $text = [IO.File]::ReadAllText($path)
    return ($text -replace "`r`n", "`n" -replace "`r", "`n")
}

$utf8 = New-Object System.Text.UTF8Encoding $false
$files = @()
foreach ($name in @('apps.json', 'tweaks.json', 'bloat.json')) {
    $source = Join-Path $configs $name
    if (-not (Test-Path $source)) { throw "нет файла конфигурации: $source" }

    $text = Read-Normalized $source

    # Проверяем, что файл разбирается как JSON: битый каталог нельзя публиковать.
    try { $text | ConvertFrom-Json | Out-Null }
    catch { throw "конфиг не разбирается как JSON: $name" }

    $target = Join-Path $catalog $name
    [IO.File]::WriteAllText($target, $text, $utf8)

    $bytes = [IO.File]::ReadAllBytes($target)
    $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
    $files += [ordered]@{ name = $name; url = $name; sha256 = $hash }
    Write-Output ("  {0,-12} {1}" -f $name, $hash)
}

$manifest = [ordered]@{
    version = $Version
    files   = $files
}
$manifestPath = Join-Path $catalog 'manifest.json'
$json = $manifest | ConvertTo-Json -Depth 5
[IO.File]::WriteAllText($manifestPath, ($json -replace "`r`n", "`n") + "`n", $utf8)

Write-Output "Манифест: $manifestPath"
Write-Output "Версия:   $Version"
Write-Output ''
Write-Output 'Дальше: закоммитить папку catalog и запушить — приложение увидит обновление.'
