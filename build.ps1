param([switch]$Check, [switch]$Setup)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$programs = ${env:ProgramFiles(x86)}
$vswhere = Join-Path $programs 'Microsoft Visual Studio\Installer\vswhere.exe'
$compiler = & $vswhere -latest -products '*' -find 'MSBuild\**\Bin\Roslyn\csc.exe' | Select-Object -First 1
if (!$compiler) { throw 'Install the Visual Studio Build Tools Roslyn C# compiler.' }
$sdk = Get-ChildItem "$programs\Windows Kits\10\UnionMetadata" -Directory |
    Where-Object { $_.Name -match '^10\.0\.\d+\.0$' -and [version]$_.Name -ge [version]'10.0.22000.0' } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$sdk) { throw 'Install the Windows SDK 10.0.22000.0 or later.' }
$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$libraries = 'mscorlib','System','System.Core','System.Xml','System.Xaml','System.Drawing',
    'System.Windows.Forms','System.Runtime','System.Runtime.InteropServices.WindowsRuntime',
    'System.Runtime.WindowsRuntime','WPF\WindowsBase','WPF\PresentationCore','WPF\PresentationFramework'
$options = @('/nologo','/noconfig','/nostdlib+','/langversion:latest','/platform:x64','/optimize+',
    '/utf8output','/codepage:65001',"/r:$($sdk.FullName)\Windows.winmd")
$options += $libraries | ForEach-Object { "/r:$fx\$_.dll" }
$options += '/resource:src\Main.xaml,Main.xaml','/win32icon:src\Sideplay.ico'
New-Item -ItemType Directory -Force -Path bin,obj\calls | Out-Null
# Pack the call package that Set up calls installs. Packing never installs it.
$makeappx = Get-ChildItem "$programs\Windows Kits\10\bin\*\x64\makeappx.exe" -ErrorAction SilentlyContinue |
    Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
if (!$makeappx) { throw 'makeappx.exe is missing. Install the Windows SDK 10.0.22000.0 or later with its app packaging tools.' }
Copy-Item src\CallPackage.xml obj\calls\AppxManifest.xml
# The last icon image is the largest and is already a PNG.
$icon = [IO.File]::ReadAllBytes("$PSScriptRoot\src\Sideplay.ico")
$entry = 6 + 16 * ([BitConverter]::ToUInt16($icon, 4) - 1)
$logo = New-Object byte[] ([BitConverter]::ToInt32($icon, $entry + 8))
[Array]::Copy($icon, [BitConverter]::ToInt32($icon, $entry + 12), $logo, 0, $logo.Length)
[IO.File]::WriteAllBytes("$PSScriptRoot\obj\calls\logo.png", $logo)
$packed = & $makeappx.FullName pack /o /nv /d obj\calls /p obj\Calls.msix
if ($LASTEXITCODE) { $packed; throw 'Packing the call setup failed.' }
$options += '/resource:obj\Calls.msix,Calls.msix'
if ($Check) {
    & $compiler @options /target:exe /main:Sideplay.Check /out:obj\Check.exe src\*.cs tests\*.cs
    if ($LASTEXITCODE) { throw 'Check build failed.' }
    & .\obj\Check.exe
    if ($LASTEXITCODE) { throw 'Device check failed.' }
    return
}
& $compiler @options /target:winexe /out:bin\Sideplay.exe src\*.cs
if ($LASTEXITCODE) { throw 'Sideplay build failed.' }
Write-Host "Built $PSScriptRoot\bin\Sideplay.exe"
if ($Setup) {
    $inno = "$programs\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe" |
        Where-Object { Test-Path $_ } | Select-Object -First 1
    if (!$inno) { throw 'Install Inno Setup 6 to make the setup file.' }
    $version = [Reflection.AssemblyName]::GetAssemblyName("$PSScriptRoot\bin\Sideplay.exe").Version.ToString(3)
    & $inno /Qp "/DVersion=$version" src\Setup.iss
    if ($LASTEXITCODE) { throw 'Making the setup file failed.' }
    Write-Host "Built $PSScriptRoot\bin\Sideplay-Setup.exe"
}
