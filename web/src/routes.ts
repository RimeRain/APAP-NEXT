import type { Point, Route, RoutePurpose, Summary, Waypoint } from './model'

export type Purpose = Summary['purpose']

// The one place that picks lines for a page or a task. Lines of different purposes are kept apart:
// the patrol page shows patrol lines, a farm task is offered farm lines. An older summary without a
// purpose is a patrol line.
export function routesFor(routes: Summary[] | undefined, purpose: Purpose, mapId?: string) {
  return (routes ?? []).filter(row => (row.purpose ?? 'patrol') === purpose && (!mapId || row.mapId === mapId))
}

// One draft format; the task determines what happens at a stop, not how a point is stored.
export function newWaypoint(route: Route, point: Point, index: number, layer: number): Waypoint {
  const origin = route.flight && index === 0
  return { x: point.x, y: point.y, kind: origin ? 'takeoff' : route.flight ? 'pass' : 'stop',
    radius: 3, layer, travel: route.flight && !origin ? 'air' : 'ground', interaction: '' }
}

export function flightDraft(route: Route, purpose: RoutePurpose): Route {
  return { ...route, purpose, spatialVersion: 1, flight: true, loop: false, previewOnly: true }
}

export function validVertical(point: Waypoint, index: number) {
  const target = point.vertical
  if (!target) return index === 0
  const { z, aboveGround, tolerance } = target
  return Number.isFinite(tolerance) && tolerance > 0 && (z != null
    ? aboveGround == null && z >= -2000 && z <= 5000
    : aboveGround != null && aboveGround >= 0 && aboveGround <= 5000)
}
