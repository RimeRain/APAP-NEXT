import { useEffect, useRef, useState } from 'react';
import { getUiStrings } from './i18n';

interface PluginMeta { Id: string; DisplayName: string; Version: string; Description: string; }
interface HistoryRow { Id: number; PluginId: string; StartedUtc: string; Outcome: string; }
interface Waypoint { X: number; Y: number; ActionTag?: string; }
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
  history: HistoryRow[];
  waypoints?: Waypoint[];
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
    workshopPacks: []
  });
  const [routeDraft, setRouteDraft] = useState<Waypoint[]>(DEFAULT_WAYPOINTS);
  const [routeDirty, setRouteDirty] = useState(false);
  const [cfgDraft, setCfgDraft] = useState<AppConfigModel | null>(null);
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
      if (parsed.config) {
        setCfgDraft(prev => prev ?? parsed.config!);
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

    routeDraft.forEach((wp, i) => {
      ctx.fillStyle = i === 0 ? '#22c55e' : '#f59e0b';
      ctx.beginPath();
      const pt = worldToCanvas(wp.X, wp.Y, canvas.width, canvas.height);
      ctx.arc(pt.x, pt.y, 6, 0, Math.PI * 2);
      ctx.fill();
      ctx.fillStyle = '#e2e8f0';
      ctx.font = '11px system-ui';
      ctx.fillText(`${i + 1} (${wp.X},${wp.Y})`, pt.x + 9, pt.y + 4);
    });
  }, [tab, routeDraft]);

  const markDirty = () => {
    routeDirtyRef.current = true;
    setRouteDirty(true);
  };

  const handleMapClick = (e: React.MouseEvent<HTMLCanvasElement>) => {
    const rect = e.currentTarget.getBoundingClientRect();
    const scaleX = e.currentTarget.width / rect.width;
    const scaleY = e.currentTarget.height / rect.height;
    const world = canvasToWorld((e.clientX - rect.left) * scaleX, (e.clientY - rect.top) * scaleY, e.currentTarget.width, e.currentTarget.height);
    markDirty();
    setRouteDraft(prev => [...prev, { X: world.x, Y: world.y, ActionTag: 'pass' }]);
  };

  const saveRoute = () => {
    routeDirtyRef.current = false;
    setRouteDirty(false);
    send({ action: 'saveRoute', waypoints: routeDraft });
  };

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
          <section style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fill, minmax(280px, 1fr))', gap: 12, marginBottom: 20 }}>
            {status.plugins.map(p => (
              <div key={p.Id} style={{ background: '#1e293b', borderRadius: 10, padding: 16 }}>
                <div style={{ fontWeight: 700 }}>{p.DisplayName} <small>v{p.Version}</small></div>
                <p style={{ fontSize: 13, color: '#94a3b8' }}>{p.Description}</p>
                <button
                  onClick={() => send({ action: 'startPlugin', pluginId: p.Id })}
                  style={{ background: '#3b82f6', color: '#fff', border: 0, padding: '6px 14px', borderRadius: 6, cursor: 'pointer' }}
                >{t.run.startPlugin}</button>
              </div>
            ))}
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
          <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: 12 }}>
            <div>
              <b>{t.map.title}</b>
              <span style={{ marginLeft: 10, fontSize: 12, color: '#94a3b8' }}>
                {t.map.hintPrefix} {routeDraft.length} {t.map.hintUnit}{routeDirty ? t.map.unsaved : ''}{t.map.hintSuffix}
              </span>
            </div>
            <div style={{ display: 'flex', gap: 8 }}>
              <button onClick={() => { markDirty(); setRouteDraft(prev => prev.slice(0, -1)); }}>{t.map.undoLast}</button>
              <button onClick={() => { markDirty(); setRouteDraft(DEFAULT_WAYPOINTS); }}>{t.map.resetDefault}</button>
              <button
                onClick={() => { routeDirtyRef.current = false; setRouteDirty(false); send({ action: 'planRoute', waypoints: routeDraft }); }}
                style={{ background: '#0ea5e9', color: '#fff', border: 0, padding: '6px 12px', borderRadius: 6, cursor: 'pointer' }}
              >{t.map.planRoute}</button>
              <button
                onClick={saveRoute}
                style={{ background: '#10b981', color: '#fff', border: 0, padding: '6px 12px', borderRadius: 6, cursor: 'pointer' }}
              >{t.map.saveRoute}</button>
            </div>
          </div>
          <canvas
            ref={canvasRef}
            width={760}
            height={380}
            onClick={handleMapClick}
            style={{ border: '1px solid #334155', borderRadius: 8, cursor: 'crosshair', maxWidth: '100%' }}
          />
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
