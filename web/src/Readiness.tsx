import { useEffect, useState } from 'react'
import { ChevronRight, CircleAlert, Clock, ShieldCheck } from 'lucide-react'
import { request } from './bridge'
import type { Commands } from './model'
import { mapName, t } from './text'
import { Dialog, report } from './ui'
import { useWorkspace } from './workspace'

export default function Readiness({ folded }: { folded: boolean }) {
  const { home, showMapDialog } = useWorkspace()
  const [open, setOpen] = useState(false)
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
        if (next.display == null && next.runtime && !open) delay = 15000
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
  }, [revision, open])

  const missing = home?.atlases.filter(a => !a.hasImage).map(a => mapName(a.id)) ?? []
  const count = missing.length + Number(check?.runtime === false) + Number(check?.display === false)
  const warning = count > 0 || check === null
  const ready = !warning && check?.display === true
  const label = count ? t('ready.missing', { n: count }) : t(check === null ? 'ready.error' :
    !check ? 'ready.check' : ready ? 'ready.ok' : 'ready.wait')
  const Icon = warning ? CircleAlert : ready ? ShieldCheck : Clock
  const close = () => setOpen(false)
  return <>
    <button className={'readiness' + (warning ? ' issue' : ready ? ' ready' : '')}
      aria-label={label} title={label} aria-haspopup="dialog" onClick={() => setOpen(true)}>
      <Icon size={16} />{!folded && <><span>{label}</span><ChevronRight size={14} /></>}
    </button>
    {open && <div className="resource-details"><Dialog title={t('ready.title')} close={close} footer={<>
      <button className="button" disabled={check === undefined} onClick={() => { setCheck(undefined); refresh(n => n + 1) }}>{t('ready.recheck')}</button>
      <button className="button primary" onClick={close}>{t('common.close')}</button>
    </>}>
      {!check && <div role="status">{t(check === null ? 'ready.error' : 'ready.check')}</div>}
      {check && <div className={'resource-row' + (check.runtime ? '' : ' warning')}>
        <span>{t('ready.runtime')}{!check.runtime && <small>{t('ready.install')}</small>}</span>
        {check.runtime ? <span className="tag good">{t('ready.pass')}</span> :
          <button className="button" onClick={() => void request('downloadRuntime').catch(report)}>{t('ready.download')}</button>}
      </div>}
      <div className={'resource-row' + (missing.length ? ' warning' : '')}>
        {missing.length ? <><span>{t('ready.missingMap', { maps: missing.join('、') })}</span>
          <button className="button" onClick={() => { close(); showMapDialog('download') }}>{t('atlas.download')}</button></> :
          <>{t('ready.maps')}<span className="tag good">{t('ready.pass')}</span></>}
      </div>
      {check && (check.display === false ? <div className="warning">{t('ready.window')}</div> :
        <div className="resource-row">{t('ready.game')}<span className={check.display ? 'tag good' : 'tag'}>
          {t(check.display ? 'ready.pass' : 'ready.wait')}</span></div>)}
    </Dialog></div>}
  </>
}
