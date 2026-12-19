import type { Summary } from './model'

export type Purpose = Summary['purpose']

// The one place that picks lines for a page or a task. Lines of different purposes are kept apart:
// the patrol page shows patrol lines, a farm task is offered farm lines. An older summary without a
// purpose is a patrol line.
export function routesFor(routes: Summary[] | undefined, purpose: Purpose, mapId?: string) {
  return (routes ?? []).filter(row => (row.purpose ?? 'patrol') === purpose && (!mapId || row.mapId === mapId))
}
