param([string]$Iscc = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$pack = Join-Path $PSScriptRoot 'payload\DriverPack'
foreach ($name in @('WPIC-Drivers.7z', '7za64.exe')) {
    if (-not (Test-Path (Join-Path $pack $name))) { throw "Missing driver payload: $name" }
}
if (-not $Iscc) {
    $Iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
        Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $Iscc) { throw 'Inno Setup 6 compiler not found; supply -Iscc' }

$tests = Join-Path $root 'tests\WPIC.Tests\WPIC.Tests.csproj'
$app = Join-Path $root 'src\WPIC\WPIC.csproj'
$csproj = [xml](Get-Content $app -Raw)
$version = $csproj.Project.PropertyGroup.Version
# Версия установщика всегда следует за csproj. Раньше для этого правился сам
# installer.iss, и рабочее дерево оставалось грязным после каждой сборки.
# Теперь версия передаётся компилятору Inno Setup через /D.
$iss = Join-Path $PSScriptRoot 'installer.iss'
if (-not (Test-Path $iss)) { throw "Missing installer script: $iss" }
& dotnet test $tests -c Release --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }

& dotnet publish $app -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o (Join-Path $PSScriptRoot 'publish') --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }

# Артефакты прошлых версий остаются в build\release — иначе подписываются и
# попадают в отчёт старые файлы. Удаляем только прошлые версии текущего вида.
$release = Join-Path $PSScriptRoot 'release'
New-Item -ItemType Directory -Force -Path $release | Out-Null
Get-ChildItem $release -File -Filter 'WPIC_*-*' -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -notlike "WPIC_$version-*" -and $_.Name -match '^WPIC_[\d.]+-' } |
    ForEach-Object {
        Write-Output ("REMOVE-STALE " + $_.Name)
        Remove-Item $_.FullName -Force
    }

& $Iscc "/DAppVersion=$version" (Join-Path $PSScriptRoot 'installer.iss')
if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed' }

# lite-установщик: то же приложение без пака драйверов
& $Iscc '/DLITE' "/DAppVersion=$version" (Join-Path $PSScriptRoot 'installer.iss')
if ($LASTEXITCODE -ne 0) { throw 'Lite installer compilation failed' }

& dotnet publish $app -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -o (Join-Path $PSScriptRoot 'publish-portable') --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw 'Portable publish failed' }

$release = Join-Path $PSScriptRoot 'release'
New-Item -ItemType Directory -Force -Path $release | Out-Null
Move-Item (Join-Path $PSScriptRoot "installer\WPIC_$version-full.exe") $release -Force
Move-Item (Join-Path $PSScriptRoot "installer\WPIC_$version-lite.exe") $release -Force
Copy-Item (Join-Path $PSScriptRoot 'publish-portable\WindowsPostInstallClient.exe') (Join-Path $release "WPIC_$version-portable.exe") -Force
Remove-Item (Join-Path $PSScriptRoot 'publish-portable') -Recurse -Force

# zip-варианты релиза: тот же exe, упакованный без сжатия (exe уже сжат)
$sevenZip = Join-Path $pack '7za64.exe'
foreach ($variant in @('full', 'lite', 'portable')) {
    $exe = Join-Path $release "WPIC_$version-$variant.exe"
    $zip = Join-Path $release "WPIC_$version-$variant.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    & $sevenZip a -tzip -mx=1 -bd $zip $exe | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Zip failed: $variant" }
}

# Хеши считаются только для текущей версии: раньше сюда попадали артефакты
# прошлых релизов, и в отчёте и в публикацию уходили лишние файлы.
Get-ChildItem $release -File | Where-Object { $_.Name -like "WPIC_$version-*" -and ($_.Name -like '*.exe' -or $_.Name -like '*.zip') } | ForEach-Object {
    $hash = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText($_.FullName + '.sha256', "$hash  $($_.Name)`r`n")
    Write-Output ("ARTIFACT {0} {1:N1} MiB SHA256={2}" -f $_.Name, ($_.Length / 1MB), $hash)
}
Write-Output ("VERSION " + $version)
