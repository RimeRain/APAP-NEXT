import { useEffect, useState } from 'react'
import { CircleCheck, Download, Layers, Monitor, Package, RefreshCw, ShieldCheck } from 'lucide-react'
import { request, useActive } from './bridge'
import type { Commands } from './model'
import { mapName, t } from './text'
import { IconButton, report } from './ui'
import { useWorkspace } from './workspace'

export default function Readiness() {
  const { home, downloadingMap, downloadMissingMap, starting, switchingMap } = useWorkspace()
  const active = useActive()
  const [revision, refresh] = useState(0)
  const [check, setCheck] = useState<Commands['readiness'][1] | null>()
  useEffect(() => {
    let live = true, busy = false, timer: ReturnType<typeof setTimeout>
    async function probe() {
      if (document.hidden || busy) return
      clearTimeout(timer)
      busy = true
      let delay = 5000
      try {
        const next = await request('readiness')
        if (next.display == null && next.runtime) delay = 15000
        if (live) setCheck(old => old?.runtime === next.runtime && old.display === next.display ? old : next)
      } catch { if (live) setCheck(null) }
      finally {
        busy = false
        if (live) timer = setTimeout(probe, delay)
      }
    }
    void probe()
    document.addEventListener('visibilitychange', probe)
    return () => {
      live = false
      clearTimeout(timer)
      document.removeEventListener('visibilitychange', probe)
    }
  }, [revision])

  const missing = home?.atlases.filter(a => !a.hasImage) ?? []
  const unknown = t(check === null ? 'ready.error' : 'ready.check')
  const pass = <span className="resource-pass"><CircleCheck size={14} />{t('ready.pass')}</span>
  return <section className="resources" aria-label={t('ready.title')}>
    <header><ShieldCheck size={17} /><strong>{t('ready.title')}</strong>
      <IconButton icon={RefreshCw} label={t('ready.recheck')} disabled={check === undefined}
        onClick={() => { setCheck(undefined); refresh(n => n + 1) }} />
    </header>
    <div className="resource-line">
      <Package size={15} />{t('ready.runtime')}
      {!check ? <small>{unknown}</small> : check.runtime ? pass :
        <button onClick={() => void request('downloadRuntime').catch(report)} title={t('ready.install')}>
          <Download size={13} />{t('ready.download')}</button>}
    </div>
    <div className="resource-line">
      <Layers size={15} />{t('ready.maps')}
      {!missing.length ? pass : <div className="resource-maps">{missing.map(a =>
        <button key={a.id} disabled={active || starting || switchingMap || !!downloadingMap}
          title={active ? t('settings.running') : t('ready.getMap', { name: mapName(a.id) })}
          onClick={() => void downloadMissingMap(a.id)}>
          <Download size={13} />{downloadingMap === a.id ? t('ready.loading') : mapName(a.id)}
        </button>)}</div>}
    </div>
    <div className="resource-line">
      <Monitor size={15} />{t('ready.game')}
      {!check ? <small>{unknown}</small> : check.display == null ? <small>{t('ready.wait')}</small> :
        check.display ? pass : <span className="resource-requirement">{t('ready.window')}</span>}
    </div>
  </section>
}
