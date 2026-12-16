import { ReviewContext } from './Discoveries';
import { memo, useContext, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react';
import { copy as c } from './copy';
import { hasHost, request, send, type Discovery, type MapId, type Status } from './host';
import { keyOf, progress, types, type Route } from './routes';

type View = { x: number; y: number; scale: number };
type Mode = 'route' | 'follow' | 'full' | 'manual';
const Layer = memo(function Layer({ route, scale, selected, step }: {
  route: Route; scale: number; selected: boolean; step: number;
}) {
  const points = route.points;
  let current = points.length - 1;
  while (current >= 0 && points[current].index > step) current--;
  return <g opacity={selected || step >= 0 ? 1 : .52}>
    {points.map((p, i) => {
      const prev = points[i - 1];
      if (!prev || p.type === 'Teleport') return null;
      const d = `M${prev.x} ${prev.y}L${p.x} ${p.y}`;
      return <g key={i} fill="none"><path d={d} stroke="var(--paper)" strokeWidth={6 / scale} />
        <path d={d} className={p.index < step ? 'done' : p.segment} strokeWidth={(selected ? 3.5 : 2) / scale}
          strokeDasharray={p.segment === 'ground' ? `${7 / scale} ${3 / scale}` : undefined} /></g>;
    })}
    {points.map((p, i) => <g key={i} transform={`translate(${p.x} ${p.y}) scale(${1 / scale})`} className="pin">
      <title>{`${route.file.name} · ${types[p.type] ?? p.type} ${p.tp}\nX ${p.x}  Y ${-p.y}  高度 ${p.height ?? '未提供'}\n步骤 ${p.index + 1} · 停留 ${p.delay} ms`}</title>
      {current === i && <circle r="17" fill="var(--amber)" stroke="var(--paper)" strokeWidth="3" />}
      <circle r={i >= 99 ? 13 : 10} fill={i < current ? 'var(--sage)' : 'var(--coffee)'} stroke="var(--paper)" strokeWidth="2" />
      <text y="4">{i + 1}</text>
      {p.type === 'Teleport' && <><rect x="-16" y="-35" width="32" height="19" rx="6" fill="var(--ink)" /><text y="-22">TP</text></>}
    </g>)}
  </g>;
});

// A world buoy provides the observer's coordinates only.
function pendingBuoy(hit: Discovery) {
  return hit.source === 'world_observer' && !hit.group && !hit.estimate;
}

export function mapTargets(items: Discovery[], mapId: MapId) {
  const targets: Discovery[] = [];
  for (const item of items) {
    if (item.mapId !== mapId || !Object.hasOwn(c.discoverySources, item.source) ||
        !['egg', 'special_kibo'].includes(item.kind) || Math.abs(item.x) > 4096 || Math.abs(item.y) > 4096) continue;
    if (pendingBuoy(item)) continue;
    if (item.group && targets.some(t => item.group!.members.includes(t.id))) continue;
    const point = item.group ?? item.estimate ?? item;
    targets.push({ ...item, x: point.x, y: point.y });
    if (targets.length === 128) break;
  }
  return targets;
}

// Keep each pin anchored to its evidence coordinate. Fan out nearby glyphs in screen pixels.
export function layoutPins(items: Discovery[], scale: number) {
  const occupied: { x: number; y: number }[] = [];
  return items.map(hit => {
    const x = hit.x * scale, y = -hit.y * scale;
    let dx = 0, dy = -22;
    for (let i = 0; i < 16 && occupied.some(p => Math.hypot(p.x - x - dx, p.y - y - dy) < 26); i++) {
      const angle = Math.PI * (i % 8) / 4;
      const radius = i < 8 ? 32 : 60;
      dx = Math.round(Math.cos(angle) * radius);
      dy = Math.round(Math.sin(angle) * radius);
    }
    occupied.push({ x: x + dx, y: y + dy });
    return { hit, dx, dy };
  });
}

function Target({ hit, scale, historical, dx, dy }: {
  hit: Discovery; scale: number; historical: boolean; dx: number; dy: number;
}) {
  const { open } = useContext(ReviewContext);
  const egg = hit.kind === 'egg';
  const observer = !!hit.group || (!hit.estimate && hit.source !== 'minimap_estimate');
  const label = `${historical ? '历史' : '本次'} · ${egg ? '蛋' : '特殊奇波'} #${hit.id} · ${hit.group ? `${egg ? '疑似巢穴' : '疑似同一奇波'} · ${hit.group.members.length} 次观测` : hit.estimate ? (hit.estimate.site ? (egg ? '候选巢穴' : '候选栖息点') : '方位交会') : c.discoverySources[hit.source]} X ${hit.x.toFixed(1)}  Y ${hit.y.toFixed(1)}`;
  const color = egg ? '#a85a00' : '#713cb5';
  return <g className={observer ? 'targetPin observationPin' : 'targetPin'} transform={`translate(${hit.x} ${-hit.y}) scale(${1 / scale})`}
    role="button" tabIndex={0} onPointerDown={e => e.stopPropagation()} onClick={() => open(hit)}
    onKeyDown={e => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); open(hit); } }} aria-label={label} opacity={historical ? .9 : 1}>
    <title>{label}</title>
    <g pointerEvents="none">
      <line x2={dx} y2={dy} stroke="#fff" strokeWidth="4" />
      <line x2={dx} y2={dy} stroke={color} strokeWidth="2" strokeDasharray={observer ? '3 2' : undefined} />
    </g>
    <circle r="3" fill={color} stroke="#fff" strokeWidth="1.5" />
    <g transform={`translate(${dx} ${dy + 20})`}>
    <circle cy="-20" r="11" fill={color} stroke="#fff" strokeWidth="2" />
    {egg ? <g><path d="M0 -28C-6 -28 -9 -13 0 -13S6 -28 0 -28Z" fill="#fff9eb" />
      <circle cy="-19" r="3" fill="#ffc54a" /></g> :
      <path d="M0 -28L2.6 -23L8 -20L2.6 -17L0 -12L-2.6 -17L-8 -20L-2.6 -23Z" fill="#fff" />}
    {observer && <g>
      <circle cx="9" cy="-28" r="6.5" fill="#47352a" stroke="#fff" />
      <text x="9" y="-24" textAnchor="middle" fill="white" fontWeight="bold" fontSize="11">?</text>
    </g>}
    </g>
  </g>;
}

export function WorldMap({ status, mapId, routes, preview, active }: {
  status?: Status; mapId: MapId; routes: Route[]; preview?: Route; active?: Route;
}) {
  const svg = useRef<SVGSVGElement>(null);
  const [size, resize] = useState({ w: 600, h: 420 });
  const [mode, setMode] = useState<Mode>('full');
  const [failed, setFailed] = useState(false);
  const [manual, setManual] = useState<View>({ x: 0, y: 0, scale: 1 });
  const drag = useRef<{ startX: number; startY: number; view: View } | null>(null);
  const [eggs, showEggs] = useState(true);
  const [kibos, showKibos] = useState(true);
  const [history, setHistory] = useState<Discovery[]>([]);
  const [allRuns, showAll] = useState(false);
  const [historyError, setHistoryError] = useState(false);
  const { state, focus, clear, open } = useContext(ReviewContext);
  const selectedHit = focus?.mapId === mapId ? focus : undefined;
  const live = status?.task?.observations ?? [];
  const useLastRun = !status?.task?.busy && !live.length;
  useEffect(() => {
    if (!hasHost || (!useLastRun && !allRuns)) return;
    let current = true;
    setHistoryError(false);
    request('listDiscoveries', {}).then(rows => {
      if (current) setHistory(rows.filter(r => r.mapId === mapId));
    }, () => { if (current) setHistoryError(true); });
    return () => { current = false; };
  }, [mapId, useLastRun, allRuns]);
  const historical = useMemo(() => {
    const run = history[0]?.frameId.split(':')[0];
    return history.filter(h => state(h) === 'active' &&
      (allRuns || (useLastRun && h.frameId.split(':')[0] === run)));
  }, [history, allRuns, useLastRun, state]);
  const liveIds = new Set(live.map(h => h.id));
  const rows = [...live.filter(h => state(h) === 'active'), ...historical.filter(h => !liveIds.has(h.id))];
  const buoys = rows.filter(h => h.mapId === mapId && pendingBuoy(h));
  const pending = buoys.filter(h => h.kind === 'egg');
  const pendingKibo = buoys.filter(h => h.kind === 'special_kibo');
  const pins = mapTargets(rows, mapId);
  const visible = (hit: Discovery) => hit.kind === 'egg' ? eggs : kibos;
  const lastPin = pins.find(visible);
  const displayed = selectedHit ? [selectedHit, ...pins.filter(p => p.id !== selectedHit.id && !p.group?.members.includes(selectedHit.id))] : pins;
  const pose = status?.pose;
  const x = pose?.x, y = pose?.y == null ? null : -pose.y;
  const tracked = x != null && y != null;
  const [lastReading, setLastReading] = useState<{ map: MapId; text: string }>();
  useEffect(() => {
    if (x != null && y != null) {
      setLastReading({ map: mapId, text: `X ${x.toFixed(2)}  Y ${(-y).toFixed(2)}` });
      return;
    }
    const timer = window.setTimeout(() => setLastReading(undefined), 1500);
    return () => window.clearTimeout(timer);
  }, [mapId, x, y]);
  const [trail, setTrail] = useState<string[]>([]);
  useEffect(() => { setTrail(tracked ? old => [...old.slice(-119), `${x},${y}`] : []); }, [x, y]);
  useLayoutEffect(() => {
    const observer = new ResizeObserver(([entry]) => {
      const { width: w, height: h } = entry.contentRect;
      if (w && h) resize({ w, h });
    });
    observer.observe(svg.current!);
    return () => observer.disconnect();
  }, []);
  const { w, h } = size;
  useEffect(() => {
    if (!selectedHit) return;
    setManual({ x: selectedHit.x, y: -selectedHit.y, scale: 2 });
    setMode('manual');
  }, [selectedHit]);
  const full = { x: 0, y: 0, scale: Math.min(w, h) / 8192 };
  const fit = useMemo(() => {
    let left = Infinity, right = -Infinity, top = Infinity, bottom = -Infinity;
    for (const route of routes) for (const p of route.points) {
      left = Math.min(left, p.x); right = Math.max(right, p.x);
      top = Math.min(top, p.y); bottom = Math.max(bottom, p.y);
    }
    if (!Number.isFinite(left)) return;
    return { x: (left + right) / 2, y: (top + bottom) / 2,
      scale: Math.min(Math.max(1, w - 108) / Math.max(40, right - left), Math.max(1, h - 116) / Math.max(40, bottom - top), 16) };
  }, [routes, w, h]);
  useEffect(() => { setFailed(false); }, [status?.atlasReady]);
  const follow = tracked ? { x, y, scale: Math.min(w / 480, h / 300) } : undefined;
  const view = mode === 'manual' ? manual : mode === 'full' ? full : mode === 'follow' ? follow ?? full : fit ?? full;
  const { scale } = view;
  function zoom(factor: number, dx = 0, dy = 0) {
    const next = Math.min(32, Math.max(full.scale * .65, scale * factor));
    const shift = 1 / scale - 1 / next;
    setManual({ scale: next, x: view.x + dx * shift, y: view.y + dy * shift });
    setMode('manual');
  }
  useLayoutEffect(() => {
    const el = svg.current!;
    function wheel(e: WheelEvent) {
      e.preventDefault();
      const rect = el.getBoundingClientRect();
      zoom(Math.exp(-Math.sign(e.deltaY) * .21), e.clientX - rect.left - w / 2, e.clientY - rect.top - h / 2);
    }
    el.addEventListener('wheel', wheel, { passive: false });
    return () => el.removeEventListener('wheel', wheel);
  });
  const angle = (v?: number | null) => v == null ? '—' : `${v.toFixed(1)}°`;
  const { step } = progress(status?.task ?? null);
  return <article className="atlas">
    <section className="toolbar"><strong>{c.maps[mapId]}</strong>
      <button disabled={!fit} aria-pressed={mode === 'route'} onClick={() => setMode('route')}>适应路线</button>
      <button disabled={!tracked} aria-pressed={mode === 'follow'} onClick={() => setMode('follow')}>跟随角色</button>
      <button aria-pressed={mode === 'full'} onClick={() => setMode('full')}>完整全景</button>
    </section>
    <section className="targetTools">
      <label><input type="checkbox" checked={eggs} onChange={e => showEggs(e.target.checked)} />
        <i className="eggKey" />蛋 {pins.filter(h => h.kind === 'egg').length}</label>
      {eggs && pending.length > 0 && <button onClick={() => open(pending[0], pending.map(h => h.id))}>
        待定位蛋 · {pending.length} 次观测</button>}
      <label><input type="checkbox" checked={kibos} onChange={e => showKibos(e.target.checked)} />
        <i className="kiboKey" />奇波 {pins.filter(h => h.kind === 'special_kibo').length}</label>
      {kibos && pendingKibo.length > 0 && <button onClick={() => open(pendingKibo[0], pendingKibo.map(h => h.id))}>
        待定位奇波 · {pendingKibo.length} 次观测</button>}
      {useLastRun && history.length > 0 && !allRuns && <small>最近一次发现</small>}
      <button aria-pressed={allRuns} onClick={() => showAll(!allRuns)}>历史点位</button>
      <button disabled={!lastPin} onClick={() => {
        if (lastPin) { setManual({ x: lastPin.x, y: -lastPin.y, scale: Math.min(w, h) / 360 }); setMode('manual'); }
      }}>定位最新</button>
    </section>
    <div className="chart">
      <svg ref={svg} aria-label={c.maps[mapId]} onPointerDown={e => {
        if (e.button !== 0) return;
        e.currentTarget.setPointerCapture(e.pointerId);
        drag.current = { startX: e.clientX, startY: e.clientY, view };
      }} onLostPointerCapture={() => { drag.current = null; }} onPointerMove={e => {
        if (!drag.current) return;
        const { startX, startY, view: origin } = drag.current;
        setMode('manual');
        setManual({ ...origin, x: origin.x - (e.clientX - startX) / origin.scale, y: origin.y - (e.clientY - startY) / origin.scale });
      }}>
        <g transform={`translate(${w / 2} ${h / 2}) scale(${scale}) translate(${-view.x} ${-view.y})`}>
          {status?.atlasReady && <image href={`https://atlas.example/${mapId}.jpg`} onLoad={e => {
            e.currentTarget.dataset.loaded = 'true';
            setFailed(false);
          }} onError={() => setFailed(true)} x="-4096" y="-4096" width="8192" height="8192" />}
          {routes.map(r => <Layer key={keyOf(r.file)} route={r} scale={scale} selected={r === preview} step={r === active ? step : -1} />)}
          {tracked && <g pointerEvents="none"><polyline points={trail.join(' ')} stroke="var(--trail)" strokeWidth={3 / scale} fill="none" />
            <g transform={`translate(${x} ${y}) scale(${1 / scale})`}>
              {pose?.camera != null && <path transform={`rotate(${pose.camera})`} d="M0 0L-36 -62Q0 -84 36 -62Z" stroke="var(--coffee)" fill="var(--amber)" fillOpacity=".42" />}
              {pose?.motion != null && <path transform={`rotate(${pose.motion})`} d="M0 0V-48M-8 -39L0 -48L8 -39" stroke="var(--trail)" strokeWidth="4" fill="none" />}
              <g transform={`rotate(${pose?.bearing ?? 0})`} fill="var(--rust)" stroke="var(--paper)" strokeWidth="2">
                {pose?.bearing == null ? <circle r="8" /> : <path d="M0 -16L11 11L0 6L-11 11Z" />}
              </g>
            </g></g>}
          {layoutPins(displayed.filter(visible), scale).reverse().map(pin =>
            <Target key={pin.hit.id} {...pin} scale={scale} historical={!liveIds.has(pin.hit.id)} />)}
        </g>
      </svg>
      {selectedHit && <button className="clearFocus" onClick={clear}>退出定位 #{selectedHit.id}</button>}
      {historyError && <small role="alert" className="mapHint">历史点位读取失败</small>}
      {(!status?.atlasReady || failed) && <small className="mapHint">{failed ? '底图加载失败' : '等待本地底图'}</small>}
      <div className="zoom"><button aria-label="放大" onClick={() => zoom(1.35)}>+</button><small>{(scale / full.scale).toFixed(1)}×</small><button aria-label="缩小" onClick={() => zoom(1 / 1.35)}>−</button></div>
    </div>
    <section className="legend"><span>飞行</span><span>地面</span><span>冲刺</span><span>已完成</span><small>？为发现时角色位置 · 实心为目标估算位置</small></section>
    <section className="readout"><strong>{tracked ? `X ${x.toFixed(2)}  Y ${(-y).toFixed(2)}` : lastReading?.map === mapId ? '上次定位 · ' + lastReading.text : '等待定位'}</strong>
      <small>角色 {angle(pose?.bearing)}　镜头 {angle(pose?.camera)}　运动 {angle(pose?.motion)}　匹配 {pose?.score?.toFixed(3) ?? '—'}</small></section>
    <section><small>{pose?.message || c.idle}</small>{pose?.ready && <button disabled={status?.task?.busy} onClick={() => send('anchor')}>{c.anchor}</button>}</section>
  </article>;
}
