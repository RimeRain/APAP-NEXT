# 第三方登记

| 直接依赖 | 初始版本 | 用途 | 许可依据 |
| --- | --- | --- | --- |
| Microsoft.Web.WebView2 | 1.0.3124.44 | 桌面嵌入 | [NuGet 包](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.3124.44) 内 LICENSE.txt、NOTICE.txt |
| react、react-dom | 19.3.1 | UI | MIT |
| @types/react、@types/react-dom | 19.3.4、19.3.0 | 类型检查 | MIT |
| typescript | 5.9.3 | 类型检查 | Apache-2.0 |
| vite | 8.4.4 | 开发与构建 | MIT |
| OpenCvSharp4、OpenCvSharp4.runtime.win | 4.13.0.20260627 | Core OCR、Games 视觉、Desktop 和 LiveProbe Windows 原生运行库 | [上游](https://github.com/shimat/opencvsharp) Apache-2.0；原生包附带组件声明待核对 |
| Microsoft.ML.OnnxRuntime | 1.23.2 | CPU 箭头回归和 ROI OCR | [上游](https://github.com/microsoft/onnxruntime) MIT，发布时核对 ThirdPartyNotices |
| Microsoft.Data.Sqlite | 10.0.16 | 本地 SQLite 任务、奇波发现与每日宝箱截图索引（传递依赖 `Microsoft.Data.Sqlite.Core` 10.0.16、`SQLitePCLRaw.*` 2.1.14） | MIT；`SQLitePCLRaw.*` 为 Apache-2.0 |
| onnx、numpy、opencv-python-headless | 1.23.2、2.5.5、5.1.0.95 | 仅本地模型转换与比对 | Apache-2.0、BSD-3-Clause、MIT 封装（OpenCV 组件另计），不随应用分发 |

旧版箭头模型 `models/arrow_cnn.npz`（SHA-256 `9841413a3fc1f7680d89f9c8e03167208ff7718596095864c7828b258968503e`）可通过 `tools/export_arrow.py` 离线转换为本地 `arrow.onnx`（SHA-256 `f39acbe537fa038e8ce2290e894c816446e6a79f69eb60eba5c09f79b60149e9`）。权利人及再分发许可未核实，原件和派生权重均不入库、不随包分发。

完整 npm 依赖、来源与校验值见 [锁文件](../web/package-lock.json)。WebView2 Runtime 由本机提供。当前仓库未纳入旧项目模型、地图或游戏模板；分发前需按实际交付内容核对并随附第三方声明。

新增资产登记字段：名称、版本、来源链接、权利人、许可及分发条件、校验值、仓库路径、声明路径。

## M1 本地只读资产

以下均为本地只读原件，不转换、不复制入库或随包发布；权利人和再分发许可待核，加载时按 SHA-256 核对。

| 文件 | SHA-256 |
| --- | --- |
| `assets/map/felis.png` | `BF973028BF21F8E4D41AB2A07E7F7B9D8E6A35918CAE8FD6D8144FDEEBC8FB40` |
| `assets/map/sprout_valley.png` | `726A0463FA42C393A283305D230FEA4C118DA66D0D9E898C2E5349A3E8CA2F4D` |
| `assets/map/z_cal_pins_felis.json` | `984017E3AE2C898CD4362D1243FDC171CA37B8CAB8017A39FCF09603A8516DBE` |
| `assets/map/z_cal_pins_sprout_valley.json` | `FBBDA162447194CD532219CAF74A2D30E66CAA60C60CDB7A9F4DC6ACD5F70697` |
| `local-ocr/det/det.onnx` | `D7FE3EA74652890722C0F4D02458B7261D9F5AE6C92904D05707C9EB155C7924` |
| `local-ocr/rec/rec.onnx` | `BF66820F48FA99F779974C4DF78E5274A9D8E0458C4137E8C5357E40E2C3FAF2` |
| `local-ocr/ppocrv5_dict.txt` | `1EA29636956177E400AF712D9782E7693F3FB25F98617BED10479D2965A836FD` |

## M4 本地只读资产

以下为上游 APAP `assets/map/` 目录对应原件的 SHA-256 校验值。两个 NPZ 用于 `tools/export_legacy_models.py` 离线转换，PNG 用于锁定准星识别。原件及转换产物均不入库、不分发。

| 文件 | SHA-256 |
| --- | --- |
| `special_kibo_cnn.npz` | `E20120E3E0FF9B17C87CD061E6FBDC5FE9FA888E685673AC4DCE2F9636D1DB2C` |
| `world_buoy_cnn.npz` | `AAD0F8B21C1412010EFE38AE38A8D6E9F2455EAF7FEAA9A8A97CE4702D6D86D2` |
| `lockon_star_tpl.png` | `042679B4B383BD63F8E24640FB5BC30734637DED54AE867FDF6A33547DE66893` |

### 本机蛋巢穴目录（不分发）

对应上游固定点位快照（Promilia Wiki 快照 0.3.0，schema 1），只读用作巢穴候选，非完整刷新点清单。授权未核实，源文件、转换结果均不进仓库、不随包分发。在仓库根目录执行：

```powershell
python tools/import_egg_sites.py "<旧版资产目录>/assets/map/fixed_sites"
```

输出到 `%LOCALAPPDATA%/APAP-Next/data/maps/egg-sites-v1-{map}.json`。校验所有点 `x=u-4096`、`y=4096-v`，允许误差 ≤0.11 世界单位，ID 唯一。

| 地图 | 数量 | 源 SHA-256 | 转换后 SHA-256 |
|---|---:|---|---|
| felis | 47 | `38560d9f658f8a5b7815d765c99cd30df42d45cbc7b112c6d32f308e2c330952` | `12453cc1526c411bd852f1a29f83fe3e3ffbc0f91f540521ecc00cda015618f1` |
| sprout_valley | 51 | `c9d3dc90231d37e7d09dd22ac3fe85bc49c162f300d812ebfc90eec7d419e9c8` | `762b4e91dfedf07cdf966d9afab58ddd895fb96d2eec9051ca9d01e30a735f87` |

## 巡航目录与地形数据

以下输入文件仅供本地验证，未取得再分发许可，原始文件、转换产物和地图均不随仓库或程序包分发。在仓库根目录运行：

```powershell
python -X utf8 tools/import_patrol_map.py "<旧版资产目录>/assets/map"
```

脚本核验 SHA-256、投影、点数、ID 和网格，写入 `%LOCALAPPDATA%/APAP-Next/data/maps/patrol-v1-{map}.json`。已有文件不同则停止，运行时再次核验产物摘要。

| 输入 | SHA-256 |
|---|---|
| `fixed_sites/felis.json` | `38560d9f658f8a5b7815d765c99cd30df42d45cbc7b112c6d32f308e2c330952` |
| `fixed_sites/sprout_valley.json` | `c9d3dc90231d37e7d09dd22ac3fe85bc49c162f300d812ebfc90eec7d419e9c8` |
| `official_tables/terrain_heightmaps.json` | `c7f6be0496f005946780a2cf0fee865ed3ad8328a363925730379cc332d011d2` |
| `official_tables/map_scale_and_tp.json` | `e1bedcda977968e93584c95187f95231579e74d826c9345a1d4d611dedf45310` |

| 地图 | 蛋 | 栖息点 | Boss | 产物 SHA-256 |
|---|---:|---:|---:|---|
| felis | 47 | 1289 | 12 | `b1fe00f0c77c181d828b1f67197ada8886f407c79c267329cf35f48a1092bc50` |
| sprout_valley | 51 | 703 | 15 | `d63757fc95d308cb7eda6f2f142bf40295899c191b2813b6c2200eb10e9170ba` |
