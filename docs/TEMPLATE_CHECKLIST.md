# 图色模板采集清单

> 统一按 **1080p 无边框/窗口化、默认 UI 缩放** 裁剪为紧贴目标边缘的 PNG（尽量避开动态背景）。
> 遵循 C10 多语种规范：纯图形图标放 `assets/templates/`（跨语种共享），带文字的按钮/标题放 `assets/templates/zh-CN/`（首版默认简中，其他语种按目录扩展）。

| 模板 ID | 所属页面 | 存放目录 | 截图裁剪目标 | 优先级 | 当前状态 |
| :--- | :--- | :--- | :--- | :---: | :---: |
| `char_button` | 世界页 (`World`) | `assets/templates/` | 右上角角色图标按钮 | 必需 | 已有 |
| `f_break_1080p` | 世界页 (`World`) | `assets/templates/` | 交互按键 `F` 提示图标 | 必需 | 已有 |
| `lockon_star` | 世界页 (`World`) | `assets/templates/` | 锁定星标图标 | 必需 | 已有 |
| `esc_menu_close_x` | 主菜单 (`MainMenu`) | `assets/templates/` | 主菜单右上角关闭 `×` 图标 | 必需 | 已有 |
| `screen_bigmap` | 大地图 (`BigMap`) | `assets/templates/` | 大地图界面固定角落图标（缩放条或返回键） | 必需 | 待采集 |
| `screen_mail` | 邮件页 (`Mail`) | `assets/templates/zh-CN/` | 邮件页顶部标题或左侧信封高亮图标 | 必需 | 待采集 |
| `screen_daily` | 日常页 (`DailyTasks`) | `assets/templates/zh-CN/` | 日常活跃度页标题或活跃度进度条图标 | 必需 | 待采集 |
| `popup_close` | 阻断弹窗 (`Popup`) | `assets/templates/` | 通用弹窗关闭 `×` 或右下角确认按钮 | 必需 | 待采集 |
| `btn_claim_all` | 邮件/日常领取 | `assets/templates/zh-CN/` | “一键领取”可点击状态按钮（命中后直接点击中心点） | 建议 | 待采集 |
| `bigmap_teleport_btn` | 大地图传送 | `assets/templates/zh-CN/` | 选中传送点后右下角“传送”按钮 | 建议 | 待采集 |

## 采集说明

1. 文件名与上表“模板 ID”保持一致（例如 `screen_bigmap.png`、`btn_claim_all.png`），放入对应目录后启动即自动加载。
2. 如需指定归一化 ROI 或自定义阈值，可在 `assets/templates/templates.json` 或 `assets/templates/zh-CN/templates.json` 中补充条目。
