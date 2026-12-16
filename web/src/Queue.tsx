import { useRef, useState } from 'react'
import { FileArchive, Gift, ListOrdered, Play, Route, X } from 'lucide-react'
import { DragHandle } from './DragHandle'
import { RoutePreview } from './RoutePreview'
import { request, useActive, useSnapshot } from './bridge'
import { JobBuilder, jobTitle, Progress, StateTag } from './Jobs'
import type { Job } from './model'
import { mapName, t } from './text'
import { Blank, Caption, Dialog, IconButton, notify, useAction } from './ui'
import { useWorkspace } from './workspace'
import { availableJobs, maxJobs } from './queueMemory'

function JobRow({ job, index, edit }: { job: Job; index: number; edit: boolean }) {
  const { home, setQueue, queue } = useWorkspace()
  const route = job.plugin === 'patrol' && home?.routes.find(item => item.id === job.routeId)
  const missing = job.plugin === 'patrol' && !route
  const title = missing ? t('queue.missingRoute', { id: job.routeId }) : jobTitle(job, home?.routes ?? [])
  function move(from: number, to: number) {
    const next = queue.slice()
    const [moving] = next.splice(from, 1)
    next.splice(to, 0, moving)
    setQueue(next)
  }
  return <li data-sort-row={edit ? index : undefined} data-preview-route={route ? route.id : undefined}
    tabIndex={route ? 0 : undefined}>
    <span className="queue-number">{String(index + 1).padStart(2, '0')}</span>
    {job.plugin === 'patrol' ? <Route size={18} /> : <Gift size={18} />}
    <div className="job-descriptor fill">
      <span className="line" title={title}>{title}</span>
      {route && route.previewOnly && <small className="warning">{t('route.previewOnly')}</small>}
      <small>{job.plugin === 'mill' && job.recipes ? t(job.preferHighQuality ? 'home.high' : 'home.low') + ' · '
        : job.plugin !== 'patrol' && t('task.' + job.plugin) + ' · '}
        {job.plugin === 'mill' && job.loop ? (job.intervalSec ? t('home.repeat', { n: job.intervalSec }) : t('home.auto')) : t('task.roundCount', { n: job.rounds })}
        {job.resume && <span> · {t('task.resume')}</span>}</small>
    </div>
    {edit && <div className="actions">
      <IconButton icon={X} label={t('common.remove')} onClick={() => setQueue(queue.filter((_, i) => i !== index))} />
      <DragHandle index={index} count={queue.length} onMove={move} label={title} />
    </div>}
  </li>
}
function ActiveList() {
  const active = useActive()
  const data = useSnapshot()
  if (!active || !data) return null
  return <div className="panel panel-section stack">
    <Caption side={<StateTag snapshot={data} />}>{t('queue.remaining')}</Caption>
    <Progress data={data} preview />
    {!!data.queue.length && <ol className="job-list">
      {data.queue.map((job, index) => <JobRow key={index} job={job} index={index} edit={false} />)}
    </ol>}
  </div>
}

export default function Queue() {
  const { home, queue, queueIssue, setQueue, start, starting } = useWorkspace()
  const active = useActive()
  const { busy, run } = useAction()
  const [confirmExport, showExport] = useState(false)
  const list = useRef<HTMLDivElement>(null)
  const routeIds = new Set(queue.filter(job => job.plugin === 'patrol').map(job => job.routeId))
  const routes = home?.routes.filter(route => routeIds.has(route.id)) ?? []
  const missing = routes.length !== routeIds.size
  const ready = availableJobs(queue, home?.routes ?? [])
  const skipped = queue.length - ready.length
  const locked = !home || busy || starting
  const unavailable = locked || !queue.length || missing || queue.length > maxJobs
  const canStart = !locked && !active && ready.length > 0 && ready.length <= maxJobs
  const hint = ready.length > maxJobs ? t('error.queue')
    : skipped ? (ready.length ? t('queue.skipped', { n: skipped }) : t('queue.noneAvailable'))
    : active ? t('queue.activeHelp') : t(queue.length && !queueIssue ? 'queue.saved' : 'queue.order')
  function exportPlaylist() {
    if (unavailable) return
    void run(async () => {
      const path = await request('exportPlaylist', { jobs: queue })
      showExport(false)
      if (path) notify(t('common.exported', { path }))
    })
  }
  return <div className="page">
    {!confirmExport && <RoutePreview root={list} />}
    <div className="split fill" inert={confirmExport} ref={list}>
      <div className="stack page-scroll">
        <ActiveList />
        {queueIssue && <div className="warning caption" role="alert">
          {t(queueIssue)}
          {queueIssue === 'queue.writeError' && <button className="link" onClick={() => setQueue(queue)}>
            {t('queue.retrySave')}
          </button>}
        </div>}
        <div className="panel">
          <div className="panel-header">
            <Caption side={<div className="actions">
              <button className="link" disabled={unavailable} onClick={() => showExport(true)}>
                <FileArchive size={15} />{t('queue.export')}
              </button>
              <button className="link" disabled={(!queue.length && queueIssue !== 'queue.damaged') || busy || starting} onClick={() => setQueue([])}>
                {t('common.clear')}
              </button>
            </div>}>
              {t('queue.title')} <small>{t('unit.count', { n: queue.length })}</small>
            </Caption>
          </div>
          {queue.length ? <ol className="job-list" data-sort-list>
            {queue.map((job, index) => <JobRow job={job} key={index} index={index} edit={!starting} />)}
          </ol> : <Blank title={t('queue.empty')} icon={ListOrdered} text={t('queue.emptyHelp')} />}
          <div className="panel-footer caption">
            <small>{hint}</small>
            <button className="button primary" disabled={!canStart}
              onClick={() => run(() => start(ready))}><Play size={15} />
              {skipped && ready.length ? t('queue.runAvailable', { n: ready.length }) : t('queue.start')}
            </button>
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
