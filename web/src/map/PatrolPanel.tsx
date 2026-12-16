import { useEffect, useRef, useState } from 'react'
import {
  ArrowDown, ArrowUp, ChevronRight, CircleHelp, Eye, EyeOff, FolderInput, ListOrdered, PencilLine, Play, Plus,
  RefreshCw, Search, Waypoints, X,
} from 'lucide-react'
import { useActive, useRunningRoute, useSnapshot } from '../bridge'
import type { Atlas, Summary } from '../model'
import { Frame, ImportRoute, Progress, StateTag } from '../Jobs'
import { mapName, t } from '../text'
import { Blank, Field, IconButton, Numeric, Switch, report, useAction, validNumber } from '../ui'
import { useWorkspace } from '../workspace'
import { PlanInfo } from './EditorPanel'
import type { Preview } from './usePlan'
import { routeColor } from './usePatrol'
import './patrol.css'

const limits = { min: 1, max: 999, step: 1 }
const shortId = (id: string) => id.length > 14 ? id.slice(0, 5) + '…' + id.slice(-5) : id
function LiveProgress() {
  const data = useSnapshot()
  const { go } = useWorkspace()
  if (!data) return null
  return <div className="patrol-live">
    <div className="caption"><StateTag snapshot={data} />
      <span className="line fill">{data.status !== 'task.' + data.state && t(data.status)}</span>
      <button className="link" onClick={() => go('diagnostics')}>{t('nav.logs')}<ChevronRight size={14}/></button>
    </div>
    <Progress data={data} />
    <details><summary>{t('task.currentFrame')}</summary><Frame snapshot={data} /></details>
  </div>
}
function Card({ row, previous, next, showing, live }: {
  row: Summary; previous?: Summary; next?: Summary; showing: boolean; live: boolean
}) {
  const { patrol, today, page, enqueue, focusRoute, starting, switchingMap } = useWorkspace()
  const { checked, hidden, visibility, swap, toggle } = patrol
  const order = checked.findIndex(r => r.id === row.id)
  const selected = order >= 0
  const invisible = hidden.includes(row.id)
  const state = today.results.get(row.id) || 'pending'
  const color = routeColor(row.id)
  const title = row.name.split(' · ')[0]
  const button = useRef<HTMLButtonElement>(null)
  useEffect(() => {
    if (!showing || page !== 'map') return
    const card = button.current?.closest('.route-card')
    const list = card?.closest('.route-list')
    if (!card || !list) return
    const ensureVisible = () => {
      const row = card.getBoundingClientRect(), box = list.getBoundingClientRect()
      if (row.top < box.top || row.bottom > box.bottom) card.scrollIntoView({ block: 'center' })
    }
    const size = new ResizeObserver(ensureVisible)
    size.observe(list)
    return () => size.disconnect()
  }, [showing, page])
  return <div className={'route-card' + (selected ? ' checked' : '') + (showing ? ' current' : '')}>
    <div className="route-check">
      <input type="checkbox" aria-label={row.name} checked={selected}
        disabled={row.previewOnly || starting || switchingMap} onChange={e => {
          const enabled = e.currentTarget.checked
          toggle([row.id], enabled)
          if (enabled && !live) void focusRoute(row).catch(report)
        }} />
      {selected && <i role="img" title={t('patrol.' + state)} aria-label={t('patrol.' + state)} className={'route-state ' + state} />}
    </div>
    <div className="route-brief">
      <div className="route-title">
        <button ref={button} type="button" data-route-id={row.id} title={row.name} className="line fill"
          aria-current={showing ? 'true' : undefined} disabled={live || switchingMap}
          onClick={() => void focusRoute(row).catch(report)}>{title}</button>
        <small className="route-type">{t(row.previewOnly ? 'patrol.preview' : 'task.patrol')}</small>
        <small className={'route-mode' + (row.manualStart ? ' warn-ink' : '')}>
          {t(row.manualStart ? 'patrol.manual' : row.flight ? 'travel.air' : 'travel.ground')}
        </small>
        <div className="route-tools">
          <IconButton icon={FolderInput} label={t('task.queue')} disabled={row.previewOnly || !validNumber(patrol.rounds, limits)}
            onClick={() => enqueue(patrol.jobs([row]))} />
          <IconButton icon={ArrowUp} label={t('common.up')} disabled={!previous}
            onClick={() => previous && swap(row.id, previous.id)} />
          <IconButton icon={ArrowDown} label={t('common.down')} disabled={!next}
            onClick={() => next && swap(row.id, next.id)} />
          <IconButton icon={invisible ? Eye : EyeOff} label={t(invisible ? 'patrol.show' : 'patrol.hide')}
            onClick={() => visibility(row.id)} />
        </div>
      </div>
      <div className="route-description">
        <code className="line" title={row.id}>{shortId(row.id)}</code>
        <code className="route-color" style={{ color }}>{color}</code>
        <span>· {t('patrol.points', { n: row.pointCount })}</span>
        {selected && <b title={t('home.routes')}>#{order + 1}</b>}
      </div>
    </div>
  </div>
}
function routeGroup(row: Summary) {
  const suffix = row.name.split(' · ').at(1)
  return suffix || t('task.' + row.source)
}

export function PatrolPanel({ atlas, preview, routeId }: { atlas?: Atlas; preview: Preview; routeId: string }) {
  const { home, patrol, start, starting, today, selectMap, switchingMap, selected, edit, go, queue, enqueue } = useWorkspace()
  const { checked, toggle, rounds, setRounds, resume, setResume, query, search } = patrol
  const [group, setGroup] = useState('')
  const [checkedOnly, filterChecked] = useState(false)
  const active = useActive()
  const liveRoute = useRunningRoute()
  const { busy, run } = useAction()
  const map = atlas?.id
  const local = patrol.routes.filter(row => row.mapId === map)
  const groups = [...new Set(local.map(routeGroup))]
  const current = local.find(row => row.id === routeId)
  const ids = new Set(checked.map(row => row.id))
  const match = query.trim().toLowerCase()
  const filtered = local.filter(row => (!group || group === routeGroup(row)) &&
    (!checkedOnly || ids.has(row.id)) && (row.name + row.id).toLowerCase().includes(match))
  const runnable = filtered.filter(row => !row.previewOnly).map(row => row.id)
  const all = runnable.length > 0 && runnable.every(id => ids.has(id))
  const pending = checked.filter(row => today.results.get(row.id) !== 'success')
  const disabled = !home || active || starting || switchingMap || busy || !checked.length ||
    checked.length > 256 || !validNumber(rounds, limits)
  const remoteCount = checked.filter(row => row.mapId !== map).length
  useEffect(() => { setGroup(''); filterChecked(false); search('') }, [map, search, liveRoute])
  return <aside className="inspector patrol-panel">
    <div className="patrol-top">
      <div className="caption"><h2>{t('task.route')}</h2>
        <div className="actions">
          <ImportRoute compact />
          <IconButton icon={Plus} label={t('editor.create')} onClick={() => edit('')} />
          <IconButton icon={PencilLine} label={t('editor.open')} disabled={!selected || !!liveRoute || map !== home?.atlas.id}
            onClick={() => edit(selected)} />
        </div>
      </div>
      <div className="segments patrol-maps" aria-label={t('atlas.title')}>
        {(home?.atlases || (atlas ? [atlas] : [])).map(a =>
          <button key={a.id} aria-pressed={a.id === map} disabled={active || busy || starting || switchingMap}
            onClick={() => run(() => selectMap(a.id))}>
            {mapName(a.id)}<b>{checked.filter(row => row.mapId === a.id).length}</b>
          </button>)}
      </div>
      {active ? <LiveProgress/> : <div className="patrol-filter">
        <label><Search size={14} /><input value={query} aria-label={t('patrol.search')} placeholder={t('patrol.search')}
          onChange={e => search(e.target.value)} />
          {query && <IconButton icon={X} label={t('common.clear')} onClick={() => search('')}/>}</label>
        <select value={group} aria-label={t('patrol.group')} onChange={e => setGroup(e.target.value)}>
          <option value="">{t('patrol.all')}</option>{groups.map(g => <option key={g}>{g}</option>)}
        </select>
      </div>}
      <div className="patrol-selection">
        <label className="check"><input type="checkbox" disabled={!runnable.length || starting} checked={all}
          ref={el => { if (el) el.indeterminate = !all && runnable.some(id => ids.has(id)) }}
          onChange={e => toggle(runnable, e.currentTarget.checked)}/>
          {t('common.selectAll')} · {filtered.length}
        </label>
        <button type="button" className="link" onClick={() => filterChecked(!checkedOnly)} aria-pressed={checkedOnly}>
          {t(checkedOnly ? 'patrol.showAll' : 'patrol.onlyChecked')}
        </button>
        <span className="fill" />
        <span className="state-info" tabIndex={0} title={t('patrol.legend')} aria-label={t('patrol.legend')}>
          <CircleHelp size={14}/>{t('patrol.today')}
        </span>
        <IconButton icon={RefreshCw} label={t('common.refresh')} onClick={today.refresh} />
      </div>
    </div>
    <div className="route-list panel-scroll" aria-label={t('task.route')}>
      {filtered.length ? filtered.map((row, i) => <div className="route-wrap" key={row.id}>
        {!group && (!i || routeGroup(filtered[i - 1]) !== routeGroup(row)) && <p className="route-group">{routeGroup(row)}</p>}
        <Card row={row} showing={routeId === row.id} previous={filtered[i - 1]} next={filtered[i + 1]} live={active} />
      </div>) : <Blank icon={Waypoints} title={t(local.length ? 'patrol.none' : 'task.empty')}
        action={local.length ? <button className="link" onClick={() => { search(''); setGroup(''); filterChecked(false) }}>{t('common.reset')}</button>
          : <ImportRoute/>} />}
    </div>
    <div className="patrol-footer">
      {current && <div className="route-preview">
        <div className="line" title={current.name}>{current.name}</div><PlanInfo preview={preview} />
      </div>}
      {!active && current?.previewOnly && <small className="warn-ink">{t('route.previewOnly')}</small>}
      {!active && (current?.manualStart || checked.some(row => row.manualStart)) &&
        <small className="warn-ink">{t('task.manualStart')}</small>}
      <div className="job-options">
        <Field label={t('task.rounds')}><Numeric value={rounds} {...limits} onChange={setRounds}/></Field>
        <Switch label={t('task.resume')} checked={resume} onChange={setResume} />
      </div>
      <div className="selection-info">
        <span className="line">{t('patrol.checked', { n: checked.length })}{!!remoteCount && ' · ' + t('patrol.remote', { n: remoteCount })}</span>
        <button type="button" disabled={!checked.length || starting} onClick={() => toggle([...ids], false)}>{t('patrol.clear')}</button>
        <button className="link" onClick={() => go('queue')}><ListOrdered size={14}/>{t('patrol.queue')} {queue.length}</button>
      </div>
      <div className="job-buttons h-stack">
        <button className="button primary fill" disabled={disabled} onClick={() => run(() => start(patrol.jobs()))}>
          <Play size={14} fill="currentColor" />{t('patrol.start')}
        </button>
        <button className="button" title={t('patrol.retryInfo')} disabled={disabled || !today.ready || !pending.length}
          onClick={() => run(() => start(patrol.jobs(pending)))}>{t('common.retry')} {pending.length}</button>
        <button className="button" disabled={!checked.length || starting || !validNumber(rounds, limits)}
          onClick={() => { enqueue(patrol.jobs()); go('queue') }}>{t('task.queue')}</button>
      </div>
    </div>
  </aside>
}
