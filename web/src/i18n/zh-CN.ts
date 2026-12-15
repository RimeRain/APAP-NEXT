export const zhCN = {
  appTitle: 'APAP-NEXT 工作台',
  tabs: {
    run: '运行面板',
    map: '二维地图与路线',
    workshop: '轻量工坊'
  },
  status: {
    label: '状态',
    capture: '捕获',
    frame: '帧',
    templates: '模板',
    ocr: 'OCR',
    ready: '就绪',
    notReady: '未就绪',
    idle: 'Idle',
    blackboxOn: '黑匣子: 开',
    blackboxOff: '黑匣子: 关',
    exportDiagnostics: '导出诊断',
    panicStop: '急停 (F12)'
  },
  run: {
    startPlugin: '启动插件',
    recentHistory: '最近运行历史 (SQLite)',
    noHistory: '暂无记录',
    settingsTitle: '运行配置',
    windowTitle: '目标窗口标题',
    targetFps: '目标帧率',
    backgroundInput: '后台窗口消息输入',
    clientLocale: '游戏客户端语种',
    uiLocale: '界面语种',
    saveConfig: '保存配置'
  },
  map: {
    title: '新芽山谷 (Sprout Valley) 二维底图与路线编辑器',
    hintPrefix: '左键点击画布追加航点（当前',
    hintUnit: '个',
    unsaved: ' · 未保存',
    hintSuffix: '）',
    undoLast: '撤销末点',
    resetDefault: '重置默认',
    planRoute: '自动避障规划',
    saveRoute: '保存路线'
  },
  workshop: {
    title: '轻量工坊资产包管理',
    importZip: '导入本地 ZIP',
    colName: '名称',
    colVersion: '版本',
    colSource: '来源',
    colDigest: '摘要',
    colIsolation: '本地隔离',
    colActions: '操作',
    overrideEnabled: '已启用本地覆盖副本',
    readOnlyBaseline: '只读基线',
    builtinPackName: '芽芽谷基础巡航包',
    createOverride: '创建本地覆盖',
    revertOverride: '还原基线',
    activatePack: '启用路线',
    activePack: '已启用',
    exportZip: '导出 ZIP'
  }
} as const;

export type UiStrings = typeof zhCN;
