import { copy } from './copy';

export type HostReady = {
  smoke: boolean;
  version: 1;
  type: 'host.ready';
  greeting: string;
  runId: number | null;
};

export type Pose = { message: string; ready: boolean; x: number | null; y: number | null;
  mapId: 'felis' | 'sprout_valley' | null; camera: number | null; motion: number | null;
  bearing: number | null; score: number | null };

export type TaskId = keyof typeof copy.tasks;
export const mountKeys = ['T', 'Space'] as const;
export type MountKey = typeof mountKeys[number];
type StartTask = { taskId: TaskId; route?: Config; rotation?: Config; manifest?: Config; destination?: string;
  routes?: Config[]; mountKey?: MountKey; autoAnchor?: boolean; scanPulse?: boolean; terrainBoost?: boolean; escape?: boolean };
export type Status = {
  task: { busy: boolean; running: boolean; taskId: TaskId | null; runId: number | null;
    stepIndex?: number | null; stepTotal?: number | null; queueIndex?: number | null; queueTotal?: number | null;
    observations?: Discovery[];
    phase: string; step: string; message: string; elapsedMs: number } | null;
  mapId: MapId; panic: boolean; atlasReady: boolean;
  pose: Pose | null;
  state: string; pid: number; foreground: boolean; minimized: boolean;
  runId: number | null; fps: number; frames: number; age: number;
  area: string; held: number; export: string; permission: string;
};
type Command = 'hello' | 'start' | 'stop' | 'panic' | 'export' | 'anchor';

declare global {
  interface Window {
    chrome?: {
      webview?: EventTarget & { postMessage(message: { version: 1; type: Command | keyof Requests; requestId?: number }): void };
    };
  }
}

const bridge = window.chrome?.webview;
export const hasHost = !!bridge;

function isReady(value: unknown): value is HostReady {
  return typeof value === 'object' && value !== null &&
    'version' in value && value.version === 1 &&
    'type' in value && value.type === 'host.ready' &&
    'smoke' in value && typeof value.smoke === 'boolean' &&
    'greeting' in value && typeof value.greeting === 'string' &&
    'runId' in value && (value.runId === null || Number.isSafeInteger(value.runId));
}

export function send(type: Command) { bridge?.postMessage({ version: 1, type }); }

function isStatus(data: unknown): data is Status {
  if (!data || typeof data !== 'object') return false;
  const s = data as Record<string, unknown>;
  const t = s.task;
  if (t !== null && (!record(t) || typeof t.busy !== 'boolean' || typeof t.running !== 'boolean' ||
    !(t.taskId === null || text(t.taskId) && Object.hasOwn(copy.tasks, t.taskId)) ||
    !(t.runId === null || Number.isSafeInteger(t.runId)) || !Number.isFinite(t.elapsedMs) ||
    !['stepIndex', 'stepTotal', 'queueIndex', 'queueTotal'].every(k => !(k in t) || t[k] === null || Number.isFinite(t[k])) ||
    ('observations' in t && (!Array.isArray(t.observations) || t.observations.length > 128 ||
      !checks.listDiscoveries(t.observations))) ||
    !text(t.phase) || !text(t.step) || !text(t.message))) return false;
  if (s.pose !== null) {
    if (!s.pose || typeof s.pose !== 'object') return false;
    const p = s.pose as Record<string, unknown>;
    if (typeof p.message !== 'string' || typeof p.ready !== 'boolean' ||
      !(p.mapId === null || p.mapId === 'felis' || p.mapId === 'sprout_valley') ||
      !['x', 'y', 'score'].every(k => p[k] === null || Number.isFinite(p[k])) ||
      !['bearing', 'camera', 'motion'].every(k => {
        const a = p[k];
        return a === null || (typeof a === 'number' && a >= 0 && a < 360);
      })) return false;
  }
  return s.version === 1 && s.type === 'host.status' && isMap(s.mapId) &&
    typeof s.panic === 'boolean' && typeof s.atlasReady === 'boolean' &&
    ['state', 'area', 'export', 'permission'].every(k => typeof s[k] === 'string') &&
    ['pid', 'fps', 'frames', 'age', 'held'].every(k => Number.isFinite(s[k])) &&
    typeof s.foreground === 'boolean' && typeof s.minimized === 'boolean' &&
    (s.runId === null || Number.isSafeInteger(s.runId));
}

export function connectHost(onReady: (reply: HostReady) => void, onStatus: (status: Status) => void) {
  if (!bridge) return;
  function receive(event: Event) {
    if (!('data' in event)) return;
    if (isReady(event.data)) onReady(event.data);
    else if (isStatus(event.data)) onStatus(event.data);
    else receiveReply(event.data);
  }
  bridge.addEventListener('message', receive);
  send('hello');
  return () => {
    bridge.removeEventListener('message', receive);
    for (const job of pending.values()) job.reject(new Error(copy.preview));
    pending.clear();
  };
}

export type MapId = keyof typeof copy.maps;
export type Kind = keyof typeof copy.kinds;
export type Config = { name: string; origin: keyof typeof copy.origins };
export type Review = keyof typeof copy.reviews;
export type Filters = { date: string; region: string; status: Review | '' };
export type Snapshot = { id: number; date: string; region: string; pointId: string; tpId: string;
  x: number; y: number; status: Review; note: string };
export type Verdict = 'active' | 'captured' | 'false_positive';
export type Discovery = { id: number; review: Verdict;
  group?: { site: string; x: number; y: number; members: number[] } | null;
  estimate?: { x: number; y: number; site: string | null; bearings: number; errorMeters: number } | null;
  evidence?: { time: string; route: string; confidence: number; centerX: number; centerY: number; boxSize: number; firstFrame: string } | null;
  kind: string; mapId: string; x: number; y: number; source: string; frameId: string; confirmed: boolean };
export type Run = { runId: number; task: string; started: string; ended: string | null; status: string };
type Draft = { kind: Kind; name: string; json: string };
type Requests = {
  detectMap: Record<string, never>; switchMap: Record<string, never>;
  taskStart: StartTask; taskStop: Record<string, never>;
  setMap: { mapId: MapId }; listConfigs: { kind: Kind }; loadConfig: Config & { kind: Kind };
  validateConfig: Pick<Draft, 'kind' | 'json'>; saveUserConfig: Draft; importConfig: Draft;
  listDailySnapshots: Filters; reviewDailySnapshot: Pick<Snapshot, 'id' | 'note' | 'status'>;
  getDiscovery: { id: number }; reviewDiscovery: { id: number; review: Verdict };
  listDiscoveries: Record<string, never>; listTaskRuns: Record<string, never>;
};
type Results = {
  detectMap: true; switchMap: true;
  taskStart: true; taskStop: true;
  setMap: MapId; listConfigs: Config[]; loadConfig: string; validateConfig: true; saveUserConfig: string;
  importConfig: string; listDailySnapshots: Snapshot[]; reviewDailySnapshot: true; getDiscovery: Discovery; reviewDiscovery: true; listDiscoveries: Discovery[]; listTaskRuns: Run[];
};
const record = (v: unknown): v is Record<string, unknown> => !!v && typeof v === 'object' && !Array.isArray(v);
const text = (v: unknown): v is string => typeof v === 'string';
const isMap = (v: unknown): v is MapId => v === 'felis' || v === 'sprout_valley';
const dateTime = (v: unknown) => text(v) && /^\d{4}-\d\d-\d\dT/.test(v) && Number.isFinite(Date.parse(v));
const filename = (v: unknown) => text(v) && /^[^\\/:*?"<>|]+\.json$/i.test(v);
const ok = (v: unknown) => v === true;
const checks: Record<keyof Requests, (v: unknown) => boolean> = {
  detectMap: ok, switchMap: ok,
  taskStart: ok, taskStop: ok,
  setMap: isMap, validateConfig: ok, reviewDailySnapshot: ok, saveUserConfig: filename, importConfig: filename,
  loadConfig: v => {
    if (!text(v)) return false;
    try { return record(JSON.parse(v)); } catch { return false; }
  },
  listConfigs: v => Array.isArray(v) && v.every(r => record(r) && filename(r.name) && text(r.origin) && Object.hasOwn(copy.origins, r.origin)),
  listDailySnapshots: v => Array.isArray(v) && v.every(r => record(r) && typeof r.id === 'number' && Number.isSafeInteger(r.id) && r.id > 0 &&
    text(r.date) && /^\d{4}-\d\d-\d\d$/.test(r.date) && text(r.region) && text(r.pointId) && text(r.tpId) &&
    Number.isFinite(r.x) && Number.isFinite(r.y) && text(r.status) && Object.hasOwn(copy.reviews, r.status) && text(r.note)),
  reviewDiscovery: ok, getDiscovery: v => checks.listDiscoveries([v]),
  listDiscoveries: v => Array.isArray(v) && v.every(r => record(r) && text(r.kind) && text(r.mapId) && Number.isFinite(r.x) &&
    Number.isFinite(r.y) && text(r.source) && text(r.frameId) && typeof r.confirmed === 'boolean' &&
    typeof r.id === 'number' && Number.isSafeInteger(r.id) && r.id > 0 &&
    (r.review === 'active' || r.review === 'captured' || r.review === 'false_positive') &&
    (r.group == null || (record(r.group) && text(r.group.site) && Number.isFinite(r.group.x) && Number.isFinite(r.group.y) &&
      Array.isArray(r.group.members) && r.group.members.includes(r.id) && r.group.members.every(Number.isSafeInteger))) &&
    (r.estimate == null || (record(r.estimate) && Number.isFinite(r.estimate.x) && Number.isFinite(r.estimate.y) &&
      (r.estimate.site === null || text(r.estimate.site)) && Number.isSafeInteger(r.estimate.bearings) && Number.isFinite(r.estimate.errorMeters))) &&
    (r.evidence == null || (record(r.evidence) && dateTime(r.evidence.time) && text(r.evidence.route) &&
      text(r.evidence.firstFrame) && [r.evidence.confidence, r.evidence.centerX, r.evidence.centerY, r.evidence.boxSize].every(Number.isFinite)))),
  listTaskRuns: v => Array.isArray(v) && v.every(r => record(r) && Number.isSafeInteger(r.runId) && text(r.task) &&
    text(r.status) && dateTime(r.started) && (r.ended === null || dateTime(r.ended))),
};

let sequence = 0;
const pending = new Map<number, { command: keyof Requests; resolve(value: unknown): void; reject(error: Error): void }>();
function receiveReply(data: unknown) {
  if (!record(data) || data.version !== 1 || data.type !== 'host.reply' || typeof data.requestId !== 'number') return;
  const job = pending.get(data.requestId);
  if (!job || data.command !== job.command) return;
  if (text(data.error) && !('result' in data)) job.reject(new Error(data.error));
  else if (!('error' in data) && checks[job.command](data.result)) job.resolve(data.result);
  else job.reject(new Error(copy.malformed));
}

export function request<K extends keyof Requests>(type: K, args: Requests[K]): Promise<Results[K]> {
  const requestId = ++sequence;
  let timer: number;
  return new Promise<Results[K]>((resolve, reject) => {
    if (!bridge) throw new Error(copy.preview);
    pending.set(requestId, { command: type, resolve: value => resolve(value as Results[K]), reject });
    timer = window.setTimeout(() => reject(new Error(copy.timeout)), 30000);
    bridge.postMessage({ version: 1, type, requestId, ...args });
  }).finally(() => { clearTimeout(timer); pending.delete(requestId); });
}
