import { recordEnd } from './workflowMemory'
import { useSyncExternalStore } from 'react'
import type { Commands, Snapshot } from './model'

type Transport = {
  postMessage: (data: unknown) => void
  addEventListener: (type: 'message', fn: (event: MessageEvent) => void) => void
  removeEventListener: (type: 'message', fn: (event: MessageEvent) => void) => void
}
const host = (window as Window & { chrome?: { webview?: Transport } }).chrome?.webview
const bridge = location.origin === 'https://next.local' ? host : undefined
export const desktop = Boolean(bridge)
const pending = new Map<string, (message: Reply) => void>()
type Reply = { id: string; ok: boolean; error?: string; data: unknown }
const listeners = new Set<() => void>()
let last: Snapshot | undefined

function subscribe(listener: () => void) {
  listeners.add(listener)
  return () => { listeners.delete(listener) }
}

// 页面切换只改变订阅者。画面缩略图在后端省略时沿用本轮上一次推送。
export function receive(snapshot: Snapshot) {
  if (!snapshot || (last && snapshot.runId > 0 && snapshot.runId < last.runId)) return
  recordEnd(snapshot)
  last = snapshot.preview === undefined && last?.runId === snapshot.runId
    ? { ...snapshot, preview: last.preview }
    : snapshot
  for (const notify of listeners) notify()
}
export function useSnapshot() {
  return useSyncExternalStore(subscribe, () => last)
}
const active = () => last?.state === 'paused' || last?.state === 'running'
export function useRunningRoute() {
  return useSyncExternalStore(subscribe, () => active() ? last?.routeId ?? '' : '')
}
export function useRunningMap() {
  return useSyncExternalStore(subscribe, () => active() ? last?.mapId ?? '' : '')
}
export function useRunId() {
  return useSyncExternalStore(subscribe, () => last?.runId ?? 0)
}
export function useRouteInUse(id?: string) {
  // 只订阅运行中的执行队列，待启动的草稿仍允许用户编辑。
  return useSyncExternalStore(subscribe, () =>
    !!id && active() && (last?.routeId === id || !!last?.queue.some(job => job.routeId === id)))
}
export function useActive() {
  return useSyncExternalStore(subscribe, active)
}
function handleMessage({ data }: MessageEvent) {
  if (!data || typeof data !== 'object') return
  if (data.event === 'tick') receive(data.data)
  else pending.get(data.id)?.(data)
}
bridge?.addEventListener('message', handleMessage)
window.addEventListener('pagehide', event => {
  if (event.persisted) return
  bridge?.removeEventListener('message', handleMessage)
  for (const [id, finish] of pending) finish({ id, ok: false, error: 'error.cancelled', data: null })
  listeners.clear()
  last = undefined
})

// 原生文件选择、控制及写入命令等待宿主回执，避免界面超时后操作仍被执行。
const timedReads = new Set<keyof Commands>([
  'init', 'kiboCatalog', 'kiboDetail', 'windows', 'route', 'preview', 'ping', 'lastPatrol', 'history', 'discoveries', 'track', 'playlist', 'cycles',
])
export function request<K extends keyof Commands>(
  command: K,
  ...args: Commands[K][0] extends void ? [] : [Commands[K][0]]
): Promise<Commands[K][1]> {
  if (!bridge) return Promise.reject(new Error('shell.desktopOnly'))
  const id = crypto.randomUUID()
  const body = args[0] ?? {}
  const readOnly = timedReads.has(command) || (command === 'workshop' && 'refresh' in body && body.refresh === false)
  return new Promise((resolve, reject) => {
    const timeout = readOnly ? setTimeout(() => {
      pending.delete(id)
      reject(new Error('shell.timeout'))
    }, 180_000) : undefined
    pending.set(id, reply => {
      clearTimeout(timeout)
      pending.delete(id)
      if (reply.ok) resolve(reply.data as Commands[K][1])
      else reject(new Error(reply.error || 'shell.commandFailed'))
    })
    try {
      bridge.postMessage({ id, command, body })
    } catch {
      pending.get(id)?.({ id, ok: false, error: 'shell.commandFailed', data: null })
    }
  })
}
