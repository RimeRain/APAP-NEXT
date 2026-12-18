export type Point = { x: number; y: number }
export type PointKind = 'stop' | 'pass' | 'interact' | 'takeoff' | 'land'
export type Waypoint = Point & {
  kind: PointKind
  radius: number
  layer: number
  travel: 'ground' | 'air'
  interaction: string
  teleport?: Point | null
  bossName?: string | null
  bossLocale?: string | null
  height?: number | null
  altitudeSeconds?: number
  altitudeMode?: 'stop' | 'smooth'
}
export type Route = {
  id: string
  baseHash?: string
  name: string
  mapId: string
  mapVersion: string
  revision: number
  points: Waypoint[]
  fences: Point[][]
  roads: Point[][]
  loop: boolean
  flight?: boolean
  previewOnly?: boolean
}
export type Summary = Pick<Route, 'id' | 'name' | 'mapId' | 'mapVersion' | 'revision'> & {
  source: 'local' | 'builtin' | 'workshop'
  pointCount: number
  flight: boolean
  previewOnly: boolean
  manualStart: boolean
}
export type Atlas = {
  id: string
  version: string
  revision: string
  width: number
  height: number
  metersPerPixel: number
  hasImage: boolean
}
export type Plan = {
  legs: { from: number; to: number; path: Point[]; gap: boolean; layer: number; travel: string }[]
  distance: number
}
export type Channel = 'sendInput' | 'postMessage'
export type DeviceOptions = {
  windowId: number
  processName: string
  capture: 'auto' | 'wgc' | 'dxgi' | 'gdi' | 'printWindow'
  input: Record<'keyboard' | 'click' | 'drag' | 'scroll' | 'turn', Channel>
  stopKey: string
}
export type OcrEngine = 'windows' | 'hybrid' | 'onnx'
export type Settings = {
  device: DeviceOptions
  gameLocale: string
  uiLocale: string
  ocrEngine: OcrEngine
  bindings: Record<string, string>
  developer: boolean
  autoRestart: boolean
  gameExe: string
  catalogUrl: string
  turnPixelsPerDegree: number
  miniPixelsPerMeter: number
  moveMetersPerSecond: number
  showPreview: boolean
  autoElevate: boolean
  routeRetries: number
  reviewMeters: number
  switchParty: boolean
  switchSeconds: number
  partyKeys: string
}
export type Job = {
  plugin: 'patrol' | 'rewards' | 'mill' | 'hatch'
  recipe?: number
  recipes?: number[]
  preferHighQuality?: boolean
  loop?: boolean
  rescan?: boolean
  intervalSec?: number
  quantity?: number
  routeId: string
  rounds: number
  resume: boolean
  category: 'daily' | 'mail'
}
export type Plugin = { outputs?: { key: string; type: string }[]; id: string; nameKey: string; version: string }
export type Snapshot = {
  workflow?: import('./workflowPlan').FlowProgress | null
  nests?: { number: number; seconds: number[]; ends?: string | null; visit: string }[]
  mapId?: string
  runId: number
  state: 'idle' | 'running' | 'paused' | 'stopped' | 'done' | 'failed'
  plugin: string
  routeId: string
  routeName: string
  goalIndex: number
  goalCount: number
  completedActions?: number
  round: number
  rounds: number
  queue: Job[]
  status: string
  page: string
  overlay: string
  frameAgeMs: number
  device: {
    windowId: number
    capture: string
    state: string
    width: number
    height: number
    foreground: boolean
    hotkeyReady: boolean
    fps: number
    inputErrors: number
    heldCount: number
  }
  pose?: Point | null
  headingDeg?: number | null
  cameraDeg?: number | null
  confidence: number
  measured: Point[]
  prediction: Point[]
  rejoin: Point[]
  target?: Point | null
  logs: { time: string; key: string; detail: string }[]
  preview?: string | null
}
export type Cycles = Record<string, 'reward.received' | 'reward.none'>
export type Home = {
  cycles: Cycles
  settings: Settings
  atlas: Atlas
  atlases: Atlas[]
  preferredRoute?: string
  routes: Summary[]
  plugins: Plugin[]
  snapshot: Snapshot
  version: string
  dataRoot: string
}
export type WindowItem = {
  windowId: number
  title: string
  processName: string
  width: number
  height: number
}
export type HistoryRow = {
  reason?: string
  id: number
  routeId?: string
  mapId?: string
  time: string
  plugin: string
  routeName: string
  status: string
  goalIndex: number
  goalCount: number
  durationMs: number
}
export type HabitatMatch = {
  habitat?: (Point & { id: string; label: string; distance: number }) | null
  association?: 'matched' | 'ambiguous' | 'occupied' | 'far' | 'unavailable' | 'unverified' | 'boss' | null
}
export type Discovery = HabitatMatch & {
  id: number
  time: string
  kind: string
  position: Point
  mapId: string
  source: string
  detail: string
  counts?: { key: string; mini: number; world: number; reviewed: boolean }
}
export type Work = {
  id: string
  version: string
  title: string
  author: string
  type: string
  locale: string
  mapId: string
  hash: string
  source: string
  installed: string[]
  active: string
  blocked: string[]
  available: boolean
  remoteVersion: string
  remoteHash: string
  remoteType: string
  description: string
}
type PageQuery = { page: number; size: number }
export type PageResult<T> = { total: number; items: T[] }
export type TrackPage = { points: Point[]; before?: number | null }
type Calibration = Pick<Atlas, 'version' | 'metersPerPixel'>
type ById = { id: string }
type Version = ById & { version: string }

export interface Commands {
  init: [void, Home]
  cycles: [void, Cycles]
  windows: [void, WindowItem[]]
  settings: [{ settings: Settings }, Settings]
  chooseExe: [void, string | null]
  chooseMap: [Calibration, Atlas | null]
  downloadMap: [{ id: string; source: string }, boolean]
  mapProgress: [void, { phase: string; count: number } | null]
  cancelMap: [void, boolean]
  selectMap: [ById, Pick<Home, 'atlas' | 'atlases' | 'routes' | 'preferredRoute'>]
  calibrate: [Calibration, Atlas]
  routes: [void, Summary[]]
  route: [ById, Route]
  saveRoute: [{ route: Route; asCopy: boolean }, Route]
  deleteRoute: [ById & { baseHash?: string }, boolean]
  preview: [{ route: Route }, Plan]
  importRoute: [void, Route | null]
  exportRoute: [ById, string | null]
  exportWorkflow: [import('./workflowPlan').WorkflowFile, string | null]
  exportPlaylist: [{ jobs: Job[] }, string | null]
  start: [{ jobs: Job[]; workflow?: import('./workflowPlan').Schedule }, Snapshot]
  pause: [void, Snapshot]
  resume: [void, Snapshot]
  stop: [void, Snapshot]
  ping: [void, Snapshot]
  flowLogs: [{ id: string; page: number }, import('./workflowPlan').ModuleLog[]]
  history: [PageQuery, PageResult<HistoryRow>]
  lastPatrol: [void, HistoryRow | null]
  discoveries: [PageQuery, PageResult<Discovery>]
  track: [{ id: number; before?: number }, TrackPage]
  mark: [{ position: Point; detail: string; mapId: string }, Discovery]
  deleteMark: [{ id: number }, boolean]
  workshop: [{ refresh: boolean }, Work[]]
  playlist: [ById, Job[]]
  install: [ById, Work[]]
  activate: [Version, Work[]]
  unsubscribe: [ById, Work[]]
  rollback: [ById, Work[]]
  importPack: [{ folder: boolean }, Work[] | null]
  exportPack: [Version, string | null]
  diagnostics: [{ images: number }, string | null]
  openData: [void, boolean]
}
