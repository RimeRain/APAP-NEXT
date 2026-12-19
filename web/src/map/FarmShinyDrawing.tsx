import { useEffect, useMemo, useRef } from 'react'
import L from 'leaflet'
import { EARLY_ENGAGE_RADIUS_M, FIGHT_LEASH_M } from '../farmShinyRange'
import type { Atlas, LineEvent, Route } from '../model'
import { useWorkspace } from '../workspace'
import { discoverySymbol } from './DiscoveryPins'
import { shinyLines } from './shinyLines'
import { t, time } from '../text'
import { fitPoints, latLng, mapPanes, pin, useGroup, type Layers } from './Drawing'
import { readRoute } from './usePlan'

const AMBER = '#d9892b', FOUND = '#9245cf'
/** Asking the map to show every line of the batch: the panel raises it, the drawing answers it. */
export const FIT_FARM_SHINY = 'apap:fit-farm-shiny'

export function FarmShinyDrawing({ map, atlas, layers, finds }: {
  map: L.Map; atlas: Atlas; layers: Layers; finds: LineEvent[]
}) {
  const { farmShiny: { routes, checked, hidden } } = useWorkspace()
  const group = useGroup(map)
  const lines = useMemo(() => shinyLines(routes, checked, hidden, atlas.id, layers.farmShiny ? finds : []),
    [routes, checked, hidden, atlas.id, layers.farmShiny, finds])
  // A read line is kept until its revision changes.
  const cache = useRef(new Map<string, Route>())

  useEffect(() => {
    let live = true
    group.clearLayers()
    async function render() {
      // One line after another: selecting the whole page must not start dozens of requests at once.
      for (const { line, events } of lines) {
        if (!live) return
        const color = events.length ? FOUND : AMBER
        for (const event of events) {
          if (!event.position) continue
          const title = t('wf.foundOn', { line: line.name, time: time(event.time, true), channel: t(event.note) })
          pin(group, event.position, discoverySymbol('special', true), title,
            { interactive: true, zIndexOffset: 920, riseOnHover: true }, 32)
        }
        let path = cache.current.get(line.id)
        if (!path || path.revision !== line.revision) {
            try { path = await readRoute(line) } catch { continue }
            if (!live) return
            cache.current.set(line.id, path)
        }
        const stops = path.points.filter(point => point.kind === 'stop')
        if (layers.path) {
          const tip = document.createElement('span')
          tip.textContent = t('farmShiny.lineTip', { name: line.name, n: stops.length })
          L.polyline(path.points.map(latLng), {
            pane: mapPanes.features, color, opacity: .95, weight: events.length ? 4 : 3,
          }).bindTooltip(tip, { sticky: true }).addTo(group)
        }
        if (!layers.points) continue
        for (const stop of stops) {
          const at = latLng(stop)
          L.circle(at, { radius: EARLY_ENGAGE_RADIUS_M, color, weight: 1, dashArray: '5 6', fillOpacity: 0,
            opacity: .6, interactive: false }).addTo(group)
          L.circle(at, { radius: FIGHT_LEASH_M, color, weight: 1, fillColor: color,
            fillOpacity: .12, opacity: .5, interactive: false }).addTo(group)
          L.marker(at, { interactive: false, icon: L.divIcon({
            className: 'farm-shiny-stop' + (events.length ? ' found' : ''), iconSize: [9, 9],
          }) }).addTo(group)
        }
      }
    }
    void render()
    return () => { live = false }
  }, [group, lines, layers.path, layers.points])

  useEffect(() => {
    const fit = () => {
      const known = lines.map(({ line }) => cache.current.get(line.id)).filter((path): path is Route => !!path)
      const points = lines.flatMap(({ events }) => events.flatMap(event => event.position ? [event.position] : []))
      fitPoints(map, points, ...known.map(path => path.points))
    }
    window.addEventListener(FIT_FARM_SHINY, fit)
    return () => window.removeEventListener(FIT_FARM_SHINY, fit)
  }, [map, lines])

  return null
}
