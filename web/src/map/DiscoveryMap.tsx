import { useEffect, useMemo, useState } from 'react'
import type L from 'leaflet'
import { LocationIndicator } from './LocationIndicator'
import {
  ChevronLeft, ChevronRight, Expand, Focus, Layers, LocateFixed, MapPinned,
  MapPinPlus, Minus, PanelRightClose, PanelRightOpen, Plus, RefreshCw, Search, X,
} from 'lucide-react'
import { useActive, useRunningMap, useSnapshot } from '../bridge'
import type { Atlas, Discovery, Point } from '../model'
import { mapName, t } from '../text'
import { Blank, IconButton, notify, Segments } from '../ui'
import { useWorkspace } from '../workspace'
import { boundsOf, defaults, fitPoints, latLng, LiveDrawing } from './Drawing'
import { categories, DiscoveryIcon, markerType, type Category } from './DiscoveryIcon'
import { DiscoveryPins } from './DiscoveryPins'
import { MarkDialog } from './MapCanvas'
import { displayPoint, type KiboSite } from '../kibo'
import { KiboLayers, KiboSites, useKibo } from './KiboCatalog'
import { DiscoveryDetail, SiteDetail } from './KiboDetail'
import { useAtlasMap } from './useAtlasMap'
import './discovery.css'

const scopes = [{ key: 'today', title: t('map.today') }, { key: 'all', title: t('history.all') }] as const
const options = { special: true, egg: true, manual: true, image: true, player: true }
const locatorLayers = { ...defaults, prediction: false, measured: false, rejoin: false, target: false }

function PlayerLocator({ map, follow, set }: { map: L.Map; follow: boolean; set: (value: boolean) => void }) {
  const pose = useSnapshot()?.pose
  return <IconButton label={t('map.locate')} icon={LocateFixed} active={follow} disabled={!pose && !follow}
    onClick={() => {
      if (!follow && pose) map.setView(latLng(pose), Math.max(1, map.getZoom()), { animate: false })
      set(!follow)
    }} />
}

function MapView({ atlas, switchTo }: { atlas: Atlas; switchTo: (id: string) => void }) {
  const { home, discoveryTarget, today, allDates, setAllDates, configure } = useWorkspace()
  const active = useActive()
  const liveMap = useRunningMap()
  const [layers, setLayers] = useState(options)
  const [menu, setMenu] = useState(false)
  const [panel, open] = useState(false)
  const [selected, select] = useState<number>()
  const [site, setSite] = useState<KiboSite>()
  const catalog = useKibo(atlas.id)
  const [marking, mark] = useState(false)
  const [position, setPosition] = useState<Point>()
  const [query, search] = useState('')
  const [target, setTarget] = useState<Point>()
  const { map, box, coords, scale, click, imageError, retry, follow, setFollow } = useAtlasMap(atlas, layers.image)
  const showPlayer = active && liveMap === atlas.id && layers.player
  const data = allDates ? today.archive : today.marks
  const ready = today.ready && !!data
  const local = useMemo(() => data?.filter(item => item.mapId === atlas.id) ?? [], [data, atlas.id])
  // 后端已经按自然日和目标证据合并。图层仅过滤，不再根据屏幕距离合并相邻目标。
  const visible = useMemo(() => local.filter(item => layers[markerType(item)]), [local, layers])
  const index = visible.findIndex(item => item.id === selected)
  const current = visible[index]

  function center(point: Point) {
    setFollow(false)
    const detailZoom = current?.habitat && point === current.position ? 4 : 2
    map?.setView(latLng(point), Math.max(detailZoom, map.getZoom()), { animate: false })
  }
  function focusItem(item: Discovery) {
    if (!map) return
    const point = displayPoint(item)
    let nearest = Infinity
    for (const other of visible) {
      if (item.id === other.id) continue
      const neighbor = displayPoint(other)
      const spacing = Math.hypot(point.x - neighbor.x, point.y - neighbor.y)
      if (spacing > 0) nearest = Math.min(nearest, spacing)
    }
    // 保留真实坐标。选中重叠图标时，放大到最近两个标记可以分别点选的级别。
    const zoom = Math.min(map.getMaxZoom(), Math.ceil(Math.log2(42 / nearest) * 4) / 4)
    setFollow(false)
    map.setView(latLng(point), Math.max(2, zoom, map.getZoom()), { animate: false })
  }
  function chooseSite(item: KiboSite) {
    setSite(item)
    select(undefined)
    open(true)
    setMenu(false)
    mark(false)
    setTarget(undefined)
    center(item)
  }
  function locate(point: Point) {
    setTarget(point)
    center(point)
  }
  function choose(item: Discovery) {
    setSite(undefined)
    select(item.id)
    open(true)
    setMenu(false)
    mark(false)
    setTarget(undefined)
    focusItem(item)
  }
  function fit() {
    if (!map) return
    setFollow(false)
    map.fitBounds(boundsOf(atlas), {
      paddingTopLeft: [25, map.getSize().x >= 1130 ? 60 : 114], paddingBottomRight: [65, 48], animate: false,
    })
  }
  function fitResults() {
    if (!map || !visible.length) return
    setFollow(false)
    fitPoints(map, visible.map(displayPoint))
  }
  function jump(delta: number) {
    if (!visible.length) return
    const next = index === -1 ? (delta > 0 ? 0 : visible.length - 1) : (index + delta + visible.length) % visible.length
    choose(visible[next])
  }
  function searchPoint() {
    const nums = query.trim().split(/\s*[,，]\s*|\s+/).filter(Boolean).map(Number)
    const point = { x: nums[0], y: nums[1] }
    if (nums.length !== 2 || !nums.every(Number.isFinite) || !boundsOf(atlas).contains(latLng(point))) {
      notify(t('find.invalid'))
      return
    }
    setTarget(point)
    setSite(undefined)
    select(undefined)
    setMenu(false)
    center(point)
  }
  function toggle(key: keyof typeof options) {
    if (current && key === markerType(current)) select(undefined)
    setLayers(prev => ({ ...prev, [key]: !prev[key] }))
  }
  function count(kind: Category) {
    return ready ? local.filter(item => markerType(item) === kind).length : '—'
  }
  click.current = point => {
    setMenu(false)
    if (marking && boundsOf(atlas).contains(latLng(point))) { mark(false); setPosition(point) }
  }
  useEffect(() => {
    if (!map) return
    const item = discoveryTarget.mark
    if (item && item.mapId === atlas.id) choose(visible.find(m => m.id === item.id) ?? item)
    else fit()
  }, [map, discoveryTarget])
  useEffect(() => {
    if (!showPlayer) setFollow(false)
  }, [showPlayer, setFollow])
  useEffect(() => {
    function close(e: KeyboardEvent) {
      if (e.key !== 'Escape' || position) return
      if (menu) setMenu(false)
      else if (marking) mark(false)
      else { open(false); select(undefined); setSite(undefined); setTarget(undefined) }
    }
    window.addEventListener('keydown', close)
    return () => window.removeEventListener('keydown', close)
  }, [menu, position, marking])

  return <div className="discoveries">
    <section className={'canvas findings-map' + (marking ? ' picking' : '')}>
      <div className="map-surface" ref={box} aria-label={t('nav.discover')} />
      {map && <>
        {!marking && <KiboSites map={map} data={catalog} selected={site?.id} choose={chooseSite}/>}
        <LocationIndicator map={map} target={target} item={current}/>
        <DiscoveryPins map={map} items={visible} selected={selected} choose={choose} />
        {showPlayer && <LiveDrawing map={map} layers={locatorLayers} follow={follow} />}
      </>}
      <div className="findings-toolbar">
        <label className="float findings-atlas">
          <MapPinned size={16}/>
          <select aria-label={t('atlas.title')} value={atlas.id} onChange={e => switchTo(e.target.value)}>
            {(home?.atlases ?? [atlas]).map(a => <option key={a.id} value={a.id}>{mapName(a.id)}</option>)}
          </select>
        </label>
        <form className="float finding-search" onSubmit={e => { e.preventDefault(); searchPoint() }}>
          <input aria-label={t('find.search')} placeholder={t('find.search')} value={query}
            onChange={e => search(e.target.value)} />
          <IconButton icon={Search} label={t('find.locate')} onClick={searchPoint} />
        </form>
        <div className="fill" />
        <IconButton icon={MapPinPlus} className="float" label={t('map.mark')} active={marking}
          onClick={() => { mark(!marking); setMenu(false) }} />
        <button className="float layer-toggle" aria-expanded={menu} onClick={() => setMenu(!menu)}>
          <Layers size={16}/>{t('find.layers')}
        </button>
        <IconButton icon={panel ? PanelRightClose : PanelRightOpen} className="float"
          label={t(panel ? 'find.collapse' : 'find.expand')} onClick={() => { open(!panel); setMenu(false) }} />
        {menu && <div className="layer-menu with-kibo float">
          <h3>{t('map.layers')}</h3>
          {([...categories, 'image', 'player'] as const).map(kind =>
            <label key={kind} className="check"><input type="checkbox" checked={layers[kind]} onChange={() => toggle(kind)} />
              {kind === 'image' || kind === 'player' ? t(kind === 'image' ? 'layer.image' : 'map.player') :
                <><DiscoveryIcon kind={kind}/>{t('discovery.' + kind)}</>}</label>)}
          <KiboLayers data={catalog} locate={chooseSite}/>
        </div>}
      </div>
      <div className="findings-filters">
        <Segments label={t('history.scope')} value={allDates ? 'all' : 'today'} items={scopes} onChange={key => {
          if ((key === 'all') !== allDates) { setAllDates(key === 'all'); select(undefined); setSite(undefined); open(false) }
        }} />
        <div className="finding-chips float">
          {categories.map(kind => <button type="button" key={kind} className={kind} onClick={() => toggle(kind)}
            aria-label={t('discovery.' + kind)} title={t('discovery.' + kind)} aria-pressed={layers[kind]}>
            <DiscoveryIcon kind={kind}/><span>{t('discovery.' + kind)}</span><b>{count(kind)}</b>
          </button>)}
        </div>
        <IconButton icon={RefreshCw} className="float" label={t('common.refresh')} onClick={today.refresh} />
      </div>
      {(!atlas.hasImage || imageError) && <button className="float findings-warning"
        onClick={() => imageError ? retry(n => n + 1) : configure('map')}>
        {t(imageError ? 'map.imageRetry' : 'map.empty')}
      </button>}
      <div className="map-info">
        <span className="map-coords" ref={coords} aria-label={t('map.position')}>{t('common.empty')}</span>
        <span className="map-scale" ref={scale} aria-label={t('map.scale')} />
      </div>
      <div className="map-controls float">
        <IconButton icon={Expand} label={t('map.fit')} onClick={fit}/>
        <IconButton icon={Focus} label={t('find.fit')} disabled={!visible.length} onClick={fitResults}/>
        {map && showPlayer && <PlayerLocator map={map} follow={follow} set={setFollow}/>}
        <IconButton icon={Plus} label={t('map.zoomIn')} onClick={() => map?.zoomIn()}/>
        <IconButton icon={Minus} label={t('map.zoomOut')} onClick={() => map?.zoomOut()}/>
      </div>
      {marking ? <div className="edit-hint float">{t('map.markMode')}
        <button className="link" onClick={() => mark(false)}>{t('common.cancel')}</button>
      </div> : (today.error || !ready || !visible.length) && <span className="findings-empty float" role="status">
        {today.error || t(!ready ? 'common.loading' : local.length ? 'find.hidden' : allDates ? 'history.emptyDiscoveries' : 'history.emptyToday')}
      </span>}
    </section>
    {panel && <aside className="findings-panel" key={site?.id ?? current?.id}>
      <div className="caption">
        <h2>{t(site ? 'kibo.site' : 'find.details')}</h2>
        <IconButton icon={X} label={t('history.clear')} onClick={() => { open(false); select(undefined); setSite(undefined); setTarget(undefined) }}/>
      </div>
      {site ? <SiteDetail site={site} locate={locate}/> :
        current ? <DiscoveryDetail item={current} center={() => { setTarget(undefined); focusItem(current) }} locate={locate}/> :
        <Blank icon={MapPinned} title={t('find.pick')} text={t('find.hint')}/>}
      {!site && <div className="finding-step">
        <IconButton icon={ChevronLeft} label={t('find.prev')} disabled={!visible.length} onClick={() => jump(-1)} />
        <span>{current ? t('unit.range', { current: index + 1, total: visible.length }) : t('history.total', { n: visible.length })}</span>
        <IconButton icon={ChevronRight} label={t('find.next')} disabled={!visible.length} onClick={() => jump(1)} />
      </div>}
    </aside>}
    {position && <MarkDialog position={position} close={() => setPosition(undefined)} mapId={atlas.id} />}
  </div>
}

export default function DiscoveryMap() {
  const { home, discoveryTarget } = useWorkspace()
  const liveMap = useRunningMap()
  const [id, setMap] = useState(() => discoveryTarget.mapId || liveMap || home?.atlas.id)
  useEffect(() => { if (discoveryTarget.mapId) setMap(discoveryTarget.mapId) }, [discoveryTarget])
  const atlas = home?.atlases?.find(a => a.id === id) ?? home?.atlas
  if (!atlas) return <Blank icon={MapPinned} title={t('map.empty')} text={t('map.browserHelp')} />
  return <MapView key={atlas.id + '/' + atlas.revision} atlas={atlas} switchTo={setMap}/>
}
