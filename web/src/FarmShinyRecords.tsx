import { useEffect, useState } from 'react'
import { Trash2 } from 'lucide-react'
import { request } from './bridge'
import type { LineEvent } from './model'
import { t, time } from './text'

const shot = (name: string) => 'https://atlas.next.invalid/found.jpg?name=' + encodeURIComponent(name)

/** Special kibo found on the lines of the farm batch. An open record holds its line until it is settled here. */
export function useFoundEvents() {
  const [events, setEvents] = useState<LineEvent[]>()
  useEffect(() => { void request('lineEvents', { scope: 'farm_shiny', kind: 'found' }).then(setEvents, () => {}) }, [])
  function settle(id: number, state: 'caught' | 'false') {
    void request('resolveLine', { id, state }).then(() => request('lineEvents', { scope: 'farm_shiny', kind: 'found' }), () => {})
      .then(next => { if (next) setEvents(next) })
  }
  function forget(id: number) {
    void request('forgetLine', { id }).then(() => request('lineEvents', { scope: 'farm_shiny', kind: 'found' })).then(setEvents, () => {})
  }
  return { events: events ?? [], loaded: events !== undefined, settle, forget }
}

export type FoundEvents = ReturnType<typeof useFoundEvents>

/** Newest first, the ones still open before the ones already settled. */
export function openFirst(events: LineEvent[]) {
  return [...events].sort((a, b) => (!a.state === !b.state ? b.id - a.id : a.state ? 1 : -1))
}

export function FarmShinyRecords({ records, lineName, limit = 6 }: {
  records: FoundEvents; lineName: (id: string) => string | undefined; limit?: number
}) {
  const shown = openFirst(records.events).slice(0, limit)
  if (!shown.length) return <p className="wf-hint">{records.loaded ? t('farmShiny.noRecords') : t('common.loading')}</p>
  return <ul className="wf-found">
    {shown.map(e => <li key={e.id}>
      {e.image && <img src={shot(e.image)} alt={t('wf.foundShot')} title={t('wf.foundShot')}
        onClick={event => event.currentTarget.classList.toggle('large')}
        onError={event => { event.currentTarget.hidden = true }} />}
      <span>{t('wf.foundOn', { line: lineName(e.line) ?? e.line, time: time(e.time, true), channel: t(e.note) })}</span>
      {e.state ? <small>{t(e.state === 'caught' ? 'wf.caught' : 'wf.falseAlarm')}</small> : <>
        <button onClick={() => records.settle(e.id, 'caught')}>{t('wf.markCaught')}</button>
        <button onClick={() => records.settle(e.id, 'false')}>{t('wf.markFalse')}</button>
      </>}
      <button title={t('wf.forget')} aria-label={t('wf.forget')} onClick={() => records.forget(e.id)}><Trash2 size={14} /></button>
    </li>)}
  </ul>
}
