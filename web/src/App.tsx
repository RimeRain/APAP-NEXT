import { lazy, Suspense, useEffect, useState } from 'react'
import {
  Activity, BookMarked, Boxes, ChevronRight, CircleAlert, CirclePause, Compass, Ellipsis, House, ListOrdered, LocateFixed, MapPin,
  Monitor, Moon, PanelLeftClose, PanelLeftOpen, Play, Settings2, Square, Sun, Waypoints,
} from 'lucide-react'
import { desktop, receive, request, useActive, useRunningMap, useSnapshot } from './bridge'
import { mapName, t } from './text'
import { emergencyStop, useWorkspace, useWorkspaceState, Workspace, type Page } from './workspace'
import { IconButton, Loading, Notices, report, ViewBoundary, type Icon } from './ui'
import Dashboard from './Dashboard'

const MapWorkspace = lazy(() => import('./map/MapWorkspace'))
const Queue = lazy(() => import('./Queue'))
const History = lazy(() => import('./History'))
const DiscoveryMap = lazy(() => import('./map/DiscoveryMap'))
const Preferences = lazy(() => import('./Preferences'))
const Workshop = lazy(() => import('./Workshop'))
const Diagnostics = lazy(() => import('./Diagnostics'))
const AtlasDialog = lazy(() => import('./map/AtlasDialog'))

function Rail({ folded, toggle }: { folded: boolean; toggle: () => void }) {
  const { page, go, queue, draftChanged, settingsEdits, home, historyTab, setHistory, configure } = useWorkspace()
  function item(key: Page, label: string, Glyph: Icon, tab?: 'history' | 'discoveries') {
    const name = t('nav.' + label)
    return <button key={label} aria-label={name} title={folded ? name : undefined}
      aria-current={page === key && (!tab || tab === historyTab) ? 'page' : undefined}
      onClick={() => tab ? setHistory(tab) : go(key)}>
      <Glyph size={18} /><span>{name}</span>
      {key === 'queue' && queue.length > 0 && <small>{queue.length}</small>}
      {key === 'editor' && draftChanged && <i aria-label={t('editor.unsaved')} />}
    </button>
  }
  return <aside className="rail">
    <div className="brand">
      <button className="brand-label" onClick={folded ? toggle : () => go('home')}
        title={folded ? t('nav.expand') : 'APAP NEXT'}
        aria-label={folded ? t('nav.expand') : 'APAP NEXT'}>
        <span className="brand-icon" aria-hidden="true">
          <img className="brand-logo" src="./mark.svg" width="34" height="34" alt="" />
          <span className="brand-expand"><PanelLeftOpen size={18} /></span>
        </span>
        <span className="brand-text">AzurPromilia<b>AutoPilot <em>NEXT</em></b></span>
      </button>
      {!folded && <IconButton className="brand-collapse" icon={PanelLeftClose} onClick={toggle}
        label={t('nav.collapse')} />}
    </div>
    <nav aria-label={t('nav.title')}>
      <div className="rail-group"><span className="group-label">{t('nav.overview')}</span>
        {item('home', 'home', House)}
      </div>
      <div className="rail-group"><span className="group-label">{t('nav.jobs')}</span>
        {item('map', 'patrol', Compass)}
        {item('queue', 'tasks', ListOrdered)}
      </div>
      <div className="rail-group"><span className="group-label">{t('nav.results')}</span>
        {item('history', 'discover', MapPin, 'discoveries')}
        {item('history', 'runs', BookMarked, 'history')}
      </div>
      <div className="rail-group"><span className="group-label">{t('nav.creative')}</span>
        {item('editor', 'lines', Waypoints)}
        {item('workshop', 'catalog', Boxes)}
      </div>
    </nav>
    <div className="rail-footer">
      <div className="rail-tools">
        <button title={t('settings.device')} onClick={() => configure('device')}>
          <LocateFixed size={16} /><span>{t('nav.launch')}</span>
        </button>
        <button title={t('nav.diagnostics')} aria-current={page === 'diagnostics' ? 'page' : undefined} onClick={() => go('diagnostics')}>
          <Activity size={16} /><span>{t('nav.logs')}</span>
        </button>
        <button title={t('nav.settings')} aria-current={page === 'settings' ? 'page' : undefined} onClick={() => go('settings')}>
          <Settings2 size={16} /><span>{t('nav.settings')}</span>{settingsEdits && <i aria-label={t('settings.unsaved')} />}
        </button>
      </div>
      <span>{home ? t('unit.version', { version: home.version }) : t('shell.preview')}</span>
    </div>
  </aside>
}

function MapPicker() {
  const { home, selectMap, switchingMap, starting } = useWorkspace()
  const running = useRunningMap()
  const active = useActive()
  const current = running || home?.atlas.id
  if (!home) return null
  return <label className="head-map">
    <MapPin size={16} />
    <select aria-label={t('atlas.title')} value={current} disabled={active || switchingMap || starting}
      onChange={e => { void selectMap(e.target.value).catch(report) }}>
      {(home.atlases || [home.atlas]).map(a => <option key={a.id} value={a.id}>{mapName(a.id)}</option>)}
    </select>
  </label>
}

function Header({ dark, toggle }: { dark: boolean; toggle: () => void }) {
  const { page, configure, home, starting, historyTab } = useWorkspace()
  const data = useSnapshot()
  const active = data?.state === 'running' || data?.state === 'paused'
  const paused = data?.state === 'paused'
  const status = !desktop ? 'shell.preview' : data?.device.state || 'shell.connecting'
  const indicator = status === 'device.live' ? 'good'
    : ['device.noFrame', 'device.black'].includes(status) ? 'failed'
      : data?.device.windowId ? 'paused' : ''
  return <header className="topbar">
    {page === 'home' ? <div className="home-title">
      <h1>AzurPromilia-AutoPilot <small>NEXT {home && 'v' + home.version}</small></h1>
      <p>{t('home.sub')}</p>
    </div> : <h1>{t('nav.' + (page === 'map' ? 'patrol' : page === 'history' ? historyTab === 'discoveries' ? 'discover' : 'runs' : page))}</h1>}
    <div className="topbar-spacer" />
    {page === 'home' ? <MapPicker /> : <button className="device-link" onClick={() => configure('device')} title={t('settings.device')}>
      <Monitor size={16} /><i className={'dot ' + indicator} />
      <span>{t(status)}</span><ChevronRight size={14} />
    </button>}
    <IconButton icon={dark ? Sun : Moon} label={t(dark ? 'shell.light' : 'shell.dark')} onClick={toggle} />
    {(page !== 'home' || active || starting) && <>
    <div className="divider" />
    {!(active && data?.plugin === 'hatch') && <button className="button compact" disabled={!active} onClick={() => {
      void request(paused ? 'resume' : 'pause').then(receive, report)
    }}>
      {paused ? <Play size={16} /> : <CirclePause size={16} />}{t(paused ? 'task.goOn' : 'task.pause')}
    </button>}
    <button className="button compact stop" disabled={!desktop || (!!data && !active && !starting && !data.device.windowId && !data.device.heldCount)}
      onClick={emergencyStop} title={t('task.stopAll')}>
      <Square size={13} strokeWidth={2.5} />{t('task.stop')}
      {data?.device.hotkeyReady && home && <kbd>{home.settings.device.stopKey}</kbd>}
    </button>
    </>}
  </header>
}

function appearancePreference(key: string) {
  try { return localStorage.getItem(key) } catch { return null }
}
function rememberAppearance(key: string, value: string) {
  try { localStorage.setItem(key, value) } catch { /* Keep the in-memory preference. */ }
}

function Shell() {
  const { page, mapDialog, home, failure, retry, historyTab } = useWorkspace()
  const [dark, setDark] = useState(() => appearancePreference('appearance') === 'dark')
  const [folded, setFolded] = useState(() => {
    const setting = appearancePreference('rail')
    return setting ? setting === 'small' : window.innerWidth < 1160
  })
  useEffect(() => {
    document.documentElement.dataset.theme = dark ? 'dark' : 'light'
    rememberAppearance('appearance', dark ? 'dark' : 'light')
  }, [dark])
  function fold() {
    rememberAppearance('rail', !folded ? 'small' : 'wide')
    setFolded(!folded)
  }
  const isMap = page === 'map' || page === 'editor'
  return <div className={'shell' + (folded ? ' folded' : '')}>
    <Rail folded={folded} toggle={fold} />
    <main className={'screen-' + page}>
      <Header dark={dark} toggle={() => setDark(value => !value)} />
      <div className="page-body">
      {failure ? <div role="alert" className="problem"><CircleAlert size={20} />{failure}
        <button className="button" onClick={retry}>{t('common.retry')}</button></div>
        : desktop && !home ? <Loading /> : <>
          <div className="map-screen" hidden={!isMap}>
            <ViewBoundary><Suspense fallback={<Loading />}><MapWorkspace key={home?.atlas.id} visible={isMap} /></Suspense></ViewBoundary>
          </div>
          {!isMap && <ViewBoundary key={page}><Suspense fallback={<Loading />}>
            {page === 'home' && <Dashboard />}
            {page === 'history' && (historyTab === 'discoveries' ? <DiscoveryMap /> : <History />)}
            {page === 'queue' && <Queue />}
            {page === 'workshop' && <Workshop />}
            {page === 'settings' && <Preferences />}
            {page === 'diagnostics' && <Diagnostics />}
          </Suspense></ViewBoundary>}
          {mapDialog && <ViewBoundary><Suspense fallback={<Ellipsis className="spin" />}>
            <AtlasDialog />
          </Suspense></ViewBoundary>}
        </>}
      </div>
      <Notices />
    </main>
  </div>
}

export function App() {
  const workspace = useWorkspaceState()
  return <Workspace.Provider value={workspace}><Shell /></Workspace.Provider>
}
