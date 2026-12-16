param([switch]$Test, [switch]$Release, [switch]$Batch, [switch]$SignUpdate)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $compiler = Join-Path $framework 'csc.exe'
    if ($SignUpdate -and !($Release -and $Batch)) { throw 'Signing requires -Release -Batch.' }
    $refs = @('System.dll', 'System.Core.dll', 'System.Xaml.dll', 'System.Drawing.dll','System.Runtime.Serialization.dll',
              'WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll')
    $flags = @('/nologo','/optimize+','/codepage:65001','/platform:x64','/warnaserror+')
    $flags += foreach ($ref in $refs) { '/r:' + (Join-Path $framework $ref) }
    [void][IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot 'build'))
    & $compiler @flags /target:exe /out:build\Mark.exe tests\Mark.cs
    if ($LASTEXITCODE) { throw 'Icon compiler failed.' }
    & .\build\Mark.exe
    if ($LASTEXITCODE) { throw 'Icon rendering failed.' }
    & $compiler @flags /target:winexe /out:build\ReportPhoto.exe /win32icon:build\app.ico /win32manifest:src\app.manifest /resource:src\Main.xaml,Main.xaml /resource:src\Mark.xaml,Mark.xaml /resource:src\UpdateKey.xml,UpdateKey.xml src\*.cs
    if ($LASTEXITCODE) { throw 'Build failed.' }
    if ($Test -or $Release -or $Batch) {
        & $compiler @flags /target:exe /out:build\Checks.exe /reference:build\ReportPhoto.exe tests\Checks.cs
        if ($LASTEXITCODE) { throw 'Test compilation failed.' }
        if ($Batch) { & .\build\Checks.exe -batch }
        else { & .\build\Checks.exe }
        if ($LASTEXITCODE) { throw 'Checks failed.' }
    }
    if ($Release) {
        $version = [Diagnostics.FileVersionInfo]::GetVersionInfo((Resolve-Path 'build\ReportPhoto.exe').Path).ProductVersion
        $name = [Diagnostics.FileVersionInfo]::GetVersionInfo((Resolve-Path 'build\ReportPhoto.exe').Path).ProductName
        $folder = Join-Path $PSScriptRoot 'dist'
        [void][IO.Directory]::CreateDirectory($folder)
        $dest = Join-Path $folder ("${name}_v${version}.exe")
        [IO.File]::Copy((Resolve-Path 'build\ReportPhoto.exe').Path, $dest, $false)
        Get-FileHash -LiteralPath $dest -Algorithm SHA256 | Format-List
        if ($SignUpdate) { & .\tools\SignRelease.ps1 -Executable $dest }
    }
} finally { Pop-Location }
