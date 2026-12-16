# APAP-NEXT 开发进度账本

> 基线规范见 `docs/INCEPTION_REPORT.md`，工程护栏见 `docs/ARCHITECTURE.md`。本账本严格区分“已接入运行时主链路”与“仅离线算法就绪”，杜绝纸面完工。

## 已接入运行时主链路

- **捕获、输入与急停**：`WindowCapturer`（WGC 首选 / DXGI / PrintWindow / BitBlt）、`InputSender`（前景自动切窗 + 硬件扫描码 `SendInput` / 后台消息）、`PanicAndKeyWatchdog`（独立消息泵线程 `WH_KEYBOARD_LL` 低级钩子 + `RegisterHotKey` + `GetAsyncKeyState` 三层 F12 急停与失焦全键释放，待实机复验）。
- **页面识别与多语种配置**：`TemplateCatalog`（大画面走原生 `OpenCvVision.MatchTemplate`）、`LocalOcrReader`（600ms 节流）、`OcrLexicon`（默认 `zh-CN`）、`UiTextCatalog`（集中 i18n 文案）、`ScreenClassifier`、`ScreenGraph`。
- **多插件顺序队列与动态参数**：`TaskQueue`（顺序编排、启停开关、仅在单任务连续崩溃达阈值时跳过继续队列、切换时成对松键与历史落库）已接入 `DesktopHost` 主循环；`PluginMetadata.ConfigSchema` 已在工作台动态渲染并持久化生效（巡航到达半径/最大圈数、日常邮件与每日目标开关）。
- **巡航与战斗中断运行时闭环**：`DesktopHost` 已接入 `RunEpochGuard`、`FrameStabilityGate`、`CombatSignals` + `CombatInterruptState` + `CombatPolicy`、`SproutValleyTerrainMap`、`MinimapPoseTracker`；`SproutValleyPatrolPlugin` 已接入 `RouteTracker` + `MinimapSteering`；工作台 2D 地图已对齐 `[-1100, +1100]` 世界坐标双向投影，支持航点点选拖拽、单点删除、`ActionTag` 编辑、地形可行走实时校验预警与 `GridAStar` + 避障路径拉直自动规划。
- **轻量工坊与安全校验**：`WorkshopCatalog` 已接入工作台（ZIP 导入导出、三层目录隔离、本地覆盖优先的路线一键启用、可执行载荷拦截、路径穿越与同前缀目录校验）。
- **便携打包**：`tools/package.ps1` 输出独立桌面发布包与版本清单。

## 仅离线算法就绪（尚未接入实机主循环 / 待补实机素材）

- **页面模板素材**：详见 `docs/TEMPLATE_CHECKLIST.md`（当前 4 个基础图标已就位，6 个待采集）。
- **实机巡航与 F12 现场复验**：已移植 APAP v91 方案 F（`PhaseCorrelateLocalizer`：频域 FFT 相位相关 + 环形余弦窗 + SIFT 局部走廊兜底 + 小地图中心箭头朝向估计）并接入 `DesktopHost` 主循环与 2D 实时位置显示，待在游戏内完成巡航闭环与 F12 急停现场验收。
- **扩展算法模块**：`OnnxClassifier`（待接入训练权重）、`MultiLayerAStar` + `SproutValleyElevationMap`（待接入三维飞行控制）、`KiboDiscoveryTracker`（待接入目标检测输出）。

## 离线纯算法测试（C5）

- `tests/Core.Tests` 共 49 项纯算法测试全量通过，零 Mock 窗口与假输入驱动。
