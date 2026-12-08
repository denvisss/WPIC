param(
    [string]$Tag = '',
    [string]$Title = '',
    [string]$AssetFilter = '',
    [string]$Repo = 'denvisss/WPIC'
)
# Creates the GitHub release and uploads all artifacts from build\release with their .sha256 sidecars.
# The token is read from the git credential store and never printed.
#
# Версия по умолчанию берётся из csproj: запуск без аргументов не должен
# переписывать релиз прошлой версии (раньше дефолт был зашит как v1.1.0).
$ErrorActionPreference = 'Stop'
$releaseDir = Join-Path $PSScriptRoot 'release'
$notesPath = Join-Path $releaseDir 'notes.md'
if (-not (Test-Path $notesPath)) { throw "Missing release notes: $notesPath" }

$appProject = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\WPIC\WPIC.csproj'
$csproj = [xml](Get-Content $appProject -Raw)
$appVersion = $csproj.Project.PropertyGroup.Version
if (-not $Tag) { $Tag = "v$appVersion" }
if (-not $Title) { $Title = "WPIC $appVersion" }
if (-not $AssetFilter) { $AssetFilter = "WPIC_$appVersion-*" }

$files = Get-ChildItem $releaseDir -File -Filter $AssetFilter | Sort-Object Name
if ($files.Count -eq 0) { throw "No artifacts matching '$AssetFilter' in $releaseDir" }
Write-Output ("RELEASE {0} -> {1} ({2} файлов)" -f $Tag, $Repo, $files.Count)

$fill = 'protocol=https' + [Environment]::NewLine + 'host=github.com' + [Environment]::NewLine
$token = $null
$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = 'git'
$psi.Arguments = 'credential fill'
$psi.RedirectStandardInput = $true
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
$psi.UseShellExecute = $false
$psi.CreateNoWindow = $true
$process = [System.Diagnostics.Process]::Start($psi)
$process.StandardInput.Write($fill)
$process.StandardInput.Close()
while ($null -ne ($line = $process.StandardOutput.ReadLine())) {
    if ($line.StartsWith('password=')) { $token = $line.Substring(9) }
}
$process.WaitForExit()
if (-not $token) { throw 'No GitHub credential found' }

$headers = @{
    'Authorization' = 'Bearer ' + $token
    'Accept' = 'application/vnd.github+json'
    'X-GitHub-Api-Version' = '2022-11-28'
}
$bodyObject = @{
    tag_name = $Tag
    target_commitish = 'main'
    name = $Title
    body = [System.IO.File]::ReadAllText($notesPath)
    draft = $false
    prerelease = $false
}
$body = $bodyObject | ConvertTo-Json

$apiBase = "https://api.github.com/repos/$Repo"

$existing = $null
try {
    $existing = Invoke-RestMethod -Method Get -Headers $headers -TimeoutSec 60 -Uri "$apiBase/releases/tags/$Tag"
} catch { }
if ($existing -and $existing.id) {
    $releaseId = $existing.id
    Write-Output ("RELEASE existing id=" + $releaseId)
    $patch = @{ name = $Title; body = $bodyObject.body } | ConvertTo-Json
    Invoke-RestMethod -Method Patch -Headers $headers -TimeoutSec 60 -ContentType 'application/json' -Body ([System.Text.Encoding]::UTF8.GetBytes($patch)) -Uri ("$apiBase/releases/" + $releaseId) | Out-Null
    Write-Output 'RELEASE-NOTES synced'
} else {
    $release = Invoke-RestMethod -Method Post -Headers $headers -TimeoutSec 60 -ContentType 'application/json' -Body ([System.Text.Encoding]::UTF8.GetBytes($body)) -Uri "$apiBase/releases"
    $releaseId = $release.id
    Write-Output ("RELEASE created id=" + $releaseId + " tag=" + $release.tag_name)
}

$uploadBase = "https://uploads.github.com/repos/$Repo/releases/" + $releaseId + '/assets?name='

$releaseNow = Invoke-RestMethod -Method Get -Headers $headers -TimeoutSec 60 -Uri "$apiBase/releases/$releaseId"

# Удаляются только наши же артефакты (WPIC_*.exe/zip/sha256), которых нет в наборе
# к текущей версии. Раньше удалялось всё, что не совпало с фильтром, — вместе
# с чужими файлами релиза, если фильтр оказывался шире нужного.
$wanted = @{}
foreach ($file in $files) { $wanted[$file.Name] = $file.Length }
foreach ($asset in $releaseNow.assets) {
    if ($wanted.ContainsKey($asset.name)) { continue }
    if ($asset.name -notmatch '^WPIC_[\d.]+-(full|lite|portable)\.(exe|zip|sha256)$') { continue }
    Invoke-RestMethod -Method Delete -Headers $headers -TimeoutSec 60 -Uri "$apiBase/releases/assets/$($asset.id)" | Out-Null
    Write-Output ("REMOVED-ASSET " + $asset.name)
}

$present = @{}
$releaseNow = Invoke-RestMethod -Method Get -Headers $headers -TimeoutSec 60 -Uri "$apiBase/releases/$releaseId"
foreach ($asset in $releaseNow.assets) { $present[$asset.name] = $asset.size }

$headerFile = Join-Path $env:TEMP ('wpic-upload-' + [Guid]::NewGuid().ToString('N') + '.hdr')
Set-Content -Path $headerFile -Value ("Authorization: Bearer " + $token) -Encoding ASCII
try {
    foreach ($file in $files) {
        if ($present.ContainsKey($file.Name) -and $present[$file.Name] -eq $file.Length) {
            Write-Output ("ASSET-OK " + $file.Name)
            continue
        }
        $uploaded = $false
        for ($attempt = 1; $attempt -le 5 -and -not $uploaded; $attempt++) {
            Write-Output ("UPLOAD-START " + $file.Name + " attempt " + $attempt)
            $code = & curl.exe -sS -o $env:TEMP\wpic-upload-resp.json -w "%{http_code}" `
                -H "@$headerFile" -H "Content-Type: application/octet-stream" `
                --max-time 3600 --speed-time 60 --speed-limit 10240 `
                --data-binary "@$($file.FullName)" `
                ($uploadBase + [Uri]::EscapeDataString($file.Name))
            $exit = $LASTEXITCODE
            if ($exit -eq 0 -and $code -eq 201) {
                Write-Output ("ASSET " + $file.Name + " " + [Math]::Round($file.Length / 1MB, 1) + " MiB")
                $uploaded = $true
            } else {
                Write-Output ("RETRY " + $file.Name + " attempt " + $attempt + " http=" + $code + " curl_exit=" + $exit)
                Start-Sleep -Seconds 10
            }
        }
        if (-not $uploaded) { throw "Upload failed after retries: " + $file.Name }
    }
} finally { Remove-Item $headerFile -Force -ErrorAction SilentlyContinue }
Write-Output 'PUBLISH-DONE'
