import type { Atlas, Point, Route, RoutePurpose, Summary, Waypoint } from './model'

export type Purpose = Summary['purpose']

// The one place that picks lines for a page or a task. Lines of different purposes are kept apart:
// the patrol page shows patrol lines, a farm task is offered farm lines. An older summary without a
// purpose is a patrol line.
export function routesFor(routes: Summary[] | undefined, purpose: Purpose | 'farm', mapId?: string) {
  const expected = purpose === 'farm' ? 'patrol' : purpose
  return (routes ?? []).filter(row => (row.purpose ?? 'patrol') === expected && (!mapId || row.mapId === mapId)
    && (purpose !== 'farm' || !row.spatialVersion))
}

export const flightDefaults = { aboveGround: 30, radius: 5, tolerance: 4 }
export function fixedRadius(route: Route | undefined, index: number) {
  return route?.purpose === 'farm_shiny' && !route.spatialVersion && index > 0 ? 6.5 : undefined
}
export function validDefaults(d: Route['defaults']) {
  return !d || (d.aboveGround >= 0 && d.aboveGround <= 5000 && d.radius >= .5 && d.radius <= 60 &&
    Number.isFinite(d.tolerance) && d.tolerance > 0)
}
export function validDraft(route: Route, mapId: string | undefined) {
  return route.mapId === mapId && validDefaults(route.defaults) && !!route.name.trim()
    && route.points.length >= (route.spatialVersion ? 2 : 1)
}
export function insideAtlas(p: Point, atlas: Atlas) {
  return p.x >= 0 && p.y >= 0 && p.x < atlas.width * atlas.metersPerPixel && p.y < atlas.height * atlas.metersPerPixel
}
export function newWaypoint(route: Route, point: Point, index: number, layer: number,
  kind: 'stop' | 'pass' = route.purpose === 'farm_shiny' ? 'stop' : 'pass'): Waypoint {
  const origin = route.flight && index === 0
  if (route.spatialVersion && !origin) {
    const { aboveGround, radius, tolerance } = route.defaults ?? flightDefaults
    return { x: point.x, y: point.y, kind, radius, layer, travel: 'air', interaction: '',
      vertical: { aboveGround, tolerance } }
  }
  return { x: point.x, y: point.y, kind: origin ? 'takeoff' : 'stop',
    radius: 3, layer, travel: route.flight && !origin ? 'air' : 'ground', interaction: '' }
}

export function flightDraft(route: Route, purpose: RoutePurpose): Route {
  return { ...route, purpose, defaults: { ...flightDefaults }, spatialVersion: 1, flight: true, loop: false, previewOnly: true }
}

export function airStop(point: Waypoint, index: number) {
  return index > 0 && point.travel === 'air' && point.kind === 'stop'
}

export function changePointKind(kind: Waypoint['kind']): Partial<Waypoint> {
  return { kind, station: null, dwellSeconds: undefined, calibrateGround: undefined }
}

export function validVertical(point: Waypoint, index: number) {
  if (point.calibrateGround && !airStop(point, index)) return false
  const target = point.vertical
  if (!target) return index === 0
  const { z, aboveGround, tolerance } = target
  return Number.isFinite(tolerance) && tolerance > 0 && (z != null
    ? aboveGround == null && z >= -2000 && z <= 5000
    : aboveGround != null && aboveGround >= 0 && aboveGround <= 5000)
}
