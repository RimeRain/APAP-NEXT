import L from 'leaflet'
import { useEffect, useLayoutEffect, useMemo, useRef } from 'react'
import type { Atlas, Plan, Point, Route } from '../model'
import { useSnapshot } from '../bridge'
import { t } from '../text'
import type { Highlight } from '../workspace'
import { routeColor } from './usePatrol'
import { validWaypoint, type Editor } from './useEditor'

export const defaults = {
  image: true, path: true, features: true, points: true,
  egg: true, special: true, manual: true, otherRoutes: true,
  measured: true, prediction: true, rejoin: true, target: true, history: true,
}
export type Layers = typeof defaults
export const mapPanes = {
  features: 'featuresPane',
  route: 'routePane',
  track: 'trackPane',
} as const

export const colors = {
  path: '#126c51', air: '#635cc9', gap: '#d65835', roads: '#aa8158', fences: '#d35945',
  measured: '#168fde', prediction: '#c18508', rejoin: '#af62dc', target: '#de8121', history: '#6268da',
}
// 地图坐标以米表示，左上角为原点。Leaflet Simple CRS 的纬度方向相反。
export const latLng = ({ x, y }: Point) => L.latLng(-y, x)
export const toPoint = (p: L.LatLng): Point => ({ x: +p.lng.toFixed(2), y: +(-p.lat).toFixed(2) })
export const boundsOf = (a: Atlas) => L.latLngBounds([0, 0], [-a.height * a.metersPerPixel, a.width * a.metersPerPixel])
export function fitAtlas(map: L.Map, atlas: Atlas) {
  map.fitBounds(boundsOf(atlas), { animate: false, padding: [0, 0] })
}
export function fitPoints(map: L.Map, ...batches: Point[][]) {
  const bounds = L.latLngBounds([])
  for (const points of batches) for (const point of points) {
    if (Number.isFinite(point.x) && Number.isFinite(point.y)) bounds.extend(latLng(point))
  }
  // 上方的图层筛选、右侧缩放按钮与底部编辑栏都占用画布空间。
  if (bounds.isValid()) map.fitBounds(bounds, {
    paddingTopLeft: [42, 116], paddingBottomRight: [82, 118], maxZoom: 3, animate: false,
  })
}

export function useGroup(map: L.Map) {
  const group = useMemo(() => L.layerGroup(), [map])
  useEffect(() => {
    group.addTo(map)
    return () => { group.clearLayers(); group.remove() }
  }, [group, map])
  return group
}
function line(group: L.LayerGroup, points: Point[], color: string, weight: number, dashArray?: string, pane?: string) {
  return L.polyline(points.map(latLng), {
    color, weight, dashArray, pane, interactive: false, lineCap: 'round', lineJoin: 'round',
  }).addTo(group)
}
function symbol(className: string, label = '') {
  const node = document.createElement('i')
  node.className = className
  node.textContent = label
  return node
}
export function pin(group: L.LayerGroup, point: Point, glyph: HTMLElement, title: string, options: L.MarkerOptions = {}, diameter = 24) {
  const icon = L.divIcon({
    className: 'map-symbol', html: glyph, iconSize: [diameter, diameter], iconAnchor: [diameter / 2, diameter / 2],
  })
  const interactive = !!options.draggable
  return L.marker(latLng(point), { icon, title, keyboard: interactive, interactive, ...options }).addTo(group)
}

type Props = {
  map: L.Map
  layers: Layers
  atlas: Atlas
  route?: Route
  plan?: Plan
  ed?: Editor
  focus?: Highlight
}
export function Drawing({ map, layers, atlas, route, plan, ed, focus }: Props) {
  const paths = useGroup(map)
  const markers = useGroup(map)
  const feature = useGroup(map)
  const sketch = ed?.sketch
  const active = ed?.index
  const visibleLayer = ed?.visibleLayer
  const draftMode = !!ed
  const locked = ed?.busy
  const edits = useRef(ed)
  useLayoutEffect(() => { edits.current = ed }, [ed])

  useEffect(() => {
    if (route && layers.path && plan) {
      for (const leg of plan.legs) {
        if (visibleLayer != null && leg.layer !== visibleLayer) continue
        if (leg.gap) {
          const a = route.points[leg.from], b = route.points[leg.to]
          if (a && b) line(paths, [a, b], colors.gap, 3, '4 8', mapPanes.route)
        } else {
          line(paths, leg.path, '#ffffffc8', 6, undefined, mapPanes.route)
          line(paths, leg.path, draftMode ? leg.travel === 'air' ? colors.air : colors.path : routeColor(route.id), 3.5, undefined, mapPanes.route)
        }
      }
    }
    return () => { paths.clearLayers() }
  }, [route, plan, paths, layers.path, visibleLayer, draftMode])

  useEffect(() => {
    if (!route || (!layers.points && !draftMode)) return
    const canEdit = draftMode && !locked && !sketch
    const limit = boundsOf(atlas)
    route.points.forEach((point, i) => {
      if (!validWaypoint(point) || (visibleLayer != null && point.layer !== visibleLayer)) return
      const selected = active === i
      if (selected) L.circle(latLng(point), {
        radius: point.radius, color: colors.path, weight: 1.5, dashArray: '4 4', interactive: false, fillOpacity: .1,
      }).addTo(markers)
      if (point.teleport) {
        const tp = pin(markers, point.teleport, symbol('tele-pin'), t('map.teleport'), { draggable: canEdit })
        tp.on('dragend', () => {
          if (limit.contains(tp.getLatLng())) edits.current?.patch({ teleport: toPoint(tp.getLatLng()) }, '', i)
          else tp.setLatLng(latLng(point.teleport!))
        })
      }
      if (!selected && i > 0 && i < route.points.length - 1 && route.points.length > 180) {
        // 密集点保留 Canvas 命中区。点选后才创建可拖动的 DOM 标记。
        const dot = L.circleMarker(latLng(point), {
          pane: mapPanes.route, radius: 5, color: '#fff', fillColor: colors.path, fillOpacity: 1, weight: 1.5, interactive: canEdit, bubblingMouseEvents: false,
        }).addTo(markers)
        if (canEdit) dot.on('click', () => edits.current?.select(i, false))
        return
      }
      const label = t('editor.number', { n: i + 1 }) + ' · ' + t('kind.' + point.kind)
      const marker = pin(markers, point, symbol('wp ' + point.kind + (selected ? ' selected' : ''), String(i + 1)), label,
        { draggable: canEdit, zIndexOffset: selected ? 800 : 0 })
      if (canEdit) marker.on('click', () => edits.current?.select(i, false)).on('dragend', () => {
        if (limit.contains(marker.getLatLng())) edits.current?.patch(toPoint(marker.getLatLng()), '', i)
        else marker.setLatLng(latLng(point))
      })
    })
    return () => { markers.clearLayers() }
  }, [route, active, markers, layers.points, draftMode, locked, sketch, atlas, edits, visibleLayer])

  useEffect(() => {
    function draw(points: Point[], fence: boolean) {
      if (fence && points.length >= 3) {
        L.polygon(points.map(latLng), {
          pane: mapPanes.features, color: colors.fences, weight: 2, dashArray: '6 4', fillOpacity: .17, interactive: false,
        }).addTo(feature)
      } else line(feature, points, fence ? colors.fences : colors.roads, 3, '6 5', mapPanes.features)
    }
    if (route && (layers.features || draftMode)) {
      for (const type of ['roads', 'fences'] as const) {
        route[type].forEach((points, i) => {
          if (sketch?.type !== type || sketch.index !== i) draw(points, type === 'fences')
        })
      }
    }
    if (sketch) {
      draw(sketch.points, sketch.type === 'fences')
      sketch.points.forEach((point, i) => {
        const marker = pin(feature, point, symbol('handle ' + sketch.type), t('unit.ordinal', { n: i + 1 }),
          { draggable: true, zIndexOffset: 1000 })
        marker.on('dragend', () => {
          if (boundsOf(atlas).contains(marker.getLatLng())) edits.current?.moveVertex(i, toPoint(marker.getLatLng()))
          else marker.setLatLng(latLng(point))
        })
      })
    }
    return () => { feature.clearLayers() }
  }, [feature, layers.features, route, draftMode, sketch, atlas, edits])

  if (!focus || !layers.history || !('track' in focus)) return null
  // 从最近一页向前追加，页内按时间正序。每页只补到下一页首点的连线。
  return <>{focus.track.map((page, i) =>
    <TrackSegment key={focus.row.id + '/' + i} map={map} points={page.points}
      next={focus.track[i - 1]?.points[0]} />
  )}</>
}

function TrackSegment({ map, points, next }: { map: L.Map; points: Point[]; next?: Point }) {
  const group = useGroup(map)
  useEffect(() => {
    if (!points.length) return
    const segment = next ? [...points, next] : points
    line(group, segment, '#ffffffbf', 7, undefined, mapPanes.track)
    line(group, segment, colors.history, 4, undefined, mapPanes.track)
    if (!next) pin(group, points.at(-1)!, symbol('history-point'), t('history.track'))
    return () => { group.clearLayers() }
  }, [group, points, next])
  return null
}

export function LiveDrawing({ map, layers, follow }: {
  map: L.Map; layers: Layers; follow: boolean
}) {
  const snapshot = useSnapshot()
  const group = useGroup(map)
  const lines = useMemo(() => ({
    prediction: line(group, [], colors.prediction, 3, '5 7', mapPanes.track),
    rejoin: line(group, [], colors.rejoin, 3, '8 5', mapPanes.track),
    measuredHalo: line(group, [], '#ffffffd8', 6, undefined, mapPanes.track),
    measured: line(group, [], colors.measured, 3.5, undefined, mapPanes.track),
  }), [group])
  const overlay = useGroup(map)
  useEffect(() => {
    const tracks = ['measured', 'prediction', 'rejoin'] as const
    for (const name of tracks) {
      const points = layers[name] && snapshot ? snapshot[name] : []
      const latLngs = points.map(latLng)
      lines[name].setLatLngs(latLngs)
      if (name === 'measured') lines.measuredHalo.setLatLngs(latLngs)
    }
  }, [snapshot, layers, lines])
  const x = snapshot?.pose?.x, y = snapshot?.pose?.y
  const heading = snapshot?.headingDeg, camera = snapshot?.cameraDeg
  const tx = snapshot?.target?.x, ty = snapshot?.target?.y
  useEffect(() => {
    if (layers.target && tx != null && ty != null) {
      pin(overlay, { x: tx, y: ty }, symbol('goal-pin'), t('map.goal'), { zIndexOffset: 1200, interactive: false })
    }
    if (x != null && y != null) {
      const cursor = symbol('measured-pin' + (heading == null ? ' stationary' : ''))
      if (heading != null) {
        const arrow = symbol('measured-heading')
        arrow.style.transform = 'rotate(' + heading + 'deg)'
        cursor.append(arrow)
      }
      if (camera != null) {
        const fov = symbol('measured-fov')
        fov.style.transform = 'rotate(' + camera + 'deg)'
        cursor.append(fov)
      }
      const position = { x, y }
      pin(overlay, position, cursor, t('map.player'), { zIndexOffset: 1400, interactive: false })
      if (follow) map.panTo(latLng(position), { animate: false })
    }
    return () => { overlay.clearLayers() }
  }, [map, x, y, heading, camera, tx, ty, overlay, layers.target, follow])
  return null
}
