import { useState } from 'react'
import { ArrowDown, ArrowUp, FileArchive, Gift, ListOrdered, Play, Route, X } from 'lucide-react'
import { request, useActive, useSnapshot } from './bridge'
import { JobBuilder, jobTitle, Progress, StateTag } from './Jobs'
import type { Job } from './model'
import { mapName, t } from './text'
import { Blank, Caption, Dialog, IconButton, notify, useAction } from './ui'
import { useWorkspace } from './workspace'

function JobRow({ job, index, edit }: { job: Job; index: number; edit: boolean }) {
  const { home, setQueue, queue } = useWorkspace()
  function move(to: number) {
    const next = queue.slice()
    next.splice(index, 1)
    next.splice(to, 0, job)
    setQueue(next)
  }
  return <li>
    <span className="queue-number">{String(index + 1).padStart(2, '0')}</span>
    {job.plugin === 'patrol' ? <Route size={18} /> : <Gift size={18} />}
    <div className="job-descriptor fill">
      <span className="line">{jobTitle(job, home?.routes ?? [])}</span>
      <small>{t('task.' + job.plugin)} · {t('task.roundCount', { n: job.rounds })}
        {job.resume && <span> · {t('task.resume')}</span>}</small>
    </div>
    {edit && <div className="actions">
      <IconButton icon={ArrowUp} label={t('common.up')} disabled={index === 0} onClick={() => move(index - 1)} />
      <IconButton icon={ArrowDown} label={t('common.down')} disabled={index === queue.length - 1} onClick={() => move(index + 1)} />
      <IconButton icon={X} label={t('common.remove')} onClick={() => setQueue(queue.filter((_, i) => i !== index))} />
    </div>}
  </li>
}
function ActiveList() {
  const active = useActive()
  const data = useSnapshot()
  if (!active || !data) return null
  return <div className="panel panel-section stack">
    <Caption side={<StateTag snapshot={data} />}>{t('queue.remaining')}</Caption>
    <Progress data={data} />
    {!!data.queue.length && <ol className="job-list">
      {data.queue.map((job, index) => <JobRow key={index} job={job} index={index} edit={false} />)}
    </ol>}
  </div>
}

export default function Queue() {
  const { home, queue, setQueue, start, starting } = useWorkspace()
  const active = useActive()
  const { busy, run } = useAction()
  const [confirmExport, showExport] = useState(false)
  const routeIds = new Set(queue.filter(job => job.plugin === 'patrol').map(job => job.routeId))
  const routes = home?.routes.filter(route => routeIds.has(route.id)) ?? []
  const missing = routes.length !== routeIds.size
  const unavailable = !home || busy || starting || !queue.length || missing
  function exportPlaylist() {
    if (unavailable) return
    void run(async () => {
      const path = await request('exportPlaylist', { jobs: queue })
      showExport(false)
      if (path) notify(t('common.exported', { path }))
    })
  }
  return <div className="page">
    <div className="split fill" inert={confirmExport}>
      <div className="stack page-scroll">
        <ActiveList />
        <div className="panel">
          <div className="panel-header">
            <Caption side={<div className="actions">
              <button className="link" disabled={unavailable} onClick={() => showExport(true)}>
                <FileArchive size={15} />{t('queue.export')}
              </button>
              <button className="link" disabled={!queue.length || busy || starting} onClick={() => setQueue([])}>
                {t('common.clear')}
              </button>
            </div>}>
              {t('queue.title')} <small>{t('unit.count', { n: queue.length })}</small>
            </Caption>
          </div>
          {queue.length ? <ol className="job-list">
            {queue.map((job, index) => <JobRow job={job} key={index} index={index} edit={!starting} />)}
          </ol> : <Blank title={t('queue.empty')} icon={ListOrdered} text={t('queue.emptyHelp')} />}
          <div className="panel-footer caption">
            <small>{t(missing ? 'queue.missingHelp' : active ? 'queue.activeHelp' : 'queue.order')}</small>
            <button className="button primary" disabled={unavailable || active}
              onClick={() => run(() => start(queue, true))}><Play size={15} />{t('queue.start')}</button>
          </div>
        </div>
      </div>
      <div className="panel page-scroll"><JobBuilder multiple /></div>
    </div>
    {confirmExport && <Dialog title={t('queue.exportTitle')} close={() => showExport(false)} busy={busy}
      footer={<>
        <button className="button" disabled={busy} onClick={() => showExport(false)}>{t('common.cancel')}</button>
        <button className="button primary" disabled={unavailable} onClick={exportPlaylist}>
          <FileArchive size={16} />{t('queue.choosePath')}
        </button>
      </>}>
      <p>{t('queue.exportInfo', { n: queue.length })}</p>
      {!!routes.length && <div className="stack compact-stack">
        <p>{t('queue.exportRoutes', { n: routes.length })}</p>
        <ul className="export-routes copy">{routes.map(route => <li key={route.id}>{mapName(route.mapId)} · {route.name}</li>)}</ul>
      </div>}
      <p>{t('queue.exportLocal')}</p>
    </Dialog>}
  </div>
}
