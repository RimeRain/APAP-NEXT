import { useEffect, useState } from 'react'
import { useAtlasMap } from './useAtlasMap'
import 'leaflet/dist/leaflet.css'
import {
  ChevronDown, Compass, Crosshair, Expand, Focus, ImagePlus, Layers, LocateFixed,
  MapPinPlus, MapPinned, Minus, Plus, Settings2, X,
} from 'lucide-react'
import { request, useActive, useRunningMap, useSnapshot } from '../bridge'
import type { Atlas, Point, Route } from '../model'
import { pointLabel, t } from '../text'
import { Dialog, Field, IconButton, notify, useAction } from '../ui'
import { useWorkspace } from '../workspace'
import { boundsOf, colors, defaults, Drawing, fitPoints, latLng, LiveDrawing, type Layers as LayerState } from './Drawing'
import { EditHint, EditTools } from './EditorPanel'
import type { Editor } from './useEditor'
import type { Preview } from './usePlan'
import { DiscoveryFilters, PatrolDrawing } from './PatrolDrawing'
import './canvas.css'

export function MarkDialog({ position, close, mapId }: { position: Point; close: () => void; mapId: string }) {
  const [detail, setDetail] = useState('')
  const { run, busy } = useAction()
  const { inspect } = useWorkspace()
  function save() {
    void run(async () => {
      const discovery = await request('mark', { position, detail: detail.trim(), mapId })
      close()
      inspect({ discovery })
      notify(t('map.markSaved'))
    })
  }
  return <Dialog title={t('map.markTitle')} close={close} busy={busy} footer={<>
    <button className="button" disabled={busy} onClick={close}>{t('common.cancel')}</button>
    <button className="button primary" disabled={busy} onClick={save}>{t('map.markSave')}</button>
  </>}>
    <p className="copy">{t('map.markInfo')} · {pointLabel(position)}</p>
    <Field label={t('map.markName')}><textarea maxLength={512} value={detail} placeholder={t('map.markPlaceholder')}
      onChange={e => setDetail(e.target.value)} /></Field>
  </Dialog>
}

function LayerMenu({ layers, set, editing }: {
  layers: LayerState; set: (next: LayerState) => void; editing: boolean
}) {
  return <div className="layer-menu float">
    <h3>{t('map.layers')}</h3>
    {(Object.keys(layers) as (keyof LayerState)[]).filter(key =>
      !editing || !['history', 'features', 'points', 'otherRoutes', 'special', 'egg', 'manual'].includes(key)).map(key =>
        <label key={key} className="check">
          <input type="checkbox" checked={layers[key]} onChange={e => set({ ...layers, [key]: e.target.checked })} />
          <span className="fill">{t('layer.' + key)}</span>
          {key in colors && <i style={{ background: colors[key as keyof typeof colors] }} />}
        </label>)}
  </div>
}

function FollowControls({ follow, toggle, mark }: {
  follow: boolean; toggle: () => void; mark?: (point: Point) => void
}) {
  const snapshot = useSnapshot()
  const position = snapshot?.state === 'running' || snapshot?.state === 'paused' ? snapshot.pose : undefined
  const measured = snapshot?.state === 'running' ? position : undefined
  return <>
    <IconButton icon={LocateFixed} label={t('map.locate')} disabled={!position && !follow} active={follow} onClick={toggle} />
    {mark && <IconButton icon={Crosshair} label={t('map.measuredMark')} disabled={!measured}
      onClick={() => measured && mark(measured)} />}
  </>
}

function HighlightInfo() {
  const { highlight, clearHighlight, setHistory, loadEarlier } = useWorkspace()
  const { busy, run } = useAction()
  if (!highlight) return null
  return <div className="highlight-info float">
    <div className="fill">
      <h3>{t('history.track')}</h3>
      <p className="line copy">{highlight.row.plugin === 'rewards' ? t(highlight.row.routeName, undefined, 'task.rewards')
          : highlight.row.routeName || t('task.' + highlight.row.plugin)}</p>
      <div className="history-pages">
        <small>{t('history.samples', { n: highlight.track.reduce((n, part) => n + part.points.length, 0) })}</small>
        {highlight.track.at(-1)?.before != null && <button className="link" disabled={busy}
          onClick={() => run(loadEarlier)}>{t(busy ? 'common.loading' : 'history.earlier')}</button>}
      </div>
    </div>
    <button className="link" onClick={() => setHistory('history')}>{t('history.return')}</button>
    <IconButton icon={X} label={t('history.clear')} onClick={clearHighlight} />
  </div>
}

type CanvasProps = {
  atlas?: Atlas
  visible: boolean
  ed?: Editor
  route?: Route
  preview: Preview
}
export function MapCanvas({ atlas, visible, ed, route, preview }: CanvasProps) {
  const { showMapDialog, edit, configure, highlight, selectMap, home } = useWorkspace()
  const liveMap = useRunningMap()
  const atHome = home?.atlas.id === atlas?.id
  const liveVisible = !liveMap || liveMap === atlas?.id
  const switching = useAction()
  const otherMap = atlas?.id === 'felis' ? 'sprout-valley' : 'felis'
  const [menu, setMenu] = useState<'atlas' | 'layers'>()
  const [layers, setLayers] = useState(defaults)
  const [marking, mark] = useState(false)
  const [position, setPosition] = useState<Point>()
  const [show, setShow] = useState(!document.hidden)
  const { map, box, click, scale, coords, imageError, retry, follow, setFollow } = useAtlasMap(atlas, visible && layers.image)
  const focus = ed ? undefined : highlight
  const active = visible && show
  const taskActive = useActive()
  const editing = !!ed
  const hasImage = atlas?.hasImage && !imageError
  const empty = !hasImage && !editing && !route?.points.length && !focus && !marking

  click.current = point => {
    setMenu(undefined)
    if (!atlas || !boundsOf(atlas).contains(latLng(point))) return
    if (ed) { if (!ed.busy) ed.place(point) }
    else if (marking) { mark(false); setPosition(point) }
  }
  useEffect(() => {
    const sync = () => setShow(!document.hidden)
    document.addEventListener('visibilitychange', sync)
    return () => document.removeEventListener('visibilitychange', sync)
  }, [])
  useEffect(() => { if (!taskActive) setFollow(false) }, [taskActive])
  useEffect(() => {
    mark(false)
    setPosition(undefined)
    setMenu(undefined)
    setFollow(false)
  }, [editing, visible])
  useEffect(() => {
    if (!active || !map) return
    map.invalidateSize({ animate: false })
    if (focus) {
      setFollow(false)
      setLayers(prev => prev.history ? prev : { ...prev, history: true })
    }
    // 自动预览跟随窗口大小。用户平移或缩放后保留手动视角，切换路线时再适配。
    const stopFit = () => { map.off('resize', fit) }
    const fit = () => {
      map.off('movestart', stopFit)
      if (focus) fitPoints(map, ...focus.track.map(page => page.points))
      else if (route?.points.length) fitPoints(map, route.points)
      else if (atlas) map.fitBounds(boundsOf(atlas), { animate: false, padding: [18, 18] })
      map.on('movestart', stopFit)
    }
    fit()
    map.on('resize', fit)
    return () => { map.off('resize', fit); map.off('movestart', stopFit) }
  }, [active, map, focus, route?.id, editing, atlas])
  useEffect(() => {
    if (ed?.focus && map) { setFollow(false); map.panTo(latLng(ed.focus.point), { animate: false }) }
  }, [map, ed?.focus])
  useEffect(() => {
    if (!active) return
    function keyboard(event: KeyboardEvent) {
      if (event.target instanceof HTMLElement && event.target.closest('input, select, textarea, [role=dialog]')) return
      if (event.key === 'Escape') {
        setMenu(undefined)
        mark(false)
        if (!ed?.sketch) ed?.switchTool('pan')
      }
      if (event.ctrlKey && ed && !ed.busy) {
        const key = event.key.toLowerCase()
        if (key === 'z' || key === 'y') {
          event.preventDefault()
          if (event.shiftKey || key === 'y') ed.redo()
          else ed.undo()
        }
      }
    }
    window.addEventListener('keydown', keyboard)
    return () => window.removeEventListener('keydown', keyboard)
  }, [ed, active])
  const cursor = marking || (ed && ed.tool !== 'pan')
  return <>
    <div className={'canvas' + (cursor ? ' picking' : '')}>
      <div ref={box} className="map-surface" aria-label={t('map.title')} />
      {map && atlas && active && <>
        <Drawing map={map} atlas={atlas} route={route} plan={preview.plan} ed={ed} focus={focus} layers={layers} />
        {!ed && <PatrolDrawing map={map} atlas={atlas} layers={layers} route={route} />}
        {taskActive && liveVisible && <LiveDrawing map={map} layers={layers} follow={follow} />}
      </>}
      <div className="atlas-controls">
        <button className="atlas-title float" aria-expanded={menu === 'atlas'}
          onClick={() => setMenu(menu === 'atlas' ? undefined : 'atlas')}>
          <MapPinned size={18} /><b>{t(atlas?.id === 'felis' ? 'atlas.felis' : 'atlas.sprout-valley')}</b><ChevronDown size={15} />
        </button>
        {atlas && !hasImage && !empty && <button className="float grid-badge" onClick={() => {
          if (imageError) retry(n => n + 1)
          else showMapDialog('import')
        }}><ImagePlus size={14} />{t(imageError ? 'map.imageRetry' : 'map.import')}</button>}
        {menu === 'atlas' && <div className="atlas-pop float">
          {atlas && <small>{t('map.version', { version: atlas.version })}</small>}
          {atlas && <button disabled={taskActive || switching.busy} onClick={() =>
            switching.run(async () => { await selectMap(otherMap); setMenu(undefined) })}>
            <MapPinned size={15} />{t('atlas.switch', { name: t('atlas.' + otherMap) })}
          </button>}
          <button disabled={!atlas || !atHome || taskActive} onClick={() => { setMenu(undefined); showMapDialog('import') }}>
            <ImagePlus size={15} />{t(atlas?.hasImage ? 'atlas.replace' : 'atlas.import')}
          </button>
          <button onClick={() => { setMenu(undefined); configure('map') }}>
            <Settings2 size={15} />{t('map.imageSettings')}
          </button>
        </div>}
      </div>
      <div className="map-top-right">
        {!ed && <IconButton className="float" icon={MapPinPlus} label={t('map.mark')} disabled={!map}
          active={marking} onClick={() => { mark(!marking); setMenu(undefined) }} />}
        <IconButton className="float" icon={Layers} label={t('map.layers')} active={menu === 'layers'}
          onClick={() => setMenu(menu === 'layers' ? undefined : 'layers')} />
        {menu === 'layers' && <LayerMenu layers={layers} set={setLayers} editing={editing} />}
      </div>
      {empty && <div className="atlas-empty">
        <span className="atlas-emblem"><MapPinned size={32} /></span>
        <h2>{t(imageError ? 'map.imageError' : 'map.empty')}</h2>
        <p>{t(atlas ? 'map.emptyHelp' : 'map.browserHelp')}</p>
        {atlas && <div className="h-stack">
          <button className="button primary" disabled={!atHome || taskActive} onClick={() => showMapDialog('import')}>
            <ImagePlus size={16} />{t('map.import')}
          </button>
          {imageError ? <button className="button" onClick={() => retry(n => n + 1)}>{t('map.imageRetry')}</button>
            : <button className="button" onClick={() => edit('')}>{t('map.toEditor')}</button>}
        </div>}
      </div>}
      {atlas && !ed && !empty && <DiscoveryFilters mapId={atlas.id} layers={layers} setLayers={setLayers} />}
      <div className="map-controls">
        <div className="float compass-indicator" title={t('map.compass')}><Compass size={21} /></div>
        <div className="float">
          <IconButton icon={Plus} label={t('map.zoomIn')} onClick={() => map?.zoomIn()} disabled={!map} />
          <IconButton icon={Minus} label={t('map.zoomOut')} onClick={() => map?.zoomOut()} disabled={!map} />
        </div>
        <div className="float">
          <IconButton icon={Expand} label={t('map.fit')} disabled={!map}
            onClick={() => { if (atlas) { setFollow(false); map?.fitBounds(boundsOf(atlas), { padding: [18, 18] }) } }} />
          <IconButton icon={Focus} label={t('map.fitRoute')} disabled={!map || !route?.points.length}
            onClick={() => { if (route && map) { setFollow(false); fitPoints(map, route.points) } }} />
          {active && liveVisible && <FollowControls follow={follow} toggle={() => setFollow(!follow)} mark={editing ? undefined : setPosition} />}
        </div>
      </div>
      {ed && <><EditTools ed={ed} /><EditHint ed={ed} /></>}
      {marking && <div className="edit-hint float">{t('map.markMode')}
        <button className="link" onClick={() => mark(false)}>{t('common.cancel')}</button>
      </div>}
      {focus && !marking && <HighlightInfo />}
      {atlas && <div className="map-info">
        <span className="map-scale" ref={scale} aria-label={t('map.scale')} />
        <span className="map-coords" ref={coords} aria-label={t('map.position')}>{t('common.empty')}</span>
      </div>}
    </div>
    {position && atlas && <MarkDialog mapId={atlas.id} position={position} close={() => setPosition(undefined)} />}
  </>
}
