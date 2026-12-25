<#
.SYNOPSIS
    编译并打包 PblBridge 发布文件（zip + SHA256 + 发布说明）。GitHub Actions 和本地都用它。

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\package-release.ps1
    powershell -ExecutionPolicy Bypass -File tools\package-release.ps1 -Tag v1.0.0
#>
param(
    # 版本标签（如 v1.0.0）；给出时必须与 csproj 中的 Version 一致
    [string]$Tag,
    # 输出目录（相对仓库根目录）
    [string]$OutDir = "dist",
    # 跳过编译，直接用已有的 Release 输出
    [switch]$NoBuild
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

function Get-ProjectVersion([string]$path) {
    $xml = [xml](Get-Content -Raw -Encoding UTF8 $path)
    $v = @($xml.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
    if (-not $v) { throw "$path 中没有 <Version>" }
    return $v.Trim()
}

# 1. 版本号：两个项目必须一致，且与标签一致
$guiVersion = Get-ProjectVersion "src\PblBridge\PblBridge.csproj"
$cliVersion = Get-ProjectVersion "src\PblBridge.Cli\PblBridge.Cli.csproj"
if ($guiVersion -ne $cliVersion) { throw "版本号不一致：PblBridge.csproj=$guiVersion，PblBridge.Cli.csproj=$cliVersion" }
$version = $guiVersion
if ($Tag -and $Tag.TrimStart('v') -ne $version) { throw "标签 $Tag 与 csproj 中的版本 $version 不一致" }
Write-Host "版本：$version"

# 2. 编译
if (-not $NoBuild) {
    dotnet build PblBridge.sln -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "编译失败（退出码 $LASTEXITCODE）" }
}

# 3. 复制发布文件（命令行的输出目录同时带有界面程序 PblBridge.exe）
$bin = Join-Path $root "src\PblBridge.Cli\bin\Release\net48"
$name = "PblBridge-$version"
$out = Join-Path $root $OutDir
$stage = Join-Path $out $name
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force $stage | Out-Null

$files = @("PblBridge.exe", "PblBridge.exe.config", "pblbridge-cli.exe", "pblbridge-cli.exe.config")
foreach ($f in $files) {
    $src = Join-Path $bin $f
    if (-not (Test-Path $src)) { throw "缺少编译输出：$src" }
    Copy-Item $src $stage
}
Copy-Item (Join-Path $root "README.md"), (Join-Path $root "LICENSE") $stage

# 4. zip 和 SHA256
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = Join-Path $out "$name.zip"
[System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $true)
$hash = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLowerInvariant()
$utf8 = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText("$zip.sha256", "$hash  $name.zip`n", $utf8)

# 5. 发布说明
$notes = @"
## 下载

``$name.zip``：解压即可使用，无需安装。

SHA256：``$hash``

## 运行环境

- Windows 10 / 11（自带 .NET Framework 4.8）
- 本机已安装 **PowerBuilder 7**：需要其中的 ``pborc70.dll`` 及运行库（通常在 ``C:\Program Files (x86)\Sybase\Shared\PowerBuilder``）。
  本程序不附带这些文件，启动后在“设置”页指定或点“自动查找”，命令行用 ``--orca`` 或 ``pblbridge.json`` 指定。

## 内容

- ``PblBridge.exe``：界面程序（导出 / 导入 / 生成运行）
- ``pblbridge-cli.exe``：命令行，供脚本、CI 和 AI 助手调用；``pblbridge-cli help`` 查看用法
- ``README.md``：完整说明

程序没有代码签名，第一次运行时 Windows SmartScreen 可能提示“已保护你的电脑”，点“更多信息”→“仍要运行”。
"@
[System.IO.File]::WriteAllText((Join-Path $out "release-notes.md"), $notes.Replace("`r`n", "`n"), $utf8)

Write-Host "已生成：$zip"
Write-Host "SHA256：$hash"
