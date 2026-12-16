import { copy as c } from './copy';
import type { Kind, MapId } from './host';
import { move, object, types, type Row } from './routes';

const position = { x: 0, y: 0 };
const moveTo = { ...position, arrivalRadius: 5 };
const observation = { pointId: 'point_1', targetYawDeg: 0, settleMs: 500 };
const routeDefaults: Record<string, Row> = {
  Teleport: { tpId: 'tp_1', clickPos: position, landingPos: position }, Takeoff: {},
  VerticalHold: { direction: 'Up', durationMs: 500 }, FlyWaypoint: { ...moveTo, cruiseMode: 'normal' },
  GroundMove: moveTo, ObserveSnapshot: { ...observation, pitchResetPreset: 'keep' },
};
const rotationDefaults: Record<string, Row> = {
  Switch: { slot: 1 }, Skill: { key: 'Q' }, Attack: { count: 3, intervalMs: 200 },
  HeavyAttack: { holdMs: 600 }, Dodge: {}, Wait: { ms: 500 }, ReLock: { button: 'MiddleClick' },
};
const labels: Record<string, string> = {
  ...types, Switch: '切换角色', Skill: '技能', Attack: '普攻连击', HeavyAttack: '重击', Dodge: '闪避', ReLock: '重新锁定', Point: '观测点',
  mapId: '地图', id: '标识', name: '名称', reLockIntervalMs: c.interval, slot: '角色', key: '按键', count: '次数',
  intervalMs: '间隔 ms', holdMs: '按住 ms', ms: '等待 ms', postDelayMs: '后摇 ms', button: '方式', tpId: '传送点 ID',
  clickPos: '点击位置', landingPos: '落点', direction: '方向', durationMs: '持续 ms', arrivalRadius: '到达半径',
  cruiseMode: '飞行模式', pointId: '点位 ID', targetYawDeg: '朝向 °', settleMs: '截图前等待 ms', pitchResetPreset: '俯仰',
  region: c.region, approach: '接近点', pitchResetAction: '俯仰', note: c.note, x: 'X', y: 'Y',
};
const pitch = { keep: '保持', level: '水平', level_down_200ms: '水平后下移 200 ms' };
const options: Record<string, Record<string, string>> = {
  mapId: c.maps, slot: { 1: '1', 2: '2', 3: '3' }, key: { Q: 'Q', E: 'E', R: 'R' }, button: { MiddleClick: '鼠标中键' },
  direction: { Up: '上升', Down: '下降 / 降落' }, pitchResetPreset: pitch, pitchResetAction: pitch,
  cruiseMode: { normal: '常规', sprint: '冲刺' },
};
function Fields({ row, defaults, change }: { row: Row; defaults: Row; change(value: Row): void }) {
  return <section className="fields">{Object.entries(defaults).map(([key, initial]) => {
    const value = row[key];
    const update = (v: unknown) => change({ ...row, [key]: v });
    if (object(initial)) return <div key={key}><small>{labels[key]}</small>
      <Fields row={object(value) ? value : {}} defaults={initial} change={update} /></div>;
    const numeric = typeof initial === 'number';
    const text = typeof value === 'string' || typeof value === 'number' ? String(value) : '';
    const choices = options[key];
    return <label key={key}>{labels[key]}{choices ? <select value={text} onChange={e => update(numeric ? Number(e.target.value) : e.target.value)}>
      {!Object.hasOwn(choices, text) && <option value={text}>{text || '请选择'}</option>}
      {Object.entries(choices).map(([id, name]) => <option key={id} value={id}>{name}</option>)}</select> :
      <input type={numeric ? 'number' : 'text'} step="any" value={text} placeholder={String(initial)}
        onChange={e => update(numeric ? e.target.valueAsNumber : e.target.value)} />}</label>;
  })}</section>;
}

export function Steps({ json, kind, mapId, change }: { json: string; kind: Kind; mapId: MapId; change(value: Row): void }) {
  const daily = kind === 'daily-chests', combat = kind === 'rotations';
  const list = daily ? 'points' : 'steps', tag = combat ? 'op' : 'type';
  let data: unknown;
  try { data = JSON.parse(json); } catch { return <p>请在高级 JSON 中修正语法。</p>; }
  const rows = object(data) && data[list];
  if (!object(data) || !Array.isArray(rows) || !rows.every(object)) return <p>请检查高级 JSON 中的 {list}。</p>;
  const defaults: Record<string, Row> = daily ? { Point: { ...observation, mapId, region: '', tpId: 'tp_1', pitchResetAction: 'keep', approach: moveTo, note: '' } } :
    combat ? rotationDefaults : routeDefaults;
  const update = (next: Row[]) => change({ ...data, [list]: next });
  const create = (type: string) => daily ? { ...defaults.Point, pointId: `point_${rows.length + 1}` } : { [tag]: type, ...defaults[type] };
  return <>
    {!daily && <Fields row={data} defaults={combat ? { id: '', name: '', reLockIntervalMs: 0 } : { mapId }} change={change} />}
    <section className="add"><strong>{rows.length} 步</strong>{Object.keys(defaults).map(type =>
      <button key={type} onClick={() => update([...rows, create(type)])}>＋ {labels[type]}</button>)}</section>
    <div className="steps">{rows.map((row, i) => {
      const type = daily ? 'Point' : String(row[tag]);
      const replace = (next: Row) => update(rows.map((r, j) => j === i ? next : r));
      return <div className="step" key={i}>
        <section><b>{String(i + 1).padStart(2, '0')}</b>
          {daily ? <strong>观测点</strong> : <select aria-label={`步骤 ${i + 1}`} value={type} onChange={e => replace(create(e.target.value))}>
            {!Object.hasOwn(defaults, type) && <option>{type}</option>}
            {Object.keys(defaults).map(k => <option key={k} value={k}>{labels[k]}</option>)}</select>}
          <button title="上移" disabled={!i} onClick={() => update(move(rows, i, -1))}>↑</button>
          <button title="下移" disabled={i === rows.length - 1} onClick={() => update(move(rows, i, 1))}>↓</button>
          <button className="error" onClick={() => update(rows.filter((_, j) => i !== j))}>删除</button></section>
        <Fields row={row} defaults={combat ? { ...defaults[type], postDelayMs: 0 } : defaults[type] ?? {}} change={replace} />
      </div>;
    })}</div>
  </>;
}
