import { useEffect, useState } from 'react'
import { request, useActive } from './bridge'
import type { UpdateStatus } from './model'
import { t } from './text'
import { Caption, Dialog, Fact, report, useAction } from './ui'
import { useWorkspace } from './workspace'

export function UpdatePanel() {
  const { home, settingsEdits, savingSettings } = useWorkspace()
  const active = useActive()
  const { busy, run } = useAction()
  const [confirm, setConfirm] = useState(false)
  const [status, setStatus] = useState<UpdateStatus>()
  const state = status?.state
  const release = status?.release
  const blocked = active || !!settingsEdits || savingSettings

  // Only poll during a transfer or check. Reopening settings restores the host's state.
  useEffect(() => {
    if (state && state !== 'downloading' && state !== 'checking') return
    let live = true
    let timer: number
    async function refresh() {
      try {
        const next = await request('updateStatus')
        if (!live) return
        setStatus(next)
        if (next.state === 'downloading' || next.state === 'checking') timer = window.setTimeout(refresh, 600)
      } catch (error) { if (live) report(error) }
    }
    if (state) timer = window.setTimeout(refresh, 600)
    else void refresh()
    return () => { live = false; window.clearTimeout(timer) }
  }, [state])

  function start(command: 'checkUpdate' | 'downloadUpdate') {
    void run(async () => {
      setStatus({ ...status, bytes: 0, state: command === 'checkUpdate' ? 'checking' : 'downloading' })
      try { setStatus(await request(command)) }
      catch (error) { setStatus(undefined); throw error }
    })
  }

  return <section className="panel panel-section stack">
    <Caption side={<button className="link" onClick={() => void request('openReleases').catch(report)}>
      {t('update.page')}
    </button>}>{t('update.title')}</Caption>
    <div className="two">
      <Fact label={t('home.version')}>{home?.version}</Fact>
      {release && <Fact label={t('update.latest')}>{release.version} · {release.published.slice(0, 10)} · {t('update.size', { size: (release.size / 1048576).toFixed(1) })}</Fact>}
    </div>
    {state === 'current' && <small>{t('update.current')}</small>}
    {release?.notes && <div className="update-notes">{release.notes}</div>}
    <div className="h-stack">
      <button className="button" disabled={!state || busy || state === 'checking' || state === 'downloading' || state === 'installing'}
        onClick={() => start('checkUpdate')}>{t(state === 'checking' ? 'update.checking' : 'update.check')}</button>
      {state === 'available' && <button className="button primary" disabled={busy} onClick={() => start('downloadUpdate')}>{t('update.download')}</button>}
      {state === 'downloading' && release && <>
        <progress className="fill" aria-label={t('update.download')} value={status.bytes} max={release.size} />
        <span>{Math.floor(100 * status.bytes / release.size)}%</span>
        <button className="button" onClick={() => void request('cancelUpdate').catch(report)}>{t('common.cancel')}</button>
      </>}
      {state === 'ready' && (home?.canInstallUpdate ? <>
        <button className="button primary" disabled={blocked || busy} onClick={() => setConfirm(true)}>{t('update.install')}</button>
        {settingsEdits && <small>{t('update.saveFirst')}</small>}
      </> : <small>{t('update.source')}</small>)}
    </div>
    {confirm && <Dialog title={t('update.install')} busy={busy} close={() => setConfirm(false)} footer={<>
      <button className="button" disabled={busy} onClick={() => setConfirm(false)}>{t('common.cancel')}</button>
      <button className="button primary" disabled={blocked || busy} onClick={() => run(async () => {
        try { await request('applyUpdate') } finally { setConfirm(false) }
      })}>{t(busy ? 'update.installing' : 'update.install')}</button>
    </>}><p>{t('update.confirm', { version: release?.version ?? '' })}</p></Dialog>}
  </section>
}
