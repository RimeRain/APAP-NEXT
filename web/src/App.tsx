import { lazy, Suspense, useEffect, useState } from 'react'
import {
  Activity, BookMarked, Boxes, ChevronRight, CircleAlert, CirclePause, Compass, Ellipsis, ListOrdered,
  Monitor, Moon, PanelLeftClose, PanelLeftOpen, Play, Settings2, Square, Sun, Waypoints,
} from 'lucide-react'
import { desktop, receive, request, useSnapshot } from './bridge'
import { t } from './text'
import { emergencyStop, useWorkspace, useWorkspaceState, Workspace, type Page } from './workspace'
import { IconButton, Loading, Notices, report, ViewBoundary, type Icon } from './ui'

const MapWorkspace = lazy(() => import('./map/MapWorkspace'))
const Queue = lazy(() => import('./Queue'))
const History = lazy(() => import('./History'))
const Preferences = lazy(() => import('./Preferences'))
const Workshop = lazy(() => import('./Workshop'))
const Diagnostics = lazy(() => import('./Diagnostics'))
const AtlasDialog = lazy(() => import('./map/AtlasDialog'))

const main: [Page, Icon][] = [['map', Compass], ['editor', Waypoints], ['queue', ListOrdered]]
const library: [Page, Icon][] = [['history', BookMarked], ['workshop', Boxes]]
const tools: [Page, Icon][] = [['diagnostics', Activity], ['settings', Settings2]]

function Rail({ folded, toggle }: { folded: boolean; toggle: () => void }) {
  const { page, go, queue, draftChanged, settingsEdits, home } = useWorkspace()
  const group = (rows: [Page, Icon][], label?: string) => <div className="rail-group">
    {label && <span className="group-label">{label}</span>}
    {rows.map(([key, Glyph]) => {
      const name = t('nav.' + key)
      return <button key={key} aria-label={name} title={folded ? name : undefined}
        aria-current={page === key ? 'page' : undefined} onClick={() => go(key)}>
        <Glyph size={19} /><span>{name}</span>
        {key === 'queue' && queue.length > 0 && <small>{queue.length}</small>}
        {key === 'editor' && draftChanged && <i aria-label={t('editor.unsaved')} />}
        {key === 'settings' && settingsEdits && <i aria-label={t('settings.unsaved')} />}
      </button>
    })}
  </div>
  return <aside className="rail">
    <div className="brand"><img src="./mark.svg" width="33" height="33" alt="" />
      <span>{t('brand.name')}<b>{t('brand.suffix')}</b></span></div>
    <nav aria-label={t('nav.title')}>
      {group(main, t('nav.primary'))}
      {group(library, t('nav.library'))}
      <div className="rail-spacer" />
      {group(tools)}
    </nav>
    <div className="rail-footer">
      <span>{home ? t('unit.version', { version: home.version }) : t('shell.preview')}</span>
      <IconButton icon={folded ? PanelLeftOpen : PanelLeftClose} onClick={toggle}
        label={t(folded ? 'nav.expand' : 'nav.collapse')} />
    </div>
  </aside>
}

function Header({ dark, toggle }: { dark: boolean; toggle: () => void }) {
  const { page, configure, home, starting } = useWorkspace()
  const data = useSnapshot()
  const active = data?.state === 'running' || data?.state === 'paused'
  const paused = data?.state === 'paused'
  const status = !desktop ? 'shell.preview' : data?.device.state || 'shell.connecting'
  const indicator = status === 'device.live' ? 'good'
    : ['device.noFrame', 'device.black'].includes(status) ? 'failed'
      : data?.device.windowId ? 'paused' : ''
  return <header className="topbar">
    <h1>{t('nav.' + page)}</h1>
    <div className="topbar-spacer" />
    <button className="device-link" onClick={() => configure('device')} title={t('settings.device')}>
      <Monitor size={16} /><i className={'dot ' + indicator} />
      <span>{t(status)}</span><ChevronRight size={14} />
    </button>
    <IconButton icon={dark ? Sun : Moon} label={t(dark ? 'shell.light' : 'shell.dark')} onClick={toggle} />
    <div className="divider" />
    <button className="button compact" disabled={!active} onClick={() => {
      void request(paused ? 'resume' : 'pause').then(receive, report)
    }}>
      {paused ? <Play size={16} /> : <CirclePause size={16} />}{t(paused ? 'task.goOn' : 'task.pause')}
    </button>
    <button className="button compact stop" disabled={!desktop || (!!data && !active && !starting && !data.device.windowId && !data.device.heldCount)}
      onClick={emergencyStop} title={t('task.stopAll')}>
      <Square size={13} strokeWidth={2.5} />{t('task.stop')}
      {data?.device.hotkeyReady && home && <kbd>{home.settings.device.stopKey}</kbd>}
    </button>
  </header>
}

function Shell() {
  const { page, mapDialog, home, failure, retry } = useWorkspace()
  const [dark, setDark] = useState(() => localStorage.getItem('appearance') === 'dark')
  const [folded, setFolded] = useState(() => {
    const setting = localStorage.getItem('rail')
    return setting ? setting === 'small' : window.innerWidth < 1160
  })
  useEffect(() => {
    document.documentElement.dataset.theme = dark ? 'dark' : 'light'
    localStorage.setItem('appearance', dark ? 'dark' : 'light')
  }, [dark])
  function fold() {
    localStorage.setItem('rail', !folded ? 'small' : 'wide')
    setFolded(!folded)
  }
  const isMap = page === 'map' || page === 'editor'
  return <div className={'shell' + (folded ? ' folded' : '')}>
    <Rail folded={folded} toggle={fold} />
    <Header dark={dark} toggle={() => setDark(value => !value)} />
    <main>
      {failure ? <div role="alert" className="problem"><CircleAlert size={20} />{failure}
        <button className="button" onClick={retry}>{t('common.retry')}</button></div>
        : desktop && !home ? <Loading /> : <>
          <div className="map-screen" hidden={!isMap}>
            <ViewBoundary><Suspense fallback={<Loading />}><MapWorkspace visible={isMap} /></Suspense></ViewBoundary>
          </div>
          {!isMap && <ViewBoundary key={page}><Suspense fallback={<Loading />}>
            {page === 'history' && <History />}
            {page === 'queue' && <Queue />}
            {page === 'workshop' && <Workshop />}
            {page === 'settings' && <Preferences />}
            {page === 'diagnostics' && <Diagnostics />}
          </Suspense></ViewBoundary>}
          {mapDialog && <ViewBoundary><Suspense fallback={<Ellipsis className="spin" />}>
            <AtlasDialog />
          </Suspense></ViewBoundary>}
        </>}
      <Notices />
    </main>
  </div>
}

export function App() {
  const workspace = useWorkspaceState()
  return <Workspace.Provider value={workspace}><Shell /></Workspace.Provider>
}
