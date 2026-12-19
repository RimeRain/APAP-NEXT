import { ArrowUp, Eye, EyeOff, Maximize2, Play, Square } from 'lucide-react'
import { useSnapshot, useTaskActive } from '../bridge'
import { Progress } from '../Jobs'
import { FarmShinyRecords, useFoundEvents } from '../FarmShinyRecords'
import { emergencyStop, useWorkspace } from '../workspace'
import { mapName, t } from '../text'
import { Field, Numeric, Switch, validNumber, useAction } from '../ui'
import { farmLoopLimits } from '../workflowPlan'
import { EARLY_ENGAGE_RADIUS_M, FIGHT_LEASH_M } from '../farmShinyRange'
import type { Atlas, Route } from '../model'
import { FIT_FARM_SHINY } from './FarmShinyDrawing'
import './farmShinyPanel.css'

// The panel of the farm batch, beside the map like the patrol and the farm panel. It lists the lines
// of its page for the current map, the loop of its page, and the records of the kibo its lines found.
export function FarmShinyPanel({ atlas, route }: { atlas?: Atlas; route?: Route }) {
  const { home, farmShiny, today, selected, setSelected, start, enqueue, starting, switchingMap, selectMap } = useWorkspace()
  const { hidden, raise, check } = farmShiny
  const active = useTaskActive()
  const live = useSnapshot()
  const { busy, run } = useAction()
  const records = useFoundEvents()
  const { loop, setLoop } = farmShiny
  const locked = busy || active || starting || switchingMap
  const map = atlas?.id
  const lines = farmShiny.routes
  const here = lines.filter(line => line.mapId === map)
  const held = new Set(records.events.filter(event => !event.state).map(event => event.line))
  const shown = lines.find(line => line.id === selected && route?.id === selected)
  const liveHere = active && live?.plugin === 'farm_shiny'
  // The batch's progress, status and last events stay on the page after it has ended, until another task runs.
  const batch = liveHere || live?.plugin === 'farm_shiny' && live.state !== 'idle' ? live : undefined
  const order = farmShiny.checked.map(line => line.id)
  const runnable = here.filter(line => !line.previewOnly).map(line => line.id)
  return <aside className="patrol-panel farm-shiny-panel">
    <div className="panel-scroll stack panel-section">
      <div className="caption"><h2>{t('farmShiny.lines')}</h2>
        <span>{t('farmShiny.checkedCount', { n: farmShiny.checked.length })}</span></div>
      <select disabled={locked} value={map} aria-label={t('wf.map')} onChange={e => run(() => selectMap(e.target.value))}>
        {(home?.atlases ?? []).filter(a => a.id === map || lines.some(line => line.mapId === a.id))
          .map(a => <option key={a.id} value={a.id}>{mapName(a.id)} · {farmShiny.checked.filter(line => line.mapId === a.id).length}</option>)}
      </select>
      <div className="farm-shiny-actions">
        <button type="button" className="link" disabled={locked || liveHere || !runnable.length} onClick={() => check(runnable, true)}>{t('farmShiny.checkAll')}</button>
        <button type="button" className="link" disabled={locked || liveHere || !runnable.some(id => order.includes(id))}
          onClick={() => check(runnable, false)}>{t('farmShiny.clearAll')}</button>
        <button type="button" className="link" disabled={!here.length} onClick={() => window.dispatchEvent(new Event(FIT_FARM_SHINY))}>
          <Maximize2 size={14} />{t('farmShiny.showAll')}</button>
      </div>
      {batch && <>
        <Progress data={batch} />
        <ol className="log-list copy" aria-label={t('task.events')}>
          {batch.logs.slice(-4).reverse().map((line, index) =>
            <li key={line.time + index}><div>{t(line.key)}{line.detail && <small>{line.detail}</small>}</div></li>)}
        </ol>
      </>}
      <ul className="farm-shiny-lines">
        {here.map(line => <li key={line.id}>
          <label>
            <input type="checkbox" disabled={locked || !!liveHere} aria-label={line.name}
              checked={farmShiny.checked.some(item => item.id === line.id)} onChange={() => farmShiny.toggle(line.id)} />
            <button type="button" className="line" disabled={locked} aria-current={shown?.id === line.id ? 'true' : undefined}
              onClick={() => setSelected(line.id)}>{line.name}</button>
            {order.includes(line.id) && <b className="farm-shiny-order" title={t('patrol.orderHelp')}>#{order.indexOf(line.id) + 1}</b>}
          </label>
          <span className="farm-shiny-tools">
            {held.has(line.id) && <small className="warn-ink">{t('farmShiny.held')}</small>}
            {today.ready && !held.has(line.id) && <i role="img" title={t('patrol.' + (today.results.get(line.id) || 'pending'))}
              aria-label={t('patrol.' + (today.results.get(line.id) || 'pending'))}
              className={'route-state ' + (today.results.get(line.id) || 'pending')} />}
            <button type="button" className="link" disabled={locked || liveHere || order.indexOf(line.id) <= 0}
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
        <p>{t('farmShiny.lineInfo', {
          stops: route.points.filter(point => point.kind === 'stop').length,
          passes: route.points.filter(point => point.kind === 'pass').length })}</p>
      </section>}
      <div className="caption"><h2>{t('farmShiny.loop')}</h2></div>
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
      <div className="caption"><h2>{t('farmShiny.records')}</h2></div>
      <FarmShinyRecords records={records} lineName={(id: string) => lines.find(line => line.id === id)?.name} />
      <small className="wf-hint">{t('farmShiny.recordsHint')}</small>
      <small className="wf-hint">{t('farmShiny.rangeHint', { engage: EARLY_ENGAGE_RADIUS_M, leash: FIGHT_LEASH_M })}</small>
    </div>
    <div className="patrol-footer">
      {liveHere
        ? <button className="button stop" onClick={emergencyStop}><Square size={13} fill="currentColor" />{t('task.stop')}</button>
        : <button className="button primary" disabled={locked || !farmShiny.checked.length}
          onClick={() => run(() => start(farmShiny.jobs()))}><Play size={15} fill="currentColor" />{t('farmShiny.start')}</button>}
      <button className="button" disabled={locked || !farmShiny.checked.length} onClick={() => enqueue(farmShiny.jobs())}>
        {t('farm.queue')}</button>
    </div>
  </aside>
}
