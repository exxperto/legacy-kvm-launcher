<#
    Сборка Legacy KVM Launcher в папку dist\.

    Требуется:
      * Windows .NET Framework 4.x  — компилятор csc.exe (есть в системе)
      * JDK 8+                      — только чтобы собрать src\LaunchKVM.java
                                      (нужен при сборке, не при работе)

    Клиентские JAR'ы и Java 8 в репозитории не лежат: JAR'ы лаунчер скачивает
    с BMC при первом запуске, Java 8 указывается в интерфейсе.
#>
[CmdletBinding()]
param(
    [string]$OutputDir = (Join-Path $PSScriptRoot 'dist')
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

function Q([string]$path) { return '"' + $path + '"' }

function Find-Csc {
    foreach ($c in @(
        "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
        "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe")) {
        if (Test-Path $c) { return $c }
    }
    throw 'csc.exe (.NET Framework 4.x) не найден'
}

function Find-Javac {
    if ($env:JAVA_HOME) {
        $p = Join-Path $env:JAVA_HOME 'bin\javac.exe'
        if (Test-Path $p) { return $p }
    }
    $cmd = Get-Command javac.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    foreach ($r in @("$env:ProgramFiles\Eclipse Adoptium", "$env:ProgramFiles\Java", "$env:ProgramFiles\Microsoft")) {
        if (-not (Test-Path $r)) { continue }
        $found = Get-ChildItem $r -Recurse -Depth 3 -Filter javac.exe -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($found) { return $found.FullName }
    }
    throw 'javac.exe (JDK 8+) не найден. Он нужен только для сборки src\LaunchKVM.java.'
}

function Get-JavacMajor([string]$javac) {
    $log = [IO.Path]::GetTempFileName()
    $errLog = [IO.Path]::GetTempFileName()
    Start-Process -FilePath $javac -ArgumentList '-version' -Wait -NoNewWindow `
                  -RedirectStandardOutput $log -RedirectStandardError $errLog | Out-Null
    $text = ''
    if (Test-Path $log) { $text += [IO.File]::ReadAllText($log) }
    if (Test-Path $errLog) { $text += [IO.File]::ReadAllText($errLog) }
    Remove-Item $log, $errLog -Force -ErrorAction SilentlyContinue
    if ($text -match 'javac\s+(\d+)') { return [int]$Matches[1] }
    return 0
}

function Get-ClassMajor([string]$path) {
    $bytes = [IO.File]::ReadAllBytes($path)
    if ($bytes.Length -lt 8) { return 0 }
    return ([int]$bytes[6] * 256) + [int]$bytes[7]
}

function Invoke-Tool([string]$file, [string[]]$arguments) {
    $log = [IO.Path]::GetTempFileName()
    $errLog = [IO.Path]::GetTempFileName()
    $p = Start-Process -FilePath $file -ArgumentList $arguments -Wait -PassThru -NoNewWindow `
                       -RedirectStandardOutput $log -RedirectStandardError $errLog
    $out = ''
    if (Test-Path $log) { $out += [IO.File]::ReadAllText($log) }
    if (Test-Path $errLog) { $out += [IO.File]::ReadAllText($errLog) }
    $out = $out.Trim()
    Remove-Item $log, $errLog -Force -ErrorAction SilentlyContinue
    if ($p.ExitCode -ne 0) {
        throw ("{0} завершился с кодом {1}`n{2}" -f (Split-Path $file -Leaf), $p.ExitCode, $out)
    }
    if ($out.Length -gt 0) { Write-Host $out }
}

$csc = Find-Csc
$javac = Find-Javac
Write-Host "csc:   $csc"
Write-Host "javac: $javac"

foreach ($dir in @($OutputDir, "$OutputDir\data\shim", "$OutputDir\data\tools",
                   "$OutputDir\data\native", "$OutputDir\lang")) {
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
}

$refs = @(
    '/r:System.Windows.Forms.dll',
    '/r:System.Drawing.dll',
    '/r:System.Xml.dll',
    '/r:System.Security.dll',
    '/r:System.IO.Compression.dll',
    '/r:System.IO.Compression.FileSystem.dll'
)
$launcherSrc = Q (Join-Path $root 'src\IKvmLauncher.cs')

Write-Host 'Собираю Legacy KVM Launcher.exe…'
Invoke-Tool $csc (@('/nologo', '/target:winexe', '/optimize+',
    ('/out:' + (Q (Join-Path $OutputDir 'Legacy KVM Launcher.exe')))) + $refs + $launcherSrc)

Write-Host 'Собираю консольную сборку…'
Invoke-Tool $csc (@('/nologo', '/target:exe', '/optimize+',
    ('/out:' + (Q (Join-Path $OutputDir 'Legacy KVM Launcher (console).exe')))) + $refs + $launcherSrc)

Write-Host 'Собираю подмену javaws.exe…'
Invoke-Tool $csc @('/nologo', '/target:exe', '/optimize+',
    ('/out:' + (Q (Join-Path $OutputDir 'data\shim\javaws.exe'))), '/r:System.Xml.dll',
    (Q (Join-Path $root 'src\JavawsShim.cs')))

Write-Host 'Компилирую LaunchKVM под Java 8…'
$classDir = Join-Path $OutputDir 'data\tools'
$javacMajor = Get-JavacMajor $javac
if ($javacMajor -ge 9) {
    Invoke-Tool $javac @('--release', '8', '-d', (Q $classDir), (Q (Join-Path $root 'src\LaunchKVM.java')))
} else {
    Invoke-Tool $javac @('-source', '8', '-target', '8', '-d', (Q $classDir), (Q (Join-Path $root 'src\LaunchKVM.java')))
}
# клиент запускается на Java 8 (class file 52): новее — UnsupportedClassVersionError
$classMajor = Get-ClassMajor (Join-Path $classDir 'LaunchKVM.class')
if ($classMajor -ne 52) {
    throw ("LaunchKVM.class собран как class file {0}, а Java 8 понимает максимум 52" -f $classMajor)
}
Write-Host '  class file 52 — ok'

Write-Host 'Копирую языки, README и скриншоты…'
Copy-Item (Join-Path $root 'lang\*.txt') (Join-Path $OutputDir 'lang') -Force
if (Test-Path (Join-Path $root 'README.md')) { Copy-Item (Join-Path $root 'README.md') $OutputDir -Force }
if (Test-Path (Join-Path $root 'docs\images')) {
    New-Item -ItemType Directory -Force -Path (Join-Path $OutputDir 'docs\images') | Out-Null
    Copy-Item (Join-Path $root 'docs\images\*.png') (Join-Path $OutputDir 'docs\images') -Force
}

Write-Host ''
Write-Host ('Готово: ' + $OutputDir)
Get-ChildItem $OutputDir | Select-Object Mode, Name | Format-Table -AutoSize | Out-String | Write-Host
