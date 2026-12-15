# APAP-NEXT 架构边界与开发规范

> 本文档为 `D:\Code\APAP-Private\apap-next` 的工程护栏，与 `docs/INCEPTION_REPORT.md`（立项基线）和 `docs/ROADMAP.md`（进度账本）共同构成项目的 3 份核心文档。

## 1. 四层单向依赖边界（不可突破）

```text
Desktop (WPF + WebView2 桌面壳)
   ├── Core (核心调度 / Screen Graph / 自愈 / 插件加载)
   ├── Windows (Win32 抓图 / 输入 / 急停与持键看门狗)
   ├── Games/AzurPromilia (游戏 HUD / Screen 定义 / 大地图与小地图 / 地面寻路 / 战斗信号)
   └── Plugins/* (独立业务插件：Patrol、DailyClaim 等)
```

- **`src/Core`**：零游戏专有名词、零 Win32 API、零 UI 依赖。仅承载平台通用原语与纯算法（单槽位帧容器、Screen Graph、恢复阶梯、排他文本匹配、调度器与插件装载）。
- **`src/Windows`**：全仓库**唯一**允许调用 Win32 / DXGI / WGC / SendInput / PostMessage / 热键钩子的边界层。
- **`src/Games/AzurPromilia`**：可依赖 `Core`（及必要接口），封装单一游戏的共享画面状态、HUD、地图定位与战斗状态，不承载某条具体刷怪或日常流程。
- **`src/Plugins/*`**：仅依赖 `Core` 与对应 `Games/*` 的公开 API。**插件之间严格禁止互相引用**；插件不得直接调用 Win32。
- **`src/Desktop` + `web`**：负责桌面承载、WebView2 前端界面与配置/SQLite 历史管理，不含自动化控制循环逻辑。

## 2. C1–C10 一票否决红线

1. **C1 画面即唯一事实**：绝不依赖 `SendInput` / `PostMessage` 的返回值、回执、超时或异常来中止任务或取消恢复；所有状态推进与恢复判定一律以实时屏幕观测为准。
2. **C2 韧性恢复、禁止全局熔断**：不因轻微抖动或未知弹窗直接防御性停机；不设全局恢复次数上限，按独立卡点逐级升级恢复，一旦观测到真实进展立即清零。
3. **C3 禁止过度抽象**：同类能力未出现 **2 个及以上真实实现**前，禁止预写单实现 `I*` 接口，禁止滥造 `Manager` / `Service` / `Factory` / `Strategy` / `Coordinator` / `Provider` / `Resolver` / `Registry` / `Adapter` / `Helper` 胶水层。
4. **C4 减法优先**：禁止保留死代码或 `*_v2` / `Legacy*` 双份并存实现；过时实现直接删除。
5. **C5 纯算法单测、严禁 Mock 戏法**：`tests/Core.Tests` 只测纯算法与数学逻辑（Dijkstra/A* 寻路、坐标变换、排他文本匹配、卡点升级、路线校验）。**严禁**伪造 Mock 窗口、假输入驱动、假帧序列或模拟任务主循环。
6. **C6 热路径零阻塞 I/O**：抓图、识别与控制热路径禁止同步磁盘 I/O 或全量 JSON 序列化；诊断录制默认关闭，仅在内存中保留环形缓冲并支持一键导出。
7. **C7 独立急停与持键释放**：急停热键与持键看门狗必须运行在独立高优先级线程；任何停止、暂停、焦点丢失或异常退出路径必须成对释放所有按下键位。
8. **C8 零环境白名单拦截**：禁止在启动阶段写死分辨率、DPI、显卡或系统版本的硬性白名单拦截用户运行。
9. **C9 集中文案与去免责**：所有用户可见文本必须集中统一配置（支持 i18n），保持自然简洁、去 AI 味，严禁任何防御性免责声明或风险推诿措辞。
10. **C10 多语种资产与 OCR 扩展**：图色模板与 OCR 目标文本配置必须按语种隔离与寻址，首版默认仅需简体中文（`zh-CN`），但保留其他语种客户端的平滑扩展能力。

## 3. 技术栈与构建约定

- **语言与框架**：C# + WPF + WebView2 + React/TS/Vite，配置采用本地 JSON，运行历史采用 SQLite。
- **目标框架**：统一由根目录 `Directory.Build.props` 控制（当前因本机为 `.NET 8.0.428 SDK` 设为 `net8.0` / `net8.0-windows`，升级 `.NET 10 SDK` 后改一行即可全仓切换）。
- **测试运行**：`tests/Core.Tests` 使用 xUnit v3 进程内运行器，直接通过 `dotnet run --project tests/Core.Tests/Apap.Core.Tests.csproj` 执行，避免 `testhost` 跨进程权限冲突。

## 4. 仓库隔离与 Star 保留发布规范

- 日常开发全部在独立本地仓库 `D:\Code\APAP-Private\apap-next` 进行；现役 Python 生产版（`v91` 与 `_pub_sync`）保持只读维护，互不污染。
- 当 C# 平台达到可替代生产版本（WP4/WP5 完成并通过实机验收）时，在原 GitHub 仓库 `xeKapw/AzurPromilia-AutoPilot` 执行以下切换以 100% 保留原有 Star、Fork、Issue 与仓库 URL：
  1. 将原 Python 主线打标签并归档到 `legacy-v1` 分支；
  2. 将 `apap-next` 作为新 `v2` / `main` 推送至原仓库并发布 v2.0 Release。
