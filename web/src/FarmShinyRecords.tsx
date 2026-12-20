import { useEffect, useState } from 'react'
import { Trash2 } from 'lucide-react'
import { request, useDiscoveryRevision } from './bridge'
import type { LineEvent } from './model'
import { report } from './ui'
import { t, time } from './text'

const shot = (name: string) => 'https://atlas.next.invalid/found.jpg?name=' + encodeURIComponent(name)

/** Special kibo found on the lines of the farm batch. An open record holds its line until it is settled here. */
export function useFoundEvents(enabled = true) {
  const [events, setEvents] = useState<LineEvent[]>()
  const [version, refresh] = useState(0)
  const revision = useDiscoveryRevision()
  useEffect(() => {
    if (!enabled) return
    let live = true, timer: ReturnType<typeof setTimeout>
    async function update() {
      try {
        const next = await request('lineEvents', { scope: 'farm_shiny', kind: 'found' })
        if (live) setEvents(old => old && old.length === next.length &&
          old.every((row, i) => row.id === next[i].id && row.state === next[i].state) ? old : next)
      } catch { /* Keep the last known records until the next refresh. */ }
      if (live) {
        const now = new Date()
        const reset = new Date(now.getFullYear(), now.getMonth(), now.getDate() + (now.getHours() >= 4 ? 1 : 0), 4)
        timer = setTimeout(update, reset.getTime() - now.getTime() + 100)
      }
    }
    void update()
    return () => { live = false; clearTimeout(timer) }
  }, [enabled, version, revision])
  async function settle(id: number, state: 'caught' | 'false') {
    const saved = await request('resolveLine', { id, state })
    if (saved) setEvents(old => old?.map(row => row.id === id ? { ...row, state } : row))
    refresh(n => n + 1)
    return saved
  }
  function forget(id: number) {
    void request('forgetLine', { id }).then(() => refresh(n => n + 1), () => {})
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
      {e.state ? <small>{t(e.state === 'expired' ? 'wf.expired' : e.state === 'caught' ? 'wf.caught' : 'wf.falseAlarm')}</small> : <>
        <button onClick={() => records.settle(e.id, 'caught').catch(report)}>{t('wf.markCaught')}</button>
        <button onClick={() => records.settle(e.id, 'false').catch(report)}>{t('wf.markFalse')}</button>
      </>}
      <button title={t('wf.forget')} aria-label={t('wf.forget')} onClick={() => records.forget(e.id)}><Trash2 size={14} /></button>
    </li>)}
  </ul>
}
