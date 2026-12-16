import { createContext, memo, useContext, useEffect, useState } from 'react';
import { copy as c } from './copy';
import { hasHost, request, type Config, type Discovery, type Filters, type Kind, type MapId, type Review, type Run, type Snapshot } from './host';
import { ReviewContext, kindName, verdicts } from './Discoveries';
import { Steps } from './Steps';

const templates = {
  routes: { mapId: 'felis', steps: [{ type: 'GroundMove', x: 0, y: 0, arrivalRadius: 5 }] },
  rotations: { id: 'rotation', name: c.rotationName, reLockIntervalMs: 0, steps: [{ op: 'Wait', ms: 500 }] },
  'daily-chests': { points: [] },
};
const pretty = (value: unknown) => JSON.stringify(value, null, 2);

export const Selection = createContext<{ locked: boolean; mapId: MapId; select(kind: Kind, file?: Config): void }>({ locked: false, mapId: 'felis', select() {} });

function Editor({ kind }: { kind: Kind }) {
  const { locked, select, mapId } = useContext(Selection);
  const template = () => pretty(kind === 'routes' ? { ...templates.routes, mapId } : templates[kind]);
  const [search, setSearch] = useState('');
  const [files, setFiles] = useState<Config[]>([]);
  const [name, setName] = useState(`${kind}.json`);
  const [json, setJson] = useState(template);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState('');
  const [error, setError] = useState('');
  const [checked, setChecked] = useState<{ json: string; error?: string }>();
  const valid = checked?.json === json && !checked.error;
  const refresh = () => request('listConfigs', { kind }).then(setFiles);
  useEffect(() => { if (hasHost) refresh().catch(e => setError(e.message)); }, [kind]);
  useEffect(() => {
    let active = true;
    const timer = setTimeout(async () => {
      try {
        if (json.length > 512000) throw new Error(c.size);
        await request('validateConfig', { kind, json });
        if (active) setChecked({ json });
      } catch (e) { if (active) setChecked({ json, error: (e as Error).message }); }
    }, 250);
    return () => { active = false; clearTimeout(timer); };
  }, [json, kind]);

  function edit(value: string, filename = name, file?: Config) {
    select(kind, file);
    setJson(value); setName(filename); setNotice(''); setError('');
  }
  async function operate(action: () => Promise<void>) {
    setBusy(true); setNotice(''); setError('');
    try { await action(); } catch (e) { setError((e as Error).message); }
    finally { setBusy(false); }
  }
  async function save(file?: File) {
    if (file && file.size > 2048000) throw new Error(c.size);
    const value = file ? await file.text() : json;
    if (value.length > 512000) throw new Error(c.size);
    const filename = await request(file ? 'importConfig' : 'saveUserConfig', { kind, name: file?.name ?? name, json: value });
    edit(value, filename, { name: filename, origin: file ? 'Imported' : 'User' });
    setNotice(`${file ? c.imported : c.saved} · ${filename}`);
    await refresh();
  }
  return <fieldset disabled={locked || busy}><article className="editor">
    <aside>
      <section><strong>{c.kinds[kind]}</strong><button disabled={busy} onClick={() => operate(refresh)}>{c.refresh}</button></section>
      <input value={search} onChange={e => setSearch(e.target.value)} placeholder="搜索文件名或来源" aria-label="搜索配置" />
      {!files.length && <p>{c.empty}</p>}
      {files.filter(f => `${c.origins[f.origin]} ${f.name}`.toLowerCase().includes(search.toLowerCase())).map(f => <button key={f.origin + f.name} disabled={busy} onClick={() => operate(async () => {
        edit(await request('loadConfig', { kind, ...f }), f.name, f);
      })}><small>{c.origins[f.origin]}</small> {f.name}</button>)}
    </aside>
    <div>
      <section>
        <label>{c.filename}<input value={name} disabled={busy} onChange={e => edit(json, e.target.value)} /></label>
        <button disabled={busy} onClick={() => edit(template(), `${kind}.json`)}>{c.new}</button>
        <label className="file">{c.import}<input type="file" disabled={busy || !hasHost} accept=".json" onChange={e => {
          const file = e.target.files?.[0]; e.target.value = '';
          if (file) operate(() => save(file));
        }} /></label>
      </section>
      <Steps json={json} kind={kind} mapId={mapId} change={value => edit(pretty(value))} />
      <details><summary>高级 JSON</summary>
        <textarea disabled={busy} spellCheck={false} aria-label={c.json} value={json} onChange={e => edit(e.target.value)} />
      </details>
      <section><button className="primary" disabled={busy || !valid || !name} onClick={() => operate(() => save())}>{c.save}</button>
        <span role="status" className={checked?.json === json && checked.error ? 'error' : ''}>
          {checked?.json !== json ? c.validating : checked.error || notice || c.valid}</span></section>
      {error && <p role="alert">{error}</p>}
    </div>
  </article></fieldset>;
}

export function duration(ms: number) {
  const seconds = Math.floor(ms / 1000);
  return [Math.floor(seconds / 3600), Math.floor(seconds / 60) % 60, seconds % 60].map(v => String(v).padStart(2, '0')).join(':');
}
const statuses: Record<string, string> = { completed: '已完成', running: '运行中', failed: '失败', stopped: '已停止' };
function Records({ runs, active = true }: { runs: boolean; active?: boolean }) {
  const { open, state } = useContext(ReviewContext);
  const [filter, setFilter] = useState('');
  const [query, setQuery] = useState('');
  const [items, setItems] = useState<(Run | Discovery)[]>([]);
  const [message, setMessage] = useState('');
  const refresh = async () => {
    setMessage(c.loading);
    try { setItems(await request(runs ? 'listTaskRuns' : 'listDiscoveries', {})); setMessage(''); }
    catch (e) { setMessage((e as Error).message); }
  };
  useEffect(() => { if (active) refresh(); }, [runs, active]);
  const label = (r: Run) => Object.hasOwn(c.tasks, r.task) ? c.tasks[r.task as keyof typeof c.tasks] : r.task;
  const visible = items.filter(r => 'task' in r ? (!filter || r.status === filter) && `${label(r)} ${r.task} ${r.runId}`.includes(query) : (!filter || state(r) === filter) && `${kindName(r)} ${r.evidence?.route ?? ""} ${r.kind} ${r.mapId} ${r.source} ${c.discoverySources[r.source] ?? ""}`.includes(query));
  return <article>
    <section><strong>{runs ? c.runs : c.discoveries} · {visible.length}</strong>
      <input aria-label="搜索记录" placeholder={runs ? '任务或编号' : '类型、地图、路线或来源'} value={query} onChange={e => setQuery(e.target.value)} />
      {!runs && <select aria-label="审核状态" value={filter} onChange={e => setFilter(e.target.value)}>
        <option value="">全部状态</option>{Object.entries(verdicts).map(([v, name]) => <option key={v} value={v}>{name}</option>)}</select>}
      {runs && <select aria-label={c.status} value={filter} onChange={e => setFilter(e.target.value)}><option value="">全部状态</option>
        {Object.entries(statuses).map(([key, name]) => <option key={key} value={key}>{name}</option>)}</select>}
      <button disabled={message === c.loading} onClick={refresh}>{c.refresh}</button></section>
    {message || !visible.length ? <p>{message || c.none}</p> : <div className="scroll"><table>
      <thead><tr>{(runs ? c.runColumns : c.discoveryColumns).map(h => <th key={h}>{h}</th>)}</tr></thead>
      <tbody>{visible.map((r, i) => <tr key={i}>{'task' in r ? <>
        <td>#{r.runId} · {label(r)}</td><td>{new Date(r.started).toLocaleString()}</td><td>{r.ended ? new Date(r.ended).toLocaleString() : '—'}</td>
        <td>{duration((r.ended ? Date.parse(r.ended) : Date.now()) - Date.parse(r.started))}</td>
        <td><span className={`badge ${r.status}`}>{Object.hasOwn(statuses, r.status) ? statuses[r.status] : r.status}</span></td>
      </> : <><td><button onClick={() => open(r)}>#{r.id} {kindName(r)} · 查看</button></td><td>{r.mapId}</td><td>{r.x.toFixed(2)}, {r.y.toFixed(2)}</td><td>{c.discoverySources[r.source] ?? r.source}</td>
        <td>{r.evidence ? new Date(r.evidence.time).toLocaleString() : r.frameId}</td><td>{verdicts[state(r)]}</td></>}</tr>)}</tbody>
    </table></div>}
  </article>;
}

const reviews = Object.keys(c.reviews) as Review[];
function Photo({ shot }: { shot: Snapshot }) {
  const [missing, setMissing] = useState(false);
  return missing ? <p>{c.missing}</p> : <img loading="lazy" src={`https://snapshots.example/${shot.id}`} alt={shot.pointId} onError={() => setMissing(true)} />;
}

function Gallery({ active }: { active: boolean }) {
  const [filters, setFilters] = useState<Filters>({ date: '', region: '', status: '' });
  const [items, setItems] = useState<Snapshot[]>([]);
  const [revision, setRevision] = useState(0);
  const [message, setMessage] = useState('');
  const [index, pick] = useState(0);
  const [drafts, setDrafts] = useState<Record<number, string>>({});
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const shot = items[index];
  const note = shot && (drafts[shot.id] ?? shot.note);
  async function mark(status: Review, advance = true) {
    if (!shot || busy || message) return;
    setBusy(true); setError('');
    try {
      await request('reviewDailySnapshot', { id: shot.id, note, status });
      const remove = filters.status && filters.status !== status;
      const next = remove ? items.filter(r => r !== shot) : items.map(r => r === shot ? { ...r, status, note } : r);
      setItems(next);
      pick(Math.max(0, Math.min(next.length - 1, index + (advance && !remove ? 1 : 0))));
      if (!next.length) setMessage(c.none);
    } catch (e) { setError((e as Error).message); }
    finally { setBusy(false); }
  }
  useEffect(() => {
    if (!active || !shot || busy || message) return;
    function key(e: KeyboardEvent) {
      if (e.repeat || e.isComposing || e.ctrlKey || e.metaKey || e.altKey ||
        (e.target instanceof HTMLElement && e.target.closest('input,textarea,select,[contenteditable]'))) return;
      switch (e.key.toLowerCase()) {
        case 'y': mark('Found'); break;
        case 'n': mark('Empty'); break;
        case 'arrowleft': pick(Math.max(0, index - 1)); break;
        case 'arrowright': pick(Math.min(items.length - 1, index + 1)); break;
        default: return;
      }
      e.preventDefault();
    }
    window.addEventListener('keydown', key);
    return () => window.removeEventListener('keydown', key);
  });
  const refresh = () => setRevision(n => n + 1);
  useEffect(() => {
    let active = true;
    setMessage(c.loading); setError(''); pick(0);
    const timer = setTimeout(() => request('listDailySnapshots', filters).then(rows => {
      if (active) { setItems(rows); setMessage(rows.length ? '' : c.none); }
    }).catch(e => { if (active) setMessage(e.message); }), 150);
    return () => { active = false; clearTimeout(timer); };
  }, [filters, revision]);
  return <>
    <fieldset disabled={busy}><section>
      <label>{c.date}<input type="date" value={filters.date} onChange={e => setFilters({ ...filters, date: e.target.value })} /></label>
      <label>{c.region}<input value={filters.region} placeholder={c.all} onChange={e => setFilters({ ...filters, region: e.target.value })} /></label>
      <label>{c.status}<select value={filters.status} onChange={e => setFilters({ ...filters, status: e.target.value as Filters['status'] })}>
        <option value="">{c.all}</option>{reviews.map(r => <option key={r} value={r}>{c.reviews[r]}</option>)}</select></label>
      <button onClick={refresh}>{c.refresh}</button>
    </section>
    {message && <p role="status">{message}</p>}
    {!message && shot && <><article className="review">
      <Photo key={shot.id} shot={shot} />
      <section><strong>{shot.region} · {shot.pointId} · {shot.tpId}</strong><small>{shot.date} · {shot.x}, {shot.y}</small>
        <button disabled={!index} onClick={() => pick(index - 1)}>←</button>{index + 1} / {items.length}
        <button disabled={index === items.length - 1} onClick={() => pick(index + 1)}>→</button></section>
      <section>{reviews.map(value => <button key={value} aria-pressed={shot.status === value} onClick={() => mark(value)}>
        {c.reviews[value]} {value === 'Found' ? 'Y' : value === 'Empty' ? 'N' : ''}</button>)}
        <input aria-label={c.note} placeholder={c.note} maxLength={2000} value={note} onChange={e => setDrafts({ ...drafts, [shot.id]: e.target.value })} />
        <button disabled={note === shot.note} onClick={() => mark(shot.status, false)}>{c.saveNote}</button></section>
      {error && <p role="alert">{error}</p>}
    </article><div className="grid">{items.map((item, i) => <button key={item.id} aria-pressed={i === index} onClick={() => pick(i)}>
      <Photo shot={item} /><section><strong>{item.pointId}</strong><span className={`badge ${item.status}`}>{c.reviews[item.status]}</span></section>
      <small>{item.region} · {item.date}</small></button>)}</div></>}
    </fieldset>
    <details><summary>{c.points}</summary><Editor kind="daily-chests" /></details>
  </>;
}

export const Panel = memo(function Panel({ tab, active }: { tab: number; active: boolean }) {
  if (tab === 1) return <Editor kind="routes" />;
  if (tab === 5) return <Records runs={false} active={active} />;
  if (tab === 2) return <Editor kind="rotations" />;
  if (tab === 3) return <Gallery active={active} />;
  return <Records runs />;
});
