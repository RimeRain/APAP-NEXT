import { useEffect, useId, useState } from 'react'
import { Activity, ChevronRight, FileInput, Gift, ListPlus, PencilLine, Play, Plus, Route, Scan, Waypoints } from 'lucide-react'
import { desktop, request, useActive, useSnapshot } from './bridge'
import type { Cycles, Job, Snapshot, Summary } from './model'
import { elapsed, mapName, pointLabel, t, time } from './text'
import { Caption, Fact, Field, IconButton, Loading, notify, Numeric, report, Segments, Switch, useAction, validNumber } from './ui'
import { useWorkspace } from './workspace'
import { lastMill, rememberMill } from './queueMemory'
import './jobs.css'

const roundLimits = { min: 1, max: 999, step: 1 }
const defaultRecipes = [1, 2, 3, 4, 5, 6]
const intervalLimits = { min: 0, max: 86400, step: 1 }
const modes = [
  { key: 'patrol', title: t('task.patrol'), icon: Route },
  { key: 'rewards', title: t('task.rewards'), icon: Gift },
  { key: 'mill', title: t('task.mill'), icon: Activity },
  { key: 'hatch', title: t('task.hatch'), icon: Scan },
] as const
const categories = [
  { key: 'daily', title: t('task.daily') },
  { key: 'mail', title: t('task.mail') },
] as const
const origin = (route: Summary) => t('task.' + route.source)

export function jobTitle(job: Job, routes: Summary[]) {
  if (job.plugin === 'hatch') return t(job.loop ? 'home.revisit' : 'task.hatch')
  if (job.plugin === 'mill') return t('task.mill') + ' · ' + (job.recipes ?? [job.recipe]).map(i => t('recipe.' + i)).join('、') + ' × ' + (job.quantity || t('home.max'))
  if (job.plugin !== 'patrol') return t('task.' + job.category)
  const route = routes.find(row => row.id === job.routeId)
  return route ? mapName(route.mapId) + ' · ' + route.name : t('queue.missing')
}

export function ImportRoute({ compact = false, onImported }: { compact?: boolean; onImported?: (id: string) => void }) {
  const { refreshRoutes } = useWorkspace()
  const { busy, run } = useAction()
  const click = () => run(async () => {
    const next = await request('importRoute')
    if (!next) return
    await refreshRoutes(next.id)
    onImported?.(next.id)
    notify(t('editor.imported'))
  })
  if (compact) return <IconButton icon={FileInput} label={t('editor.import')} onClick={click} disabled={!desktop || busy} />
  return <button className="button" disabled={!desktop || busy} onClick={click}><FileInput size={15} />{t('editor.import')}</button>
}

function SingleRoute() {
  const { home, selected, setSelected, edit } = useWorkspace()
  const match = home?.routes.find(item => item.id === selected)
  return <div className="stack compact-stack">
    <div className="caption">
      <span className="label">{t('task.route')}</span>
      <div className="h-stack">
        <ImportRoute compact />
        <IconButton icon={Plus} label={t('editor.create')} onClick={() => edit('')} />
      </div>
    </div>
    {home?.routes.some(route => route.mapId === home.atlas.id) ?
      <div className="h-stack">
        <select aria-label={t('task.route')} value={selected} onChange={e => setSelected(e.target.value)}>
          {home.routes.filter(route => route.mapId === home.atlas.id).map(route => <option key={route.id} value={route.id}>
            {t('task.summary', { name: route.name, n: route.pointCount })}
          </option>)}
        </select>
        <IconButton icon={PencilLine} label={t('editor.open')} onClick={() => edit(selected)} />
      </div> : <button className="empty-route" onClick={() => edit('')}>
        <Waypoints size={19} /><span>{t('task.empty')}<small>{t('task.emptyHelp')}</small></span><ChevronRight size={15} />
      </button>}
    {match && <small>{origin(match)} · {t('unit.revision', { n: match.revision })}</small>}
    {match?.previewOnly && <small className="warning">{t('route.previewOnly')}</small>}
    {match?.flight && <small>{t(match.manualStart ? 'task.manualStart' : 'task.flight')}</small>}
  </div>
}

function MultiRoute({ choices, setChoices }: { choices: string[]; setChoices: (ids: string[]) => void }) {
  const { home, edit } = useWorkspace()
  const routes = home?.routes.filter(route => !route.previewOnly).sort((a, b) => a.mapId.localeCompare(b.mapId)) ?? []
  const all = choices.length === routes.length && !!routes.length
  return <div className="stack compact-stack">
    <div className="caption">
      <span className="label">{t('queue.selected', { n: choices.length })}</span>
      {!!routes.length && <button className="link" onClick={() => setChoices(all ? [] : routes.map(row => row.id))}>
        {t(all ? 'common.clear' : 'common.selectAll')}
      </button>}
    </div>
    {routes.length ? <div className="check-list">
      {routes.map(route => <label className="check-row" key={route.id} data-preview-route={route.id}>
        <input type="checkbox" checked={choices.includes(route.id)}
          onChange={e => setChoices(e.target.checked ? choices.concat(route.id) : choices.filter(id => id !== route.id))} />
        <span className="line fill"><small>{mapName(route.mapId)} · </small>{route.manualStart && t('task.manual')}{route.name}</span><small>{t('task.pointTotal', { n: route.pointCount })}</small>
      </label>)}
    </div> : <div className="h-stack">
      <button className="button" onClick={() => edit('')}><Plus size={15} />{t('editor.create')}</button><ImportRoute />
    </div>}
  </div>
}

function Rewards({ category, choose }: { category: Job['category']; choose: (key: Job['category']) => void }) {
  const { home, page } = useWorkspace()
  const group = useId()
  const active = useActive()
  const [cycles, setCycles] = useState<Cycles>(home?.cycles ?? {})
  useEffect(() => {
    if (!desktop || (page !== 'map' && page !== 'queue')) return
    let live = true
    request('cycles').then(data => {
      if (live) setCycles(data)
    }, error => { if (live) report(error) })
    return () => { live = false }
  }, [active, page])
  return <div className="stack compact-stack">
    <div className="caption">
      <span className="label">{t('task.category')}</span>
      <small>{t('task.cycle')}</small>
    </div>
    <div className="check-list" role="radiogroup" aria-label={t('task.category')}>
      {categories.map(({ key, title }) =>
        <label className="check-row" key={key}>
          <input type="radio" name={group} value={key} checked={category === key} onChange={() => choose(key)} />
          <span className="fill">{title}</span>
          <small>{t(cycles['ap.' + key] || (desktop ? 'task.unrecorded' : 'common.empty'))}</small>
        </label>)}
    </div>
  </div>
}

function NestTimes({ data }: { data?: Snapshot }) {
  const local = (date: string) => new Date(date).toLocaleString(undefined, { month: 'numeric', day: 'numeric', hour: '2-digit', minute: '2-digit' })
  return <>{data?.nests?.map(p => <small key={p.number}>{t('home.nestTime', {
    n: p.number, total: p.ends ? elapsed(p.seconds.reduce((a, b) => a + b, 0) * 1000) : t('home.unknownTime'),
    ends: p.ends ? local(p.ends) : t('home.unknownTime'), visit: local(p.visit),
  })}<br />{t('home.slotTimes', { slots: p.seconds.map(s => s > 0 ? elapsed(s * 1000) : t('home.unknownTime')).join(' / ') || '—' })}</small>)}</>
}

export function JobBuilder({ multiple = false }: { multiple?: boolean }) {
  const { home, selected, start, starting, enqueue, go, queue } = useWorkspace()
  const [plugin, choose] = useState<Job['plugin']>('patrol')
  const [roundCounts, setRoundCounts] = useState({ patrol: 1, rewards: 1, mill: 1, hatch: 1 })
  const [saved] = useState(lastMill)
  const [recipes, setRecipes] = useState(saved?.recipes ?? defaultRecipes)
  const [quantity, setQuantity] = useState(saved?.quantity ?? 0)
  const [preferHighQuality, setHigh] = useState(saved?.preferHighQuality ?? false)
  const [loop, setLoop] = useState(saved?.loop ?? false)
  const [intervalSec, setIntervalSec] = useState(saved?.intervalSec ?? 0)
  const [revisit, setRevisit] = useState(false)
  const [rescan, setRescan] = useState(false)
  const snapshot = useSnapshot()
  const looping = (plugin === 'mill' && loop) || (plugin === 'hatch' && revisit)
  const rounds = looping ? 1 : roundCounts[plugin]
  const [resume, setResume] = useState(false)
  const [category, chooseCategory] = useState<Job['category']>('daily')
  const [choices, setChoices] = useState<string[]>([])
  const active = useActive()
  const { busy, run } = useAction()
  const routeIds = multiple ? choices : (selected ? [selected] : [])
  const jobs: Job[] = plugin === 'patrol'
    ? routeIds.map(routeId => ({ plugin, rounds, routeId, resume, category }))
    : [{ plugin, rounds, category, routeId: '', resume: false, ...(plugin === 'mill' ? {
      recipe: recipes[0], recipes, quantity, preferHighQuality, loop, intervalSec: loop ? intervalSec : 0,
    } : plugin === 'hatch' ? { loop: revisit, rescan } : {}) }]
  const disabled = !home || !jobs.length || busy || !validNumber(rounds, roundLimits)
    || (plugin === 'mill' && (!recipes.length || !validNumber(quantity, { min: 0, max: 99, step: 1 }) ||
      (loop && !validNumber(intervalSec, intervalLimits))))
    || (plugin === 'patrol' && routeIds.some(id => !home.routes.some(row => row.id === id && !row.previewOnly)))
  function saveMill() {
    if (plugin === 'mill' && !rememberMill(jobs[0])) notify(t('home.saveError'))
  }
  function add() {
    saveMill()
    enqueue(jobs)
    if (multiple) setChoices([])
  }
  return <>
    <section className="panel-section stack">
      <Caption>{t(multiple ? 'queue.builder' : 'task.choose')}</Caption>
      <div className="task-modes"><Segments label={t('task.plugin')} value={plugin} onChange={choose} items={modes} /></div>
      {plugin === 'rewards' ? <Rewards category={category} choose={chooseCategory} />
        : plugin === 'hatch' ? <>
          <Switch label={t('home.revisit')} checked={revisit} onChange={setRevisit} />
          <Switch label={t('home.rescanOnce')} checked={rescan} onChange={setRescan} />
          <small>{t('home.hatchHelp')}</small>
          {revisit && <small>{t('home.revisitHelp')}</small>}
          <NestTimes data={snapshot} />
        </>
        : plugin === 'mill' ? <>
          <Caption side={<button className="link" onClick={() => setRecipes(defaultRecipes)}>{t('home.defaults')}</button>}>
            {t('home.recipe', { n: recipes.length })}
          </Caption>
          <div className="mill-recipes">
            {[0, ...defaultRecipes].map(i => <label className="check-row" key={i}>
              <input type="checkbox" checked={recipes.includes(i)} onChange={e => setRecipes(e.target.checked
                ? [...recipes, i] : recipes.filter(v => v !== i))} />{recipes.includes(i) && `${recipes.indexOf(i) + 1}. `}{t('recipe.' + i)}
            </label>)}
          </div>
          <Segments label={t('home.quality')} value={preferHighQuality ? 'high' : 'low'} onChange={v => setHigh(v === 'high')}
            items={[{ key: 'low', title: t('home.low') }, { key: 'high', title: t('home.high') }]} />
          <Field label={t('home.quantity')}>
            <Numeric value={quantity} min={0} max={99} step={1} onChange={setQuantity} />
          </Field>
          <Switch label={t('home.loop')} checked={loop} onChange={setLoop} />
          {loop && <Field label={t('home.interval')}>
            <Numeric value={intervalSec} {...intervalLimits} onChange={setIntervalSec} />
          </Field>}
          <small>{t(loop ? 'home.loopHelp' : 'home.onceHelp')}</small>
        </>
        : multiple ? <MultiRoute choices={choices} setChoices={setChoices} /> : <SingleRoute />}
      {!looping && <div className="job-options">
        <Field label={t('task.rounds')}>
          <Numeric key={plugin} value={rounds} {...roundLimits}
            onChange={value => setRoundCounts(current => ({ ...current, [plugin]: value }))} />
        </Field>
        {plugin === 'patrol' && <Switch label={t('task.resume')} checked={resume} onChange={setResume} />}
      </div>}
      <div className="h-stack job-buttons">
        {multiple && (plugin === 'mill' || plugin === 'hatch') && <button className="button" disabled={disabled || active || starting}
          onClick={() => run(() => { saveMill(); return start(jobs) })}><Play size={15} />{t(plugin === 'mill' ? 'mill.start' : 'task.start')}</button>}
        {multiple ? <button className="button primary fill" disabled={disabled} onClick={add}>
          <ListPlus size={17} />{t('queue.addSelected', { n: jobs.length })}
        </button> : <>
          <button className="button primary fill" disabled={disabled || active || starting} onClick={() => run(() => start(jobs))}>
            <Play size={15} />{t('task.start')}
          </button>
          <button className="button" disabled={disabled} onClick={add}><ListPlus size={16} />{t('task.queue')}</button>
        </>}
      </div>
      {!multiple && queue.length > 0 && <button className="link" onClick={() => go('queue')}>
        {t('task.queueReady', { n: queue.length })}<ChevronRight size={14} />
      </button>}
    </section>
  </>
}

export function StateTag({ snapshot }: { snapshot?: Snapshot }) {
  if (!snapshot) return <span className="tag">{t('shell.preview')}</span>
  const state = snapshot.state
  if (state === 'done' && snapshot.status === 'task.partial') {
    return <span className="tag warning"><i className="dot paused" />{t(snapshot.status)}</span>
  }
  return <span className={'tag' + (state === 'running' || state === 'done' ? ' good' : '')}>
    <i className={'dot ' + state} />{t('task.' + state)}
  </span>
}

export function Progress({ data, preview = false }: { data: Snapshot; preview?: boolean }) {
  const current = Math.min(data.goalIndex, data.goalCount)
  const route = preview && data.plugin === 'patrol' ? data.routeId : undefined
  return <div className="run-progress" data-preview-route={route} tabIndex={route ? 0 : undefined}>
    <div className="caption">
      <b className="line">{data.routeName || t('task.' + data.plugin)}</b>
      {data.rounds > 0 && <small>{t('task.roundInfo', { n: data.round, all: data.rounds })}</small>}
    </div>
    {data.plugin === 'mill' && <small>{t('home.count', { n: data.completedActions ?? 0 })} · {t(data.status)}</small>}
    {data.plugin === 'hatch' && <div className="stack"><small>{t(data.status)}</small><NestTimes data={data} /></div>}
    {data.goalCount > 0 && <div className="h-stack">
      <progress aria-label={t('task.progress')} className="fill" value={current} max={data.goalCount} />
      <span>{t('unit.range', { current, total: data.goalCount })}</span>
    </div>}
    {!!data.target && <small>{t('task.pointNumber', { n: current + 1 })} · {pointLabel(data.target)}</small>}
  </div>
}
export function Frame({ snapshot }: { snapshot?: Snapshot }) {
  const { home } = useWorkspace()
  const source = snapshot?.preview?.startsWith('data:image/jpeg;base64,') ? snapshot.preview : ''
  const enabled = home?.settings.showPreview !== false
  return <div className={'frame' + (enabled && source ? ' loaded' : '')}>
    {enabled && source ? <>
      <img src={source} alt={t('task.currentFrame')} />
      {snapshot && snapshot.frameAgeMs >= 0 &&
        <span>{t('task.age', { duration: elapsed(snapshot.frameAgeMs) })}</span>}
    </> : <><Scan size={20} /><span>{t(enabled ? 'task.noFrame' : 'task.frameOff')}</span></>}
  </div>
}
export function RuntimePanel() {
  const data = useSnapshot()
  const { go } = useWorkspace()
  return <section className="panel-section stack">
    <Caption side={<StateTag snapshot={data} />}>{t('task.live')}</Caption>
    {data && data.plugin && <Progress data={data} />}
    <div className="stat-grid">
      <Fact label={t('task.status')}>{data && t(data.status)}</Fact>
      <Fact label={t('task.screen')}>{data && t(data.page)}</Fact>
      {data?.overlay && <Fact label={t('task.overlay')}>{t(data.overlay)}</Fact>}
      <Fact label={t('task.pose')}>{pointLabel(data?.pose)}</Fact>
    </div>
    <div className="stack compact-stack">
      <span className="label">{t('task.currentFrame')}</span>
      <Frame snapshot={data} />
    </div>
    <button className="link" onClick={() => go('diagnostics')}>
      <Activity size={15} />{t('nav.diagnostics')}<ChevronRight size={14} />
    </button>
  </section>
}
export function Logs() {
  const data = useSnapshot()
  const logs = data?.logs ?? []
  if (desktop && !data) return <Loading />
  return <div className="panel log-panel stack">
    <div className="panel-header"><Caption side={<small>{t('unit.count', { n: logs.length })}</small>}>
      {t('task.events')}</Caption></div>
    <div className="panel-scroll">
      {logs.length ? <ol className="log-list copy">
        {logs.slice().reverse().map((line, index) =>
          <li key={line.time + (logs.length - index)}><time>{time(line.time)}</time>
            <div>{t(line.key)}{line.detail && <small>{line.detail}</small>}</div>
          </li>)}
      </ol> : <div className="muted-row">{t('task.noEvents')}</div>}
    </div>
  </div>
}
