#requires -Version 7.4
# 使用项目外的 P-256 私钥对 UTF-8 清单原文签名。不会上传，不输出密钥。
param(
    [Parameter(Mandatory)][string]$Manifest,
    [Parameter(Mandatory)][string]$PrivateKeyFile,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference='Stop'
$配置=Get-Content -LiteralPath "$PSScriptRoot\..\app\channels.json" -Raw | ConvertFrom-Json
if(!$配置.publicKey){throw '先在 channels.json 中配置公钥并重建客户端。'}
$数据=[IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Manifest).Path)
$内容=[Text.Encoding]::UTF8.GetString($数据)|ConvertFrom-Json
if($内容.revision -lt 1 -or [datetimeoffset]$内容.expires -le [DateTimeOffset]::UtcNow){throw '发布序号或过期时间有误。'}
if($内容.installer.urls.Count -eq 0){throw '请配置 MSI 的 HTTPS 下载地址。'}
$下载项=@($内容.installer)+@($内容.resources.download)
if($内容.profiles){$下载项+=@($内容.profiles.download)}
foreach($条目 in $下载项){
    if(!$条目.urls.Count -and !$条目.parts.Count){throw '缺少资源下载地址。'}
    if(!$条目 -or $条目.hash -cnotmatch '^[0-9a-f]{64}$' -or $条目.bytes -le 0){throw '文件摘要或大小有误。'}
    foreach($地址 in @($条目.urls)+@($条目.parts.urls)){
        if($地址 -and ([uri]$地址).Scheme -ne 'https'){throw '下载地址必须使用 HTTPS。'}
    }
}
$签名者=[Security.Cryptography.ECDsa]::Create()
$验证者=[Security.Cryptography.ECDsa]::Create()
try {
    if($PrivateKeyFile.EndsWith('.dpapi')){
        $秘密=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $PrivateKeyFile).Path),$null,'CurrentUser')
        $已读=0
        try{$签名者.ImportPkcs8PrivateKey($秘密,[ref]$已读)}finally{[array]::Clear($秘密)}
    }else{
        $签名者.ImportFromPem([IO.File]::ReadAllText((Resolve-Path -LiteralPath $PrivateKeyFile).Path))
    }
    $验证者.ImportFromPem([string]$配置.publicKey)
    $算法=[Security.Cryptography.HashAlgorithmName]::SHA256
    $签名=$签名者.SignData($数据,$算法)
    if(!$验证者.VerifyData($数据,$签名,$算法)){throw '密钥与客户端公钥不一致。'}
    $封装=[ordered]@{payload=[Convert]::ToBase64String($数据);signature=[Convert]::ToBase64String($签名)}
    $封装|ConvertTo-Json|Set-Content -LiteralPath $Output -Encoding utf8NoBOM
} finally {
    $签名者.Dispose()
    $验证者.Dispose()
}
