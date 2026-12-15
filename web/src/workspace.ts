import { createContext, useContext, useEffect, useState } from 'react'
import { desktop, receive, request } from './bridge'
import type { Atlas, Discovery, HistoryRow, Home, Job, Settings, TrackPage } from './model'
import { message, t } from './text'
import { notify, report } from './ui'

export type Page = 'map' | 'editor' | 'queue' | 'history' | 'workshop' | 'settings' | 'diagnostics'
export type Preferences = 'device' | 'keys' | 'map' | 'general'
export type HistoryTab = 'history' | 'discoveries'
export type Highlight = { row: HistoryRow; track: TrackPage[] } | { discovery: Discovery }

export function useWorkspaceState() {
  const [page, go] = useState<Page>('map')
  const [home, setHome] = useState<Home>()
  const [failure, setFailure] = useState('')
  const [attempt, retry] = useState(0)
  const [tab, setTab] = useState<Preferences>('device')
  const [settingsEdits, setSettingsEdits] = useState<Partial<Settings>>()
  const [savingSettings, setSavingSettings] = useState(false)
  const [historyTab, setHistoryTab] = useState<HistoryTab>('history')
  const [selected, setSelected] = useState('')
  const [queue, setQueue] = useState<Job[]>([])
  const [starting, setStarting] = useState(false)
  const [highlight, setHighlight] = useState<Highlight>()
  const [editRequest, setEditRequest] = useState<{ id: string }>()
  const [mapDialog, showMapDialog] = useState<'import' | 'calibrate'>()
  const [draftChanged, setDraftChanged] = useState(false)

  useEffect(() => {
    if (!desktop) return
    let live = true
    setFailure('')
    request('init').then(data => {
      if (!live) return
      receive(data.snapshot)
      setHome(data)
      setSelected(data.routes.find(r => r.id === data.snapshot.routeId)?.id || data.routes[0]?.id || '')
    }, err => { if (live) setFailure(message(err)) })
    return () => { live = false }
  }, [attempt])

  const configure = (view: Preferences) => { setTab(view); go('settings') }
  const inspect = (next: Highlight) => { setHighlight(next); go('map') }
  async function loadEarlier() {
    if (!highlight || !('track' in highlight)) return
    const before = highlight.track.at(-1)?.before
    if (before == null) return
    const chunk = await request('track', { id: highlight.row.id, before })
    // 用户可在加载时关闭轨迹或切换到另一条记录。
    setHighlight(current => current === highlight ? { ...highlight, track: [...highlight.track, chunk] } : current)
  }
  const edit = (id: string) => { setEditRequest({ id }); go('editor') }
  function updateRoutes(routes: Home['routes'], preferred?: string) {
    setHome(prev => prev && { ...prev, routes })
    setSelected(id => {
      const wanted = preferred ?? id
      return routes.some(row => row.id === wanted) ? wanted : (routes[0]?.id || '')
    })
  }
  async function refreshRoutes(preferred?: string) {
    updateRoutes(await request('routes'), preferred)
  }
  async function refreshLibrary() {
    // 工坊更新可能同时更换底图与路线。保留设置草稿，不重放旧的运行快照。
    const { atlas, routes } = await request('init')
    updateRoutes(routes)
    if (atlas.revision !== home?.atlas.revision || atlas.hasImage !== home?.atlas.hasImage) setAtlas(atlas)
  }
  function setAtlas(atlas: Atlas) {
    setHome(prev => prev && { ...prev, atlas })
    setHighlight(undefined)
  }
  async function saveSettings(settings: Settings, commitDraft = false) {
    setSavingSettings(true)
    try {
      const updated = await request('settings', { settings })
      setHome(prev => prev && { ...prev, settings: updated })
      if (commitDraft) setSettingsEdits(current => current === settingsEdits ? undefined : current)
    } finally { setSavingSettings(false) }
  }
  function enqueue(jobs: Job[]) {
    setQueue(list => list.concat(jobs))
    notify(t('queue.added', { n: jobs.length }))
  }
  async function start(jobs: Job[], consume = false) {
    if (starting) return
    setStarting(true)
    try {
      receive(await request('start', { jobs }))
      if (consume) setQueue(previous => previous.filter(job => !jobs.includes(job)))
      setHighlight(undefined)
      go('map')
    } finally {
      setStarting(false)
    }
  }
  function setHistory(tab: HistoryTab) {
    setHistoryTab(tab)
    go('history')
  }
  return {
    page, go, tab, setTab, configure, historyTab, setHistory, home, failure, retry: () => retry(n => n + 1),
    settingsEdits, setSettingsEdits, savingSettings, saveSettings,
    selected, setSelected, refreshRoutes, refreshLibrary, setAtlas, queue, setQueue, enqueue, start, starting,
    highlight, inspect, loadEarlier, clearHighlight: () => setHighlight(undefined), editRequest, edit,
    clearEdit: () => setEditRequest(undefined), mapDialog, showMapDialog, draftChanged, setDraftChanged,
  }
}
export const Workspace = createContext<ReturnType<typeof useWorkspaceState> | null>(null)
export function useWorkspace() {
  const workspace = useContext(Workspace)
  if (!workspace) throw new Error('shell.viewFailed')
  return workspace
}
export function emergencyStop() {
  void request('stop').then(receive, report)
}
