# 奇波发现离线复核

在仓库根目录运行，使用 Windows x64 和 .NET 10。工具只读本地图片，按帧输出 JSONL。它不会连接游戏窗口、发送输入或向巡航数据库写入发现。唯一写入模式为显式指定的 `--calibrate`。

## 快速检查

```powershell
dotnet run --project tools/DiscoveryCheck -c Release -- --self-test
```

此命令不需要截图、底图或标定文件。覆盖同帧重复、缺少世界标识、近场换算、相邻目标、同位置不同类型、观察过期、静止贴边和多视角交会。另含原地复核、失去画面、同帧多目标、重复停车和错用同一小地图的回归。

## 回放本机截图

```powershell
$models = Join-Path $env:LOCALAPPDATA 'APAP-NEXT/models'
dotnet run --project tools/DiscoveryCheck -c Release -- --models $models --input D:/frames/run01 --map D:/maps/atlas.png --map-id felis
dotnet run --project tools/DiscoveryCheck -c Release -- --models $models --input D:/frames/mini --crop --diameter 184
dotnet run --project tools/DiscoveryCheck -c Release -- --models $models --input D:/frames/run01 --map D:/maps/atlas.png --review --interval-ms 400
dotnet run --project tools/DiscoveryCheck -c Release -- --models $models --archive D:/frames/review01
```

- `--input` 接受图片、文件夹或 `-`。文件夹按名称排序且不递归。使用 `-` 时从标准输入逐行读取文件名。每组连续帧放在同一文件夹，切换文件夹会清空轨迹。回放默认帧间隔 250 毫秒，可用 `--interval-ms` 指定。这里的间隔用于测试时间窗口，并非原始帧采集时间。
- 加入 `--review` 复现实机的三秒特殊奇波复核。首次发现候选后等待刹车稳定，在 400 至 3000 毫秒内至少两张间隔 150 毫秒的有效画面必须分别有小地图和世界标识。复核时移动超过 3 米不会确认，画面中断超过 1100 毫秒时重启观察。检查 `review` 的 Started、Passed 或 Rejected。缺少 `--review` 时只检验图标与几何定位。
- 整帧模式按简体中文 HUD 识别页面和小地图，跳过遮挡、战斗和未知页面。默认规则目录为 `content/games/azur-promilia/visual`，可用 `--visual` 修改。可省略 `--map` 仅检测图标。传入底图时应与截图所在地图一致，`--map-id` 只用于标记输出。
- 默认底图规格为 8192 × 8192，`--meters-per-pixel` 默认为 0.256348。北朝上小地图归一到直径 184 像素，`--mini-meters-per-pixel` 默认为 0.5845。输出位置按底图左上角为原点，向右为正 X，向下为正 Y，单位为米。
- 小地图裁片用 `--crop`，需居中。完整 220 × 220 带边裁片用 `--diameter 184`。只有裁片时无法确认画面内独立的世界标识，所有 `inWorld` 均为假，`fixes` 为空。

每行的 `player` 是底图定位结果。`hits` 列出小地图候选，`dx` 和 `dy` 是相对圆心的归一像素偏移，`score` 是匹配分数，`inWorld` 表示同类世界图标数量足以独立印证。一次出现两个同类候选却只找到一个世界图标时，两者暂不确认。两类标识分别为 `discovery.egg` 和 `discovery.special`。

`fixes` 是达到确认条件后的坐标和后续质量提升，条数不能当作独立目标数量。至少两帧同时具备世界和小地图证据，且同一目标轨迹在地图上相容，才会输出坐标。小地图边缘图标只给方向，需等目标进入内圈，或积累至少五帧、具备足够视差且误差可控的观测。飞行时世界标识的斜距不参与地面距离换算。闪光、重叠或静止贴边会导致暂时无结果。实机巡航按本地自然日、地图、类型先分组再分页。4 米内优先采用证据较强的坐标，同帧分别可见的目标独立。4 至 8 米之间的特殊奇波只在同一趟巡航中前后两段近场轨迹有连续证据时合并。不进行链式扩张。原始记录和手动标记保留。

## 巡航留图

每次巡航在数据目录的 `minimap-review/日期/运行号-随机标识` 下保存首帧、每累计移动指定距离后的原尺寸 PNG，以及原地复核期间的连续小地图。默认间隔 50 米，传送和重新定位不累计跨越距离。每组最多 512 张或 96 MiB PNG，以先到者为准。程序不清除往日文件。

`frames.jsonl` 逐帧记录实际位置、时间、地图、哈希、小地图命中及当时的世界标识结果。它仅保留世界标识的现场判定，不包含完整游戏截图。结束时重新读取截图，校验 SHA-256，核对同种图标在两像素以内的对应关系，写入 `review.json`。只有已有现场双证据的目标可以优化位置，特殊奇波还要通过三秒复核。小地图单独命中不会生成新发现。

`--archive` 指向包含 `frames.jsonl` 的一组留图目录，可只读复核。每行给出原图校验状态 `valid`、实时图标数 `live`、重检图标数 `detected` 及有合格现场证据的匹配数 `matched`。缺失或变动的原图不会提供匹配。

## 生成本地标定文件

应用读取 `<模型目录>/discovery/profile-v1.bin`，未安装时仅关闭自动发现。仓库不包含私人截图、标定清单或标定文件。可使用有权使用的截图自行生成。标定文件保存了图标区域颜色特征，也应与截图一同留在本机。

准备 UTF-8 JSON 对象，四个键分别对应下表，每个值为 3 至 256 项样本的数组。每个样本形如 `{"file":"samples/01.png","x":112,"y":91}`。路径相对清单或使用绝对路径，坐标为原图从零开始的图标中心。请选取不同背景、无重叠、无闪光且中心对齐的样本，避开图标下方的距离数字。将回放验证集与标定集分开。

| 键 | 图标位置 | 基准尺寸 | 窗口宽高 |
| --- | --- | --- | --- |
| `egg` | 小地图奇波蛋 | 小地图直径 184 像素 | 19 × 23 |
| `special` | 小地图特殊奇波 | 小地图直径 184 像素 | 21 × 23 |
| `worldEgg` | 画面中奇波蛋标识 | 画面高 1080，普通尺寸 | 24 × 30 |
| `worldSpecial` | 画面中特殊奇波标识 | 画面高 1080，普通尺寸 | 29 × 31 |

```powershell
dotnet run --project tools/DiscoveryCheck -c Release -- --calibrate D:/samples/manifest.json --models D:/samples/models
dotnet run --project tools/DiscoveryCheck -c Release -- --input D:/frames/run01 --models D:/samples/models --map D:/maps/atlas.png
```

标定按像素取各通道中位数，生成 7625 字节的文件。目标已存在时拒绝覆盖。建议先在单独的模型目录回放核验，再将通过验证的 `discovery` 文件夹放入实际模型目录。默认目录为 `%LOCALAPPDATA%/APAP-NEXT/models`。
