import { useEffect, useState } from 'react'
import { AppWindow, Check, FolderOpen, Keyboard, Languages, Map, Monitor, RefreshCw, RotateCcw, Settings2 } from 'lucide-react'
import { request, useActive } from './bridge'
import { ThirdParty } from './Diagnostics'
import type { Channel, DeviceOptions, Settings, WindowItem } from './model'
import { t } from './text'
import { Blank, Caption, Fact, Field, IconButton, notify, Numeric, report, Segments, Switch, useAction, validNumber } from './ui'
import { useWorkspace } from './workspace'
import './preferences.css'

const tabs = [
  { key: 'device', title: t('settings.device'), icon: Monitor },
  { key: 'keys', title: t('settings.keys'), icon: Keyboard },
  { key: 'map', title: t('settings.map'), icon: Map },
  { key: 'general', title: t('settings.general'), icon: Settings2 },
] as const
type SectionProps = { settings: Settings; update: (fields: Partial<Settings>) => void }

function Device({ settings, update }: SectionProps) {
  const [windows, setWindows] = useState<WindowItem[]>([])
  const [refresh, reload] = useState(0)
  const { busy, run } = useAction()
  const { device } = settings
  const set = (fields: Partial<DeviceOptions>) => update({ device: { ...device, ...fields } })
  useEffect(() => {
    let live = true
    request('windows').then(rows => { if (live) setWindows(rows) }, report)
    return () => { live = false }
  }, [refresh])
  return <>
    <section className="panel panel-section stack">
      <Caption>{t('settings.window')}</Caption>
      <div className="h-stack bottom">
        <Field label={t('settings.bind')} className="fill">
          <select value={device.windowId} onChange={e => {
            const windowId = Number(e.target.value)
            const match = windows.find(win => win.windowId === windowId)
            set({ windowId, processName: match?.processName ?? device.processName })
          }}>
            <option value={0}>{t('settings.autoWindow')}</option>
            {device.windowId > 0 && !windows.some(win => win.windowId === device.windowId) &&
              <option value={device.windowId}>{t('settings.oldWindow', { id: device.windowId })}</option>}
            {windows.map(win => <option key={win.windowId} value={win.windowId}>{t('settings.windowTitle', {
              title: win.title, process: win.processName, w: win.width, h: win.height,
            })}</option>)}
          </select>
        </Field>
        <IconButton label={t('settings.chooseWindow')} icon={RefreshCw} onClick={() => reload(n => n + 1)} />
      </div>
      <div className="two">
        <Field label={t('settings.process')} help={t('settings.windowHelp')}>
          <input value={device.processName} onChange={e => set({ processName: e.target.value, windowId: 0 })} />
        </Field>
        <Field label={t('settings.capture')} help={t('settings.captureHelp')}>
          <select value={device.capture} onChange={e => set({ capture: e.target.value as DeviceOptions['capture'] })}>
            {['auto', 'wgc', 'dxgi', 'gdi', 'printWindow'].map(key =>
              <option key={key} value={key}>{t('capture.' + key)}</option>)}
          </select>
        </Field>
      </div>
      <Switch label={t('settings.showPreview')} help={t('settings.previewHelp')} checked={settings.showPreview}
        onChange={showPreview => update({ showPreview })} />
    </section>
    <section className="panel panel-section stack">
      <Switch label={t('settings.autoElevate')} help={t('settings.elevateHelp')} checked={settings.autoElevate}
        onChange={autoElevate => update({ autoElevate })} />
      <Switch label={t('settings.restart')} help={t('settings.restartHelp')} checked={settings.autoRestart}
        onChange={autoRestart => update({ autoRestart })} />
      <div className="h-stack bottom">
        <Field label={t('settings.path')} className="fill">
          <input value={settings.gameExe} readOnly placeholder={t('settings.gamePath')} />
        </Field>
        <button className="button" disabled={busy} onClick={() => run(async () => {
          const gameExe = await request('chooseExe')
          if (gameExe) update({ gameExe })
        })}><FolderOpen size={16} />{t('settings.chooseExe')}</button>
      </div>
    </section>
  </>
}

const functionKeys = Array.from({ length: 12 }, (_, i) => 'F' + (i + 1))
const keyNames = ['Escape', 'Space', 'Ctrl', ...functionKeys, ...'ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789']
function KeySelect({ value, onChange, hotkey = false }: {
  value: string; onChange: (key: string) => void; hotkey?: boolean
}) {
  const options = hotkey ? functionKeys.slice(0, -1) : keyNames
  return <select value={value} onChange={e => onChange(e.target.value)}>
    {!options.includes(value) && <option disabled={hotkey} value={value}>{value || t('settings.neutral')}</option>}
    {options.map(name => <option key={name}>{name}</option>)}
  </select>
}
function Keys({ settings, update }: SectionProps) {
  const { device, bindings } = settings
  return <>
    <section className="panel panel-section stack">
      <Caption>{t('settings.input')}</Caption>
      <p>{t('settings.inputHelp')}</p>
      <div className="three">
        {(Object.keys(device.input) as (keyof DeviceOptions['input'])[]).map(key =>
          <Field key={key} label={t('input.' + key)}>
            <select value={device.input[key]} onChange={e => update({
              device: { ...device, input: { ...device.input, [key]: e.target.value as Channel } },
            })}>
              <option value="sendInput">{t('input.sendInput')}</option>
              <option value="postMessage">{t('input.postMessage')}</option>
            </select>
          </Field>)}
        <Field label={t('settings.stop')}>
          <KeySelect value={device.stopKey} hotkey onChange={stopKey => update({ device: { ...device, stopKey } })} />
        </Field>
      </div>
    </section>
    <section className="panel panel-section stack">
      <Caption>{t('settings.binding')}</Caption>
      <p>{t('settings.keyHelp')}</p>
      <div className="three">
        {Object.entries(bindings).map(([key, value]) => <Field key={key} label={t('key.' + key)}>
          <KeySelect value={value} onChange={next => update({ bindings: { ...bindings, [key]: next } })} />
        </Field>)}
      </div>
    </section>
  </>
}

const limits = {
  turnPixelsPerDegree: { min: 0.1, max: 100 },
  moveMetersPerSecond: { min: 0.5, max: 100 },
  miniPixelsPerMeter: { min: 0.01, max: 100 },
  routeRetries: { min: 0, max: 5, step: 1 },
  reviewMeters: { min: 10, max: 1000, step: 1 },
  switchSeconds: { min: 1.8, max: 12, step: 0.1 },
}
const scales = Object.keys(limits) as (keyof typeof limits)[]

function partyIssue(settings: Settings) {
  if (!settings.switchParty) return ''
  const keys = new Set(settings.partyKeys.split(/[,，\s]+/).filter(Boolean))
  if (keys.size < 2 || [...keys].some(key => !/^[1-4]$/.test(key))) return 'settings.partyInvalid'
  if ([settings.device.stopKey, ...Object.values(settings.bindings)].some(key => keys.has(key)))
    return 'settings.partyConflict'
  return ''
}

function PatrolOptions({ settings, update }: SectionProps) {
  const issue = partyIssue(settings)
  return <section className="panel panel-section stack">
    <Caption>{t('settings.patrol')}</Caption>
    <div className="two">
      <Field label={t('settings.routeRetries')} help={t('settings.retriesHelp')}>
        <Numeric value={settings.routeRetries} {...limits.routeRetries} onChange={routeRetries => update({ routeRetries })} />
      </Field>
      <Field label={t('settings.reviewMeters')} help={t('settings.reviewHelp')}>
        <Numeric value={settings.reviewMeters} {...limits.reviewMeters} onChange={reviewMeters => update({ reviewMeters })} />
      </Field>
    </div>
    <Switch label={t('settings.switchParty')} help={t('settings.switchHelp')} checked={settings.switchParty}
      onChange={switchParty => update({ switchParty })} />
    <Switch label={t('settings.enableSprint')} help={t('settings.sprintHelp')} checked={settings.enableSprint}
      onChange={enableSprint => update({ enableSprint })} />
    <div className="two">
      <Field label={t('settings.takeoffMode')} help={t('settings.takeoffModeHelp')}>
        <select value={settings.takeoffMode || 'tripleSpace'}
          onChange={e => update({ takeoffMode: e.target.value as 'tripleSpace' | 'shortcut' })}>
          <option value="tripleSpace">{t('settings.takeoffTripleSpace')}</option>
          <option value="shortcut">{t('settings.takeoffShortcut')}</option>
        </select>
      </Field>
      <Field label={t('settings.iconPrecision')} help={t('settings.iconPrecisionHelp')}>
        <select value={settings.iconPrecision || 'fp32'}
          onChange={e => update({ iconPrecision: e.target.value as 'fp32' | 'int8' })}>
          <option value="fp32">{t('settings.precisionFp32')}</option>
          <option value="int8">{t('settings.precisionInt8')}</option>
        </select>
      </Field>
    </div>
    <div className="two">
      <Field label={t('settings.switchSeconds')} help={t('settings.secondsHelp')}>
        <Numeric value={settings.switchSeconds} {...limits.switchSeconds} onChange={switchSeconds => update({ switchSeconds })} />
      </Field>
      <Field label={t('settings.partyKeys')} help={t('settings.partyHelp')}>
        <input value={settings.partyKeys} aria-invalid={!!issue} maxLength={32}
          onChange={e => update({ partyKeys: e.target.value })} />
        {issue && <small role="alert" className="field-error">{t(issue)}</small>}
      </Field>
    </div>
  </section>
}

function Calibration({ settings, update }: SectionProps) {
  const { home, showMapDialog, selectMap, switchingMap } = useWorkspace()
  const active = useActive()
  const { run } = useAction()
  if (!home) return null
  const { atlas, atlases, fusion } = home
  const pxPerMeter = atlas.metersPerPixel > 0 ? (1 / atlas.metersPerPixel).toFixed(4) : '—'
  const mapTitle = (id: string) => {
    const key = 'atlas.' + id
    const label = t(key)
    return label === key ? id : label
  }
  return <>
    <PatrolOptions settings={settings} update={update} />
    {fusion && <section className="panel panel-section stack">
      <Caption side={<span className="tag">{t('fusion.locateFast')}</span>}>
        {t('fusion.title')} · {mapTitle(atlas.id)}
      </Caption>
      <div className="stat-grid">
        <Fact label={t('fusion.navMask')}>{fusion.hasNavMask
          ? t('fusion.navReady', { width: fusion.navWidth, height: fusion.navHeight }) : t('fusion.notLoaded')}</Fact>
        <Fact label={t('fusion.mapScale')}>{fusion.hasMapScale
          ? t('fusion.teleports', { n: fusion.teleportCount }) : t('fusion.notLoaded')}</Fact>
        <Fact label={t('fusion.elevation')}>{fusion.hasElevation
          ? t('fusion.zPins', { n: fusion.zCalPinCount }) : t('fusion.notLoaded')}</Fact>
        <Fact label={t('fusion.reference')}>{fusion.referencePointCount > 0
          ? t('fusion.refCount', { n: fusion.referencePointCount }) : t('fusion.notLoaded')}</Fact>
        <Fact label={t('fusion.modelMini')}>{fusion.hasMinimapModel
          ? t(fusion.modelManifestVerified ? 'fusion.modelVerified' : 'fusion.modelLoaded', { p: fusion.iconPrecision.toUpperCase() })
          : t('fusion.modelFallback')}</Fact>
        <Fact label={t('fusion.modelWorld')}>{fusion.hasWorldModel
          ? t(fusion.modelManifestVerified ? 'fusion.modelVerified' : 'fusion.modelLoaded', { p: fusion.iconPrecision.toUpperCase() })
          : t('fusion.modelFallback')}</Fact>
      </div>
    </section>}
    <section className="panel panel-section stack">
      <Caption side={<span className="tag">{t(atlas.hasImage ? 'atlas.loaded' : 'atlas.empty')}</span>}>
        {t('atlas.title')}
      </Caption>
      {atlases && atlases.length > 0 && <div className="atlas-thumbs" role="radiogroup" aria-label={t('atlas.chooseMap')}>
        {atlases.map(item => {
          const selected = item.id === atlas.id
          const thumb = item.hasImage
            ? 'https://atlas.next.invalid/current.png?map=' + encodeURIComponent(item.id) + '&v=' + encodeURIComponent(item.revision)
            : ''
          const ppm = item.metersPerPixel > 0 ? (1 / item.metersPerPixel).toFixed(2) : '—'
          return <button key={item.id} type="button" role="radio" aria-checked={selected}
            className={'atlas-thumb' + (selected ? ' active' : '')}
            disabled={active || switchingMap}
            onClick={() => !selected && run(() => selectMap(item.id))}>
            <div className="atlas-thumb-img">
              {thumb ? <img src={thumb} alt={mapTitle(item.id)} loading="lazy" decoding="async" /> : <Map size={26} />}
              {selected && <span className="atlas-thumb-badge">{t('atlas.current')}</span>}
            </div>
            <div className="atlas-thumb-meta">
              <strong>{mapTitle(item.id)}</strong>
              <small>{t('unit.pixels', { width: item.width, height: item.height })}</small>
              <small>{t('atlas.scaleSummary', { mpp: item.metersPerPixel.toFixed(6), ppm })}</small>
            </div>
          </button>
        })}
      </div>}
      <div className="stat-grid">
        <Fact label={t('atlas.id')}>{mapTitle(atlas.id)} ({atlas.id})</Fact>
        <Fact label={t('atlas.version')}>{atlas.version}</Fact>
        <Fact label={t('atlas.size')}>{t('unit.pixels', { width: atlas.width, height: atlas.height })}</Fact>
        <Fact label={t('atlas.ratio')}>{t('atlas.ratioSummary', { mpp: atlas.metersPerPixel, ppm: pxPerMeter })}</Fact>
        <Fact label={t('atlas.bounds')}>{t('atlas.boundsInfo', {
          width: (atlas.width * atlas.metersPerPixel).toFixed(1), height: (atlas.height * atlas.metersPerPixel).toFixed(1),
        })}</Fact>
      </div>
      <div className="h-stack">
        <button className="button" disabled={active || switchingMap} onClick={() => showMapDialog('import')}>
          {t(atlas.hasImage ? 'atlas.replace' : 'atlas.import')} · {mapTitle(atlas.id)}
        </button>
        <button className="button" disabled={active || switchingMap} onClick={() => showMapDialog('calibrate')}>
          {t('atlas.calibrate')} · {mapTitle(atlas.id)}
        </button>
      </div>
    </section>
    <section className="panel panel-section stack">
      <Caption>{t('settings.mapScale')}</Caption>
      <div className="three">
        <Field label={t('settings.sensitivity')}>
          <Numeric value={settings.turnPixelsPerDegree} {...limits.turnPixelsPerDegree} onChange={turnPixelsPerDegree => update({ turnPixelsPerDegree })} />
        </Field>
        <Field label={t('settings.moveSpeed')}>
          <Numeric value={settings.moveMetersPerSecond} {...limits.moveMetersPerSecond} onChange={moveMetersPerSecond => update({ moveMetersPerSecond })} />
        </Field>
        <Field label={t('settings.miniRatio')} help={t('settings.miniRatioHelp')}>
          <Numeric value={settings.miniPixelsPerMeter} {...limits.miniPixelsPerMeter} onChange={miniPixelsPerMeter => update({ miniPixelsPerMeter })} />
        </Field>
      </div>
    </section>
  </>
}
function General({ settings, update }: SectionProps) {
  const { home } = useWorkspace()
  const { run, busy } = useAction()
  return <>
    <section className="panel panel-section stack">
      <Caption><span className="h-stack"><Languages size={17} />{t('settings.language')}</span></Caption>
      <div className="two">
        <Field label={t('settings.ui')}><select disabled value={settings.uiLocale}>
          <option value="zh-CN">{t('settings.zhCN')}</option>
        </select></Field>
        <Field label={t('settings.game')} help={t('settings.gameHelp')}>
          <select value={settings.gameLocale} onChange={e => update({ gameLocale: e.target.value })}>
            <option value="zh-CN">{t('settings.zhCN')}</option>
            <option value="zh-TW">{t('settings.zhTW')}</option>
          </select>
        </Field>
      </div>
    </section>
    <section className="panel panel-section stack">
      <Caption>{t('settings.catalog')}</Caption>
      <Field label={t('settings.catalogUrl')} help={t('settings.urlTip')}>
        <input type="url" placeholder={t('settings.urlPlaceholder')} value={settings.catalogUrl}
          onChange={e => update({ catalogUrl: e.target.value })} />
      </Field>
    </section>
    <section className="panel panel-section stack">
      <Caption side={<button className="link" disabled={busy} onClick={() => run(() => request('openData'))}>
        <FolderOpen size={15} />{t('diagnostics.openData')}
      </button>}>{t('settings.devicePath')}</Caption>
      <p className="copy">{home?.dataRoot}</p>
      <ThirdParty />
    </section>
  </>
}

export default function Preferences() {
  const { home, saveSettings, savingSettings, tab, setTab, settingsEdits, setSettingsEdits } = useWorkspace()
  const draft = home && { ...home.settings, ...settingsEdits }
  const { run } = useAction()
  const active = useActive()
  const dirty = !!settingsEdits
  const invalid = draft && (!!partyIssue(draft) || scales.some(key => !validNumber(draft[key], limits[key])))
  const Section = { device: Device, keys: Keys, map: Calibration, general: General }[tab]
  return <div className="page preferences">
    <div className="toolbar">
      <Segments label={t('settings.tabs')} items={tabs} value={tab} onChange={setTab} />
    </div>
    {home && draft ? <>
      <div className="page-scroll fill stack" key={tab}>
        {active && <div className="warning">{t('settings.running')}</div>}
        <Section settings={draft} update={changed => setSettingsEdits(current => ({ ...current, ...changed }))} />
      </div>
      <div className="actions">
        {invalid ?
          <button className="link danger" onClick={() => setTab('map')}>{t('settings.invalidScale')}</button> :
          <small className="fill">{t(dirty ? 'settings.unsaved' : 'settings.noChanges')}</small>}
        <button className="button" disabled={savingSettings || !dirty} onClick={() => setSettingsEdits(undefined)}>
          <RotateCcw size={15} />{t('common.reset')}
        </button>
        <button className="button primary" disabled={savingSettings || active || invalid || !dirty} onClick={() => run(async () => {
          await saveSettings(draft, true)
          notify(t('common.saved'))
        })}><Check size={16} />{t('settings.save')}</button>
      </div>
    </> : <div className="panel fill"><Blank icon={AppWindow}
      title={t('shell.desktopOnly')} text={t('shell.offline')} /></div>}
  </div>
}
