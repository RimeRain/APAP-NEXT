import { useEffect, useState } from 'react'
import { request, useRunningMap, useRunningRoute } from '../bridge'
import type { Route } from '../model'
import { PatrolPanel } from './PatrolPanel'
import { report, ViewBoundary } from '../ui'
import { useWorkspace } from '../workspace'
import { EditorDialog, EditorPanel } from './EditorPanel'
import { MapCanvas } from './MapCanvas'
import { useEditor } from './useEditor'
import { usePlan } from './usePlan'
import './workspace.css'

export default function MapWorkspace({ visible }: { visible: boolean }) {
  const { home, page, selected, highlight, patrol } = useWorkspace()
  const running = useRunningRoute()
  const liveMap = useRunningMap()
  const [view, setView] = useState<Route>()
  const [panelOpen, setPanelOpen] = useState(true)
  const editing = page === 'editor'
  const ed = useEditor(editing)
  const focus = !editing ? highlight?.row : undefined
  const requested = focus?.mapId || (!editing ? liveMap || home?.routes.find(row => row.id === running)?.mapId : undefined)
  const atlas = home?.atlases?.find(a => a.id === requested) ?? home?.atlas
  const routeId = focus ? focus.routeId || '' : running || selected
  const summary = home?.routes.find(row => row.id === routeId && row.mapId === atlas?.id)
  const route = editing ? ed.route : summary && view?.id === summary.id && view.revision === summary.revision ? view : undefined
  const preview = usePlan(editing && ed.invalidPoint >= 0 ? undefined : route, atlas?.revision)
  const hidden = !editing && patrol.hidden.includes(routeId)

  useEffect(() => {
    if (!summary || editing || !visible) return
    let live = true
    request('route', { id: summary.id }).then(data => {
      if (live) setView(data)
    }, err => { if (live) { setView(undefined); report(err) } })
    return () => { live = false }
  }, [summary, editing, visible])

  return <div className={'map-workspace' + (editing ? '' : ' patrol-view') + (panelOpen ? '' : ' panel-collapsed')}>
    <ViewBoundary>
      <MapCanvas key={atlas?.id + '/' + atlas?.revision} atlas={atlas} visible={visible} ed={editing ? ed : undefined}
        route={hidden ? undefined : route} preview={preview}
        panelOpen={panelOpen} onTogglePanel={() => setPanelOpen(open => !open)} />
    </ViewBoundary>
    {editing ? <>
      <EditorPanel ed={ed} preview={preview} />
      <EditorDialog ed={ed} />
    </> : <PatrolPanel atlas={atlas} preview={preview} routeId={summary?.id ?? ''} />}
  </div>
}
