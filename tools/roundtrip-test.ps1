<#
.SYNOPSIS
    批量导入往返测试：复制 PBL → 导出（基准）→ 把导出的源码导入到全新的空 PBL → 再导出新 PBL → 逐文件对比。
    原始 PBL 只读取、复制，不会被修改。

    默认导入到 pbl_new\ 下由工具自动新建的空 PBL（同时测试“PBL 不存在时自动新建”），
    这样导入后的内容一定来自导入。原 PBL 的副本放在库列表末尾，只用来设置当前应用和解析引用。
    （不采用“先删除副本中的对象再导入”：PB7 的 ORCA 大量删除对象时会栈溢出崩溃，且删不掉 Pipeline/Project。）

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\roundtrip-test.ps1 -PblDir C:\work\myapp\src

.EXAMPLE
    # 导入到已有对象的副本中（覆盖导入），测试覆盖场景
    powershell -ExecutionPolicy Bypass -File tools\roundtrip-test.ps1 -PblDir C:\work\myapp\src -KeepExisting
#>
param(
    [Parameter(Mandatory = $true)] [string] $PblDir,        # 原始 PBL 所在目录（只读）
    [string] $OrcaDir,                                       # pborc70.dll 所在目录；不填则自动查找
    [string] $WorkDir,                                       # 测试工作目录；不填则在 %TEMP% 下新建
    [string] $Exe,                                           # PblBridge.exe；不填则用 Release 编译结果
    [ValidateSet('Batch', 'OneByOne')] [string] $Mode = 'Batch',
    [string[]] $LibraryOrder,                                # 库列表顺序（PBL 名，不带扩展名）；不填则应用 PBL 在前、其余按名称
    [switch] $KeepExisting,                                  # 覆盖导入到副本（默认导入到新建的空 PBL）
    [switch] $InPlaceCopyOnly                                # 只复制 PBL，不执行（调试用）
)

$ErrorActionPreference = 'Stop'

# pborc70.dll 是 32 位，必须在 32 位 PowerShell 中运行
if ([Environment]::Is64BitProcess) {
    $ps32 = Join-Path $env:WINDIR 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe'
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath)
    foreach ($kv in $PSBoundParameters.GetEnumerator()) {
        if ($kv.Value -is [switch]) { if ($kv.Value) { $argList += "-$($kv.Key)" } }
        elseif ($kv.Value -is [array]) { $argList += "-$($kv.Key)"; $argList += ($kv.Value -join ',') }
        else { $argList += "-$($kv.Key)"; $argList += [string]$kv.Value }
    }
    & $ps32 @argList
    exit $LASTEXITCODE
}

if (-not $Exe) { $Exe = Join-Path $PSScriptRoot '..\src\PblBridge\bin\Release\net48\PblBridge.exe' }
$Exe = (Resolve-Path $Exe).Path
if (-not $WorkDir) { $WorkDir = Join-Path $env:TEMP ('pb7-roundtrip-' + (Get-Date -Format 'yyyyMMdd_HHmmss')) }
New-Item -ItemType Directory -Force $WorkDir | Out-Null
$WorkDir = (Resolve-Path $WorkDir).Path
if ($LibraryOrder -and $LibraryOrder.Count -eq 1) { $LibraryOrder = $LibraryOrder[0] -split ',' }

$report = New-Object System.Collections.Generic.List[string]
function Say([string]$text) { Write-Host $text; $report.Add($text) }

$asm = [Reflection.Assembly]::LoadFrom($Exe)
function T([string]$name) { $asm.GetType("PblBridge.$name", $true) }

# 收集 IProgress<T> 回调（Import/Export 同步执行，回调在当前线程）
$collectorType = Add-Type -PassThru -TypeDefinition @'
namespace RoundTrip {
    public class Collector<T> : System.IProgress<T> {
        public System.Collections.Generic.List<T> Items = new System.Collections.Generic.List<T>();
        public void Report(T value) { Items.Add(value); }
    }
}
'@
$collectorType = @($collectorType)[0]
function New-Collector([type]$itemType) { [Activator]::CreateInstance($collectorType.MakeGenericType($itemType)) }

# ---------- 1. 加载 ORCA ----------
$loader = T 'Orca.OrcaLoader'
if (-not $OrcaDir) { $OrcaDir = $loader.GetMethod('DetectPbDirectory').Invoke($null, @()) }
$loadArgs = [object[]]@([string]$OrcaDir, $null)
if (-not $loader.GetMethod('TryLoad').Invoke($null, $loadArgs)) { throw "加载 pborc70.dll 失败：$($loadArgs[1])" }
Say ("ORCA：" + $loader.GetProperty('LoadedPath').GetValue($null))

# ---------- 2. 复制 PBL ----------
$pblCopy = Join-Path $WorkDir 'pbl'
New-Item -ItemType Directory -Force $pblCopy | Out-Null
$sources = Get-ChildItem $PblDir -Filter *.pbl
if ($sources.Count -eq 0) { throw "$PblDir 中没有 PBL" }
foreach ($s in $sources) { Copy-Item $s.FullName (Join-Path $pblCopy $s.Name) -Force }
Say ("已复制 {0} 个 PBL 到 {1}（原文件不会被修改）" -f $sources.Count, $pblCopy)
if ($InPlaceCopyOnly) { return }

$entryT = T 'Orca.LibraryEntry'
$typeT = T 'Orca.PbObjectType'
$sessionT = T 'Orca.OrcaSession'

function Get-Entries([string[]]$libs) {
    $all = [Activator]::CreateInstance([Collections.Generic.List`1].MakeGenericType($entryT))
    $session = [Activator]::CreateInstance($sessionT)
    try {
        foreach ($lib in $libs) {
            $a = [object[]]@([string]$lib, $null)
            foreach ($e in $sessionT.GetMethod('GetDirectory').Invoke($session, $a)) { $all.Add($e) }
        }
    } finally { $session.Dispose() }
    return , $all
}

function Export-All([string[]]$libs, [string]$outDir) {
    $entries = Get-Entries $libs
    $opts = [Activator]::CreateInstance((T 'Export.ExportOptions'))
    $opts.OutputDirectory = $outDir
    $summary = (T 'Export.ExportService').GetMethod('Export').Invoke($null,
        [object[]]@($entries, $opts, $null, [Threading.CancellationToken]::None))
    return $summary
}

# ---------- 3. 库列表顺序 ----------
$copies = Get-ChildItem $pblCopy -Filter *.pbl | ForEach-Object { $_.FullName }
$allEntries = Get-Entries $copies
$appEntry = $allEntries | Where-Object { $_.Type -eq [Enum]::Parse($typeT, 'Application') } | Select-Object -First 1
if (-not $appEntry) { throw '副本 PBL 中没有 Application 对象，无法导入编译' }
if ($LibraryOrder) {
    $ordered = foreach ($n in $LibraryOrder) { Join-Path $pblCopy ($n.Trim() + '.pbl') }
    $ordered += $copies | Where-Object { $ordered -notcontains $_ }
} else {
    $ordered = @($appEntry.LibraryPath) + ($copies | Where-Object { $_ -ne $appEntry.LibraryPath } | Sort-Object)
}
Say ("应用：{0}（{1}）" -f $appEntry.Name, (Split-Path $appEntry.LibraryPath -Leaf))
Say ("库列表：" + (($ordered | ForEach-Object { Split-Path $_ -Leaf }) -join '; '))

# ---------- 4. 导出基准 ----------
$before = Join-Path $WorkDir 'export_before'
$s1 = Export-All $ordered $before
Say ("导出基准：对象 {0}，成功 {1}，含 OLE {2}，失败 {3}" -f ($s1.Succeeded + $s1.Failed + $s1.Skipped), $s1.Succeeded, $s1.WithBinary, $s1.Failed)
if ($s1.Failed -gt 0) { Say "  导出基准有失败，详见 $($s1.LogFile)" }

# ---------- 5. 准备导入 ----------
$toCreate = New-Object 'Collections.Generic.List[string]'
$importLibs = New-Object 'Collections.Generic.List[string]'   # 导入时的库列表
$targetLibs = New-Object 'Collections.Generic.List[string]'   # 导入目标（也是再导出的范围）
if ($KeepExisting) {
    foreach ($l in $ordered) { $importLibs.Add($l); $targetLibs.Add($l) }
    Say '方式：覆盖导入到副本 PBL（副本中原本就有这些对象）'
} else {
    $newDir = Join-Path $WorkDir 'pbl_new'
    foreach ($l in $ordered) { $n = Join-Path $newDir (Split-Path $l -Leaf); $targetLibs.Add($n); $toCreate.Add($n); $importLibs.Add($n) }
    foreach ($l in $ordered) { $importLibs.Add($l) }   # 副本放在末尾：只用于当前应用和解析引用，新 PBL 中的对象优先
    Say "方式：导入到全新的空 PBL（$newDir，由工具自动新建）"
}

$reader = T 'Import.SourceFileReader'
$folderT = T 'Export.LibraryFolder'
$sourceFileT = T 'Import.SourceFile'
$files = [Activator]::CreateInstance([Collections.Generic.List`1].MakeGenericType($sourceFileT))
$unmatched = 0
foreach ($f in Get-ChildItem $before -Recurse -File | Where-Object { $reader.GetMethod('IsSourceFile').Invoke($null, [object[]]@([string]$_.FullName)) }) {
    $sf = $reader.GetMethod('Read').Invoke($null, [object[]]@([string]$f.FullName, [string]$before))
    $base = $folderT.GetMethod('GetLibraryBaseName').Invoke($null, [object[]]@([string]$f.Directory.Name))
    $target = $targetLibs | Where-Object { [IO.Path]::GetFileNameWithoutExtension($_) -ieq $base } | Select-Object -First 1
    if (-not $target) { $unmatched++; Say "  无法确定目标 PBL：$($sf.RelativePath)"; continue }
    $sf.TargetLibrary = $target
    $sf.TargetSource = [Enum]::Parse((T 'Import.TargetSource'), 'Folder')
    $files.Add($sf)
}
$withBinary = @($files | Where-Object { $_.BinarySection }).Count
Say ("待导入：{0} 个文件（含二进制段 {1} 个），无法匹配 {2} 个，方式：{3}" -f $files.Count, $withBinary, $unmatched, $Mode)

# ---------- 6. 导入 ----------
$opts = [Activator]::CreateInstance((T 'Import.ImportOptions'))
$opts.LibraryList = $importLibs
$opts.LibrariesToCreate = $toCreate
$opts.ApplicationLibrary = $appEntry.LibraryPath
$opts.ApplicationName = $appEntry.Name
$opts.Backup = $false
$opts.OneByOne = ($Mode -eq 'OneByOne')
$progressT = T 'Import.ImportProgress'
$collector = New-Collector $progressT
$watch = [Diagnostics.Stopwatch]::StartNew()
$s2 = (T 'Import.ImportService').GetMethod('Import').Invoke($null,
    [object[]]@($files, $opts, $collector, [Threading.CancellationToken]::None))
Say ("导入完成：成功 {0}，失败 {1}，新建 PBL {2} 个，用时 {3:F1} 秒" -f $s2.Succeeded, $s2.Failed, $s2.CreatedLibraries.Count, $watch.Elapsed.TotalSeconds)
$importLog = Join-Path $WorkDir 'import_messages.txt'
$msgs = $collector.Items | Where-Object { $_.Message } | ForEach-Object { $_.Message }
[IO.File]::WriteAllLines($importLog, [string[]]@($msgs), (New-Object Text.UTF8Encoding $true))
# 每个文件取最后一个状态判断是否失败（“整批导入中”“导入中”是过程状态）
$lastStatus = @{}
foreach ($it in $collector.Items) { if ($it.File -and $it.Status) { $lastStatus[$it.File.RelativePath] = $it.Status } }
$failedFiles = $lastStatus.Keys | Where-Object { $lastStatus[$_] -like '失败*' -or $lastStatus[$_] -like '整批*' } | Sort-Object
if ($failedFiles) { Say ("  失败的文件（{0} 个，前 20 个）：" -f @($failedFiles).Count); $failedFiles | Select-Object -First 20 | ForEach-Object { Say "    $_" } }
Say "  导入消息（编译错误等）：$importLog"

# ---------- 7. 再导出并对比 ----------
$after = Join-Path $WorkDir 'export_after'
$s3 = Export-All ([string[]]$targetLibs) $after
Say ("导入后再导出：成功 {0}，含 OLE {1}，失败 {2}" -f $s3.Succeeded, $s3.WithBinary, $s3.Failed)

$enc = [Text.Encoding]::Default
$stampLine = '(?m)^([0-9A-Fa-f]{2}\S+\.bin \d+) \d+\s*$'   # 二进制段首尾行里的时间戳，重新导入后可能变化
$marker = 'Start of PowerBuilder Binary Data Section'
$same = 0; $sameButStamp = 0
$binOnly = New-Object 'Collections.Generic.List[string]'; $blankOnly = New-Object 'Collections.Generic.List[string]'
$diff = New-Object 'Collections.Generic.List[string]'; $missing = New-Object 'Collections.Generic.List[string]'
$cut = { param($s) if ($null -eq $s) { '（无）' } elseif ($s.Length -gt 100) { $s.Substring(0, 100) + '...' } else { $s } }
function Split-Binary([string]$s) { $i = $s.IndexOf($marker); if ($i -lt 0) { return @($s, '') } else { return @($s.Substring(0, $i), $s.Substring($i)) } }
function Strip-Blank([string]$s) { (($s -split "`r`n") | Where-Object { $_.Trim() -ne '' }) -join "`n" }
foreach ($f in Get-ChildItem $before -Recurse -File -Include *.sr?) {
    $rel = $f.FullName.Substring($before.Length + 1)
    $other = Join-Path $after $rel
    if (-not (Test-Path $other)) { $missing.Add($rel); continue }
    $a = [IO.File]::ReadAllText($f.FullName, $enc); $b = [IO.File]::ReadAllText($other, $enc)
    if ($a -ceq $b) { $same++; continue }
    if (($a -replace $stampLine, '$1 *') -ceq ($b -replace $stampLine, '$1 *')) { $sameButStamp++; continue }

    $pa = Split-Binary $a; $pb = Split-Binary $b
    $srcA = $pa[0].TrimEnd(); $srcB = $pb[0].TrimEnd()
    if ((Strip-Blank $srcA) -cne (Strip-Blank $srcB)) {
        # 去掉空行后源码仍不同：真正的差异，定位到第一处非空行差异
        $la = @(($srcA -split "`r`n") | Where-Object { $_.Trim() -ne '' }); $lb = @(($srcB -split "`r`n") | Where-Object { $_.Trim() -ne '' }); $i = 0
        while ($i -lt [Math]::Min($la.Count, $lb.Count) -and $la[$i] -ceq $lb[$i]) { $i++ }
        $diff.Add(("{0}：第 {1} 个非空行起不同（非空行数 {2} → {3}）`r`n      导入前：{4}`r`n      导入后：{5}" -f $rel, ($i + 1), $la.Count, $lb.Count, (& $cut $la[$i]), (& $cut $lb[$i])))
        continue
    }
    if ($srcA -cne $srcB) {
        $blankOnly.Add(("{0}：行数 {1} → {2}" -f $rel, ($srcA -split "`r`n").Count, ($srcB -split "`r`n").Count))
    }
    if (($pa[1] -replace $stampLine, '$1 *').TrimEnd() -cne ($pb[1] -replace $stampLine, '$1 *').TrimEnd()) {
        # 源码部分一致，二进制段不同：记录二进制数据大小变化
        $ha = [regex]::Match($pa[1], '(?m)^[0-9A-Fa-f]{2}\S+\.bin (\d+)'); $hb = [regex]::Match($pb[1], '(?m)^[0-9A-Fa-f]{2}\S+\.bin (\d+)')
        $binOnly.Add(("{0}：二进制数据 {1} → {2} 字节" -f $rel, $ha.Groups[1].Value, $hb.Groups[1].Value))
    }
}
$extra = @(Get-ChildItem $after -Recurse -File -Include *.sr? | Where-Object { -not (Test-Path (Join-Path $before $_.FullName.Substring($after.Length + 1))) }).Count

Say ''
Say '========== 对比结果（导入前导出 vs 导入后导出） =========='
Say ("完全相同：{0}" -f $same)
Say ("仅二进制段时间戳不同：{0}" -f $sameButStamp)
Say ("源码只差空行：{0}（PB 导入时重新生成源码，在代码块之间补了空行，代码内容一致）" -f $blankOnly.Count)
Say ("二进制数据不同：{0}（OLE 数据被 PB 重新保存，需在 IDE 中确认 OLE 控件是否正常）" -f $binOnly.Count)
Say ("源码不同（忽略空行后仍不同）：{0}" -f $diff.Count)
Say ("导入后缺失：{0}    导入后多出：{1}" -f $missing.Count, $extra)
$oleBefore = @($s1.BinaryObjects); $oleAfter = @($s3.BinaryObjects)
$oleLost = $oleBefore | Where-Object { $oleAfter -notcontains $_ }
Say ("OLE 对象：导入前 {0} 个，导入后 {1} 个{2}" -f $oleBefore.Count, $oleAfter.Count, $(if ($oleLost) { '，丢失：' + ($oleLost -join ', ') } else { '，没有丢失' }))
if ($missing.Count) { Say '缺失的文件（前 20 个）：'; $missing | Select-Object -First 20 | ForEach-Object { Say "  $_" } }
if ($diff.Count) { Say '源码不同的文件（前 50 个）：'; $diff | Select-Object -First 50 | ForEach-Object { Say "  $_" } }
if ($blankOnly.Count) { Say '源码只差空行的文件：'; $blankOnly | ForEach-Object { Say "  $_" } }
if ($binOnly.Count) { Say '二进制数据不同的文件：'; $binOnly | ForEach-Object { Say "  $_" } }

$ok = ($diff.Count -eq 0 -and $missing.Count -eq 0 -and $s2.Failed -eq 0 -and -not $oleLost)
Say ''
Say ($(if ($ok) { '结论：通过' } else { '结论：未通过，请把 report.txt 和 import_messages.txt 发给开发人员' }))
$reportPath = Join-Path $WorkDir 'report.txt'
[IO.File]::WriteAllLines($reportPath, $report, (New-Object Text.UTF8Encoding $true))
Write-Host "报告：$reportPath"
if (-not $ok) { exit 1 }
