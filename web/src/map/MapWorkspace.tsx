import { useEffect, useState } from 'react'
import { request, useRunningRoute } from '../bridge'
import { JobBuilder, RuntimePanel } from '../Jobs'
import type { Route } from '../model'
import { t } from '../text'
import { report, ViewBoundary } from '../ui'
import { useWorkspace } from '../workspace'
import { EditorDialog, EditorPanel, PlanInfo } from './EditorPanel'
import { MapCanvas } from './MapCanvas'
import { useEditor } from './useEditor'
import { usePlan } from './usePlan'
import './workspace.css'

export default function MapWorkspace({ visible }: { visible: boolean }) {
  const { home, page, selected } = useWorkspace()
  const running = useRunningRoute()
  const [view, setView] = useState<Route>()
  const editing = page === 'editor'
  const ed = useEditor(editing)
  const routeId = running || selected
  const summary = home?.routes.find(row => row.id === routeId)
  const route = editing ? ed.route : summary && view?.id === summary.id && view.revision === summary.revision ? view : undefined
  const preview = usePlan(editing && ed.invalidPoint >= 0 ? undefined : route, home?.atlas.revision)

  useEffect(() => {
    if (!summary || editing || !visible) return
    let live = true
    request('route', { id: summary.id }).then(data => {
      if (live) setView(data)
    }, err => { if (live) { setView(undefined); report(err) } })
    return () => { live = false }
  }, [summary, editing, visible])

  return <div className="map-workspace">
    <ViewBoundary>
      <MapCanvas key={home?.atlas.revision} atlas={home?.atlas} visible={visible} ed={editing ? ed : undefined} route={route} preview={preview} />
    </ViewBoundary>
    {editing ? <>
      <EditorPanel ed={ed} preview={preview} />
      <EditorDialog ed={ed} />
    </> : <aside className="inspector panel-scroll">
      <JobBuilder />
      {route && <div className="browse-plan">
        {!!running && running !== selected && <small>{t('task.current')} · {route.name}</small>}
        <PlanInfo preview={preview} />
      </div>}
      {visible && <RuntimePanel />}
    </aside>}
  </div>
}
