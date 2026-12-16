# 许可证适用范围

APAP-Next 沿用上游 Autopilot-AzurPromilia（APAP）的代码许可协议：**GNU Affero General Public License version 3 only**（SPDX：`AGPL-3.0-only`），完整英文正文见 [LICENSE](LICENSE)。

## 适用 AGPL-3.0-only 的范围
- 本项目自研及维护的 C#、TypeScript、React、XAML、构建脚本与离线转换脚本。
- 既有的版权、上游归属及许可证声明必须保留。

## 不因代码协议自动获得授权的内容
- 第三方依赖库（例如 Microsoft.Web.WebView2、React、Vite、以及后续引入的 OpenCvSharp、ONNX Runtime、RapidOCR 等）适用各自原许可证，统一登记于 [docs/THIRD_PARTY.md](docs/THIRD_PARTY.md)。
- 游戏地图、点位资料、截图、UI 模板、OCR 字典与预训练模型权重保持独立权利边界，不因代码采用 AGPL-3.0-only 而自动获授权。
- 运行期个人数据（`data/` 下的本机配置、日志、截图、SQLite 数据库、凭据）严禁提交至 Git 仓库或随发布包分发。
