# APAP-NEXT 开发进度账本

> 基线规范见 `docs/INCEPTION_REPORT.md`，工程护栏见 `docs/ARCHITECTURE.md`。本账本严格区分“已接入运行时主链路”与“仅离线算法就绪”，杜绝纸面完工。

## 已接入运行时主链路

- **捕获、输入与急停**：`WindowCapturer`（DXGI / PrintWindow / BitBlt）、`InputSender`（前景自动切窗 + 硬件扫描码 `SendInput` / 后台消息）、`PanicAndKeyWatchdog`（独立线程 F12 急停与失焦释放）。
- **页面识别与多语种配置**：`TemplateCatalog`（大画面走原生 `OpenCvVision.MatchTemplate`）、`LocalOcrReader`（600ms 节流）、`OcrLexicon`（默认 `zh-CN`）、`UiTextCatalog`（集中 i18n 文案）、`ScreenClassifier`、`ScreenGraph`。
- **巡航与战斗中断运行时闭环**：`DesktopHost` 已接入 `RunEpochGuard`、`FrameStabilityGate`、`CombatSignals` + `CombatInterruptState` + `CombatPolicy`、`SproutValleyTerrainMap`、`MinimapPoseTracker`；`SproutValleyPatrolPlugin` 已接入 `RouteTracker` + `MinimapSteering`；工作台地图已对齐 `[-1100, +1100]` 世界坐标双向投影，并接入 `GridAStar` + 避障路径拉直自动规划。
- **轻量工坊与安全校验**：`WorkshopCatalog` 已接入工作台（ZIP 导入导出、三层目录隔离、本地覆盖优先的路线一键启用、可执行载荷拦截、路径穿越与同前缀目录校验）。
- **便携打包**：`tools/package.ps1` 输出独立桌面发布包与版本清单。

## 仅离线算法就绪（尚未接入实机主循环 / 待补实机素材）

- **页面模板素材**：详见 `docs/TEMPLATE_CHECKLIST.md`（当前 4 个基础图标已就位，6 个待采集）。
- **小地图真实视觉定位与大地图 SIFT 配准**：`OpenCvVision.RegisterSubMap` 已完成算法单测，运行时当前以航位推算 + 地形可行走约束推进，待接入大地图完整参考底图做实机重定位。
- **扩展算法模块**：`OnnxClassifier`（待接入训练权重）、`MultiLayerAStar` + `SproutValleyElevationMap`（待接入三维飞行控制）、`KiboDiscoveryTracker`（待接入目标检测输出）。

## 离线纯算法测试（C5）

- `tests/Core.Tests` 共 42 项纯算法测试全量通过，零 Mock 窗口与假输入驱动。
