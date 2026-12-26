# PblBridge — PB7 PBL 与源码双向工具（导出 / 导入 / 运行）

C# + .NET Framework 4.8 + WinForms。通过 PowerBuilder 7 的 ORCA 接口（`pborc70.dll`）
在 PBL 和源码文件之间双向转换：批量导出 Window、DataWindow、UserObject、Menu、Function 等对象源码，
把源码批量导入编译回 PBL，并能一键生成 EXE 运行，无需在 PB IDE 中逐个操作。

（原名 Pb7Exporter。改名后第一次启动时，如果 `%APPDATA%\PblBridge\settings.ini` 不存在，
会读取原来的 `%APPDATA%\Pb7Exporter\settings.ini`，原文件保留不动。）

## 下载与安装

1. 到 [Releases](https://github.com/dearming623/PblBridge/releases) 下载最新的 `PblBridge-版本号.zip`，
   解压到任意目录（如 `C:\Tools\PblBridge`），无需安装。zip 中有：
   - `PblBridge.exe`：界面程序
   - `pblbridge-cli.exe`：命令行（见下文“命令行”一节）
   - 两者各自的 `.exe.config`，以及本说明和 LICENSE
2. 运行环境：
   - Windows 10 / 11（自带 .NET Framework 4.8；更早的 Windows 需先安装 .NET Framework 4.8）
   - 本机已安装 **PowerBuilder 7**。程序要用其中的 `pborc70.dll` 及运行库，但**不附带这些文件**（Sybase 版权所有）。
     首次启动后在“设置”页指定 PB7 ORCA 目录或点“自动查找”，详见“运行环境”一节
3. 程序没有代码签名，第一次运行时 Windows SmartScreen 可能提示“已保护你的电脑”，点“更多信息”→“仍要运行”。
   从浏览器下载的 zip 也可以先在文件属性中勾选“解除锁定”再解压
4. 命令行（可选）：
   - 把解压目录加入 `PATH`，就能在任意目录直接运行 `pblbridge-cli`
   - 使用 pb7-* Claude Code skills 时，设置用户环境变量 `PBLBRIDGE_CLI` 为 `pblbridge-cli.exe` 的完整路径：

     ```powershell
     [Environment]::SetEnvironmentVariable('PBLBRIDGE_CLI', 'C:\Tools\PblBridge\pblbridge-cli.exe', 'User')
     ```
   - 确认版本：`pblbridge-cli version`
5. 升级：用新版本的文件覆盖解压目录即可。设置保存在 `%APPDATA%\PblBridge\` 和各工程的 `pblbridge.json` 中，不受影响

## 界面

主窗口分四个页签，导出、导入、运行各自的选项和日志互不影响，公共部分只在“设置”页修改：

| 页签 | 内容 |
|---|---|
| 设置 | PB7 ORCA 目录；PBL 库列表（添加 / 从 PBT 添加 / 移除 / 上移下移 / 清空 / 重新读取）；当前应用；源码目录（导出目标 = 导入来源）；新建 PBL 目录；是否写回 PBT；“检查设置” |
| 导出 | 对象浏览、筛选、勾选，导出选项，右键诊断导出 |
| 导入 | 扫描源码目录、目标 PBL、备份、整批 / 逐个导入、导入后重建 |
| 运行（F5） | 运行目录、启动参数；运行前先导入源码（可关）；只保留最近 N 份运行文件 |

- 顶部一行显示当前应用、库列表和源码目录，点击跳到“设置”页
- 同一时间只执行一个任务（ORCA 是进程内单个 DLL）；执行中可以切换页签查看、修改参数，其他页签的执行按钮不可用。
  状态栏显示当前任务、进度和“取消”按钮；任务进行中不能关闭窗口
- 把 `.pbl` / `.pbt` 拖到窗口上加入库列表；把目录拖到“导入”页设为源码目录并扫描
- 旧版本分开保存的导出目录 / 导入目录，升级后合并为“源码目录”（优先取导入目录）

## 功能

- 添加一个或多个 `.pbl`，或从 `.pbt` 目标文件读取 `LibList` 一次性添加；支持拖放
- 对象列表：按 PBL / 类型 / 名称筛选，全选、全不选、反选
- 导出到指定目录，可选“每个 PBL 一个子目录”，目录名为 `PBL名_pbl`（如 `mainwin.pbl` → `mainwin_pbl\`），适合放入 Git/SVN
- 自动补充 `$PBExportHeader$xxx.srw` / `$PBExportComments$` 头，导出文件可直接导回 PB7
- 输出编码：系统 ANSI（默认，可导回 PB7）、GBK、UTF-8（带/不带 BOM，仅供阅读和版本管理）。
  ANSI 导出时，当前代码页解不了的字节原样写入文件，与 PBL 中的字节一致；其他编码写成 `~hXX` 转义
- 统一 CRLF 换行；同名对象冲突时写入日志
- **非 ANSI 导出（UTF-8 等）时，当前代码页解不了的字节写成 `~hXX`**（PowerScript 的十六进制转义；ANSI 导出时原样保留字节）。例如英文系统上做的控件属性 `DisplayData="\xC0"`、
  注释里的 `©`（0xA9）：在中文代码页下这类字节会和后一个字节（常常是右引号）被一起解成“?”，引号丢失，
  源码再也编译不过（示例中的 `w_dw_expressions`、`w_preview`）。写成 `~hC0` 后，字符串里导入编译得到的仍是原字节；
  在注释里只是可读的标记。日志对每个这样的对象给出提示
- 设置与上次的 PBL 列表保存在 `%APPDATA%\PblBridge\settings.ini`，按功能分节：
  `[Common]`（“设置”页：ORCA 目录、库列表、PBT、当前应用、源码目录、新建 PBL 目录）、`[Export]`、`[Import]`、`[Run]`。
  旧版本不分节的设置文件可以直接读取，下次保存时自动改写为分节格式

### 批量导入（“导入”页）

把 `.srw/.srd/.sru/...` 源码文件导入并编译到 PBL：

- 前提：“设置”页已加载应用的**全部** PBL（建议“从 PBT 添加”），其中要有 Application 对象。
  ORCA 导入需要完整库列表和当前应用才能编译
- 扫描源码目录（可含子目录），自动去掉 `$PBExportHeader$` / `$PBExportComments$` 行，注释作为对象注释写入
- 源文件编码自动识别：UTF-8 BOM / UTF-16 / 合法 UTF-8 / 系统 ANSI（ANSI 文件里代码页解不了的字节同样写成 `~hXX`，
  所以 PB IDE 直接导出的这类文件也能导入）；
  含系统代码页无法表示的字符的文件会被拒绝，避免变成乱码
- 选择导出时的根目录即可：按子目录识别目标 PBL，`xxx_pbl\` → 已加载的 `xxx.pbl`
  （不带 `_pbl` 后缀的旧目录名也能识别）。扫描后日志列出“目录 → PBL”对应关系和未找到 PBL 的目录
- **PBL 不存在时自动新建**：`xxx_pbl\` 没有对应的已加载 PBL 时，目标为“新建 PBL 目录”（默认是应用 PBL 所在目录）下的 `xxx.pbl`：
  - 文件不存在 → 导入前用 `PBORCA_LibraryCreate` 新建
  - 文件已存在但未加载 → 直接使用
  - 新 PBL 追加在库列表末尾参与编译；导入后自动加入库列表
  - 库列表是“从 PBT 添加”的、且“设置”页勾选了写回 PBT 时：追加到 `LibList`
    （PBT 目录下的写相对路径，沿用原文件的反斜杠写法），修改前备份为 `xxx.pbt.bak_时间戳`
- 不是 `xxx_pbl` 的目录：同名对象所在的 PBL → “新对象默认导入到”的 PBL → 右键手工指定
- 目标列标明“覆盖 / 新建”；同名对象已在另一个 PBL 中时橙色警告（导入后库列表会出现重名对象）
- 两种方式：
  - **整批导入**（默认）：`PBORCA_CompileEntryImportList`，ORCA 自己处理对象间（含循环）引用
  - **逐个导入**：按 Structure → Function → DataWindow → UserObject → Menu → Window 顺序，
    失败的对象下一轮重试（最多 5 轮），每个文件单独显示结果和编译错误
- 默认导入前备份 PBL（`xxx.pbl.bak_yyyyMMdd_HHmmss`；同一秒内多次导入时依次加 `_2`、`_3`…，不覆盖已有备份）；可选导入后全量重建
- **导入后校验**：每个对象导入后都从 PBL 导出核对源码，有二进制段的还核对 OLE 数据行；
  整批导入时以校验结果为准，校验不通过的对象自动改为逐个导入
  - **整批导入返回错误时，整批的对象全部逐个重新导入**。原因：编译失败时 ORCA 仍会把源码写入 PBL，单看源码校验会误判为成功；
    而且声明部分的错误还会让同批其他对象的编译结果不完整（源码校验看不出来），之后编译某些对象时 pborc70.dll 会崩溃
    （实测 PB7 示例：`w_dw_expressions` 与 `nvo_database` 同批导入后，再导入 `nvo_database` 带 ProxyName 的后代即崩溃）。
    编译失败的对象，其（编译不过的）源码可能留在 PBL 中，需要时用导入前的备份恢复
  - **带 `ProxyName` 的对象（远程对象）不参与整批**，整批之后逐个导入（同类型中排在最后）：PB7 ORCA 把它和它的祖先
    放在同一次 `PBORCA_CompileEntryImportList` 中导入、且源码含原型段时，会在 pborc70.dll 内部访问违例，整个进程崩溃
  - PB 导出时按 `forward prototypes` 的顺序输出函数/事件实现。手工编辑的文件中实现顺序与原型顺序不同时，
    只是顺序变化、内容一致，校验按通过处理并在日志中提示；重新导出后文件顺序与 PBL 一致
  - 不一致时日志给出文件中的实际行号以及两边的该行内容
- **PB7 ORCA 中文截断问题**：实测 PB7 的 ORCA 导入时只读取“长度 − 双字节字符数”个字节，含中文的源码末尾会被截掉
  （如 `f_msg_box_fixed` 丢失 `end function` 导致 C0114 错误）。工具在源码末尾补上同等数量的空格来绕开，被截掉的正好是这些空格
- 导入完成后自动重新读取 PBL 目录

**导入会覆盖 PBL 中的同名对象，执行前请在 PB IDE 中关闭相关 PBL。**

### OLE / 二进制数据段

含 OLE 控件等二进制数据的对象，在 PBL 中另有一个同名、类型为 `PBORCA_BINARY` 的条目。
PB7 的 ORCA 导出源码时不会带上它，所以：

- **导出**：对每个对象用 `PBORCA_LibraryEntryInformation(PBORCA_BINARY)` 检查，存在则再以
  `PBORCA_BINARY` 导出一次，追加到文件末尾，与 IDE 格式一致：
  `Start of PowerBuilder Binary Data Section : Do NOT Edit` … `End of PowerBuilder Binary Data Section : No Source Expected After This Point`。
  ORCA 返回内容没有这两行标记时自动补上；导出的第一个含二进制的对象会在日志中记录首尾行，便于核对格式
- **导入**：按 ORCA 文档分两次调用——先导入标记之前的源码，紧接着以 `PBORCA_BINARY`、同名导入从开始标记行到文件末尾的内容；
  整批导入时在该对象后面追加一个 `PBORCA_BINARY` 元素
- 对象列表中含二进制数据的对象类型显示为“Window + OLE”
- **数据行格式与 IDE 一致（1.0.2 起）**：每个数据行是 `20` + 十六进制，一行 1996 字节（3994 个字符），
  流的头部行（如 `0Auo_e230_objects.bin 5128 1552598737`）写明数据长度。PB7 ORCA 导出时有两个与 IDE 不同之处：
  **每个流的最后一行会重复写一次**，最后一行也不用 0 补满。ORCA 导入时又不看头部声明的长度，按每块 1996 字节连续读取，
  于是重复行（连同它的 `20` 前缀）会被当成数据收进 PBL，**每往返一次 OLE 数据就多一段**
  （实测 `uo_opos_ss_obj`：5128 → 7992 → 9984 字节）。现在导出时按头部长度去掉重复行、把最后一行补 0，
  结果与 IDE 导出逐字节相同；导入时遇到旧版本导出的带重复行的文件，也先去掉再导入，日志中会提示
- 导入后 PBL 中的 OLE 数据长度会补齐到整行（如 5128 → 5988 字节，多出的全是 0）：这是 ORCA 导入本身的行为，
  导入 IDE 导出的文件也一样；之后再往返，长度不再变化。导入后校验会比对数据行，不一致时给出警告

> 用旧版本导出的、缺少二进制段的文件需要**重新导出**，否则导入后 OLE 控件仍会丢失。
> 1.0.1 及之前导出的含 OLE 文件带有重复行，建议用新版本重新导出；直接导入也会自动去掉重复行。

**诊断导出**：在对象列表中右键一个对象 →“诊断导出（与 IDE 导出对比）...”，可选择 IDE 导出的同一对象文件。
会在输出目录下生成 `diag_对象名_时间\`，包含 ORCA 原始返回数据（`orca_source.raw`、`orca_binary.raw`）、
工具生成的文件、IDE 文件副本，以及逐行对比的 `report.txt`（含二进制数据行去掉前缀后拼接是否一致）。

扩展名与 IDE 一致：`.sra` `.srw` `.srd` `.sru` `.srm` `.srf` `.srs` `.srq` `.srp` `.srj` `.srx`。

## 编译

需要 .NET Framework 4.8 Targeting Pack（VS 2019/2022/2026 均可，或 .NET SDK）：

```bash
dotnet build PblBridge.sln -c Release
```

输出：`src\PblBridge\bin\Release\net48\PblBridge.exe`（界面）、
`src\PblBridge.Cli\bin\Release\net48\pblbridge-cli.exe`（命令行，目录中同时带有它依赖的 PblBridge.exe）

项目固定 `PlatformTarget=x86`，**不要改成 AnyCPU/x64**，否则无法加载 32 位的 `pborc70.dll`。

### 发布新版本

1. 把 `src\PblBridge\PblBridge.csproj` 和 `src\PblBridge.Cli\PblBridge.Cli.csproj` 中的 `<Version>` 改成新版本号（两者必须一致）；
   命令行行为有变化时，同时在 `src\PblBridge.Cli\VersionCommand.cs` 的 `Features` 中加一项
2. 提交并推送，然后打标签并推送：

   ```powershell
   git tag v1.0.1
   git push origin v1.0.1
   ```
3. GitHub Actions（`.github/workflows/release.yml`）会自动编译、打包，并创建 Release，上传 zip 和 SHA256。
   标签与 csproj 中的版本号不一致时，工作流会失败，不会发布
4. 本地预览打包结果：`powershell -ExecutionPolicy Bypass -File tools\package-release.ps1`（输出到 `dist\`）

## 命令行（pblbridge-cli）

`pblbridge-cli.exe`（项目 `src/PblBridge.Cli`）提供与界面相同的导出 / 导入 / 生成 / 运行功能，供脚本、CI 和 AI 助手调用。
两者共用同一套服务代码，设置互不影响：命令行不读界面的 `settings.ini`，而是用工程目录里的 `pblbridge.json`。

基于命令行的 Claude Code skills（pb7-export / pb7-import / pb7-build / pb7-run / pb7-source-format）在独立项目 `..\pb7-skills` 中。

```bash
cd C:\work\myapp          # PB 工程目录
pblbridge-cli init --pbt myapp.pbt --source src --workdir bin   # 生成 pblbridge.json（--from-gui 可沿用界面的设置）
pblbridge-cli init --libraries src\common.pbl,src\mainwin.pbl,src\extra.pbl --source source --workdir dist   # 没有 PBT 时（PB7）
pblbridge-cli check                        # 检查 ORCA、库列表、当前应用、目录
pblbridge-cli export                       # 导出全部对象到源码目录（xxx_pbl 子目录）
pblbridge-cli export w_main d_sales_*      # 只导出指定对象（可带扩展名、可用通配符）
pblbridge-cli plan src\mainwin_pbl\w_main.srw     # 预览导入目标（覆盖 / 新建），不修改任何文件
pblbridge-cli import src\mainwin_pbl\w_main.srw   # 导入并编译（默认先备份 PBL）
pblbridge-cli build                        # 导入全部源码 → 在副本中全量重建 → 生成 EXE（编译检查，不启动）
pblbridge-cli run                          # 同上，生成后启动
pblbridge-cli help import                  # 各命令的完整用法
```

| 命令 | 说明 |
|---|---|
| `version` | 版本号和功能列表（也可用 `--version`）；不读配置、不加载 ORCA。所有命令的 `--json` 结果都带 `version` 字段 |
| `init` | 生成 `pblbridge.json`；`--libraries` 按库搜索顺序列出全部 PBL（逗号分隔或重复使用，与 `--pbt` 二选一，PBL 必须存在）；两者都没有时，当前目录只有一个 `.pbt` 就用它 |
| `check` | 检查配置和环境，列出库列表、对象数、当前应用 |
| `list` | 列出对象，可按 `--lib` / `--type` / `--name`（或位置参数）筛选 |
| `export` | 导出；`--out` 输出目录、`--encoding ansi\|gbk\|utf8\|utf8bom`、`--flat`、`--no-header` |
| `plan` | 预览导入：每个文件的目标 PBL、覆盖还是新建、是否与另一个 PBL 重名 |
| `import` | 导入；`--one-by-one` 逐个导入、`--rebuild` 导入后全量重建、`--no-backup`、`--default-lib` |
| `build` | （默认先导入整个源码目录）在 `.pb7-run\时间\` 副本中全量重建并生成 PBD/EXE，不启动 |
| `run` | 同 `build`，生成后在运行目录中启动，不等待程序退出；`--workdir`、`--args`。启动的程序不继承本程序的标准输入/输出句柄，通过管道调用时不会等程序退出才返回 |
| `diag` | 诊断导出一个对象，`--ide` 指定 IDE 导出的文件做对比 |
| `view` | 按文件原来的编码显示源码文件（带行号）；`--offset`、`--limit`。解不了的字节和造字区字符写成 `~{XX}` |
| `edit` | 按文件原来的编码修改源码文件：`--edits <JSON>`，内容为 `[{"old": "...", "new": "..."}]`；未修改的字节保持不变，`~{XX}` 还原为原字节，任何一处失败都不修改文件 |

- **输出**：过程日志写 stderr，结果写 stdout；`--json` 时 stdout 是一个 JSON 对象（含 `ok`、`exitCode`、`error`
  及各命令的数据），导入/生成失败时每个文件的编译信息解析为 `compileMessages`（对象、脚本、级别、行、列、错误码、内容）。
  编译信息的行号相对于脚本：函数/事件的头行（`function …;` / `event …;`）为第 1 行
- `--verbose` 在日志中输出每个对象的状态变化；ORCA 在 pborc70.dll 内部崩溃时进程会直接退出，可据此看出最后处理的对象
- **编码**：默认按控制台编码输出（PowerShell / cmd 直接可读）；`--utf8` 或环境变量 `PBLBRIDGE_UTF8=1` 改为 UTF-8，
  适合 Git Bash 或程序读取
- **退出码**：0 成功；1 有对象失败（导出 / 导入 / 编译 / 生成）；2 用法或配置错误（未做任何修改）；
  3 环境错误（加载 ORCA、读取 PBL）；130 已取消（Ctrl+C）
- 导入时同一目标 PBL 的同一对象有多个源码文件会拒绝导入；读取失败的源码文件也会让整个导入停止
- 命令行同样必须是 32 位进程（已固定 x86），从 64 位的 PowerShell / Git Bash 中直接运行即可

`pblbridge.json`（从当前目录向上查找，或 `--config` / 环境变量 `PBLBRIDGE_CONFIG` 指定；相对路径相对于该文件所在目录）：

```json
{
  "orcaDir": "C:\\Program Files (x86)\\Sybase\\Shared\\PowerBuilder",
  "pbt": "myapp.pbt",
  "libraries": [],
  "application": "",
  "sourceDir": "src",
  "newLibraryDir": "",
  "updatePbt": true,
  "export": { "encoding": "ansi", "subfolderPerLibrary": true, "addHeader": true },
  "import": { "backup": true, "oneByOne": false, "recursive": true },
  "run": { "workingDir": "bin", "arguments": "", "keepBuilds": 5 }
}
```

- `pbt` 与 `libraries` 二选一：有 `pbt` 时读取其 `LibList`；PB7 没有 PBT 时用 `libraries` 按顺序列出 PBL
- `application` 为空时取库列表中的第一个 Application 对象；`orcaDir` 为空时自动查找
- 命令行选项 `--pbt`、`--source`、`--orca`、`--app`、`--workdir` 等覆盖配置文件

## 运行环境

- 需要 PB7 的 `pborc70.dll` 及其依赖的运行库（`pbvm70.dll` 等），通常在
  `C:\Program Files (x86)\Sybase\Shared\PowerBuilder`
- 在“设置”页的“PB7 ORCA 目录”中指定该目录，或点“自动查找”；也可以把这些 DLL 复制到程序目录
- ORCA DLL 一旦加载，更换目录需要重启程序
- 导出时 PBL 不要被 PB IDE 以独占方式打开，否则可能返回 -7（库文件读写错误）

## 往返测试（tools\roundtrip-test.ps1）

在装有 PB7（pborc70.dll）的机器上验证“导出 → 导入 → 再导出”是否一致。原始 PBL 只复制、不修改：

```bash
powershell -ExecutionPolicy Bypass -File tools\roundtrip-test.ps1 -PblDir C:\work\myapp\src
```

步骤：复制 PBL 到工作目录 → 导出基准 `export_before` → 按 `xxx_pbl` 目录导入到 `pbl_new\` 下自动新建的空 PBL
（原 PBL 副本放在库列表末尾，只用于设置当前应用和解析引用）→ 再导出新 PBL 到 `export_after`
→ 逐文件对比（区分源码不同 / 仅二进制数据不同），
并核对 OLE 对象是否丢失。结果写入工作目录下的 `report.txt` 和 `import_messages.txt`（编译错误等）。

常用参数：

- `-Mode OneByOne`：逐个导入（默认 `Batch` 整批导入）
- `-KeepExisting`：改为覆盖导入到副本 PBL（测试覆盖已有对象的场景）
- `-LibraryOrder common,mainwin,...`：指定库列表顺序（默认应用 PBL 在前，其余按名称）
- `-OrcaDir`：pborc70.dll 所在目录（默认自动查找）；`-WorkDir`：工作目录（默认 %TEMP%\pb7-roundtrip-时间）

## 代码结构

```
src/PblBridge/
  Orca/OrcaNative.cs      pborc70.dll P/Invoke 声明（ANSI、stdcall）
  Orca/OrcaLoader.cs      定位并加载 pborc70.dll（SetDllDirectory + LoadLibrary）
  Orca/OrcaSession.cs     ORCA 会话：列目录、导出单个对象
  Orca/PbObjectType.cs    对象类型、扩展名
  Orca/AnsiText.cs        按 ANSI 代码页无损解码源码字节（解不了的字节写成 ~hXX）
  Export/ExportService.cs 批量导出、补文件头、编码与换行处理
  Export/PbtParser.cs     解析 .pbt 的 LibList
  Import/SourceFile.cs    读取源码文件：识别类型、编码，去掉导出头
  Import/ImportService.cs 批量导入（整批 / 逐个多轮重试）、备份、重建
  Import/ImportTargetResolver.cs  为源码文件确定目标 PBL（xxx_pbl 目录 / 新建 / 同名对象 / 默认）
  Import/ImportPipeline.cs        导入流程（扫描 → 检查生成计划 → 导入 → 登记新 PBL、写回 PBT），不依赖界面
  Run/RunService.cs       在副本中全量重建、生成 EXE/PBD 并启动
  Run/RunPipeline.cs      运行流程（可选先导入源码 → 生成 → 启动），不依赖界面
  UI/MainForm.cs          主窗口：四个页签、全局任务锁、状态栏（界面在代码中构建，无设计器文件）
  UI/PageHost.cs          页签与主窗口之间的接口、界面小工具
  UI/SettingsPage.cs      “设置”页
  UI/ExportPage.cs        “导出”页
  UI/ImportPage.cs        “导入”页
  UI/RunPage.cs           “运行”页
  Workspace.cs            导出/导入/运行共用的工程状态：ORCA 目录、库列表、PBT、对象目录、当前应用
  AppSettings.cs          设置读写

src/PblBridge.Cli/        命令行（引用 PblBridge 项目，只复用不依赖界面的服务）
  Program.cs              入口：参数解析、输出编码、Ctrl+C 取消、退出码
  Commands.cs             命令表、帮助、选项检查
  CliArgs.cs / CliConfig.cs       命令行参数；pblbridge.json 读取与命令行覆盖
  Project.cs              库列表、对象目录、当前应用；对象筛选；收集要导入的源码；导入结果收集
  InfoCommands.cs         init / check / list / export / diag
  ImportCommands.cs       plan / import / build / run
  Infrastructure.cs       退出码、JSON 输出、编译信息解析
  VersionCommand.cs       version 命令；行为变化时升级两个 csproj 的 Version，并在 Features 中加一项
  StdHandles.cs           run 启动程序前清除标准句柄的继承标志
  SourceEditCommands.cs   view / edit：按原编码查看、修改源码文件（供 AI 助手修改 ANSI 源码）
```

## 尚未验证

本仓库开发环境中没有 PB7，以下内容只完成了编译和界面启动检查，还需在装有 PB7 的机器上实测：

- ORCA 调用（目录读取、导出）与结构体布局
- ORCA 导出内容是否已带 `$PBExportHeader$`（工具会先检查，已带则不重复添加）
- 导出文件能否在 PB7 中正常导入
- 导入：`PBORCA_CompileEntryImport(List)` 的调用、`lEntrySyntaxBuffSize` 取值、编译错误回调结构体，
  以及 pborc70.dll 是否提供 `PBORCA_ApplicationRebuild`（没有时会提示手工 Full Rebuild）
- 二进制段：PB7 ORCA 以 `PBORCA_BINARY` 导出时返回内容的确切格式（是否自带标记行），以及导入后 OLE 控件是否完整
