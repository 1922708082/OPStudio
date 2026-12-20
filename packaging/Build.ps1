param([switch]$Offline,[string]$OutputDir='release')
$ErrorActionPreference='Stop'
Push-Location "$PSScriptRoot\.."
try {
    $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
    $版本 = ([xml](Get-Content -LiteralPath 'app/OPStudio.csproj' -Raw)).Project.PropertyGroup.Version
    $包目录=if($env:NUGET_PACKAGES){$env:NUGET_PACKAGES}else{"$env:USERPROFILE\.nuget\packages"}
    $编译器="$包目录\wixtoolset.sdk\6.0.2\tools\net472\x64\wix.exe"
    if(!(Test-Path -LiteralPath $编译器)){throw '请先准备 WiX Toolset SDK 6.0.2。'}
    $目录=(New-Item -ItemType Directory -Path $OutputDir -Force).FullName
    $发布目录=Join-Path $目录 'publish'
    $参数=@()
    if($Offline){$参数+='--no-restore'}
    dotnet publish app -c Release @参数 -p:UseSharedCompilation=false -o $发布目录
    if($LASTEXITCODE){throw '构建未完成'}
    $说明=@('microsoft.web.webview2\1.0.3719.77\LICENSE.txt','microsoft.web.webview2\1.0.3719.77\NOTICE.txt')
    $依赖=Get-Content -LiteralPath 'app/obj/project.assets.json' -Raw | ConvertFrom-Json -AsHashtable
    foreach($名称 in 'Microsoft.NETCore.App.Runtime.win-x64','Microsoft.WindowsDesktop.App.Runtime.win-x64'){
        $运行时版本=$依赖.project.frameworks.Values.downloadDependencies | Where-Object {$_.name -eq $名称} | Select-Object -First 1
        $号=($运行时版本.version -split '[\[\], ]+' | Where-Object {$_})[0]
        if(!$号){throw "找不到运行时版本 $名称"}
        if($名称 -like 'Microsoft.NETCore*'){$说明+="$名称\$号\LICENSE.TXT";$说明+="$名称\$号\THIRD-PARTY-NOTICES.TXT"}
        else{$说明+="$名称\$号\LICENSE"}
    }
    $文本=foreach($项 in $说明){"--- $项 ---";Get-Content -LiteralPath (Join-Path $包目录 $项) -Raw}
    $文本+=@("--- OP工作台 · MPL-2.0 ---", (Get-Content -LiteralPath LICENSE -Raw))
    $文本 | Set-Content -LiteralPath "$发布目录\THIRD-PARTY-NOTICES.txt" -Encoding utf8
    $目标=Join-Path $目录 "OP工作台-$版本-x64.msi"
    & $编译器 build packaging\Setup.wxs -arch x64 -d "PublishDir=$发布目录" -d "ProductVersion=$版本" -pdbtype none -out $目标
    if($LASTEXITCODE){throw '生成 MSI 失败'}
    Get-FileHash -LiteralPath $目标
    & "$PSScriptRoot/BuildInstaller.ps1" -OutputDir $目录
} finally {Pop-Location}
