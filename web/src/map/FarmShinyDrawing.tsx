import { useEffect, useMemo, useRef } from 'react'
import L from 'leaflet'
import { EARLY_ENGAGE_RADIUS_M, FIGHT_LEASH_M } from '../farmShinyRange'
import type { Atlas, Route } from '../model'
import { useWorkspace } from '../workspace'
import { t } from '../text'
import { fitPoints, latLng, mapPanes, useGroup, type Layers } from './Drawing'
import { readRoute } from './usePlan'

const AMBER = '#d9892b', FAINT = '#8b93a3'
/** Asking the map to show every line of the batch: the panel raises it, the drawing answers it. */
export const FIT_FARM_SHINY = 'apap:fit-farm-shiny'

/**
 * Every line of the farm batch on this map, so that its range can be seen at a glance: the line
 * itself, its combat points, and around each of them the two ranges the engine works with. The line
 * shown in the panel is drawn by the map itself and is left out here.
 */
export function FarmShinyDrawing({ map, atlas, layers }: { map: L.Map; atlas: Atlas; layers: Layers }) {
  const { farmShiny, selected } = useWorkspace()
  const all = farmShiny.routes
  const group = useGroup(map)
  const lines = useMemo(() => all.filter(line => line.mapId === atlas.id && !farmShiny.hidden.includes(line.id)),
    [all, farmShiny.hidden, atlas.id])
  const checked = useMemo(() => new Set(farmShiny.checked.map(line => line.id)), [farmShiny.checked])
  // A read line is kept until its revision changes.
  const cache = useRef(new Map<string, Route>())

  useEffect(() => {
    let live = true
    group.clearLayers()
    async function render() {
      // One line after another: selecting the whole page must not start dozens of requests at once.
      for (const line of lines) {
        if (!live) return
        let path = cache.current.get(line.id)
        if (!path || path.revision !== line.revision) {
            try { path = await readRoute(line) } catch { continue }
            if (!live) return
            cache.current.set(line.id, path)
        }
        const on = checked.has(line.id), current = line.id === selected
        const stops = path.points.filter(point => point.kind === 'stop')
        if (layers.path && !current)
          L.polyline(path.points.map(latLng), on ? {
            pane: mapPanes.features, color: AMBER, opacity: .9, weight: 3,
          } : {
            pane: mapPanes.features, color: FAINT, opacity: .45, weight: 1.5, dashArray: '4 6', interactive: false,
          }).bindTooltip(t('farmShiny.lineTip', { name: line.name, n: stops.length }), { sticky: true }).addTo(group)
        for (const stop of stops) {
          const at = latLng(stop)
          if (layers.points) {
            L.circle(at, { radius: EARLY_ENGAGE_RADIUS_M, color: AMBER, weight: 1, dashArray: '5 6', fillOpacity: 0,
              opacity: on ? .6 : .25, interactive: false }).addTo(group)
            L.circle(at, { radius: FIGHT_LEASH_M, color: AMBER, weight: 1, fillColor: AMBER,
              fillOpacity: on ? .12 : .04, opacity: on ? .5 : .2, interactive: false }).addTo(group)
          }
          L.marker(at, { interactive: false, icon: L.divIcon({ className: 'farm-shiny-stop' + (on ? ' on' : ''), iconSize: [9, 9] }) })
            .addTo(group)
        }
      }
    }
    void render()
    return () => { live = false }
  }, [group, lines, checked, selected, layers.path, layers.points])

  useEffect(() => {
    const fit = () => {
      const known = lines.map(line => cache.current.get(line.id)).filter((path): path is Route => !!path)
      if (known.length) fitPoints(map, ...known.map(path => path.points))
    }
    window.addEventListener(FIT_FARM_SHINY, fit)
    return () => window.removeEventListener(FIT_FARM_SHINY, fit)
  }, [map, lines])

  return null
}
