import { useEffect, useMemo, useRef } from 'react'
import L from 'leaflet'
import { DiscoveryIcon, markerType } from './DiscoveryIcon'
import { DiscoveryPins } from './DiscoveryPins'
import { request } from '../bridge'
import type { Atlas, Discovery, Route } from '../model'
import { t } from '../text'
import { useWorkspace } from '../workspace'
import { report } from '../ui'
import { latLng, mapPanes, useGroup, type Layers } from './Drawing'
import { routeColor } from './usePatrol'

export function DiscoveryFilters({ mapId, layers, setLayers }: {
  mapId: string; layers: Layers; setLayers: (next: Layers) => void
}) {
  const { today, showDiscoveries } = useWorkspace()
  const marks = today.marks.filter(mark => mark.mapId === mapId)
  return <div className="discovery-filters float">
    <button type="button" onClick={() => showDiscoveries(mapId)} title={t('history.discoveries')}>{t('map.today')}</button>
    {(['special', 'egg'] as const).map(kind => {
      return <button className={kind} type="button" key={kind} aria-pressed={layers[kind]}
        title={t('layer.' + kind)} aria-label={t('layer.' + kind)} onClick={() => setLayers({ ...layers, [kind]: !layers[kind] })}>
        <DiscoveryIcon kind={kind} /><span>{t('discovery.' + kind)}</span>
        <b>{today.ready ? marks.filter(mark => markerType(mark) === kind).length : '—'}</b>
      </button>
    })}
  </div>
}

export function PatrolDrawing({ map, atlas, layers, route, selected, choose }: {
  map: L.Map; atlas: Atlas; layers: Layers; route?: Route; selected?: number; choose: (item: Discovery) => void
}) {
  const { patrol, today } = useWorkspace()
  const ghosts = useGroup(map)
  const items = useMemo(() => today.marks.filter(mark => mark.mapId === atlas.id && layers[markerType(mark)]),
    [today.marks, atlas.id, layers])

  // 其他已选路线只描绘航点间的虚线。当前路线的实线预览始终来自执行端规划器。
  const cache = useRef(new Map<string, Route>())
  useEffect(() => {
    if (!layers.otherRoutes || !layers.path) return
    let live = true
    async function render() {
      for (const row of patrol.checked) {
        if (!live) return
        if (row.id === route?.id || row.mapId !== atlas.id || row.mapVersion !== atlas.version ||
            patrol.hidden.includes(row.id)) continue
        let path = cache.current.get(row.id)
        if (!path || path.revision !== row.revision) {
          path = await request('route', { id: row.id })
          if (!live) return
          cache.current.set(row.id, path)
        }
        const positions = path.points.map(latLng)
        if (path.loop && positions.length) positions.push(positions[0])
        L.polyline(positions, {
          pane: mapPanes.features, color: routeColor(row.id), opacity: .76, weight: 2.75, dashArray: '6 6', interactive: false,
        }).addTo(ghosts)
      }
    }
    void render().catch(error => { if (live) report(error) })
    return () => { live = false; ghosts.clearLayers() }
  }, [patrol.checked, patrol.hidden, atlas.id, atlas.version, route?.id, layers.otherRoutes, layers.path, ghosts])
  return <DiscoveryPins map={map} items={items} choose={choose} selected={selected} />
}
