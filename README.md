# OP工作台 0.3.2 正式版

Windows x64 游戏组件管理工具，使用 .NET 10、Windows Forms 和 WebView2。安装包仅包含工作台和运行所需的依赖。资源包、账户令牌、发布私钥和原版 EXE 都不会随应用分发。

## 官方发行页

[GitHub](https://github.com/1922708082/OPStudio/releases) · [Gitee](https://gitee.com/muya0/OPStudio/releases) · [GitCode](https://gitcode.com/m0_60328862/OPStudio/releases)

## 从 0.3.1 升级

在「设置」点击「检查更新」。弹窗显示 0.3.2 后，点击「更新并重启」才会下载安装包。已经打开工作台时也可以手动检查。若自动更新未能完成，可关闭工作台，使用发行页的 Setup EXE 升级。

从 0.3.2 起，检查时会显示版本信息。版本相同时不重复下载。确认更新后可暂停并继续下载。可在「日志」查看检查结果、确认下载、校验和启动安装程序的记录。

## 从 0.3.0 升级

部分 WebView2 版本下，0.3.0 的「更新并重启」按钮点击后没有反应。请关闭旧版，从上方任一发行页下载 0.3.2 的 Setup EXE，运行后选择「立即升级」。无需卸载旧版。MSI 用于客户端自动更新。0.3.1 已修复该按钮和配置下载等操作的兼容问题。

## 开始使用

1. 退出工作台并双击发行页的 `OPStudio-0.3.2-Setup-x64.exe`。选择安装目录和是否创建桌面快捷方式，点击「立即安装」或「立即升级」。默认安装在当前用户的 %LOCALAPPDATA%\Programs\OP工作台。需要 Microsoft Edge WebView2 Runtime。
2. 在「资源」中下载正式版、Master 加强版或两档 FSR4Lite 配置。下载器最多四路并行，支持自动换源、断点续传、签名分片与整包校验。缓存可以离线使用。点击「移除」并确认后只删除下载包，保留游戏内文件和备份。加强版解包后约 2 GB，需另留缓存和备份空间。
3. 首页点「扫描游戏」扫描所有就绪的本地固定盘。右侧箭头支持指定磁盘或目录。候选项需勾选确认，未识别时可以手动添加或批量粘贴 EXE 路径。游戏图标来自本机可执行文件，读取失败显示名称缩写。多盘最多三路并行，跳过系统、依赖、重解析点与不可读目录。
4. 选中游戏与资源，关闭游戏，先查看部署清单，再确认安装。备份以游戏目录区分。支持安装全部、还原全部和按游戏管理。批量操作可在两款游戏之间取消。避免对有反作弊限制的游戏使用。
5. 脚本默认关闭。界面中可选自动检测、包内程序、外部 BAT、CMD 或 EXE。运行前确认脚本路径、参数和摘要，脚本可以修改部署范围之外的文件。命令行显式指定脚本时不会弹出确认，请谨慎使用。
6. 安装后可以切换 FSR4Lite 默认档或关闭伪 DLSS5 档。首次启用备份原始配置，关闭时尝试恢复。若文件被外部修改，请查看操作记录并人工核对冲突。
7. 「备份」中可导入可信的 `OP安装控制台_备份` 文件夹。先保留旧备份，再核对迁移结果。同一个目录只用一个版本管理。旧版记录缺少的安装摘要以导入时文件内容为准，请逐项核实。
8. 本地数据保存在 `%LOCALAPPDATA%\OPStudio\Data`。还原只处理清单记录的路径，保留冲突、存档和未跟踪文件。不会撤销任意脚本的所有副作用，也不承诺恢复完整 NTFS 权限。卸载工作台会保留数据，请先还原需要处理的游戏。

## 显卡伪装

在首页选择「显卡伪装」，核对 NVIDIA 适配器并选择显示型号。退出游戏后再操作，需要管理员确认。仅修改 Windows 驱动的 DriverDesc 显示名，不改变 PCI 设备 ID、显存、性能或驱动能力。部分程序会直接读取硬件信息，仍会显示实际型号。修改后可能需要重启 Windows。

首次修改前保存原名。在同一入口选择「恢复原名」。更新驱动、更换显卡或卸载工作台前，请先恢复。若驱动或名称已被其他程序改动，工作台会保留备份并停止写入。备份位于 HKLM\SOFTWARE\OPStudio\DisplayNames。

## 界面

保留了所提供前端的顶部导航与无边框窗口，只保留深、浅两种主题。首页直接显示游戏列表和安装配置，页头放置扫描及当前游戏的操作。扫描范围和脚本菜单支持方向键、Home、End 和 Esc。动画默认开启，也会响应系统的减少动态效果偏好。

## 构建

Windows x64、PowerShell 7.4+、.NET 10 SDK、Microsoft.Web.WebView2 1.0.3719.77、.NET Framework 4.8（用于 WPF 安装向导）和 WiX Toolset SDK 6.0.2。打包脚本从 NuGet 全局缓存读取 WiX，可先通过 NuGet 将对应的 WixToolset.Sdk 包还原至缓存。已随项目附上图标，重新生成可运行 packaging/Icon.ps1。

从项目根目录运行以下命令。测试使用临时文件夹，最后一个可选参数用于验证正式版、加强版与两份 FSR4Lite ZIP，并在隔离目录测试部署与还原。

```powershell
dotnet restore app
dotnet restore tests
dotnet run --project tests
# dotnet run --project tests -- "D:\本地资源包"
./packaging/Build.ps1 -OutputDir release
# 以下为可选本机 HTTPS 测试，最后一个参数请指定新的空目录
# dotnet run --project tests -- --https "release/OP工作台-0.3.2-x64.msi" "D:\本地资源包\payload.zip" "release/https-test"
```

打包使用自包含、压缩单文件，包含 .NET 和 WebView2 加载器，不包含浏览器运行时。MSI 携带第三方说明。更新时保持 Setup.wxs 的 UpgradeCode 不变，提高项目版本号、界面版本及 Program.cs 中的版本后重新构建。

## 更新协议

- 配置写在 app/channels.json，三个 feeds 值为公开 HTTPS 地址，响应内容为已签名 JSON 封装。publicKey 使用 PEM 编码的 P-256 公钥。只有通过签名校验的清单能提供下载地址。不得把发布凭据填入此文件。
- Delivery.cs 并行查询各平台，校验 ECDSA P-256 / SHA-256 签名、有效期和历史序号，采用可用的最高 revision。缓存的已签名清单可在有效期内复用。启动时在后台检查，发现更新后显示版本与说明。用户确认后自动下载、校验并交给 Windows Installer 安装及重新打开。也可在设置中手动检查和查看更新日志。
- 发布原文是无 BOM 的 UTF-8 JSON。顶层包含 revision、expires（UTC）、version、installer 和 resources。installer 对应 Download，包含 bytes、hash（小写 SHA-256）、urls（HTTPS 数组）和可选 parts 数组。每个分片包含 bytes、hash 和 urls。resources 的每个元素包含 id（stable 或 master）、title 和 download。每次调整源、资源或 MSI 都需增加 revision 并重新签名。GitCode 的 contents 接口可返回带 base64 内容的 stable.json 包装。profiles 列出 default 和 alt 两个固定摘要的 FSR4Lite 配置，notes 提供版本说明。
- 发布前先将公钥和正式源地址写入项目，再构建、签署 MSI，最后按实际产物计算字节数及摘要。在隔离的签名环境运行 packaging/SignRelease.ps1 -Manifest release.json -PrivateKeyFile <项目外私钥路径> -Output stable.json。脚本仅生成签名封装。源地址必须能直接下载文件，不能是需要登录的 HTML 页面。
- 先上传对应版本的源码、安装包、获准分发的资源和校验文件，验证下载后最后更新各平台 main 分支根目录的 stable.json。任何一个镜像不可用时，客户端可重试和切换。按需发布分片，客户端会检查每片和合并后的完整摘要。
- 本版本未配置 Windows 代码签名证书。发布清单签名与 Windows Authenticode 是两套独立的验证。请只在官方发行页获取首次安装包。

## 本地验证

`--backup-dir` 可指定隔离的数据目录，`--out` 可接收命令行输出。测试前关闭正在使用同一应用的常规窗口。

- `--import-original <原版路径>` 只读导入四个资源，`--selfcheck` 列出缓存校验状态。
- `--packages` 列出包，`--list` 列出游戏，`--preview <游戏EXE> --package stable` 查看文件计划。
- `--install <游戏EXE> --no-run-bat` 部署正式版并禁止脚本，`--uninstall <游戏EXE>` 还原。
- `--fsr4lite on --fsr4-profile alt --fsr4-game <游戏EXE>` 切换到备用档。支持 on、off、status。
- `--ui-test --backup-dir <独立的空测试目录>` 启动界面自检和程序内截图。若目录中有 TestLibrary 样例库，扫描限定在此目录，需至少两款可识别的样例。需要预览测试时先向同一隔离缓存导入正式版。

## 项目结构

| 位置 | 用途 |
|---|---|
| app/index.html、app.css、workbench.css | 顶部导航、主题、下拉菜单与业务页面 |
| app/Program.cs、Window.cs、Workflow.cs | 窗口、界面消息及任务处理 |
| app/Scanner.cs、Discover.cs | 分盘扫描、候选项及批量添加 |
| app/Engine.cs、Features.cs、Legacy.cs | 备份还原、脚本、档位和旧版迁移 |
| app/Delivery.cs、channels.json | 三源下载、签名检查、续传和分片 |
| app/GpuNames.cs、AliasPolicy.cs | 显卡显示名和原名恢复策略 |
| tests、app/UiChecks.cs | 引擎回归、HTTPS 与界面检查 |
| packaging | 图标生成、打包和清单签名 |

## 许可和来源

OP工作台自有源码使用 [MPL-2.0](LICENSE)。本项目是对原版工作流程的独立实现，界面基础样式来自 PascalConsole，主题动效参考 ORBIT。第三方组件及单独提供的游戏资源由各自权利人授权，不随工作台源码改用 MPL。运行时第三方说明随 MSI 安装。
