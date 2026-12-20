param([Parameter(Mandatory)][string]$OutputDir)
$ErrorActionPreference='Stop'
$输出=(Resolve-Path -LiteralPath $OutputDir).Path
$版本=([xml](Get-Content -LiteralPath "$PSScriptRoot\..\app\OPStudio.csproj" -Raw)).Project.PropertyGroup.Version
$内包=Join-Path $输出 "OP工作台-$版本-x64.msi"
$工作目录=(New-Item -Path (Join-Path $输出 'obj-installer') -ItemType Directory -Force).FullName
$运行库="$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319"
$外包=Join-Path $输出 "OPStudio-$版本-Setup-x64.exe"
$版本|Set-Content -LiteralPath "$工作目录\version" -Encoding ascii
(Get-FileHash -LiteralPath $内包).Hash|Set-Content -LiteralPath "$工作目录\digest" -Encoding ascii
@"
using System.Reflection;
[assembly:AssemblyTitle("OP工作台安装程序")]
[assembly:AssemblyProduct("OP工作台")]
[assembly:AssemblyFileVersion("$版本.0")]
[assembly:AssemblyVersion("$版本.0")]
"@ | Set-Content -LiteralPath "$工作目录\Version.cs" -Encoding utf8BOM
& "$运行库\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /utf8output /nowarn:0618 "/out:$外包" "/win32icon:$PSScriptRoot\..\app\studio.ico" "/r:$运行库\WPF\PresentationFramework.dll" "/r:$运行库\WPF\PresentationCore.dll" "/r:$运行库\WPF\WindowsBase.dll" /r:System.Xaml.dll /r:System.Windows.Forms.dll "/res:$PSScriptRoot\Installer.xaml,layout" "/res:$PSScriptRoot\..\app\brand.png,logo" "/res:$内包,package" "/res:$工作目录\digest,digest" "/res:$工作目录\version,version" "$工作目录\Version.cs" "$PSScriptRoot\Installer.cs"
if($LASTEXITCODE){throw '独立安装器生成失败'}
Get-FileHash -LiteralPath $外包
