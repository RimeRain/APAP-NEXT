import { useEffect, useMemo, useState } from 'react';
import { createRoot } from 'react-dom/client';
import './style.css';
import { connectHost, hasHost, mountKeys, request, send, type HostReady, type Status, type MapId, type Config, type Kind, type TaskId } from './host';
import { copy as c } from './copy';
import { Panel, Selection, duration } from './Panels';
import { Discoveries } from './Discoveries';
import { WorldMap } from './WorldMap';
import { keyOf, move, progress, useCatalog } from './routes';

const icons = [
  'M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20M16 8l-2 6-6 2 2-6z',
  'M7 5h10a3.5 3.5 0 0 1 0 7H7a3.5 3.5 0 0 0 0 7h10M7 5a2 2 0 1 1-4 0 2 2 0 1 1 4 0M21 19a2 2 0 1 1-4 0 2 2 0 1 1 4 0',
  'M3 6h4m5 0h9M3 12h10m5 0h3M3 18h4m5 0h9M7 4h5v4H7zM13 10h5v4h-5zM7 16h5v4H7z',
  'M3 9V7q0-4 4-4h10q4 0 4 4v2M3 10h18v10H3zM10 9h4v5h-4zM7 4v5m10-5v5',
  'M3 10a9 9 0 1 1 2 8M3 4v6h6m3-3v6l4 2',
  'M12 2l2.7 7.3L22 12l-7.3 2.7L12 22l-2.7-7.3L2 12l7.3-2.7Z',
];
function App() {
  const [tab, setTab] = useState(0);
  const [visited, setVisited] = useState<number[]>([]);
  const [switching, setSwitching] = useState(false);
  const [error, setError] = useState('');
  const [reply, setReply] = useState<HostReady>();
  const [s, setStatus] = useState<Status>();
  const [files, setFiles] = useState<Partial<Record<Kind, Config>>>({});
  const [taskId, setTask] = useState<TaskId>('patrol');
  const [destination, setDestination] = useState('');
  const [starting, setStarting] = useState(false);
  const [revision, refresh] = useState(0);
  const [keys, setKeys] = useState<string[]>([]);
  const [scanPulse, setScanPulse] = useState(true);
  const [terrainBoost, setTerrainBoost] = useState(false);
  const [escape, setEscape] = useState(false);
  const [autoAnchor, setAnchor] = useState(true);
  const [mountKey, setMount] = useState(() => {
    const stored = localStorage.getItem('apap.mountKey');
    return stored === 'None' ? 'Space' : mountKeys.find(k => k === stored) ?? 'T';
  });
  const mapId = s?.mapId ?? 'felis';
  const task = s?.task;
  const locked = starting || !!task?.busy || switching;
  const patrol = taskId === 'patrol' || taskId === 'shiny';
  const catalog = useCatalog(!!reply && !reply.smoke, revision);
  const available = useMemo(() => catalog.routes.filter(r => r.mapId === mapId), [catalog.routes, mapId]);
  const preview = available.find(r => keyOf(r.file) === keyOf(files.routes));
  const queue = useMemo(() => keys.flatMap(k => available.filter(r => keyOf(r.file) === k)), [keys, available]);
  const layers = useMemo(() => preview ? [...queue.filter(r => r !== preview), preview] : queue, [queue, preview]);
  const selected = queue.length ? queue : layers;
  const { step, total, queue: current } = progress(task ?? null);
  const active = task?.running && !!task.taskId && patrol ? selected[current] : undefined;
  const selection = useMemo(() => ({ locked, mapId, select(kind: Kind, file?: Config) {
    setFiles(prev => ({ ...prev, [kind]: file }));
    if (kind === 'routes') setKeys([]);
    if (file) refresh(n => n + 1);
  } }), [locked, mapId]);
  async function gameMap(command: 'detectMap' | 'switchMap') {
    setStarting(true); setError('');
    try { await request(command, {}); }
    catch (e) { setError((e as Error).message); }
    finally { setStarting(false); }
  }
  async function changeMap(mapId: MapId) {
    setSwitching(true); setError('');
    try { await request('setMap', { mapId }); setKeys([]); setFiles(f => ({ ...f, routes: undefined })); }
    catch (e) { setError((e as Error).message); }
    finally { setSwitching(false); }
  }
  const readyToStart = patrol ? selected.length > 0 && (taskId !== 'shiny' || !!files.rotations) :
    taskId === 'menu' ? !!destination.trim() : !!files['daily-chests'];
  async function startTask() {
    setStarting(true); setError('');
    const routes = selected.map(r => r.file);
    try {
      await request('taskStart', taskId === 'menu' ? { taskId, destination: destination.trim() } :
        taskId === 'daily_chest' ? { taskId, manifest: files['daily-chests'], autoAnchor } :
          { taskId, route: routes[0], routes: routes.length > 1 ? routes : undefined, rotation: taskId === 'shiny' ? files.rotations : undefined, mountKey, autoAnchor, terrainBoost, escape,
            scanPulse: taskId === 'patrol' ? scanPulse : undefined });
    } catch (e) { setError((e as Error).message); }
    finally { setStarting(false); }
  }
  useEffect(() => connectHost(setReply, setStatus), []);

  useEffect(() => {
    if (!reply || !s) return;
    const ready = () => {
      document.title = `${c.brand} · ${reply.greeting}`;
    };
    if (!reply.smoke) { ready(); return; }
    // Smoke mode disables capture in the host. Require both task IPC replies before signalling success.
    request('taskStart', { taskId: 'menu', destination: '' }).then(
      () => setError(c.malformed),
      e => {
        if (e.message === c.captureRequired) request('taskStop', {}).then(async () => {
          if (s.atlasReady) {
            const atlas = document.querySelector<SVGImageElement>('.chart image');
            if (!atlas) throw Error('Missing atlas element');
            document.title = 'Smoke · loading atlas';
            for (let n = 0; !atlas.dataset.loaded && n < 150; n++)
              await new Promise(resolve => setTimeout(resolve, 100));
            if (!atlas.dataset.loaded || !atlas.getBoundingClientRect().width) throw Error('Empty atlas');
          }
          ready();
        }).catch(err => { document.title = `Smoke · ${err.message}`; setError(err.message); });
        else setError(e.message);
      },
    );
  }, [reply, !!s]);

  function navigate(i: number) {
    setTab(i); if (i && !visited.includes(i)) setVisited([...visited, i]);
  }
  const windowState = s?.pid ? `${s.pid} · ${s.minimized ? c.minimized : s.foreground ? c.front : c.back}` : c.absent;
  return <main>
    <aside className="rail">
      <div className="brand"><b>✦</b><div>{c.brand}<small>{c.game}</small></div></div>
      <nav>{c.tabs.map((title, i) => <button key={title} aria-pressed={tab === i} onClick={() => navigate(i)}>
        <svg viewBox="0 0 24 24" aria-hidden="true"><path d={icons[i]} /></svg>{title}</button>)}</nav>
      <footer><span className={`badge ${s?.panic ? 'bad' : s ? 'ok' : ''}`}>{s?.panic ? c.stopped : s ? '宿主已连接' : hasHost ? c.connecting : '浏览器预览'}</span>
        <small>{s?.state}</small><button disabled={!s?.runId} onClick={() => send('panic')}>急停 F12 / Pause</button></footer>
    </aside>
    <div className="workspace">
      <header><span className={'badge ' + (s?.pid ? 'ok' : '')}>{c.window} · {windowState}</span>
        <label>{c.map}<select disabled={!s || locked} value={mapId} onChange={e => changeMap(e.target.value as MapId)}>
          {Object.entries(c.maps).map(([key, label]) => <option key={key} value={key}>{label}</option>)}</select></label>
        <label>起飞方式<select disabled={locked} value={mountKey} onChange={e => {
          const key = e.target.value === 'Space' ? 'Space' : 'T';
          setMount(key); localStorage.setItem('apap.mountKey', key);
        }}>
          {mountKeys.map(k => <option key={k} value={k}>{k === 'T' ? '单按 T' : '短按三次空格'}</option>)}</select></label>
        <button className="panic" disabled={!s?.runId} onClick={() => send('panic')}>◼　急停</button></header>
      <div className="content">
        <section className="heading"><h1>{c.tabs[tab]}</h1>{!hasHost && <small>{c.preview}</small>}
          {!tab && <><button disabled={!s} onClick={() => send('export')}>{c.export}</button>
            <button className="primary" disabled={!s || reply?.smoke} onClick={() => send(s?.runId ? 'stop' : 'start')}>{s?.runId ? '停止采集' : c.start}</button></>}
        </section>
        {error && <p role="alert">{error}</p>}
        <Discoveries mapId={mapId} navigate={navigate}>
        <Selection.Provider value={selection}>
          {visited.map(i => <div key={i} hidden={tab !== i}><Panel tab={i} active={tab === i} /></div>)}
        </Selection.Provider>
        {tab === 0 && <>
          <section className="gameMaps">
            <button disabled={locked || !s?.runId} onClick={() => gameMap('detectMap')}>检测游戏地图</button>
            <button disabled={locked || !s?.runId} onClick={() => gameMap('switchMap')}>切到{c.maps[mapId]}</button>
            <small>会切回游戏并按需打开地图，仅切换地图界面，不传送角色</small>
          </section>
          <div className="desk">
            <WorldMap key={mapId} status={s} mapId={mapId} routes={layers} preview={preview ?? queue[0]} active={active} />
            <article className="control">
              <section><strong>任务控制</strong><span className={`badge ${task?.running ? 'live' : ''}`}>{task?.phase || '待机'}</span></section>
              <fieldset disabled={locked}>
                <label>{c.task}<select value={taskId} onChange={e => setTask(e.target.value as TaskId)}>
                  {Object.entries(c.tasks).map(([id, label]) => <option key={id} value={id}>{label}</option>)}</select></label>
                {taskId === 'menu' ? <label>{c.destination}<input value={destination} onChange={e => setDestination(e.target.value)} /></label> :
                  <label><input type="checkbox" role="switch" checked={autoAnchor} onChange={e => setAnchor(e.target.checked)} />自动大地图锚定</label>}
                {taskId === 'daily_chest' && <button onClick={() => navigate(3)}>{files['daily-chests']?.name ?? '选择观测点配置 →'}</button>}
                {patrol && <>
                  {taskId === 'patrol' && <label title="水平飞行时每 4.5 秒切换一次角色，升降和重新定位时暂停">
                    <input type="checkbox" checked={scanPulse} onChange={e => setScanPulse(e.target.checked)} />
                    轮切刷新探测 · 1 → 2 → 3
                  </label>}
                  {autoAnchor && <section>
                    <label title="根据前方粗地形高度，直飞时按需按住空格上升"><input type="checkbox" checked={terrainBoost}
                      onChange={e => setTerrainBoost(e.target.checked)} />地形补升</label>
                    <label title="确认持续受阻后短暂上升、后退，再复测原航点"><input type="checkbox" checked={escape}
                      onChange={e => setEscape(e.target.checked)} />受阻退避</label>
                  </section>}
                  <section><strong>路线队列 · {queue.length}</strong><button onClick={() => refresh(n => n + 1)}>{c.refresh}</button></section>
                  <small>{catalog.message || (queue.length ? '按勾选顺序执行 · 点击名称预览' : '点击名称单跑 · 勾选多条连跑')}</small>
                  <div className="choices">
                    {[...queue, ...available.filter(r => !queue.includes(r))].map(r => {
                      const key = keyOf(r.file), i = queue.indexOf(r);
                      return <div key={key} className={r === preview ? 'selected' : ''}>
                        <input aria-label={`加入队列 ${r.file.name}`} type="checkbox" checked={i >= 0} disabled={i < 0 && queue.length >= 128}
                          onChange={() => setKeys(i < 0 ? [...keys, key] : keys.filter(k => k !== key))} />
                        <button title={r.file.name} onClick={() => setFiles({ ...files, routes: r.file })}>
                          {i >= 0 && `${i + 1}. `}{r.file.name.replace(/\.json$/i, '')}<small>{c.origins[r.file.origin]} · {r.count} 步</small>
                          <small>{r.points[0]?.index === 0 && r.points[0].type === 'Teleport'
                            ? `起点传送 · ${r.points[0].tp}` : '从当前角色位置出发'}</small></button>
                        {i >= 0 && <><button title="上移" disabled={!i} onClick={() => setKeys(move(queue.map(q => keyOf(q.file)), i, -1))}>↑</button>
                          <button title="下移" disabled={i === queue.length - 1} onClick={() => setKeys(move(queue.map(q => keyOf(q.file)), i, 1))}>↓</button></>}
                      </div>;
                    })}
                    {!available.length && <button onClick={() => navigate(1)}>本图暂无路线 · 新建或导入 →</button>}
                  </div>
                  {taskId === 'shiny' && <label>排招表<select value={keyOf(files.rotations)} onChange={e => setFiles({ ...files, rotations: catalog.rotations.find(f => keyOf(f) === e.target.value) })}>
                    <option value="">请选择（必选）</option>
                    {catalog.rotations.map(f => <option key={keyOf(f)} value={keyOf(f)}>{c.origins[f.origin]} / {f.name}</option>)}</select></label>}
                </>}
              </fieldset>
              <small>{!s?.runId ? `${c.captureRequired}。` : ''}{c.focus}</small>
              <section className="actions"><button className="primary" disabled={locked || !s?.runId || !readyToStart} onClick={startTask}>▶　{c.taskStart}</button>
                <button disabled={!task?.busy && !starting} onClick={() => request('taskStop', {}).catch(e => setError(e.message))}>{c.taskStop}</button></section>
              {task && <div role="status"><strong>{task.taskId ? c.tasks[task.taskId] + ' #' + task.runId : '游戏地图'} · {duration(task.elapsedMs)}</strong>
                <p>{task.queueTotal && `队列 ${current + 1}/${task.queueTotal} · `}{active?.file.name} {task.step}</p>
                {total > 0 && <progress max={total} value={step + 1} />}<small>{task.message}</small></div>}
            </article>
          </div>
          <dl>{[[c.fps, `${s?.fps ?? 0} FPS`], [c.age, s && s.age >= 0 ? `${s.age} ms` : '—'], [c.frames, s?.frames ?? 0], [c.held, s?.held ?? 0], [c.area, s?.area || '—']].map(([label, value]) => <div key={label}><dt>{label}</dt><dd>{value}</dd></div>)}</dl>
          <small>{s?.permission} {s?.export}</small>
        </>}
        </Discoveries>
      </div>
    </div>
  </main>;
}

createRoot(document.getElementById('root')!).render(<App />);
