import type { LineEvent, Summary } from '../model'

export function shinyLines(routes: Summary[], checked: Summary[], hidden: string[], mapId: string, finds: LineEvent[], selected?: string) {
  const batch = new Set(checked.map(line => line.id))
  const found = new Map<string, LineEvent[]>()
  for (const event of finds) {
    if (event.scope !== 'farm_shiny' || event.kind !== 'found' || event.state !== '') continue
    const events = found.get(event.line) ?? []
    events.push(event)
    found.set(event.line, events)
  }
  return routes.flatMap(line => {
    if (line.mapId !== mapId || hidden.includes(line.id)) return []
    const events = found.get(line.id) ?? []
    const preview = line.previewOnly && line.id === selected
    return preview || batch.has(line.id) || events.length ? [{ line, events }] : []
  })
}
