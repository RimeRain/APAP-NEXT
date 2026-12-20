import { ArrowUp, Eye, EyeOff, Play, Square } from 'lucide-react'
import { desktop, request, useSnapshot, useTaskActive } from '../bridge'
import { Progress } from '../Jobs'
import { FarmShinyRecords, type FoundEvents } from '../FarmShinyRecords'
import { emergencyStop, useWorkspace } from '../workspace'
import { mapName, t } from '../text'
import { Field, Numeric, Switch, validNumber, useAction, notify } from '../ui'
import { farmLoopLimits } from '../workflowPlan'
import { EARLY_ENGAGE_RADIUS_M, FIGHT_LEASH_M } from '../farmShinyRange'
import type { Atlas, Route } from '../model'
import { FIT_FARM_SHINY } from './FarmShinyDrawing'
import './farmShinyPanel.css'

// The panel of the farm batch, beside the map like the patrol and the farm panel. It lists the lines
// of its page for the current map, the loop of its page, and the records of the kibo its lines found.
export function FarmShinyPanel({ atlas, route, records }: { records: FoundEvents; atlas?: Atlas; route?: Route }) {
  const { home, farmShiny, selected, setSelected, start, enqueue, starting, switchingMap, selectMap, refreshRoutes } = useWorkspace()
  const { hidden, raise, check } = farmShiny
  const active = useTaskActive()
  const live = useSnapshot()
  const { busy, run } = useAction()
  const { loop, setLoop } = farmShiny
  const locked = busy || active || starting || switchingMap
  const map = atlas?.id
  async function importLine() {
    const next = await request('importRoute', { purpose: 'farm_shiny' })
    if (!next) return
    await refreshRoutes(next.id)
    if (next.mapId !== map) await selectMap(next.mapId)
    setSelected(next.id)
    notify(t('editor.imported'))
  }
  const lines = farmShiny.routes
  const here = lines.filter(line => line.mapId === map)
  const held = new Set(records.events.filter(event => !event.state).map(event => event.line))
  const shown = lines.find(line => line.id === selected && route?.id === selected)
  const liveHere = active && live?.plugin === 'farm_shiny'
  // The batch's progress, status and last events stay on the page after it has ended, until another task runs.
  const batch = liveHere || live?.plugin === 'farm_shiny' && live.state !== 'idle' ? live : undefined
  const order = farmShiny.order
  const rank = new Map(order.map((id, i) => [id, i + 1]))
  here.sort((a, b) => (rank.get(a.id) ?? Infinity) - (rank.get(b.id) ?? Infinity))
  const runnable = here.filter(line => !line.previewOnly).map(line => line.id)
  return <aside className="patrol-panel farm-shiny-panel">
    <div className="panel-scroll stack panel-section">
      <section className="shiny-section">
      <div className="caption"><h2>{t('farmShiny.lines')}</h2>
        <span className="shiny-count">{t('farmShiny.checkedCount', { n: order.length })}</span></div>
      <select disabled={locked} value={map} aria-label={t('wf.map')} onChange={e => run(() => selectMap(e.target.value))}>
        {(home?.atlases ?? []).filter(a => a.id === map || lines.some(line => line.mapId === a.id))
          .map(a => <option key={a.id} value={a.id}>{mapName(a.id)} · {farmShiny.checked.filter(line => line.mapId === a.id).length}</option>)}
      </select>
      <div className="farm-shiny-actions">
        <button type="button" className="button" disabled={locked || !runnable.length} onClick={() => check(runnable, true)}>{t('farmShiny.checkAll')}</button>
        <button type="button" className="button" disabled={locked || !runnable.some(id => order.includes(id))}
          onClick={() => check(runnable, false)}>{t('farmShiny.clearAll')}</button>
        <button type="button" className="button" disabled={!here.length} onClick={() => window.dispatchEvent(new Event(FIT_FARM_SHINY))}>
          {t('farmShiny.showAll')}</button>
        <button type="button" className="button" disabled={!desktop || locked} onClick={() => run(importLine)}>{t('farmShiny.import')}</button>
      </div>
      {batch && <>
        <Progress data={batch} />
        <ol className="log-list copy" aria-label={t('task.events')}>
          {batch.logs.slice(-4).reverse().map((line, index) =>
            <li key={line.time + index}><div>{t(line.key)}{line.detail && <small>{line.detail}</small>}</div></li>)}
        </ol>
      </>}
      <ul className="farm-shiny-lines">
        {here.map(line => <li key={line.id} className={liveHere && live.activeLine === line.id ? 'running' : rank.has(line.id) ? 'checked' : ''}>
          <div className="shiny-line-name">
            <input type="checkbox" disabled={locked || line.previewOnly} aria-label={line.name}
              checked={rank.has(line.id)} onChange={() => farmShiny.toggle(line.id)} />
            {rank.has(line.id) && <b className="farm-shiny-order" title={t('patrol.orderHelp')}>{rank.get(line.id)}</b>}
            <button type="button" className="line" disabled={locked} aria-current={shown?.id === line.id ? 'true' : undefined}
              title={line.name} onClick={() => setSelected(line.id)}>{line.name}</button>
          </div>
          <span className="farm-shiny-tools">
            {line.previewOnly && <small title={t(line.previewReason ?? 'route.previewOnly')}>{t('patrol.preview')}</small>}
            {held.has(line.id) && <small className="warn-ink">{t('farmShiny.held')}</small>}
            <button type="button" className="link" disabled={locked || !rank.has(line.id) || here[0] === line}
              title={t('farmShiny.raise')} aria-label={t('farmShiny.raise')} onClick={() => raise(line.id)}><ArrowUp size={14} /></button>
            <button type="button" className="link" disabled={locked} title={t(hidden.includes(line.id) ? 'patrol.show' : 'patrol.hide')}
              aria-label={t(hidden.includes(line.id) ? 'patrol.show' : 'patrol.hide')} onClick={() => farmShiny.visibility(line.id)}>
              {hidden.includes(line.id) ? <Eye size={14} /> : <EyeOff size={14} />}</button>
          </span>
        </li>)}
        {!here.length && <li className="farm-shiny-empty">{t('farmShiny.noLines')}</li>}
      </ul>
      {shown && route && <section className="base-list">
        <b>{route.name}</b>
        {shown.previewOnly && <small className="warn-ink">{t(shown.previewReason ?? 'route.previewOnly')}</small>}
        <p>{t('farmShiny.lineInfo', {
          stops: route.points.slice(1).filter(point => point.kind !== 'pass').length,
          passes: route.points.slice(1).filter(point => point.kind === 'pass').length })}</p>
      </section>}
      </section>
      <section className="shiny-section shiny-loop">
      <div className="caption"><h2>{t('farmShiny.loop')}</h2></div>
      <fieldset disabled={locked}>
      <Field label={t('farmShiny.rounds')} help={t('farmShiny.roundsHint')}>
        <Numeric value={loop.rounds} min={farmLoopLimits.rounds.min} max={farmLoopLimits.rounds.max} step={1}
          onChange={rounds => { if (validNumber(rounds, { ...farmLoopLimits.rounds, step: 1 })) setLoop({ ...loop, rounds }) }} />
      </Field>
      <Switch label={t('farmShiny.multi')} help={t('farmShiny.multiHint')} checked={loop.multi}
        onChange={multi => setLoop({ ...loop, multi })} />
      {loop.multi && <Field label={t('farmShiny.cooldown')} help={t('farmShiny.cooldownHint')}>
        <Numeric value={loop.cooldownMin} min={farmLoopLimits.cooldownMin.min} max={farmLoopLimits.cooldownMin.max}
          onChange={cooldownMin => { if (validNumber(cooldownMin, farmLoopLimits.cooldownMin)) setLoop({ ...loop, cooldownMin }) }} />
      </Field>}
      </fieldset>
      </section>
      <section className="shiny-section shiny-records">
      <div className="caption"><h2>{t('farmShiny.records')}</h2></div>
      <FarmShinyRecords records={records} lineName={(id: string) => lines.find(line => line.id === id)?.name} />
      <small className="wf-hint">{t('farmShiny.recordsHint')}</small>
      <details><summary>{t('farmShiny.legend')}</summary>
        <small className="wf-hint">{t('farmShiny.rangeHint', { engage: EARLY_ENGAGE_RADIUS_M, leash: FIGHT_LEASH_M })}</small>
      </details>
      </section>
    </div>
    <div className="patrol-footer">
      {liveHere
        ? <button className="button stop" onClick={emergencyStop}><Square size={13} fill="currentColor" />{t('task.stop')}</button>
        : <button className="button primary" disabled={locked || !order.some(id => !held.has(id))}
          onClick={() => run(() => start(farmShiny.jobs()))}><Play size={15} fill="currentColor" />{t('farmShiny.start')}</button>}
      <button className="button" disabled={locked || !order.length} onClick={() => enqueue(farmShiny.jobs())}>
        {t('farm.queue')}</button>
    </div>
  </aside>
}
