import { createContext, useCallback, useEffect, useRef, useState, type ReactNode } from 'react';
import { request, type Discovery, type MapId, type Verdict } from './host';
import { copy as c } from './copy';

export const verdicts = { active: '待处理', captured: '已捕获', false_positive: '误报' };
export const kindName = (r: Discovery) => r.kind === 'egg' ? '蛋' : r.kind === 'special_kibo' ? '特殊奇波' : r.kind;
export const ReviewContext = createContext<{
  open: (hit: Discovery, observations?: number[]) => void; state: (hit: Discovery) => Verdict; focus?: Discovery; clear: () => void;
}>({ open: () => {}, clear: () => {}, state: hit => hit.review });

function Evidence({ hit }: { hit: Discovery }) {
  const [missing, setMissing] = useState(false);
  const [box, setBox] = useState(true);
  const info = hit.evidence;
  if (!info || missing) return <p>没有可用截图，仍可审核记录。</p>;
  const url = 'https://snapshots.example/discovery/' + hit.id;
  return <>
    <div className="proof">
      <img src={url + '/photo'} onError={() => setMissing(true)} alt="首次发现时的局部截图" />
      {box && <span style={{ left: info.centerX * 100 + '%', top: info.centerY * 100 + '%',
        width: info.boxSize * 100 + '%' }} />}
    </div>
    <section><img width="48" height="48" src={url + '/patch'} alt="分类样本" />
      <small>首帧 · CNN {(info.confidence * 100).toFixed(1)}%</small>
      <button aria-pressed={box} onClick={() => setBox(!box)}>识别框</button></section>
    <p>{info.route} · {new Date(info.time).toLocaleString()}</p>
    <small>首帧 {info.firstFrame}</small>
  </>;
}

export function Discoveries({ children, mapId, navigate }: {
  children: ReactNode; mapId: MapId; navigate: (tab: number) => void;
}) {
  const [reviews, update] = useState<Record<number, Verdict>>({});
  const [focus, locate] = useState<Discovery>();
  const [id, select] = useState<number>();
  const [pending, setPending] = useState<number[]>();
  const [group, setGroup] = useState<Discovery['group']>();
  const [hit, show] = useState<Discovery>();
  const [busy, lock] = useState(false);
  const [message, report] = useState('');
  const dialog = useRef<HTMLDialogElement>(null);
  const state = useCallback((r: Discovery) => reviews[r.id] ?? r.review, [reviews]);
  useEffect(() => {
    if (!id) return;
    let current = true;
    dialog.current?.showModal();
    request('getDiscovery', { id }).then(r => {
      if (current) show(r);
    }, e => { if (current) report(e.message); });
    return () => { current = false; };
  }, [id]);
  function close() {
    select(undefined);
    show(undefined);
    dialog.current?.close();
  }
  async function mark(row: Discovery, review: Verdict) {
    lock(true);
    try {
      await request('reviewDiscovery', { id: row.id, review });
      if (review !== 'active' && focus?.id === row.id) locate(undefined);
      update(old => ({ ...old, [row.id]: review }));
      report(review === 'active' ? '已恢复到待处理' : '已归档，可在「发现复核」中恢复');
    } catch (e) { report((e as Error).message); }
    finally { lock(false); }
  }
  return <ReviewContext.Provider value={{ state, focus, clear: () => locate(undefined), open: (row, observations) => {
    setPending(observations);
    setGroup(row.group); show(undefined); report(''); select(row.id);
  } }}>
    {children}
    <dialog className="reviewCard" ref={dialog} onCancel={e => { e.preventDefault(); if (!busy) close(); }} aria-label="发现详情">
      <section><strong>{hit ? kindName(hit) + ' · ' + verdicts[state(hit)] : '发现详情'} #{id}</strong>
        <button disabled={busy} onClick={close}>关闭</button></section>
      {hit ? <>
        {(group || pending) && <>
          {group ? <p>{hit.kind === 'egg' ? '疑似同一巢穴' : '疑似同一奇波'} · {group.members.length} 次观测 · ({group.x.toFixed(1)}, {group.y.toFixed(1)})</p>
            : <p>待定位{hit.kind === 'egg' ? '蛋' : '奇波'} · {pending?.length} 次浮标观测，数量未确认。坐标为拍摄位置。</p>}
          <section>{(group?.members ?? pending)?.map(member => <button key={member} disabled={busy || id === member}
            onClick={() => { show(undefined); report(''); select(member); }}>#{member}</button>)}</section>
          <small>审核仅作用于当前截图</small>
        </>}
        <Evidence key={hit.id} hit={hit} />
        {hit.estimate && <p>{hit.estimate.site ? (hit.kind === 'egg' ? '候选巢穴 ' : '候选栖息点 ') + hit.estimate.site : '小地图方位交会'} ·
          {hit.estimate.bearings > 0 && ` ${hit.estimate.bearings} 条方位线 · `}
          估算 ({hit.estimate.x.toFixed(1)}, {hit.estimate.y.toFixed(1)})</p>}
        <p>{c.discoverySources[hit.source] ?? hit.source} · {hit.mapId} · {hit.confirmed ? '已确认' : '未确认'}</p>
        <section><strong>{hit.source === 'minimap_estimate' ? '估算目标' : '观测位置'} {hit.x.toFixed(1)}, {hit.y.toFixed(1)}</strong>
          <button onClick={() => navigator.clipboard.writeText((group?.x ?? hit.estimate?.x ?? hit.x) + ', ' + (group?.y ?? hit.estimate?.y ?? hit.y)).then(() => report('坐标已复制'), () => report('无法写入剪贴板'))}>{group ? '复制候选坐标' : hit.estimate ? '复制估算坐标' : '复制坐标'}</button>
          {Object.hasOwn(c.discoverySources, hit.source) && (hit.mapId === mapId ?
            <button disabled={busy} onClick={() => { locate({ ...hit, group, x: group?.x ?? hit.estimate?.x ?? hit.x, y: group?.y ?? hit.estimate?.y ?? hit.y }); navigate(0); close(); }}>{group || hit.estimate || hit.source === 'minimap_estimate' ? '地图定位' : '定位观测点'}</button>
            : <small>切换到对应地图后可定位</small>)}</section>
        <section>{(['captured', 'false_positive', 'active'] as const).filter(v => v !== state(hit)).map(v =>
          <button key={v} disabled={busy} className={v === 'captured' ? 'primary' : ''} onClick={() => mark(hit, v)}>
            {v === 'active' ? '恢复' : verdicts[v]}</button>)}</section>
      </> : !message && <p>读取中…</p>}
      <small role="status">{message}</small>
    </dialog>
  </ReviewContext.Provider>;
}
