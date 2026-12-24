# Builds OLEDilema.exe with the C# compiler that ships with Windows (.NET Framework 4.8). Visual Studio is not needed.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$common = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/warn:4', '/codepage:65001',
    '/win32manifest:src\app.manifest', '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll',
    '/r:System.Windows.Forms.dll', '/r:Microsoft.CSharp.dll')
$src = Get-ChildItem src\*.cs | ForEach-Object { $_.FullName }

if (-not (Test-Path src\app.ico)) {
    & $csc @common '/out:make-icon.exe' $src
    if ($LASTEXITCODE) { throw 'Build failed' }
    Start-Process .\make-icon.exe -ArgumentList '--make-icon', 'src\app.ico' -Wait
    Remove-Item make-icon.exe
}
& $csc @common '/win32icon:src\app.ico' '/out:OLEDilema.exe' $src
if ($LASTEXITCODE) { throw 'Build failed' }
Get-Item OLEDilema.exe | Select-Object Name, Length
