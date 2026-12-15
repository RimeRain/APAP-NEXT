# APAP-NEXT 开发进度账本

> 基线规范见 `docs/INCEPTION_REPORT.md`，工程护栏见 `docs/ARCHITECTURE.md`。

## 已完成里程碑

- **WP0（仓库与四层解耦底座）**：独立仓库、`Directory.Build.props`、`src/Core` / `src/Windows` / `src/Games/AzurPromilia` / `src/Plugins/*` / `src/Desktop` / `web` 四层单向依赖建立完成。
- **WP1（采集、输入与独立急停）**：`WindowCapturer`（DXGI Desktop Duplication -> PrintWindow -> BitBlt）、`InputSender`（前台 `SendInput` + 后台消息通道）、`PanicAndKeyWatchdog`（独立高优先级线程 F12 急停与失焦/退出配对释放）。
- **WP2（视觉识别与 Screen Graph）**：`TemplateCatalog`、`OpenCvVision`（模板匹配与消歧、SIFT+RANSAC 大地图配准）、`OnnxClassifier`、`LocalOcrReader`、`ExclusiveTextMatcher`、`ScreenGraph`（有向多重图 + Dijkstra + 失败降权）、`RecoveryLadder`（四级按卡点升级、无全局熔断）。
- **WP3（定位、寻路与高程净空）**：`SproutValleyMapProjection`、`SproutValleyTerrainMap`（2200x2200 原始索引地形解码）、`SproutValleyElevationMap`（256x256 高程双线性插值与飞行净空判定）、`GridAStar`、`MultiLayerAStar`、`MinimapSteering`、`RouteTracker`（连续路段投影、分支保护、动作点防越过、避障路径拉直与短距脉冲）、`MinimapPoseTracker`（环形掩码、跳变抑制、搜索窗递进与大地图重定位触发）、`CombatInterruptState`。
- **WP4（插件与轻量工坊）**：`SproutValleyPatrolPlugin`、`DailyClaimPlugin`（零互引）；`WorkshopCatalog`（声明式清单、可执行载荷拦截、内置/订阅/本地覆盖三层目录隔离、ZIP 导入导出）。
- **WP5（桌面工作台、集中文案与打包）**：WPF + WebView2（软件渲染兼容与虚拟主机映射）、React/TS/Vite 三页签工作台、SQLite 运行历史、黑匣子按需导出、`tools/package.ps1` 便携发布脚本。
- **C9 / C10 合规改造**：前后端用户可见文案集中 i18n 管理（去 AI 味、零免责措辞）；图色模板与 OCR 词典支持多语种扩展（首版默认 `zh-CN`）。
- **纯算法测试（C5）**：39 项离线纯算法单元测试全量通过，零 Mock 窗口或假输入驱动。

- **扩展能力算法就绪**：新增自动战斗优先级抢占决策（`CombatPolicy`）与特殊奇波/奇波蛋同帧方位测距投影、空间去重与单调确认跟踪器（`KiboDiscoveryTracker`）。

## 后续待推进

1. 实机运行采集与识别参数联调（依赖真实游戏窗口）。
2. 三维空地联合寻路、自动战斗与特殊奇波扩展工作包接入。
