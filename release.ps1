<#
    Упаковка релиза: чистая сборка + zip без вендорских файлов.

    В архив не попадают:
      * клиентские JAR'ы и .pack.gz — они принадлежат вендору и скачиваются
        с BMC при первом запуске;
      * нативные DLL из этих JAR'ов;
      * sessions\ — локальное состояние и зашифрованные учётные данные.

    Java 8 наоборот входит в комплект: dist\jre8 копируется build.ps1 и уезжает
    в архив, поэтому пользователю не нужно ставить её отдельно.

    Пример:
        .\release.ps1 -Version 0.1.0
#>
[CmdletBinding()]
param(
    [string]$Version = '0.1.0',
    [string]$OutputDir = (Join-Path $PSScriptRoot 'release')
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dist = Join-Path $root 'dist'

Write-Host '=== 1/5 чистая сборка ==='
& (Join-Path $root 'build.ps1') | Out-Null

Write-Host '=== 2/5 удаляю вендорские и локальные файлы из dist ==='
foreach ($pattern in @('*.jar', '*.pack.gz')) {
    Get-ChildItem (Join-Path $dist 'data') -Filter $pattern -File -ErrorAction SilentlyContinue |
        ForEach-Object { Write-Host ('  - ' + $_.Name); Remove-Item $_.FullName -Force }
}
Get-ChildItem (Join-Path $dist 'data\native') -File -ErrorAction SilentlyContinue |
    ForEach-Object { Write-Host ('  - native\' + $_.Name); Remove-Item $_.FullName -Force }
if (Test-Path (Join-Path $dist 'sessions')) {
    Write-Host '  - sessions\'
    Remove-Item (Join-Path $dist 'sessions') -Recurse -Force
}
Get-ChildItem $dist -Filter 'shot*.png' -File -ErrorAction SilentlyContinue |
    ForEach-Object { Write-Host ('  - ' + $_.Name); Remove-Item $_.FullName -Force }

$jreRoot = Join-Path $dist 'jre8'
$leftovers = @(Get-ChildItem $dist -Recurse -File |
    Where-Object { ($_.Extension -in '.jar', '.gz' -or $_.Name -like '*.pack.gz') -and
                   $_.FullName -notlike ($jreRoot + '*') })
if ($leftovers.Count -gt 0) {
    throw ('в dist остались вендорские файлы: ' + ($leftovers.FullName -join ', '))
}
Write-Host '  вендорских файлов нет'

Write-Host '=== 3/5 проверка обязательных файлов ==='
$required = @(
    'Legacy KVM Launcher.exe',
    'Legacy KVM Launcher (console).exe',
    'README.md',
    'data\shim\javaws.exe',
    'data\tools\LaunchKVM.class',
    'lang\en.txt',
    'lang\ru.txt',
    'jre8\bin\java.exe',
    'jre8\bin\unpack200.exe'
)
foreach ($rel in $required) {
    if (-not (Test-Path (Join-Path $dist $rel))) { throw "в dist нет обязательного файла: $rel" }
    Write-Host ('  ok  ' + $rel)
}

# защита от шаблонной заглушки GitHub вместо настоящего README
$readme = Get-Item (Join-Path $dist 'README.md')
if ($readme.Length -lt 2000) {
    throw ("README.md подозрительно мал ({0} байт) — похоже, вместо описания лежит заглушка" -f $readme.Length)
}
$images = @(Get-ChildItem (Join-Path $dist 'docs\images') -File -ErrorAction SilentlyContinue)
if ($images.Count -eq 0) { throw 'в dist нет docs\images — README останется без скриншотов' }
Write-Host ('  ok  README.md ({0:N1} КБ), скриншотов: {1}' -f ($readme.Length/1KB), $images.Count)

Write-Host '=== 4/5 упаковка ==='
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$zip = Join-Path $OutputDir ("legacy-kvm-launcher-$Version-win64.zip")
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $dist '*') -DestinationPath $zip -CompressionLevel Optimal
$size = (Get-Item $zip).Length

Write-Host ''
Write-Host ('Готово: ' + $zip)
Write-Host ('Размер: {0:N0} КБ' -f ($size / 1KB))
Write-Host ''
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zipObj = [IO.Compression.ZipFile]::OpenRead($zip)
$zipObj.Entries | Select-Object @{n='Файл'; e={$_.FullName}}, @{n='КБ'; e={[math]::Round($_.Length/1KB,1)}} |
    Format-Table -AutoSize | Out-String | Write-Host
$zipObj.Dispose()

Write-Host '=== 5/5 распаковка рядом с архивом ==='
$unpackDir = Join-Path $OutputDir ([IO.Path]::GetFileNameWithoutExtension($zip))
New-Item -ItemType Directory -Force -Path $unpackDir | Out-Null
# распаковываем поверх: sessions\ (учётные данные) и data\ (скачанные jar'ы) не затираются
Expand-Archive -Path $zip -DestinationPath $unpackDir -Force
Write-Host ('  ' + $unpackDir)
if (Test-Path (Join-Path $unpackDir 'sessions')) { Write-Host '  sessions\ сохранён' }
if (Test-Path (Join-Path $unpackDir 'data\iKVM__V1.69.57.0x0.jar')) { Write-Host '  data\ с клиентскими jar''ами сохранён' }
Write-Host ''
Write-Host 'Готово к запуску:'
Write-Host ('  "' + (Join-Path $unpackDir 'Legacy KVM Launcher.exe') + '"')

