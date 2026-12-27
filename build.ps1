param([switch]$Check)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$programs = ${env:ProgramFiles(x86)}
$vswhere = Join-Path $programs 'Microsoft Visual Studio\Installer\vswhere.exe'
$compiler = & $vswhere -latest -products '*' -find 'MSBuild\**\Bin\Roslyn\csc.exe' | Select-Object -First 1
if (!$compiler) { throw 'Install the Visual Studio Build Tools Roslyn C# compiler.' }
$sdk = Get-ChildItem "$programs\Windows Kits\10\UnionMetadata" -Directory |
    Where-Object { $_.Name -match '^10\.0\.\d+\.0$' -and [version]$_.Name -ge [version]'10.0.19041.0' } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$sdk) { throw 'Install the Windows SDK 10.0.19041.0 or later.' }
$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$libraries = 'mscorlib','System','System.Core','System.Xml','System.Xaml','System.Drawing',
    'System.Windows.Forms','System.Runtime','System.Runtime.InteropServices.WindowsRuntime',
    'System.Runtime.WindowsRuntime','WPF\WindowsBase','WPF\PresentationCore','WPF\PresentationFramework'
$options = @('/nologo','/noconfig','/nostdlib+','/langversion:latest','/platform:x64','/optimize+',
    '/utf8output','/codepage:65001',"/r:$($sdk.FullName)\Windows.winmd")
$options += $libraries | ForEach-Object { "/r:$fx\$_.dll" }
$options += '/resource:src\Main.xaml,Main.xaml','/win32icon:src\Sideplay.ico'
New-Item -ItemType Directory -Force -Path bin,obj | Out-Null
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
