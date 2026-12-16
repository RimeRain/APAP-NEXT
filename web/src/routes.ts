import { useEffect, useState } from 'react';
import { request, type Config, type MapId, type Status } from './host';

export type Row = Record<string, unknown>;
export const object = (value: unknown): value is Row => !!value && typeof value === 'object' && !Array.isArray(value);
export const keyOf = (file?: Config) => file ? `${file.origin}:${file.name}` : '';
export function move<T>(list: T[], index: number, by: number) {
  const next = [...list];
  next.splice(index + by, 0, ...next.splice(index, 1));
  return next;
}

export const types: Record<string, string> = {
  Teleport: '传送', Takeoff: '起飞', VerticalHold: '垂直移动', FlyWaypoint: '飞行航点', GroundMove: '地面航点',
  ObserveSnapshot: '观察截图', Wait: '等待',
};
type Point = { x: number; y: number; index: number; type: string; segment: string; height?: number; delay: number; tp: string };
export type Route = { file: Config; mapId: MapId; points: Point[]; count: number };
function parse(file: Config, json: string): Route {
  const { mapId, steps } = JSON.parse(json);
  if (!Array.isArray(steps) || !steps.every(object) || !['felis', 'sprout_valley'].includes(mapId)) throw Error(file.name);
  const points: Point[] = [];
  steps.forEach((step, index) => {
    const type = String(step.type);
    const pos = object(step.landingPos) ? step.landingPos : step;
    const delay = Number(step.settleMs ?? step.waitMs ?? step.ms ?? 0);
    if (!Number.isFinite(pos.x) || !Number.isFinite(pos.y)) {
      const prev = points.at(-1);
      if (prev && Number.isFinite(delay)) prev.delay += delay;
      return;
    }
    const height = step.z ?? step.altitude;
    points.push({ index, x: Number(pos.x), y: -Number(pos.y), type, delay,
      height: typeof height === 'number' ? height : undefined, tp: String(step.tpId ?? ''),
      segment: /sprint|dash|boost/i.test(String(step.cruiseMode)) || step.sprint ? 'sprint' : type === 'GroundMove' ? 'ground' : 'fly' });
  });
  return { file, mapId, points, count: steps.length };
}

export function progress(task: Status['task']) {
  const match = task?.step.match(/^\s*(\d+)\s*(?:\/\s*(\d+)|$)/);
  return { step: (task?.stepIndex ?? Number(match?.[1] ?? 0)) - 1,
    total: task?.stepTotal ?? Number(match?.[2] ?? 0), queue: (task?.queueIndex ?? 1) - 1 };
}

// listConfigs only carries references. Read sequentially so other IPC can interleave.
export function useCatalog(enabled: boolean, revision: number) {
  const [routes, setRoutes] = useState<Route[]>([]);
  const [rotations, setRotations] = useState<Config[]>([]);
  const [message, setMessage] = useState('');
  useEffect(() => {
    if (!enabled) return;
    let active = true;
    async function load() {
      setMessage('读取路线中…');
      const [files, rotations] = await Promise.all([request('listConfigs', { kind: 'routes' }), request('listConfigs', { kind: 'rotations' })]);
      const next: Route[] = [], failed: string[] = [];
      for (const file of files) {
        if (!active) return;
        try { next.push(parse(file, await request('loadConfig', { kind: 'routes', ...file }))); }
        catch { failed.push(file.name); }
      }
      if (active) {
        setRoutes(next); setRotations(rotations);
        setMessage(failed.length ? `读取失败：${failed.join('、')}` : '');
      }
    }
    load().catch(e => { if (active) setMessage(e.message); });
    return () => { active = false; };
  }, [enabled, revision]);
  return { routes, rotations, message };
}
