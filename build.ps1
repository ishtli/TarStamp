# Run with Windows PowerShell 5.1 or PowerShell 7.
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) { throw 'Install .NET Framework 4.8 first.' }

function Invoke-TarStampCompiler {
    param([string[]]$Options)
    & $compiler /nologo /noconfig /codepage:65001 /optimize+ /warnaserror+ /debug- /platform:anycpu /r:System.dll /r:System.Core.dll /r:System.Drawing.dll @Options
    if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }
}

Push-Location -LiteralPath $PSScriptRoot
try {
    [void][System.IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot 'build'))
    Invoke-TarStampCompiler @('/target:exe', '/define:ICON_BUILD', '/out:build\MakeIcon.exe', 'src\Artwork.cs')
    & .\build\MakeIcon.exe 'build\TarStamp.ico'
    if ($LASTEXITCODE -ne 0) { throw 'Icon generation failed.' }
    Invoke-TarStampCompiler @('/target:winexe', '/out:build\TarStamp.exe', '/r:System.Windows.Forms.dll',
        '/win32icon:build\TarStamp.ico', '/win32manifest:src\app.manifest',
        'src\Program.cs', 'src\Archive.cs', 'src\Artwork.cs', 'src\MainWindow.cs')
    Get-FileHash -LiteralPath '.\build\TarStamp.exe' -Algorithm SHA256 | Select-Object Path, Hash
}
finally { Pop-Location }
