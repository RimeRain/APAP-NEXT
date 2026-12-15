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

type TabKey = 'run' | 'map' | 'workshop';

const WORLD_MIN = -1100;
const WORLD_SPAN = 2200;
const worldToCanvas = (wx: number, wy: number, w: number, h: number) => ({ x: ((wx - WORLD_MIN) / WORLD_SPAN) * w, y: ((wy - WORLD_MIN) / WORLD_SPAN) * h });
const canvasToWorld = (cx: number, cy: number, w: number, h: number) => ({ x: Math.round(WORLD_MIN + (cx / w) * WORLD_SPAN), y: Math.round(WORLD_MIN + (cy / h) * WORLD_SPAN) });
const DEFAULT_WAYPOINTS: Waypoint[] = [
  { X: -120, Y: 40, ActionTag: 'pass' },
  { X: -40, Y: 95, ActionTag: 'pass' },
  { X: 45, Y: 60, ActionTag: 'pass' },
  { X: -20, Y: -35, ActionTag: 'pass' }
];

export function App() {
  const [tab, setTab] = useState<TabKey>('run');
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
  const [selectedWp, setSelectedWp] = useState<number | null>(null);
  const [draggingWp, setDraggingWp] = useState<number | null>(null);
  const [cfgDraft, setCfgDraft] = useState<AppConfigModel | null>(null);
  const [pluginDrafts, setPluginDrafts] = useState<Record<string, Record<string, string>>>({});
  const [queueDraft, setQueueDraft] = useState<TaskQueueItem[]>([]);
  const queueDirtyRef = useRef(false);
  const routeDirtyRef = useRef(false);
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const mapImgRef = useRef<HTMLImageElement | null>(null);

  const t = getUiStrings(status.uiLocale);

  const send = (payload: Record<string, unknown>) => {
    window.chrome?.webview?.postMessage(JSON.stringify(payload));
  };

  useEffect(() => {
    const handler = (e: { data: unknown }) => {
      const parsed = (typeof e.data === 'string' ? JSON.parse(e.data) : e.data) as HostStatus;
      setStatus(parsed);
      if (!routeDirtyRef.current && parsed.waypoints && parsed.waypoints.length > 0) {
        setRouteDraft(parsed.waypoints);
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
    const timer = window.setInterval(() => send({ action: 'getStatus' }), 1500);
    return () => {
      window.chrome?.webview?.removeEventListener?.('message', handler as never);
      window.clearInterval(timer);
    };
  }, []);

  useEffect(() => {
    if (tab !== 'map' || !canvasRef.current) return;
    const canvas = canvasRef.current;
    const ctx = canvas.getContext('2d');
    if (!ctx) return;

    ctx.fillStyle = '#0b1220';
    ctx.fillRect(0, 0, canvas.width, canvas.height);

    if (!mapImgRef.current) {
      const img = new Image();
      img.onload = () => { mapImgRef.current = img; setRouteDirty(d => d); setTab(cur => cur); };
      img.src = './maps/nav2d_sprout_valley.png';
    }
    if (mapImgRef.current && mapImgRef.current.complete) {
      ctx.globalAlpha = 0.85;
      ctx.drawImage(mapImgRef.current, 0, 0, canvas.width, canvas.height);
      ctx.globalAlpha = 1.0;
    }

    ctx.strokeStyle = '#1e293b';
    ctx.lineWidth = 1;
    for (let x = 0; x <= canvas.width; x += 40) {
      ctx.beginPath(); ctx.moveTo(x, 0); ctx.lineTo(x, canvas.height); ctx.stroke();
    }
    for (let y = 0; y <= canvas.height; y += 40) {
      ctx.beginPath(); ctx.moveTo(0, y); ctx.lineTo(canvas.width, y); ctx.stroke();
    }

    if (routeDraft.length > 1) {
      ctx.strokeStyle = '#38bdf8';
      ctx.lineWidth = 2.5;
      ctx.beginPath();
      routeDraft.forEach((wp, i) => {
        const pt = worldToCanvas(wp.X, wp.Y, canvas.width, canvas.height);
        if (i === 0) ctx.moveTo(pt.x, pt.y);
        else ctx.lineTo(pt.x, pt.y);
      });
      ctx.stroke();
    }

    const checks = status.waypointValidation ?? [];
    routeDraft.forEach((wp, i) => {
      const pt = worldToCanvas(wp.X, wp.Y, canvas.width, canvas.height);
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

      ctx.fillStyle = blocked ? '#ef4444' : i === 0 ? '#22c55e' : wp.ActionTag === 'collect' ? '#a855f7' : wp.ActionTag === 'interact' ? '#38bdf8' : '#f59e0b';
      ctx.beginPath();
      ctx.arc(pt.x, pt.y, 6, 0, Math.PI * 2);
      ctx.fill();
      ctx.fillStyle = '#e2e8f0';
      ctx.font = '11px system-ui';
      ctx.fillText(`${i + 1} (${wp.X},${wp.Y})`, pt.x + 11, pt.y + 4);
    });
  }, [tab, routeDraft, selectedWp, status.waypointValidation]);

  const markRouteDirty = () => {
    routeDirtyRef.current = true;
    setRouteDirty(true);
  };

  const getCanvasCoords = (e: React.MouseEvent<HTMLCanvasElement>) => {
    const rect = e.currentTarget.getBoundingClientRect();
    const scaleX = e.currentTarget.width / rect.width;
    const scaleY = e.currentTarget.height / rect.height;
    return {
      cx: (e.clientX - rect.left) * scaleX,
      cy: (e.clientY - rect.top) * scaleY,
      w: e.currentTarget.width,
      h: e.currentTarget.height
    };
  };

  const findHitWaypoint = (cx: number, cy: number, w: number, h: number): number | null => {
    for (let i = 0; i < routeDraft.length; i++) {
      const pt = worldToCanvas(routeDraft[i].X, routeDraft[i].Y, w, h);
      if (Math.hypot(pt.x - cx, pt.y - cy) <= 12) return i;
    }
    return null;
  };

  const handleMapMouseDown = (e: React.MouseEvent<HTMLCanvasElement>) => {
    const { cx, cy, w, h } = getCanvasCoords(e);
    const hit = findHitWaypoint(cx, cy, w, h);
    if (hit !== null) {
      setSelectedWp(hit);
      setDraggingWp(hit);
      return;
    }
    const world = canvasToWorld(cx, cy, w, h);
    markRouteDirty();
    const next = [...routeDraft, { X: world.x, Y: world.y, ActionTag: 'pass' }];
    setRouteDraft(next);
    setSelectedWp(next.length - 1);
    send({ action: 'validateRoute', waypoints: next });
  };

  const handleMapMouseMove = (e: React.MouseEvent<HTMLCanvasElement>) => {
    if (draggingWp === null) return;
    const { cx, cy, w, h } = getCanvasCoords(e);
    const world = canvasToWorld(cx, cy, w, h);
    markRouteDirty();
    setRouteDraft(prev => prev.map((wp, i) => (i === draggingWp ? { ...wp, X: world.x, Y: world.y } : wp)));
  };

  const handleMapMouseUp = () => {
    if (draggingWp !== null) {
      setDraggingWp(null);
      send({ action: 'validateRoute', waypoints: routeDraft });
    }
  };

  const saveRoute = () => {
    routeDirtyRef.current = false;
    setRouteDirty(false);
    send({ action: 'saveRoute', waypoints: routeDraft });
  };

  const updatePluginField = (pluginId: string, key: string, value: string) => {
    setPluginDrafts(prev => ({
      ...prev,
      [pluginId]: { ...(prev[pluginId] ?? {}), [key]: value }
    }));
  };

  const mutateQueue = (updater: (prev: TaskQueueItem[]) => TaskQueueItem[]) => {
    queueDirtyRef.current = true;
    setQueueDraft(prev => updater(prev));
  };

  const moveQueueItem = (idx: number, delta: number) => {
    mutateQueue(prev => {
      const target = idx + delta;
      if (target < 0 || target >= prev.length) return prev;
      const copy = [...prev];
      const [item] = copy.splice(idx, 1);
      copy.splice(target, 0, item);
      return copy;
    });
  };

  const pluginNameMap = Object.fromEntries(status.plugins.map(p => [p.Id, p.DisplayName]));
  const blockedCount = (status.waypointValidation ?? []).filter(c => !c.Walkable).length;
  const selectedCheck = selectedWp !== null ? status.waypointValidation?.[selectedWp] : undefined;

  return (
    <div style={{ fontFamily: 'system-ui, sans-serif', background: '#0f172a', color: '#e2e8f0', minHeight: '100vh', padding: 20 }}>
      <header style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: 16, flexWrap: 'wrap', gap: 10 }}>
        <div style={{ display: 'flex', alignItems: 'center', gap: 12 }}>
          <h2 style={{ margin: 0 }}>{t.appTitle}</h2>
          <nav style={{ display: 'flex', gap: 6 }}>
            {([['run', t.tabs.run], ['map', t.tabs.map], ['workshop', t.tabs.workshop]] as const).map(([k, label]) => (
              <button
                key={k}
                onClick={() => setTab(k)}
                style={{
                  background: tab === k ? '#2563eb' : '#1e293b',
                  color: '#e2e8f0', border: 0, padding: '6px 12px', borderRadius: 6, cursor: 'pointer'
                }}
              >{label}</button>
            ))}
          </nav>
        </div>

        <div style={{ display: 'flex', gap: 8, alignItems: 'center', fontSize: 13 }}>
          <span>
            {t.status.label}: <b>{status.state}</b> | {t.status.capture}: {status.captureBackend ?? t.status.idle} | {t.status.frame}: {status.frameSequence} | {t.status.templates}: {status.loadedTemplates ?? 0} | {t.status.ocr}: {status.ocrReady ? t.status.ready : t.status.notReady} | {status.currentScreen ?? 'Unknown'} ({status.lastIntent ?? 'Idle'})
          </span>
          <button onClick={() => send({ action: 'toggleDiagnostics', enabled: !status.diagnosticsEnabled })}>
            {status.diagnosticsEnabled ? t.status.blackboxOn : t.status.blackboxOff}
          </button>
          <button onClick={() => send({ action: 'exportDiagnostics' })}>{t.status.exportDiagnostics}</button>
          <button onClick={() => send({ action: 'stop' })} style={{ background: '#ef4444', color: '#fff', border: 0, padding: '6px 12px', borderRadius: 6, cursor: 'pointer' }}>
            {t.status.panicStop}
          </button>
        </div>
      </header>

      {tab === 'run' && (
        <>
          <section style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fill, minmax(320px, 1fr))', gap: 12, marginBottom: 20 }}>
            {status.plugins.map(p => (
              <div key={p.Id} style={{ background: '#1e293b', borderRadius: 10, padding: 16 }}>
                <div style={{ fontWeight: 700 }}>{p.DisplayName} <small>v{p.Version}</small></div>
                <p style={{ fontSize: 13, color: '#94a3b8' }}>{p.Description}</p>
                {p.ConfigSchema && p.ConfigSchema.length > 0 && (
                  <div style={{ display: 'flex', flexDirection: 'column', gap: 8, marginBottom: 12, fontSize: 13 }}>
                    {p.ConfigSchema.map(field => {
                      const val = pluginDrafts[p.Id]?.[field.Key] ?? field.DefaultValue;
                      if (field.FieldType === 'boolean') {
                        return (
                          <label key={field.Key} style={{ display: 'flex', alignItems: 'center', gap: 6 }}>
                            <input
                              type="checkbox"
                              checked={val.toLowerCase() !== 'false'}
                              onChange={e => updatePluginField(p.Id, field.Key, e.target.checked ? 'true' : 'false')}
                            />
                            {field.Label}
                          </label>
                        );
                      }
                      if (field.Options && field.Options.length > 0) {
                        return (
                          <label key={field.Key} style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 8 }}>
                            <span>{field.Label}</span>
                            <select
                              value={val}
                              onChange={e => updatePluginField(p.Id, field.Key, e.target.value)}
                              style={{ background: '#0f172a', color: '#e2e8f0', border: '1px solid #334155', borderRadius: 4, padding: '4px 8px' }}
                            >
                              {field.Options.map(opt => <option key={opt} value={opt}>{opt}</option>)}
                            </select>
                          </label>
                        );
                      }
                      return (
                        <label key={field.Key} style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 8 }}>
                          <span>{field.Label}</span>
                          <input
                            type={field.FieldType === 'number' ? 'number' : 'text'}
                            value={val}
                            onChange={e => updatePluginField(p.Id, field.Key, e.target.value)}
                            style={{ width: 96, background: '#0f172a', color: '#e2e8f0', border: '1px solid #334155', borderRadius: 4, padding: '4px 8px' }}
                          />
                        </label>
                      );
                    })}
                  </div>
                )}
                <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
                  <button
                    onClick={() => send({ action: 'startPlugin', pluginId: p.Id })}
                    style={{ background: '#3b82f6', color: '#fff', border: 0, padding: '6px 14px', borderRadius: 6, cursor: 'pointer' }}
                  >{t.run.startPlugin}</button>
                  {p.ConfigSchema && p.ConfigSchema.length > 0 && (
                    <button
                      onClick={() => send({ action: 'savePluginSettings', pluginId: p.Id, values: pluginDrafts[p.Id] ?? {} })}
                      style={{ background: '#10b981', color: '#fff', border: 0, padding: '6px 12px', borderRadius: 6, cursor: 'pointer' }}
                    >{t.run.savePluginParams}</button>
                  )}
                  <button
                    onClick={() => mutateQueue(prev => [...prev, { PluginId: p.Id, Enabled: true }])}
                    style={{ background: '#334155', color: '#e2e8f0', border: 0, padding: '6px 12px', borderRadius: 6, cursor: 'pointer' }}
                  >{t.run.addToQueue}</button>
                </div>
              </div>
            ))}
          </section>

          <section style={{ background: '#1e293b', borderRadius: 10, padding: 16, marginBottom: 20 }}>
            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 10, marginBottom: 12 }}>
              <div>
                <h3 style={{ margin: 0, display: 'inline' }}>{t.run.queueTitle}</h3>
                {status.queue && (
                  <span style={{ marginLeft: 12, fontSize: 12, color: '#94a3b8' }}>
                    {t.run.queueDone}: {status.queue.CompletedCount} | {t.run.queueSkipped}: {status.queue.SkippedCount} | {t.run.queueCrashes}: {status.queue.ConsecutiveCrashes}/{status.queue.CrashSkipThreshold}
                  </span>
                )}
              </div>
              <div style={{ display: 'flex', gap: 8 }}>
                <button
                  onClick={() => { queueDirtyRef.current = false; send({ action: 'saveQueue', items: queueDraft }); }}
                  style={{ background: '#334155', color: '#e2e8f0', border: 0, padding: '6px 12px', borderRadius: 6, cursor: 'pointer' }}
                >{t.run.queueSave}</button>
                <button
                  onClick={() => { queueDirtyRef.current = false; send({ action: 'startQueue', items: queueDraft }); }}
                  style={{ background: '#2563eb', color: '#fff', border: 0, padding: '6px 14px', borderRadius: 6, cursor: 'pointer' }}
                >{t.run.queueStart}</button>
              </div>
            </div>
            {queueDraft.length === 0 ? (
              <p style={{ color: '#94a3b8', margin: 0, fontSize: 13 }}>{t.run.queueEmpty}</p>
            ) : (
              <div style={{ display: 'flex', flexDirection: 'column', gap: 6 }}>
                {queueDraft.map((item, idx) => {
                  const isRunningThis = status.queue?.Active && status.queue.ActiveIndex === idx;
                  return (
                    <div key={`${item.PluginId}-${idx}`} style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', background: isRunningThis ? '#1d4ed8' : '#0f172a', borderRadius: 6, padding: '8px 12px', fontSize: 13 }}>
                      <label style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
                        <input
                          type="checkbox"
                          checked={item.Enabled}
                          onChange={e => mutateQueue(prev => prev.map((it, i) => (i === idx ? { ...it, Enabled: e.target.checked } : it)))}
                        />
                        <span>{idx + 1}. {pluginNameMap[item.PluginId] ?? item.PluginId}</span>
                        {isRunningThis && <b style={{ fontSize: 12 }}>({t.run.queueActive})</b>}
                      </label>
                      <div style={{ display: 'flex', gap: 6 }}>
                        <button onClick={() => moveQueueItem(idx, -1)} disabled={idx === 0}>{t.run.moveUp}</button>
                        <button onClick={() => moveQueueItem(idx, 1)} disabled={idx === queueDraft.length - 1}>{t.run.moveDown}</button>
                        <button onClick={() => mutateQueue(prev => prev.filter((_, i) => i !== idx))}>{t.run.remove}</button>
                      </div>
                    </div>
                  );
                })}
              </div>
            )}
          </section>

          {cfgDraft && (
            <section style={{ background: '#1e293b', borderRadius: 10, padding: 16, marginBottom: 20 }}>
              <h3 style={{ marginTop: 0 }}>{t.run.settingsTitle}</h3>
              <div style={{ display: 'flex', flexWrap: 'wrap', gap: 12, alignItems: 'center', fontSize: 13 }}>
                <label>{t.run.windowTitle}: <input value={cfgDraft.WindowTitle} onChange={e => setCfgDraft({ ...cfgDraft, WindowTitle: e.target.value })} style={{ background: '#0f172a', color: '#e2e8f0', border: '1px solid #334155', borderRadius: 4, padding: '4px 8px' }} /></label>
                <label>{t.run.targetFps}: <input type="number" value={cfgDraft.TargetFps} onChange={e => setCfgDraft({ ...cfgDraft, TargetFps: Number(e.target.value) || 30 })} style={{ width: 64, background: '#0f172a', color: '#e2e8f0', border: '1px solid #334155', borderRadius: 4, padding: '4px 8px' }} /></label>
                <label>{t.run.clientLocale}: <select value={cfgDraft.ClientLocale} onChange={e => setCfgDraft({ ...cfgDraft, ClientLocale: e.target.value })} style={{ background: '#0f172a', color: '#e2e8f0', border: '1px solid #334155', borderRadius: 4, padding: '4px 8px' }}><option value="zh-CN">zh-CN</option></select></label>
                <label>{t.run.uiLocale}: <select value={cfgDraft.UiLocale} onChange={e => setCfgDraft({ ...cfgDraft, UiLocale: e.target.value })} style={{ background: '#0f172a', color: '#e2e8f0', border: '1px solid #334155', borderRadius: 4, padding: '4px 8px' }}><option value="zh-CN">zh-CN</option></select></label>
                <label><input type="checkbox" checked={cfgDraft.BackgroundInput} onChange={e => setCfgDraft({ ...cfgDraft, BackgroundInput: e.target.checked })} /> {t.run.backgroundInput}</label>
                <button onClick={() => send({ action: 'updateConfig', config: cfgDraft })} style={{ background: '#10b981', color: '#fff', border: 0, padding: '6px 12px', borderRadius: 6, cursor: 'pointer' }}>{t.run.saveConfig}</button>
              </div>
            </section>
          )}
          <section style={{ background: '#1e293b', borderRadius: 10, padding: 16 }}>
            <h3 style={{ marginTop: 0 }}>{t.run.recentHistory}</h3>
            {status.history.length === 0 ? <p style={{ color: '#94a3b8' }}>{t.run.noHistory}</p> : (
              <ul style={{ paddingLeft: 18, margin: 0 }}>
                {status.history.map(h => <li key={h.Id}>{h.PluginId} - {h.Outcome} ({h.StartedUtc})</li>)}
              </ul>
            )}
          </section>
        </>
      )}

      {tab === 'map' && (
        <section style={{ background: '#1e293b', borderRadius: 10, padding: 16 }}>
          <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: 12, flexWrap: 'wrap', gap: 8 }}>
            <div>
              <b>{t.map.title}</b>
              <span style={{ marginLeft: 10, fontSize: 12, color: '#94a3b8' }}>
                {t.map.hintPrefix} {routeDraft.length} {t.map.hintUnit}{routeDirty ? t.map.unsaved : ''}{t.map.hintSuffix}
              </span>
            </div>
            <div style={{ display: 'flex', gap: 8 }}>
              <button onClick={() => { markRouteDirty(); const next = routeDraft.slice(0, -1); setRouteDraft(next); setSelectedWp(null); send({ action: 'validateRoute', waypoints: next }); }}>{t.map.undoLast}</button>
              <button onClick={() => { markRouteDirty(); setRouteDraft(DEFAULT_WAYPOINTS); setSelectedWp(null); send({ action: 'validateRoute', waypoints: DEFAULT_WAYPOINTS }); }}>{t.map.resetDefault}</button>
              <button onClick={() => send({ action: 'validateRoute', waypoints: routeDraft })}>{t.map.validateRoute}</button>
              <button
                onClick={() => { routeDirtyRef.current = false; setRouteDirty(false); setSelectedWp(null); send({ action: 'planRoute', waypoints: routeDraft }); }}
                style={{ background: '#0ea5e9', color: '#fff', border: 0, padding: '6px 12px', borderRadius: 6, cursor: 'pointer' }}
              >{t.map.planRoute}</button>
              <button
                onClick={saveRoute}
                style={{ background: '#10b981', color: '#fff', border: 0, padding: '6px 12px', borderRadius: 6, cursor: 'pointer' }}
              >{t.map.saveRoute}</button>
            </div>
          </div>

          {blockedCount > 0 && (
            <div style={{ background: '#7f1d1d', color: '#fecaca', borderRadius: 6, padding: '8px 12px', marginBottom: 10, fontSize: 13 }}>
              {t.map.blockedCountPrefix} {blockedCount} {t.map.blockedCountSuffix}
            </div>
          )}

          <canvas
            ref={canvasRef}
            width={760}
            height={380}
            onMouseDown={handleMapMouseDown}
            onMouseMove={handleMapMouseMove}
            onMouseUp={handleMapMouseUp}
            onMouseLeave={handleMapMouseUp}
            style={{ border: '1px solid #334155', borderRadius: 8, cursor: draggingWp !== null ? 'grabbing' : 'crosshair', maxWidth: '100%' }}
          />

          {selectedWp !== null && routeDraft[selectedWp] && (
            <div style={{ marginTop: 12, background: '#0f172a', borderRadius: 8, padding: '10px 14px', display: 'flex', alignItems: 'center', gap: 14, flexWrap: 'wrap', fontSize: 13 }}>
              <b>{t.map.selectedWaypoint} #{selectedWp + 1}</b>
              <span>({routeDraft[selectedWp].X}, {routeDraft[selectedWp].Y})</span>
              <span style={{ color: selectedCheck && !selectedCheck.Walkable ? '#f87171' : '#4ade80' }}>
                {selectedCheck && !selectedCheck.Walkable ? `${t.map.terrainBlocked} (${selectedCheck.Surface})` : `${t.map.terrainWalkable}${selectedCheck ? ` (${selectedCheck.Surface})` : ''}`}
              </span>
              <label>
                {t.map.actionTag}:{' '}
                <select
                  value={routeDraft[selectedWp].ActionTag ?? 'pass'}
                  onChange={e => {
                    const tag = e.target.value;
                    markRouteDirty();
                    setRouteDraft(prev => prev.map((wp, i) => (i === selectedWp ? { ...wp, ActionTag: tag } : wp)));
                  }}
                  style={{ background: '#1e293b', color: '#e2e8f0', border: '1px solid #334155', borderRadius: 4, padding: '4px 8px' }}
                >
                  <option value="pass">{t.map.tagPass}</option>
                  <option value="collect">{t.map.tagCollect}</option>
                  <option value="interact">{t.map.tagInteract}</option>
                </select>
              </label>
              <button
                onClick={() => {
                  markRouteDirty();
                  const next = routeDraft.filter((_, i) => i !== selectedWp);
                  setRouteDraft(next);
                  setSelectedWp(null);
                  send({ action: 'validateRoute', waypoints: next });
                }}
                style={{ background: '#ef4444', color: '#fff', border: 0, padding: '5px 10px', borderRadius: 6, cursor: 'pointer' }}
              >{t.map.deleteWaypoint}</button>
            </div>
          )}
        </section>
      )}

      {tab === 'workshop' && (
        <section style={{ background: '#1e293b', borderRadius: 10, padding: 16 }}>
          <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: 12 }}>
            <h3 style={{ margin: 0 }}>{t.workshop.title}</h3>
            <button
              onClick={() => send({ action: 'importWorkshopZip' })}
              style={{ background: '#2563eb', color: '#fff', border: 0, padding: '6px 12px', borderRadius: 6, cursor: 'pointer' }}
            >{t.workshop.importZip}</button>
          </div>
          <table style={{ width: '100%', borderCollapse: 'collapse', fontSize: 13 }}>
            <thead>
              <tr style={{ textAlign: 'left', borderBottom: '1px solid #334155' }}>
                <th style={{ padding: 8 }}>{t.workshop.colName}</th>
                <th style={{ padding: 8 }}>{t.workshop.colVersion}</th>
                <th style={{ padding: 8 }}>{t.workshop.colSource}</th>
                <th style={{ padding: 8 }}>{t.workshop.colDigest}</th>
                <th style={{ padding: 8 }}>{t.workshop.colIsolation}</th>
                <th style={{ padding: 8 }}>{t.workshop.colActions}</th>
              </tr>
            </thead>
            <tbody>
              {(status.workshopPacks && status.workshopPacks.length > 0 ? status.workshopPacks : [
                { Id: 'builtin.sprout-valley', Name: t.workshop.builtinPackName, Version: '0.1.0', Source: 'BuiltIn', Digest: 'sha256:local', HasLocalOverride: false }
              ]).map(pack => (
                <tr key={pack.Id} style={{ borderBottom: '1px solid #1e293b' }}>
                  <td style={{ padding: 8 }}>{pack.Name}</td>
                  <td style={{ padding: 8 }}>{pack.Version}</td>
                  <td style={{ padding: 8 }}>{pack.Source}</td>
                  <td style={{ padding: 8 }}><code>{pack.Digest}</code></td>
                  <td style={{ padding: 8 }}>{pack.HasLocalOverride ? t.workshop.overrideEnabled : t.workshop.readOnlyBaseline}</td>
                  <td style={{ padding: 8, display: 'flex', gap: 6 }}>
                    {pack.HasLocalOverride ? (
                      <button onClick={() => send({ action: 'revertLocalOverride', packId: pack.Id })}>{t.workshop.revertOverride}</button>
                    ) : (
                      <button onClick={() => send({ action: 'createLocalOverride', packId: pack.Id })}>{t.workshop.createOverride}</button>
                    )}
                    <button onClick={() => send({ action: 'activateWorkshopPack', packId: pack.Id })} style={{ background: status.activeWorkshopPackId === pack.Id ? '#10b981' : '#3b82f6', color: '#fff', border: 0, padding: '4px 10px', borderRadius: 4, cursor: 'pointer' }}>{status.activeWorkshopPackId === pack.Id ? t.workshop.activePack : t.workshop.activatePack}</button>
                    <button onClick={() => send({ action: 'exportWorkshopPack', packId: pack.Id })}>{t.workshop.exportZip}</button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </section>
      )}
    </div>
  );
}
