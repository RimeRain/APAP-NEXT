import { useState } from 'react'
import {
  ArrowDown, ArrowUp, ChevronLeft, ChevronRight, Copy, CornerDownRight, Crosshair, Download,
  Layers, List, MapPin, MousePointer2, PenLine, Pentagon, Plus, Redo2, RefreshCw, Route,
  Save, Signpost, SlidersHorizontal, Spline, Trash2, Undo2,
} from 'lucide-react'
import { ImportRoute } from '../Jobs'
import type { PointKind, Waypoint } from '../model'
import { metric, pointLabel, t } from '../text'
import { Blank, Dialog, Field, IconButton, Numeric, Segments, Switch, type Icon } from '../ui'
import { useWorkspace } from '../workspace'
import { waypointLimits, type Editor, type Shape, type Tool } from './useEditor'
import type { Preview } from './usePlan'

const tools: [Tool, Icon][] = [
  ['pan', MousePointer2], ['point', MapPin], ['insert', CornerDownRight], ['teleport', Signpost],
  ['roads', Spline], ['fences', Pentagon],
]
const tabs = [
  { key: 'list', title: t('editor.list'), icon: Route },
  { key: 'features', title: t('editor.features'), icon: Layers },
] as const

export function EditTools({ ed }: { ed: Editor }) {
  if (!ed.route) return null
  return <div className="edit-tools float" role="toolbar" aria-label={t('editor.mapTools')}>
    {tools.map(([tool, icon]) =>
      <IconButton key={tool} icon={icon} label={t('editor.' + tool)}
        disabled={ed.busy || !!ed.sketch || (['teleport', 'insert'].includes(tool) && !ed.current)}
        active={ed.tool === tool} onClick={() => ed.switchTool(tool)} />)}
    <span className="divider" />
    <IconButton icon={Undo2} label={t('editor.undo')} disabled={!ed.canUndo || ed.busy} onClick={ed.undo} />
    <IconButton icon={Redo2} label={t('editor.redo')} disabled={!ed.canRedo || ed.busy} onClick={ed.redo} />
  </div>
}
export function EditHint({ ed }: { ed: Editor }) {
  if (ed.sketch) return <div className="edit-hint float">
    <span>{t(ed.sketch.type === 'fences' ? 'map.drawFence' : 'map.drawRoad')}</span>
    <small>{t('map.featureCount', { n: ed.sketch.points.length })}</small>
    <button className="button compact" onClick={() => ed.switchTool('pan')}>{t('common.cancel')}</button>
    <button className="button primary compact" disabled={ed.sketch.points.length < ed.minVertices}
      title={t(ed.sketch.type === 'fences' ? 'map.minFence' : 'map.minRoad')} onClick={ed.finishSketch}>{t('map.finish')}</button>
  </div>
  if (ed.tool === 'pan' || !ed.route) return null
  const text = ed.tool === 'point' ? 'map.clickAdd' : ed.tool === 'insert' ? 'map.clickInsert' : 'map.clickTp'
  return <div className="edit-hint float">
    <span>{t(text)}</span>
    <button className="link" onClick={() => ed.switchTool('pan')}>{t('common.cancel')}</button>
  </div>
}
export function PlanInfo({ preview }: { preview: Preview }) {
  const { plan, error, loading, replan } = preview
  const gaps = plan?.legs.filter(leg => leg.gap) || []
  if (error) return <div className="warning h-stack"><span className="fill">{error}</span>
    <IconButton label={t('editor.replan')} onClick={replan} icon={RefreshCw} /></div>
  if (loading) return <small>{t('editor.previewing')}</small>
  if (!plan) return null
  return <div className="preview-info">
    <span>{t('editor.plan')} · {metric(plan.distance)}</span>
    {gaps.length > 0 && <details>
      <summary>{t('editor.gap', { n: gaps.length })}</summary>
      {gaps.map((leg, i) => <div key={i}>{t('editor.gapBetween', { from: leg.from + 1, to: leg.to + 1 })}</div>)}
    </details>}
  </div>
}

const viewTabs = [
  { key: 'table', title: t('editor.tableView'), icon: List },
  { key: 'detail', title: t('editor.detailView'), icon: SlidersHorizontal },
] as const

const pointKinds: PointKind[] = ['stop', 'pass', 'interact', 'takeoff', 'land']

function PointTable({ ed, onOpenDetail }: { ed: Editor; onOpenDetail: (i: number) => void }) {
  const route = ed.route!
  const last = route.points.length - 1
  return <div className="point-table stack compact-stack">
    <div className="point-table-list">
      {route.points.map((wp, i) => {
        const selected = i === ed.index
        return <div key={i} className={'point-row' + (selected ? ' active' : '')}
          onClick={() => ed.select(i)}>
          <div className="point-row-head">
            <span className="point-row-num">#{i + 1}</span>
            <select aria-label={t('editor.travel')} value={wp.travel}
              onClick={e => e.stopPropagation()}
              onChange={e => ed.patch({ travel: e.target.value as Waypoint['travel'] }, undefined, i)}>
              <option value="ground">{t('travel.ground')}</option>
              <option value="air">{t('travel.air')}</option>
            </select>
            <select aria-label={t('editor.kind')} value={wp.kind}
              onClick={e => e.stopPropagation()}
              onChange={e => {
                const kind = e.target.value as PointKind
                const travel = kind === 'takeoff' ? 'ground' : kind === 'land' ? 'air' : wp.travel
                ed.patch({ kind, travel }, undefined, i)
              }}>
              {pointKinds.map(kind => <option key={kind} value={kind}>{t('kind.' + kind)}</option>)}
            </select>
            {wp.teleport && <span className="point-row-badge" title={pointLabel(wp.teleport)}>{t('editor.tpBadge')}</span>}
            <div className="point-row-ops" onClick={e => e.stopPropagation()}>
              <IconButton icon={ArrowUp} label={t('common.up')} disabled={i === 0} onClick={() => ed.shift(i - 1, i)} />
              <IconButton icon={ArrowDown} label={t('common.down')} disabled={i === last} onClick={() => ed.shift(i + 1, i)} />
              <IconButton icon={Plus} label={t('editor.insertAfter')} onClick={() => ed.insertAfter(i)} />
              <IconButton icon={SlidersHorizontal} label={t('editor.detailView')} onClick={() => onOpenDetail(i)} />
              <IconButton icon={Trash2} label={t('common.delete')} className="danger" onClick={() => ed.removePoint(i)} />
            </div>
          </div>
          <div className="point-row-fields" onClick={e => e.stopPropagation()}>
            <label className="point-mini-field">
              <span>X</span>
              <Numeric value={wp.x} onChange={x => ed.patch({ x }, 'x', i)} />
            </label>
            <label className="point-mini-field">
              <span>Y</span>
              <Numeric value={wp.y} onChange={y => ed.patch({ y }, 'y', i)} />
            </label>
            {route.flight && <>
              <label className="point-mini-field" title={t('editor.direction')}>
                <span>{t('editor.altShort')}</span>
                <Numeric value={wp.altitudeSeconds ?? 0} {...waypointLimits.altitudeSeconds}
                  onChange={altitudeSeconds => ed.patch({ altitudeSeconds }, 'altitudeSeconds', i)} />
              </label>
              <select className="point-alt-mode" aria-label={t('editor.altitudeMode')}
                value={wp.altitudeMode ?? 'stop'}
                onChange={e => ed.patch({ altitudeMode: e.target.value as Waypoint['altitudeMode'] }, undefined, i)}>
                <option value="stop">{t('editor.stopAltitude')}</option>
                <option value="smooth">{t('editor.smoothAltitude')}</option>
              </select>
            </>}
          </div>
        </div>
      })}
    </div>
    <button className="button compact" onClick={() => ed.insertAfter(route.points.length - 1)}>
      <Plus size={14} />{t('editor.appendPoint')}
    </button>
  </div>
}

function PointEditor({ ed, wp }: { ed: Editor; wp: Waypoint }) {
  const route = ed.route!
  const { index, patch, shift } = ed
  const last = route.points.length - 1
  return <div className="point-editor stack" key={index}>
    <div className="h-stack">
      <IconButton icon={ChevronLeft} label={t('editor.previous')} disabled={!index} onClick={() => ed.select(index - 1)} />
      <select aria-label={t('editor.pointPicker')} value={index} onChange={e => ed.select(Number(e.target.value))}>
        {route.points.map((p, i) => <option key={i} value={i}>
          {t('editor.number', { n: i + 1 })} · {t('kind.' + p.kind)}
        </option>)}
      </select>
      <IconButton icon={ChevronRight} label={t('editor.next')} disabled={index === last} onClick={() => ed.select(index + 1)} />
    </div>
    <div className="caption">
      <span>{t('editor.details')}</span>
      <div className="actions">
        <IconButton icon={Crosshair} label={t('editor.selection')} onClick={() => ed.select(index)} />
        <IconButton icon={ArrowUp} label={t('common.up')} disabled={!index} onClick={() => shift(index - 1)} />
        <IconButton icon={ArrowDown} label={t('common.down')} disabled={index === last} onClick={() => shift(index + 1)} />
        <IconButton icon={Trash2} label={t('common.delete')} className="danger" onClick={() => ed.removePoint()} />
      </div>
    </div>
    <div className="two">
      <Field label={t('editor.x')}><Numeric value={wp.x} onChange={x => patch({ x }, 'x')} /></Field>
      <Field label={t('editor.y')}><Numeric value={wp.y} onChange={y => patch({ y }, 'y')} /></Field>
      <Field label={t('editor.kind')}>
        <select value={wp.kind} onChange={e => patch({ kind: e.target.value as PointKind })}>
          {['stop', 'pass', 'interact', 'takeoff', 'land'].map(kind =>
            <option key={kind} value={kind}>{t('kind.' + kind)}</option>)}
        </select>
      </Field>
      <Field label={t('editor.radius')}><Numeric value={wp.radius} {...waypointLimits.radius} onChange={radius => patch({ radius }, 'radius')} /></Field>
      <Field label={t('editor.travel')}>
        <select value={wp.travel} onChange={e => patch({ travel: e.target.value as Waypoint['travel'] })}>
          <option value="ground">{t('travel.ground')}</option>
          <option value="air">{t('travel.air')}</option>
        </select>
      </Field>
      <Field label={t('editor.layer')}><Numeric value={wp.layer} {...waypointLimits.layer} onChange={layer => patch({ layer }, 'layer')} /></Field>
    </div>
    {wp.kind === 'interact' && <Field label={t('editor.interaction')} help={t('editor.interactionHint')}>
      <input value={wp.interaction} onChange={e => patch({ interaction: e.target.value }, 'interaction')} />
    </Field>}
    <div className="two">
      <Field label={t('editor.height')}>
        <input type="number" step="any" value={wp.height ?? ''} placeholder={t('editor.unknownHeight')}
          onChange={e => patch({ height: Number.isFinite(e.target.valueAsNumber) ? e.target.valueAsNumber : null }, 'height')} />
      </Field>
      <div className="field">
        <span>{t('editor.heightSource')}</span>
        <span className="height-source">{t(wp.height == null ? 'editor.unknownHeight' : 'editor.estimatedHeight')}</span>
      </div>
    </div>
    {route.flight ? <>
      {!!wp.interaction && <small>{wp.interaction}</small>}
      <div className="two">
        <Field label={t('editor.seconds')} help={t('editor.direction')}>
          <Numeric value={wp.altitudeSeconds ?? 0} {...waypointLimits.altitudeSeconds}
            onChange={altitudeSeconds => patch({ altitudeSeconds }, 'altitudeSeconds')} />
        </Field>
        <Field label={t('editor.altitudeMode')}>
          <select value={wp.altitudeMode ?? 'stop'} onChange={e => patch({ altitudeMode: e.target.value as Waypoint['altitudeMode'] })}>
            <option value="stop">{t('editor.stopAltitude')}</option>
            <option value="smooth">{t('editor.smoothAltitude')}</option>
          </select>
        </Field>
      </div>
    </> : (wp.travel === 'air' || wp.kind === 'takeoff' || wp.kind === 'land') && <small>{t('editor.airHelp')}</small>}
    <div className="stack compact-stack">
      <div className="caption">
        <span className="label">{t('editor.teleportLabel')}</span>
        <div className="h-stack">
          <button className="link" onClick={() => ed.switchTool('teleport')}><Signpost size={15} />{t('editor.setTp')}</button>
          {wp.teleport && <IconButton icon={Trash2} label={t('editor.removeTp')} onClick={() => patch({ teleport: null, bossName: null })} />}
        </div>
      </div>
      {wp.teleport ? <small className="copy">{wp.bossName && wp.bossName + ' · '}{pointLabel(wp.teleport)}</small> : <small>{t('editor.tpHint')}</small>}
    </div>
  </div>
}
function Shapes({ ed }: { ed: Editor }) {
  const route = ed.route!
  const options: [Shape, Icon][] = [['roads', Spline], ['fences', Pentagon]]
  return <div className="shapes stack">
    <div className="two">
      {options.map(([type, Glyph]) => <button className="button compact" key={type} disabled={!!ed.sketch}
        onClick={() => ed.switchTool(type)}><Glyph size={15} />{t('editor.' + type)}</button>)}
    </div>
    {options.map(([type, Glyph]) => !!route[type].length && <ul key={type}>
      {route[type].map((shape, index) => <li key={index}>
        <Glyph size={17} />
        <span>{t(type === 'fences' ? 'editor.fence' : 'editor.road', { n: index + 1 })}</span>
        <small className="fill">{t('editor.points', { n: shape.length })}</small>
        <IconButton icon={PenLine} label={t('common.edit')} disabled={!!ed.sketch} onClick={() => ed.switchTool(type, index)} />
        <IconButton icon={Trash2} label={t('common.delete')} disabled={!!ed.sketch} onClick={() => ed.removeShape(type, index)} />
      </li>)}
    </ul>)}
    {!route.fences.length && !route.roads.length && <Blank icon={Layers}
      title={t('editor.emptyShape')} text={t('editor.emptyShapeInfo')} />}
  </div>
}

export function EditorPanel({ ed, preview }: { ed: Editor; preview: Preview }) {
  const { home, go, edit } = useWorkspace()
  const [pointView, setPointView] = useState<'table' | 'detail'>('table')
  const { route, current, busy, saved, copyOnly, inUse, conflict, changed } = ed
  const isLocal = saved?.source === 'local'
  const canSave = !busy && !ed.sketch && ed.invalidPoint < 0 && route && route.name.trim() && route.points.length > 0
  return <aside className="inspector editor">
    <div className="editor-head stack">
      <div className="caption">
        <h2>{t('editor.routes')}</h2>
        <div className="actions">
          <ImportRoute compact onImported={edit} />
          <IconButton icon={Plus} label={t('editor.create')} disabled={busy || !home} onClick={() => ed.selectRoute('')} />
        </div>
      </div>
      <select disabled={busy || !home} value={saved?.id || ''} aria-label={t('editor.choose')}
        onChange={e => ed.selectRoute(e.target.value)}>
        <option value="" disabled>{t('editor.new')}</option>
        {home?.routes.filter(summary => summary.mapId === home.atlas.id).map(summary => <option key={summary.id} value={summary.id}>
          {summary.name} · {t('task.' + summary.source)}
        </option>)}
      </select>
    </div>
    {route && home ? <>
      <div className="panel-scroll">
        <fieldset disabled={busy}>
          <section className="panel-section stack">
            <Field label={t('editor.name')}>
              <input maxLength={100} value={route.name} onChange={e => ed.commit({ ...route, name: e.target.value }, ed.index, 'name')} />
            </Field>
            <div className="caption">
              <small>{t('editor.pointCount', { n: route.points.length })} · {t('map.version', { version: route.mapVersion })}</small>
              <div className="h-stack">
                <Switch label={t('editor.flightMode')} checked={!!route.flight}
                  onChange={flight => ed.commit({ ...route, flight })} />
                <Switch label={t('editor.closed')} checked={route.loop} onChange={loop => ed.commit({ ...route, loop })} />
              </div>
            </div>
            {current && route.points.some(p => p.layer !== current.layer) &&
              <Switch label={t('editor.filterLayer', { n: current.layer })}
                checked={ed.visibleLayer != null} onChange={ed.filterLayer} />}
            {home.atlas.version !== route.mapVersion && <div className="warning stack compact-stack">
              <span>{t('map.outsideVersion')}</span>
              <button className="link" title={t('map.syncHint')}
                onClick={() => ed.commit({ ...route, mapVersion: home.atlas.version })}>{t('map.restore')}</button>
            </div>}
            <PlanInfo preview={preview} />
          </section>
          <section className="panel-section stack">
            <Segments items={tabs} value={ed.section} label={t('editor.section')}
              onChange={next => { if (!ed.sketch) ed.setSection(next) }} />
            {ed.section === 'features' ? <Shapes ed={ed} /> : route.points.length > 0 ? <>
              <Segments items={viewTabs} value={pointView} label={t('editor.pointView')} onChange={setPointView} />
              {pointView === 'table'
                ? <PointTable ed={ed} onOpenDetail={i => { ed.select(i); setPointView('detail') }} />
                : current && <PointEditor ed={ed} wp={current} />}
            </> : <Blank icon={MapPin} title={t('editor.empty')} text={t('editor.emptyInfo')} />}
          </section>
        </fieldset>
      </div>
      <div className="panel-footer stack compact-stack">
        {ed.invalidPoint >= 0 && <button className="link danger" disabled={!!ed.sketch}
          onClick={() => ed.select(ed.invalidPoint)}>{t('editor.invalidPoint', { n: ed.invalidPoint + 1 })}</button>}
        {copyOnly && <small>{t(conflict ? 'editor.conflict' : inUse && isLocal ? 'route.running' : 'editor.copyNote')}</small>}
        <div className="h-stack">
          {isLocal && <IconButton icon={Trash2} label={t('editor.delete')} className="danger"
            disabled={busy || copyOnly} onClick={() => ed.confirmDelete(true)} />}
          {saved && <IconButton icon={Download} label={t(changed ? 'editor.exportSaved' : 'editor.export')}
            disabled={busy || conflict} onClick={ed.exportRoute} />}
          {isLocal && !copyOnly && <IconButton icon={Copy} label={t('editor.copy')} disabled={!canSave} onClick={() => ed.save(true)} />}
          <button className="button primary fill" disabled={!canSave || (isLocal && !copyOnly && !changed)}
            onClick={() => ed.save(false)}>
            {copyOnly ? <Copy size={16} /> : <Save size={16} />}{t(copyOnly ? 'editor.copy' : 'editor.save')}
          </button>
        </div>
      </div>
    </> : <Blank icon={Route} title={t(home ? 'editor.choose' : 'shell.desktopOnly')}
      action={<button className="link" onClick={() => go('map')}>{t('editor.close')}</button>} />}
  </aside>
}

export function EditorDialog({ ed }: { ed: Editor }) {
  if (!ed.askDelete && ed.switchTo === undefined) return null
  const close = () => { ed.confirmDelete(false); ed.confirmSwitch(undefined) }
  return <Dialog title={t(ed.askDelete ? 'editor.delete' : 'editor.askDiscard')} close={close} busy={ed.busy}
    footer={<>
      <button className="button" disabled={ed.busy} onClick={close}>{t('common.cancel')}</button>
      <button className="button danger" disabled={ed.busy} onClick={ed.askDelete ? ed.deleteRoute : ed.discard}>
        {t(ed.askDelete ? 'common.delete' : 'editor.discard')}
      </button>
    </>}>
    <p>{t(ed.askDelete ? 'editor.deleteHelp' : 'editor.discardHelp', { name: ed.saved?.name ?? '' })}</p>
  </Dialog>
}
