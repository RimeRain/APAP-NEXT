# APAP NEXT

Windows x64 的本地巡航工作台。本地测试版支持新芽山谷和弗利斯城邦，提供地图与路线编辑、地面巡航、试验性飞行巡航、日常及邮件领取、任务队列和内容工坊。当前开发版为 **0.1.0**。

[项目计划书](docs/项目计划书.md) · [交付核对表](docs/交付核对表.md) · [使用与验收](docs/使用与验收.md) · [Windows 设备](docs/Windows设备.md) · [识别与实测](docs/识别与实测.md) · [发现识别标定与回放](tools/DiscoveryCheck/README.md) · [工坊与路线格式](docs/工坊与路线格式.md) · [第三方组件](docs/第三方组件.md)

## 当前验证范围

工作台、离线图像识别、地图编辑、个人路线独立副本和工坊版本回退已用本机数据检查。已有全屏样本覆盖飞行中的世界画面和主菜单。已实测新芽山谷与弗利斯城邦双向切换、同图连续执行、计时升降、空中避障和断点续跑。实测范围见识别文档。

巡航内置 19 条默认航线，弗利斯城邦 001–010、新芽山谷 001–009，按地图内编号排列。编辑内置航线时另存为个人副本。

安装包内置奇波蛋和特殊奇波的小地图与世界标识特征、地图发现图标（`icons/`）、双图奇波地点目录与头像（`kibo/v1/`）以及简体中文 ONNX OCR 模型（`models/zh-CN/`），首次运行即可使用；数据目录中的本机同名文件或标定优先覆盖内置资源。游戏底图、个人路线、原始截图与运行记录均不随包分发。

## 解压运行

1. 将整个 ZIP 解压到独立目录，启动 `APAP-NEXT\APAP-NEXT.exe`。应用包含 .NET 桌面运行时，使用系统的 [WebView2 Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/) 承载界面。若提示缺少 MSVC 运行库，可安装微软提供的 [Visual C++ x64 运行库](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist?view=msvc-170)。
2. 首次打开可直接编辑坐标网格。点击画布左上角的地图名切换区域，再导入有权使用的底图。使用与实测相同范围的 8192 × 8192 底图时，填写每像素 **0.256348 米**，地图版本默认 `1`。裁切过或覆盖范围不同的地图需要重新标定。
3. 在「线路」添加一个地面停靠点并保存。进入「设置」核对窗口、按键和客户端语言。默认急停键为 **F10**。应用空闲时不采集游戏画面，只有明确开始任务才会控制目标。
4. 「运行诊断」显示画面通道、识别页面与最近日志。导出时可选 0 至 3 张缩略图，默认不附图。开发者记录和自动重启游戏默认关闭。

数据目录为 `%LOCALAPPDATA%\APAP-NEXT`。可用 `APAP-NEXT.exe --data "D:\APAP-Profile"` 指定独立目录。升级时解压到新目录即可，个人数据与程序文件分开放置。需要回退前先退出应用并备份数据目录。

## 从源码构建

使用 Windows x64、PowerShell 7.4 以上、Node.js 24.18.1、npm 11.16.0 和 [.NET SDK 10.0.405](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)。SDK 和依赖版本见 `global.json`、`.node-version`、各项目的 `packages.lock.json` 和 `web/package-lock.json`。

```powershell
# 已安装指定 SDK 时可跳过第一步
pwsh -File .\tools\sdk.ps1
pwsh -File .\tools\build.ps1 -CheckOnly
pwsh -File .\tools\build.ps1
```

`sdk.ps1` 校验 SHA-512 后解压到 `%LOCALAPPDATA%\APAP-NEXT-SDK`，不修改系统 PATH。构建脚本优先使用该 SDK。首次还原和收集第三方声明需要联网，代理沿用当前终端的环境变量。`-CheckOnly` 先运行 `tools/check-rules.ps1`，再执行前端安装与构建、锁定还原、完整解决方案编译和纯算法测试。

在源码仓库从 `AGENTS.md` 开始，工程约束以 `rules/立项报告.md` 为准。每次合入前按 `.agents/skills/apap-review/SKILL.md` 逐项核查。自动检查的范围和待实机项目见[交付核对表](docs/交付核对表.md)。

完整构建另行生成 `artifacts\<时间>\APAP-NEXT\`、ZIP 与对应 SHA-256 文件。构建目录按时间隔离，脚本不改动正在使用的安装目录。支持对解压目录或 ZIP 复核。

```powershell
$zip = Get-ChildItem -Path .\artifacts -Recurse -Filter '*.zip' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
pwsh -File .\tools\verify.ps1 -Path $zip.FullName
# 以下命令需要本机的 cloc
pwsh -File .\tools\measure.ps1
```

开发时可在 `web` 目录运行 `npm.cmd run dev` 检查前端。普通浏览器只展示不带桌面能力的界面，原生文件选择、数据和任务控制需要使用桌面程序。命令行实图检查工具见[识别与实测](docs/识别与实测.md)。

## 仓库布局

| 目录 | 责任 |
| --- | --- |
| `src/Core` | 帧、观测判据、任务与取消、页面图、SQLite、内容包 |
| `src/Windows` | 窗口、捕获、键鼠、独立急停与 Windows OCR |
| `src/Games/AzurPromilia` | 游戏视觉、页面动作、定位、地面规划、脱困 |
| `src/Plugins` | 巡航和奖励两项独立业务 |
| `src/Desktop`、`web` | WPF 宿主、消息桥、诊断、React 与 Leaflet 工作台 |
| `content` | 页面图、通用图形与多语种词表、内置发现图标、奇波图鉴目录与头像及简中 OCR 模型 |
| `tools`、`tests` | 构建与发布、实图检查工具、纯算法测试 |

远端仓库为 [xeKapw/APAP-NEXT](https://github.com/xeKapw/APAP-NEXT)。构建离线使用仓库内资源，不读取外部旧工程，也不提交或上传用户个人数据（底图、路线、记录与配置）。
