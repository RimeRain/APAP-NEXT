# APAP-NEXT 开发与协作指南

> 适用于本仓库的所有 AI 编码助手与协作者。改动前请先阅读 `docs/INCEPTION_REPORT.md`、`docs/ARCHITECTURE.md` 与 `docs/ROADMAP.md`。

## 四层单向依赖

- `src/Core`：平台通用原语与纯算法（帧槽、Screen Graph、恢复阶梯、排他文本匹配、集中文案、多语种 OCR 词典、轻量工坊），零游戏专有名词、零 Win32、零 UI 依赖。
- `src/Windows`：全仓库唯一允许调用 Win32 / DXGI / WGC / SendInput / PostMessage / 热键钩子的边界层。
- `src/Games/AzurPromilia`：单一游戏的共享 HUD、Screen 定义、大小地图定位、地形/高程与战斗信号。
- `src/Plugins/*`：独立业务插件，仅依赖 `Core` 与对应 `Games/*` 公开接口；插件间禁止互引或私调 Win32。
- `src/Desktop` 与 `web`：WPF + WebView2 + React/TS/Vite 工作台、配置与 SQLite 历史，不含自动化控制循环。

## C1–C10 一票否决红线

1. **C1 画面即唯一事实**：绝不依赖 `SendInput` / `PostMessage` 的返回值、回执、超时或异常中止任务或取消恢复。
2. **C2 韧性恢复、禁止全局熔断**：不设全局恢复次数上限，按独立卡点逐级升级恢复，有进展即清零。
3. **C3 禁止过度抽象**：同类能力未出现 2 个及以上真实实现前，禁止预写单实现 `I*` 接口或 `Manager`/`Service`/`Factory`/`Helper` 胶水层。
4. **C4 减法优先**：直接删除过时代码，禁止保留 `*_v2`/`Legacy*` 副本。
5. **C5 纯算法单测、严禁 Mock 剧场**：`tests/Core.Tests` 只测纯算法与数学逻辑，严禁 Mock 窗口、假输入或模拟任务循环。
6. **C6 热路径零阻塞 I/O**：抓图、识别与控制热路径禁止同步写盘或全量 JSON 序列化；诊断默认关闭，仅内存环形缓冲并支持按需导出。
7. **C7 独立急停与持键释放**：急停热键与持键看门狗运行在独立高优先级线程，任何退出/失焦路径成对释放全部持键。
8. **C8 零环境白名单拦截**：禁止写死分辨率、DPI、显卡或系统版本硬性白名单拦截启动。
9. **C9 集中文案与去免责**：所有用户可见文本集中统一配置（支持 i18n），保持自然简洁、去 AI 味，严禁防御性免责声明或风险推诿措辞。
10. **C10 多语种资产与 OCR 扩展**：图色模板与 OCR 目标文本按语种隔离与寻址，首版默认 `zh-CN`，保留多语种平滑扩展能力。

## 构建与验证

```powershell
dotnet build ApapNext.sln
dotnet run --project tests/Core.Tests/Apap.Core.Tests.csproj --no-build
```
