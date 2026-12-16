import { useEffect, useRef, useState } from 'react';
import { getUiStrings } from './i18n';

interface PluginConfigField { Key: string; Label: string; FieldType: string; DefaultValue: string; Options?: string[]; }
interface PluginMeta { Id: string; DisplayName: string; Version: string; Description: string; ConfigSchema?: PluginConfigField[]; }
interface HistoryRow { Id: number; PluginId: string; StartedUtc: string; Outcome: string; }
interface Waypoint { X: number; Y: number; ActionTag?: string; }
interface WaypointTerrainCheck { Index: number; Walkable: boolean; Surface: string; }
interface TaskQueueItem { PluginId: string; Enabled: boolean; }
interface TaskQueueSnapshot {
  Active: boolean;
  ActiveIndex: number;
  CurrentPluginId?: string;
  CompletedCount: number;
  SkippedCount: number;
  ConsecutiveCrashes: number;
  CrashSkipThreshold: number;
  IsFinished: boolean;
  Items: TaskQueueItem[];
}
interface WorkshopPack { Id: string; Name: string; Version: string; Source: string; Digest: string; HasLocalOverride: boolean; }
interface AppConfigModel { WindowTitle: string; TargetFps: number; PanicVirtualKey: number; BackgroundInput: boolean; DiagnosticsEnabled: boolean; SelectedPluginId: string; TemplatesDir: string; ClientLocale: string; UiLocale: string; }
interface HostStatus {
  state: string;
  activePluginId?: string;
  frameSequence: number;
  captureBackend?: string;
  currentScreen?: string;
  lastIntent?: string;
  loadedTemplates?: number;
  ocrReady?: boolean;
  localizationReady?: boolean;
  localizationBackend?: string;
  localizationResponse?: number;
  playerX?: number;
  playerY?: number;
  playerHeadingDeg?: number;
  panicHookActive?: boolean;
  isElevated?: boolean;
  panicTriggerCount?: number;
  liveTrail?: Waypoint[];
  uiLocale?: string;
  clientLocale?: string;
  diagnosticsEnabled: boolean;
  plugins: PluginMeta[];
  pluginSettings?: Record<string, Record<string, string>>;
  queue?: TaskQueueSnapshot;
  history: HistoryRow[];
  waypoints?: Waypoint[];
  waypointValidation?: WaypointTerrainCheck[];
  activeWorkshopPackId?: string;
  workshopPacks?: WorkshopPack[];
  config?: AppConfigModel;
}

declare global {
  interface Window {
    chrome?: { webview?: { postMessage: (msg: string) => void; addEventListener: (ev: string, cb: (e: { data: unknown }) => void) => void; removeEventListener?: (ev: string, cb: (e: { data: unknown }) => void) => void } };
  }
}

type NavPage = 'patrol' | 'workshop' | 'settings';

const WORLD_HALF = 4096;
const WORLD_SPAN = 8192;
const worldToNorm = (wx: number, wy: number) => ({ nx: (wx + WORLD_HALF) / WORLD_SPAN, ny: (WORLD_HALF - wy) / WORLD_SPAN });
const normToWorld = (nx: number, ny: number) => ({ x: Math.round(nx * WORLD_SPAN - WORLD_HALF), y: Math.round(WORLD_HALF - ny * WORLD_SPAN) });
const DEFAULT_WAYPOINTS: Waypoint[] = [
  { X: -120, Y: 40, ActionTag: 'pass' },
  { X: -40, Y: 95, ActionTag: 'pass' },
  { X: 45, Y: 60, ActionTag: 'pass' },
  { X: -20, Y: -35, ActionTag: 'pass' }
];

const btnBase: React.CSSProperties = {
  background: '#27272a',
  color: '#e4e4e7',
  border: '1px solid rgba(255,255,255,0.08)',
  borderRadius: 6,
  padding: '5px 10px',
  fontSize: 12,
  cursor: 'pointer'
};

const inputStyle: React.CSSProperties = {
  background: '#111113',
  color: '#f4f4f5',
  border: '1px solid rgba(255,255,255,0.12)',
  borderRadius: 6,
  padding: '5px 8px',
  fontSize: 12
};

export function App() {
  const [page, setPage] = useState<NavPage>('patrol');
  const [status, setStatus] = useState<HostStatus>({
    state: 'Idle',
    frameSequence: 0,
    captureBackend: 'Idle',
    loadedTemplates: 0,
    ocrReady: false,
    uiLocale: 'zh-CN',
    diagnosticsEnabled: false,
    plugins: [],
    history: [],
    waypoints: DEFAULT_WAYPOINTS,
    waypointValidation: [],
    workshopPacks: []
  });
  const [routeDraft, setRouteDraft] = useState<Waypoint[]>(DEFAULT_WAYPOINTS);
  const [routeDirty, setRouteDirty] = useState(false);
  const [editMap, setEditMap] = useState(false);
  const [selectedWp, setSelectedWp] = useState<number | null>(null);
  const [draggingWp, setDraggingWp] = useState<number | null>(null);
  const [panning, setPanning] = useState<{ startX: number; startY: number; origX: number; origY: number } | null>(null);
  const [view, setView] = useState<{ zoom: number; cx: number; cy: number }>({ zoom: 3.2, cx: 0.46, cy: 0.27 });
  const [cfgDraft, setCfgDraft] = useState<AppConfigModel | null>(null);
  const [pluginDrafts, setPluginDrafts] = useState<Record<string, Record<string, string>>>({});
  const [queueDraft, setQueueDraft] = useState<TaskQueueItem[]>([]);
  const queueDirtyRef = useRef(false);
  const routeDirtyRef = useRef(false);
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const mapWrapRef = useRef<HTMLDivElement | null>(null);
  const mapImgRef = useRef<HTMLImageElement | null>(null);
  const didAutoFocusRef = useRef(false);

  const t = getUiStrings(status.uiLocale);
  const isRunning = status.state === 'Running';

  const send = (payload: Record<string, unknown>) => {
    window.chrome?.webview?.postMessage(JSON.stringify(payload));
  };

  const focusOnRoute = (wps: Waypoint[]) => {
    if (!wps || wps.length === 0) {
      setView({ zoom: 1, cx: 0.5, cy: 0.5 });
      return;
    }
    let minX = Infinity, maxX = -Infinity, minY = Infinity, maxY = -Infinity;
    for (const wp of wps) {
      const n = worldToNorm(wp.X, wp.Y);
      if (n.nx < minX) minX = n.nx;
      if (n.nx > maxX) maxX = n.nx;
      if (n.ny < minY) minY = n.ny;
      if (n.ny > maxY) maxY = n.ny;
    }
    const span = Math.max(maxX - minX, maxY - minY, 0.08);
    const zoom = Math.min(8, Math.max(1.2, 0.55 / span));
    setView({ zoom, cx: (minX + maxX) / 2, cy: (minY + maxY) / 2 });
  };

  useEffect(() => {
    const handler = (e: { data: unknown }) => {
      const parsed = (typeof e.data === 'string' ? JSON.parse(e.data) : e.data) as HostStatus;
      setStatus(parsed);
      if (!routeDirtyRef.current && parsed.waypoints && parsed.waypoints.length > 0) {
        setRouteDraft(parsed.waypoints);
        if (!didAutoFocusRef.current) {
          didAutoFocusRef.current = true;
          focusOnRoute(parsed.waypoints);
        }
      }
      if (!queueDirtyRef.current && parsed.queue?.Items) {
        setQueueDraft(parsed.queue.Items);
      }
      if (parsed.config) {
        setCfgDraft(prev => prev ?? parsed.config!);
      }
      if (parsed.plugins && parsed.plugins.length > 0) {
        setPluginDrafts(prev => {
          const next = { ...prev };
          for (const p of parsed.plugins) {
            if (!next[p.Id]) {
              const init: Record<string, string> = {};
              for (const f of p.ConfigSchema ?? []) {
                init[f.Key] = parsed.pluginSettings?.[p.Id]?.[f.Key] ?? f.DefaultValue;
              }
              next[p.Id] = init;
            }
          }
          return next;
        });
      }
    };
    window.chrome?.webview?.addEventListener('message', handler);
    send({ action: 'getStatus' });
    const timer = window.setInterval(() => send({ action: 'getStatus' }), 1000);
    return () => {
      window.chrome?.webview?.removeEventListener?.('message', handler as never);
      window.clearInterval(timer);
    };
  }, []);

  useEffect(() => {
    if (page !== 'patrol' || !canvasRef.current || !mapWrapRef.current) return;
    const canvas = canvasRef.current;
    const rect = mapWrapRef.current.getBoundingClientRect();
    const cw = Math.max(320, Math.floor(rect.width));
    const ch = Math.max(320, Math.floor(rect.height));
    if (canvas.width !== cw || canvas.height !== ch) {
      canvas.width = cw;
      canvas.height = ch;
    }
    const ctx = canvas.getContext('2d');
    if (!ctx) return;

    ctx.fillStyle = '#0c0e12';
    ctx.fillRect(0, 0, cw, ch);

    const baseSize = Math.min(cw, ch) * view.zoom;
    const ox = cw / 2 - view.cx * baseSize;
    const oy = ch / 2 - view.cy * baseSize;
    const toScreen = (wx: number, wy: number) => {
      const n = worldToNorm(wx, wy);
      return { x: ox + n.nx * baseSize, y: oy + n.ny * baseSize };
    };

    if (!mapImgRef.current) {
      const img = new Image();
      img.onload = () => { mapImgRef.current = img; setView(v => ({ ...v })); };
      img.src = './maps/sprout_valley_display.jpg';
    }
    if (mapImgRef.current && mapImgRef.current.complete) {
      ctx.drawImage(mapImgRef.current, ox, oy, baseSize, baseSize);
    }

    // Route polyline
    if (routeDraft.length > 1) {
      ctx.strokeStyle = 'rgba(56, 189, 248, 0.85)';
      ctx.lineWidth = 2.5;
      ctx.beginPath();
      routeDraft.forEach((wp, i) => {
        const pt = toScreen(wp.X, wp.Y);
        if (i === 0) ctx.moveTo(pt.x, pt.y);
        else ctx.lineTo(pt.x, pt.y);
      });
      ctx.stroke();
    }

    // Waypoints
    const checks = status.waypointValidation ?? [];
    routeDraft.forEach((wp, i) => {
      const pt = toScreen(wp.X, wp.Y);
      const check = checks[i];
      const blocked = check && !check.Walkable;
      const isSelected = selectedWp === i;
      if (blocked || isSelected) {
        ctx.strokeStyle = blocked ? '#ef4444' : '#ffffff';
        ctx.lineWidth = 2.5;
        ctx.beginPath();
        ctx.arc(pt.x, pt.y, 10, 0, Math.PI * 2);
        ctx.stroke();
      }
      ctx.fillStyle = blocked ? '#ef4444' : i === 0 ? '#10b981' : '#f59e0b';
      ctx.beginPath();
      ctx.arc(pt.x, pt.y, 6, 0, Math.PI * 2);
      ctx.fill();
      ctx.fillStyle = '#fafafa';
      ctx.font = '600 11px system-ui';
      ctx.fillText(`${i + 1}`, pt.x + 9, pt.y + 4);
    });

    // Live actual trail (emerald/green)
    const trail = status.liveTrail ?? [];
    if (trail.length > 1) {
      ctx.strokeStyle = '#22c55e';
      ctx.lineWidth = 3;
      ctx.beginPath();
      trail.forEach((tp, idx) => {
        const pt = toScreen(tp.X, tp.Y);
        if (idx === 0) ctx.moveTo(pt.x, pt.y);
        else ctx.lineTo(pt.x, pt.y);
      });
      ctx.stroke();
    }

    // Player position & heading
    if (typeof status.playerX === 'number' && typeof status.playerY === 'number') {
      const pPt = toScreen(status.playerX, status.playerY);
      const rad = ((status.playerHeadingDeg ?? 0) * Math.PI) / 180;
      ctx.strokeStyle = '#22d3ee';
      ctx.lineWidth = 3;
      ctx.beginPath();
      ctx.moveTo(pPt.x, pPt.y);
      ctx.lineTo(pPt.x + Math.cos(rad) * 18, pPt.y - Math.sin(rad) * 18);
      ctx.stroke();
      ctx.fillStyle = '#06b6d4';
      ctx.beginPath();
      ctx.arc(pPt.x, pPt.y, 5.5, 0, Math.PI * 2);
      ctx.fill();
      ctx.strokeStyle = '#ffffff';
      ctx.lineWidth = 1.5;
      ctx.stroke();
    }
  }, [page, view, routeDraft, selectedWp, status.waypointValidation, status.liveTrail, status.playerX, status.playerY, status.playerHeadingDeg]);

  const markRouteDirty = () => {
    routeDirtyRef.current = true;
    setRouteDirty(true);
  };

  const screenToWorld = (clientX: number, clientY: number) => {
    const canvas = canvasRef.current!;
    const rect = canvas.getBoundingClientRect();
    const cx = (clientX - rect.left) * (canvas.width / rect.width);
    const cy = (clientY - rect.top) * (canvas.height / rect.height);
    const baseSize = Math.min(canvas.width, canvas.height) * view.zoom;
    const ox = canvas.width / 2 - view.cx * baseSize;
    const oy = canvas.height / 2 - view.cy * baseSize;
    return { cx, cy, baseSize, ox, oy, world: normToWorld((cx - ox) / baseSize, (cy - oy) / baseSize) };
  };

  const handleMapMouseDown = (e: React.MouseEvent<HTMLCanvasElement>) => {
    const { cx, cy, baseSize, ox, oy, world } = screenToWorld(e.clientX, e.clientY);
    if (!editMap) {
      setPanning({ startX: e.clientX, startY: e.clientY, origX: view.cx, origY: view.cy });
      return;
    }
    for (let i = 0; i < routeDraft.length; i++) {
      const n = worldToNorm(routeDraft[i].X, routeDraft[i].Y);
      const px = ox + n.nx * baseSize;
      const py = oy + n.ny * baseSize;
      if (Math.hypot(px - cx, py - cy) <= 12) {
        setSelectedWp(i);
        setDraggingWp(i);
        return;
      }
    }
    markRouteDirty();
    const next = [...routeDraft, { X: world.x, Y: world.y, ActionTag: 'pass' }];
    setRouteDraft(next);
    setSelectedWp(next.length - 1);
    send({ action: 'validateRoute', waypoints: next });
  };

  const handleMapMouseMove = (e: React.MouseEvent<HTMLCanvasElement>) => {
    if (panning && canvasRef.current) {
      const baseSize = Math.min(canvasRef.current.width, canvasRef.current.height) * view.zoom;
      const dx = (e.clientX - panning.startX) / baseSize;
      const dy = (e.clientY - panning.startY) / baseSize;
      setView(v => ({ ...v, cx: Math.max(0, Math.min(1, panning.origX - dx)), cy: Math.max(0, Math.min(1, panning.origY - dy)) }));
      return;
    }
    if (draggingWp !== null) {
      const { world } = screenToWorld(e.clientX, e.clientY);
      markRouteDirty();
      setRouteDraft(prev => prev.map((wp, i) => (i === draggingWp ? { ...wp, X: world.x, Y: world.y } : wp)));
    }
  };

  const handleMapMouseUp = () => {
    setPanning(null);
    if (draggingWp !== null) {
      setDraggingWp(null);
      send({ action: 'validateRoute', waypoints: routeDraft });
    }
  };

  const handleMapWheel = (e: React.WheelEvent<HTMLCanvasElement>) => {
    const factor = e.deltaY < 0 ? 1.18 : 0.85;
    setView(v => ({ ...v, zoom: Math.max(1, Math.min(10, v.zoom * factor)) }));
  };

  const saveRoute = () => {
    routeDirtyRef.current = false;
    setRouteDirty(false);
    send({ action: 'saveRoute', waypoints: routeDraft });
  };

  const updatePluginField = (pluginId: string, key: string, value: string) => {
    setPluginDrafts(prev => ({ ...prev, [pluginId]: { ...(prev[pluginId] ?? {}), [key]: value } }));
  };

  const mutateQueue = (updater: (prev: TaskQueueItem[]) => TaskQueueItem[]) => {
    queueDirtyRef.current = true;
    setQueueDraft(prev => updater(prev));
  };

  const patrolPlugin = status.plugins.find(p => p.Id === 'azur.patrol.sprout-valley');
  const otherPlugins = status.plugins.filter(p => p.Id !== 'azur.patrol.sprout-valley');
  const blockedCount = (status.waypointValidation ?? []).filter(c => !c.Walkable).length;
  const selectedCheck = selectedWp !== null ? status.waypointValidation?.[selectedWp] : undefined;

  return (
    <div style={{ fontFamily: "'Inter','Microsoft YaHei UI',system-ui,sans-serif", background: '#111113', color: '#f4f4f5', height: '100vh', display: 'flex', overflow: 'hidden', userSelect: 'none' }}>
      {/* Left Navigation Rail (APAP v91 style) */}
      <aside style={{ width: 64, background: '#111113', display: 'flex', flexDirection: 'column', alignItems: 'center', padding: '12px 6px', gap: 8, flexShrink: 0 }}>
        <div style={{ width: 38, height: 38, borderRadius: 10, background: '#18181b', border: '1px solid rgba(255,255,255,0.08)', display: 'flex', alignItems: 'center', justifyContent: 'center', fontWeight: 700, fontSize: 12, color: '#22c55e', marginBottom: 8 }}>
          APAP
        </div>
        {([
          ['patrol', '巡航'],
          ['workshop', '工坊'],
          ['settings', '设置']
        ] as const).map(([key, label]) => (
          <button
            key={key}
            onClick={() => setPage(key)}
            style={{
              width: 50,
              padding: '9px 4px',
              borderRadius: 10,
              border: page === key ? '1px solid rgba(34,197,94,0.35)' : '1px solid transparent',
              background: page === key ? 'rgba(34,197,94,0.14)' : 'transparent',
              color: page === key ? '#4ade80' : '#a1a1aa',
              fontSize: 12,
              fontWeight: page === key ? 600 : 400,
              cursor: 'pointer'
            }}
          >
            {label}
          </button>
        ))}
        <div style={{ flex: 1 }} />
        <button
          onClick={() => send({ action: 'stop' })}
          title={t.status.panicStop}
          style={{ width: 50, padding: '8px 4px', borderRadius: 10, border: 0, background: isRunning ? '#dc2626' : '#27272a', color: '#fff', fontSize: 11, fontWeight: 600, cursor: 'pointer' }}
        >
          急停
        </button>
      </aside>

      {/* Main Content Card */}
      <main style={{ flex: 1, minWidth: 0, margin: '8px 8px 8px 0', background: '#18181b', borderRadius: 12, border: '1px solid rgba(255,255,255,0.08)', display: 'flex', flexDirection: 'column', overflow: 'hidden' }}>
        {/* Compact Top Status Bar */}
        <header style={{ height: 44, padding: '0 14px', borderBottom: '1px solid rgba(255,255,255,0.07)', display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 10, flexShrink: 0, fontSize: 12 }}>
          <div style={{ display: 'flex', alignItems: 'center', gap: 10, minWidth: 0, overflow: 'hidden', whiteSpace: 'nowrap' }}>
            <span style={{ display: 'inline-flex', alignItems: 'center', gap: 6, fontWeight: 600 }}>
              <span style={{ width: 8, height: 8, borderRadius: '50%', background: isRunning ? '#22c55e' : '#71717a' }} />
              {isRunning ? '运行中' : '待机'}
            </span>
            <span style={{ color: '#a1a1aa' }}>画面: <b style={{ color: '#e4e4e7' }}>{status.currentScreen ?? 'Unknown'}</b></span>
            <span style={{ color: '#a1a1aa' }}>意图: <b style={{ color: '#e4e4e7' }}>{status.lastIntent ?? 'Idle'}</b></span>
            <span style={{ color: '#a1a1aa' }}>定位: <b style={{ color: '#e4e4e7' }}>{status.localizationBackend ?? 'DeadReckoning'}</b> ({status.playerX ?? 0}, {status.playerY ?? 0})</span>
            <span style={{ color: '#a1a1aa' }}>{status.captureBackend ?? 'Idle'} · {status.frameSequence}帧</span>
            <span style={{ color: status.isElevated ? '#4ade80' : '#f87171' }}>{status.isElevated ? '管理员' : '非管理员'} · F12:{status.panicHookActive ? '就绪' : '未启用'}</span>
          </div>
          <div style={{ display: 'flex', alignItems: 'center', gap: 6, flexShrink: 0 }}>
            <button style={btnBase} onClick={() => send({ action: 'toggleDiagnostics', enabled: !status.diagnosticsEnabled })}>
              {status.diagnosticsEnabled ? '黑匣子: 开' : '黑匣子: 关'}
            </button>
            <button style={btnBase} onClick={() => send({ action: 'exportDiagnostics' })}>导出诊断</button>
          </div>
        </header>

        {/* Patrol View: Persistent Map (center) + Task Panel (right) */}
        {page === 'patrol' && (
          <div style={{ flex: 1, minHeight: 0, display: 'flex', overflow: 'hidden' }}>
            {/* Persistent Map Canvas */}
            <div ref={mapWrapRef} style={{ flex: 1, minWidth: 0, position: 'relative', background: '#0c0e12', overflow: 'hidden' }}>
              <canvas
                ref={canvasRef}
                onMouseDown={handleMapMouseDown}
                onMouseMove={handleMapMouseMove}
                onMouseUp={handleMapMouseUp}
                onMouseLeave={handleMapMouseUp}
                onWheel={handleMapWheel}
                style={{ display: 'block', width: '100%', height: '100%', cursor: editMap ? (draggingWp !== null ? 'grabbing' : 'crosshair') : (panning ? 'grabbing' : 'grab') }}
              />

              {/* Floating Map Controls */}
              <div style={{ position: 'absolute', top: 12, left: 12, right: 12, display: 'flex', justifyContent: 'space-between', alignItems: 'center', pointerEvents: 'none', gap: 8, flexWrap: 'wrap' }}>
                <div style={{ pointerEvents: 'auto', background: 'rgba(24,24,27,0.88)', backdropFilter: 'blur(8px)', border: '1px solid rgba(255,255,255,0.1)', borderRadius: 8, padding: '6px 10px', display: 'flex', alignItems: 'center', gap: 8, fontSize: 12 }}>
                  <b>新芽山谷 · 001 迹影崖谷</b>
                  <span style={{ color: '#a1a1aa' }}>{routeDraft.length} 航点{routeDirty ? ' · 未保存' : ''}</span>
                  <span style={{ color: '#22c55e' }}>● 实时轨迹 {(status.liveTrail ?? []).length}</span>
                </div>
                <div style={{ pointerEvents: 'auto', background: 'rgba(24,24,27,0.88)', backdropFilter: 'blur(8px)', border: '1px solid rgba(255,255,255,0.1)', borderRadius: 8, padding: 4, display: 'flex', alignItems: 'center', gap: 4 }}>
                  <button style={btnBase} onClick={() => focusOnRoute(routeDraft)}>聚焦路线</button>
                  <button style={btnBase} onClick={() => setView({ zoom: 1, cx: 0.5, cy: 0.5 })}>全图</button>
                  <button style={btnBase} onClick={() => setView(v => ({ ...v, zoom: Math.min(10, v.zoom * 1.25) }))}>+</button>
                  <button style={btnBase} onClick={() => setView(v => ({ ...v, zoom: Math.max(1, v.zoom * 0.8) }))}>-</button>
                  <button
                    style={{ ...btnBase, background: editMap ? '#10b981' : '#27272a', color: '#fff' }}
                    onClick={() => { setEditMap(v => !v); setSelectedWp(null); }}
                  >
                    {editMap ? '完成编辑' : '编辑航点'}
                  </button>
                </div>
              </div>

              {editMap && (
                <div style={{ position: 'absolute', bottom: 12, left: 12, right: 12, background: 'rgba(24,24,27,0.92)', border: '1px solid rgba(255,255,255,0.1)', borderRadius: 8, padding: '8px 12px', display: 'flex', alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap', gap: 8, fontSize: 12 }}>
                  <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
                    {selectedWp !== null && routeDraft[selectedWp] ? (
                      <>
                        <b>航点 #{selectedWp + 1}</b>
                        <span>({routeDraft[selectedWp].X}, {routeDraft[selectedWp].Y})</span>
                        <span style={{ color: selectedCheck && !selectedCheck.Walkable ? '#f87171' : '#4ade80' }}>
                          {selectedCheck && !selectedCheck.Walkable ? `不可行(${selectedCheck.Surface})` : '可行走'}
                        </span>
                        <button style={{ ...btnBase, background: '#dc2626', color: '#fff' }} onClick={() => { markRouteDirty(); const next = routeDraft.filter((_, i) => i !== selectedWp); setRouteDraft(next); setSelectedWp(null); send({ action: 'validateRoute', waypoints: next }); }}>删除</button>
                      </>
                    ) : (
                      <span style={{ color: '#a1a1aa' }}>点击地图添加航点，拖拽已有航点调整位置{blockedCount > 0 ? `（${blockedCount} 个不可行走）` : ''}</span>
                    )}
                  </div>
                  <div style={{ display: 'flex', gap: 6 }}>
                    <button style={btnBase} onClick={() => { markRouteDirty(); const next = routeDraft.slice(0, -1); setRouteDraft(next); setSelectedWp(null); send({ action: 'validateRoute', waypoints: next }); }}>撤销</button>
                    <button style={btnBase} onClick={() => send({ action: 'validateRoute', waypoints: routeDraft })}>地形校验</button>
                    <button style={btnBase} onClick={() => { routeDirtyRef.current = false; setRouteDirty(false); setSelectedWp(null); send({ action: 'planRoute', waypoints: routeDraft }); }}>自动避障</button>
                    <button style={{ ...btnBase, background: '#10b981', color: '#fff' }} onClick={saveRoute}>保存路线</button>
                  </div>
                </div>
              )}
            </div>

            {/* Right Task Control Panel (APAP v91 style, 360px) */}
            <aside style={{ width: 356, borderLeft: '1px solid rgba(255,255,255,0.07)', background: '#18181b', padding: 14, display: 'flex', flexDirection: 'column', gap: 12, overflowY: 'auto', flexShrink: 0 }}>
              {patrolPlugin && (
                <div style={{ background: '#202024', borderRadius: 10, border: '1px solid rgba(255,255,255,0.07)', padding: 14, display: 'flex', flexDirection: 'column', gap: 10 }}>
                  <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                    <div>
                      <div style={{ fontWeight: 600, fontSize: 14 }}>{patrolPlugin.DisplayName}</div>
                      <div style={{ fontSize: 11, color: '#a1a1aa' }}>001 迹影崖谷 · {routeDraft.length} 航点</div>
                    </div>
                    <span style={{ fontSize: 11, color: '#a1a1aa' }}>v{patrolPlugin.Version}</span>
                  </div>

                  {patrolPlugin.ConfigSchema && patrolPlugin.ConfigSchema.length > 0 && (
                    <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 8, fontSize: 12 }}>
                      {patrolPlugin.ConfigSchema.map(field => {
                        const val = pluginDrafts[patrolPlugin.Id]?.[field.Key] ?? field.DefaultValue;
                        if (field.FieldType === 'boolean') {
                          const checked = val.toLowerCase() === 'true';
                          return (
                            <label key={field.Key} style={{ display: 'flex', alignItems: 'center', gap: 6, color: '#a1a1aa', gridColumn: '1 / -1', paddingTop: 2 }}>
                              <input
                                type="checkbox"
                                checked={checked}
                                onChange={e => updatePluginField(patrolPlugin.Id, field.Key, e.target.checked ? 'true' : 'false')}
                              />
                              <span>{field.Label}</span>
                            </label>
                          );
                        }
                        return (
                          <label key={field.Key} style={{ display: 'flex', flexDirection: 'column', gap: 4, color: '#a1a1aa' }}>
                            <span>{field.Label}</span>
                            <input
                              type={field.FieldType === 'number' ? 'number' : 'text'}
                              value={val}
                              onChange={e => updatePluginField(patrolPlugin.Id, field.Key, e.target.value)}
                              style={inputStyle}
                            />
                          </label>
                        );
                      })}
                    </div>
                  )}

                  <div style={{ display: 'flex', gap: 8 }}>
                    {isRunning && status.activePluginId === patrolPlugin.Id ? (
                      <button
                        onClick={() => send({ action: 'stop' })}
                        style={{ flex: 1, background: '#dc2626', color: '#fff', border: 0, borderRadius: 8, padding: '9px 12px', fontWeight: 600, fontSize: 13, cursor: 'pointer' }}
                      >
                        停止巡航 (F12)
                      </button>
                    ) : (
                      <button
                        onClick={() => send({ action: 'startPlugin', pluginId: patrolPlugin.Id })}
                        style={{ flex: 1, background: '#16a34a', color: '#fff', border: 0, borderRadius: 8, padding: '9px 12px', fontWeight: 600, fontSize: 13, cursor: 'pointer' }}
                      >
                        启动巡航
                      </button>
                    )}
                    <button
                      style={btnBase}
                      onClick={() => send({ action: 'savePluginSettings', pluginId: patrolPlugin.Id, values: pluginDrafts[patrolPlugin.Id] ?? {} })}
                    >
                      保存参数
                    </button>
                  </div>
                </div>
              )}

              {otherPlugins.map(p => (
                <div key={p.Id} style={{ background: '#202024', borderRadius: 10, border: '1px solid rgba(255,255,255,0.07)', padding: 12, display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 8 }}>
                  <div>
                    <div style={{ fontWeight: 600, fontSize: 13 }}>{p.DisplayName}</div>
                    <div style={{ fontSize: 11, color: '#a1a1aa' }}>{p.Description}</div>
                  </div>
                  <div style={{ display: 'flex', gap: 6, flexShrink: 0 }}>
                    <button style={{ ...btnBase, background: '#16a34a', color: '#fff' }} onClick={() => send({ action: 'startPlugin', pluginId: p.Id })}>启动</button>
                    <button style={btnBase} onClick={() => { mutateQueue(prev => [...prev, { PluginId: p.Id, Enabled: true }]); setPage('settings'); }}>+队列</button>
                  </div>
                </div>
              ))}

              <div style={{ background: '#202024', borderRadius: 10, border: '1px solid rgba(255,255,255,0.07)', padding: 12, fontSize: 12 }}>
                <div style={{ fontWeight: 600, marginBottom: 6 }}>最近运行</div>
                {status.history.length === 0 ? (
                  <div style={{ color: '#71717a' }}>暂无记录</div>
                ) : (
                  <div style={{ display: 'flex', flexDirection: 'column', gap: 4 }}>
                    {status.history.slice(0, 5).map(h => (
                      <div key={h.Id} style={{ display: 'flex', justifyContent: 'space-between', color: '#a1a1aa' }}>
                        <span style={{ overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap', maxWidth: 180 }}>{h.PluginId}</span>
                        <span style={{ color: h.Outcome === 'Completed' ? '#4ade80' : '#e4e4e7' }}>{h.Outcome}</span>
                      </div>
                    ))}
                  </div>
                )}
              </div>
            </aside>
          </div>
        )}

        {/* Workshop Page */}
        {page === 'workshop' && (
          <div style={{ flex: 1, padding: 18, overflowY: 'auto' }}>
            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: 14 }}>
              <h3 style={{ margin: 0, fontSize: 15 }}>{t.workshop.title}</h3>
              <button style={{ ...btnBase, background: '#16a34a', color: '#fff' }} onClick={() => send({ action: 'importWorkshopZip' })}>{t.workshop.importZip}</button>
            </div>
            <table style={{ width: '100%', borderCollapse: 'collapse', fontSize: 12 }}>
              <thead>
                <tr style={{ textAlign: 'left', borderBottom: '1px solid rgba(255,255,255,0.08)', color: '#a1a1aa' }}>
                  <th style={{ padding: 8 }}>{t.workshop.colName}</th>
                  <th style={{ padding: 8 }}>{t.workshop.colVersion}</th>
                  <th style={{ padding: 8 }}>{t.workshop.colSource}</th>
                  <th style={{ padding: 8 }}>{t.workshop.colIsolation}</th>
                  <th style={{ padding: 8 }}>{t.workshop.colActions}</th>
                </tr>
              </thead>
              <tbody>
                {(status.workshopPacks ?? []).map(pack => (
                  <tr key={pack.Id} style={{ borderBottom: '1px solid rgba(255,255,255,0.05)' }}>
                    <td style={{ padding: 8 }}>{pack.Name}</td>
                    <td style={{ padding: 8 }}>{pack.Version}</td>
                    <td style={{ padding: 8 }}>{pack.Source}</td>
                    <td style={{ padding: 8 }}>{pack.HasLocalOverride ? t.workshop.overrideEnabled : t.workshop.readOnlyBaseline}</td>
                    <td style={{ padding: 8, display: 'flex', gap: 6 }}>
                      <button
                        style={{ ...btnBase, background: status.activeWorkshopPackId === pack.Id ? '#16a34a' : '#27272a', color: '#fff' }}
                        onClick={() => send({ action: 'activateWorkshopPack', packId: pack.Id })}
                      >
                        {status.activeWorkshopPackId === pack.Id ? t.workshop.activePack : t.workshop.activatePack}
                      </button>
                      <button style={btnBase} onClick={() => send({ action: 'exportWorkshopPack', packId: pack.Id })}>{t.workshop.exportZip}</button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}

        {/* Settings & Queue Page */}
        {page === 'settings' && (
          <div style={{ flex: 1, padding: 18, overflowY: 'auto', display: 'flex', flexDirection: 'column', gap: 16 }}>
            {cfgDraft && (
              <section style={{ background: '#202024', borderRadius: 10, border: '1px solid rgba(255,255,255,0.07)', padding: 16 }}>
                <h3 style={{ margin: '0 0 12px 0', fontSize: 14 }}>{t.run.settingsTitle}</h3>
                <div style={{ display: 'flex', flexWrap: 'wrap', gap: 12, alignItems: 'center', fontSize: 12 }}>
                  <label>{t.run.windowTitle}: <input value={cfgDraft.WindowTitle} onChange={e => setCfgDraft({ ...cfgDraft, WindowTitle: e.target.value })} style={inputStyle} /></label>
                  <label>{t.run.targetFps}: <input type="number" value={cfgDraft.TargetFps} onChange={e => setCfgDraft({ ...cfgDraft, TargetFps: Number(e.target.value) || 30 })} style={{ ...inputStyle, width: 64 }} /></label>
                  <label><input type="checkbox" checked={cfgDraft.BackgroundInput} onChange={e => setCfgDraft({ ...cfgDraft, BackgroundInput: e.target.checked })} /> {t.run.backgroundInput}</label>
                  <button style={{ ...btnBase, background: '#16a34a', color: '#fff' }} onClick={() => send({ action: 'updateConfig', config: cfgDraft })}>{t.run.saveConfig}</button>
                </div>
              </section>
            )}

            <section style={{ background: '#202024', borderRadius: 10, border: '1px solid rgba(255,255,255,0.07)', padding: 16 }}>
              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: 10 }}>
                <h3 style={{ margin: 0, fontSize: 14 }}>{t.run.queueTitle}</h3>
                <div style={{ display: 'flex', gap: 8 }}>
                  <button style={btnBase} onClick={() => { queueDirtyRef.current = false; send({ action: 'saveQueue', items: queueDraft }); }}>{t.run.queueSave}</button>
                  <button style={{ ...btnBase, background: '#16a34a', color: '#fff' }} onClick={() => { queueDirtyRef.current = false; send({ action: 'startQueue', items: queueDraft }); }}>{t.run.queueStart}</button>
                </div>
              </div>
              {queueDraft.length === 0 ? (
                <div style={{ fontSize: 12, color: '#71717a' }}>{t.run.queueEmpty}</div>
              ) : (
                <div style={{ display: 'flex', flexDirection: 'column', gap: 6 }}>
                  {queueDraft.map((item, idx) => (
                    <div key={`${item.PluginId}-${idx}`} style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', background: '#141416', borderRadius: 6, padding: '6px 10px', fontSize: 12 }}>
                      <label style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
                        <input type="checkbox" checked={item.Enabled} onChange={e => mutateQueue(prev => prev.map((it, i) => (i === idx ? { ...it, Enabled: e.target.checked } : it)))} />
                        <span>{idx + 1}. {item.PluginId}</span>
                      </label>
                      <button style={btnBase} onClick={() => mutateQueue(prev => prev.filter((_, i) => i !== idx))}>{t.run.remove}</button>
                    </div>
                  ))}
                </div>
              )}
            </section>
          </div>
        )}
      </main>
    </div>
  );
}
