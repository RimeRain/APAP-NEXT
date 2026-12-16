import { useEffect, useState } from 'react'
import { BookMarked, ChevronLeft, ChevronRight, Compass, RefreshCw, Route } from 'lucide-react'
import { desktop, request } from './bridge'
import type { HistoryRow, PageResult } from './model'
import { t, elapsed, time, message, mapName } from './text'
import { Blank, IconButton, Loading, notify, useAction } from './ui'
import { useWorkspace } from './workspace'
import './history.css'

const size = 20

export default function History() {
  const { go, inspect } = useWorkspace()
  const [page, setPage] = useState(1)
  const [version, reload] = useState(0)
  const [error, setError] = useState('')
  const [data, setData] = useState<PageResult<HistoryRow>>()
  const { busy, run } = useAction()
  const pages = Math.max(1, Math.ceil((data?.total ?? 0) / size))
  const refresh = () => reload(value => value + 1)
  useEffect(() => {
    if (!desktop) return
    let live = true
    setData(undefined)
    setError('')
    request('history', { page, size }).then(result => {
      if (live) setData(result)
    }, err => { if (live) setError(message(err)) })
    return () => { live = false }
  }, [page, version])
  function view(item: HistoryRow) {
    void run(async () => {
      const chunk = await request('track', { id: item.id })
      if (chunk.points.length) inspect({ row: item, track: [chunk] })
      else notify(t('history.noTrack'))
    })
  }
  return <div className="page">
    <div className="toolbar">
      <h2>{t('history.history')}</h2>
      <div className="fill" />
      <button className="button compact" disabled={!desktop} onClick={refresh}>
        <RefreshCw size={14} />{t('common.refresh')}
      </button>
    </div>
    <section className="panel records fill">
      {error ? <div className="problem">{error}<button className="button" onClick={refresh}>{t('common.retry')}</button></div>
        : desktop && !data ? <Loading />
          : !data?.items.length ? <Blank icon={BookMarked}
            title={t('history.emptyHistory')}
            text={t('history.emptyHistoryInfo')}
            action={<button className="button" onClick={() => go('map')}><Compass size={15} />{t('history.goMap')}</button>} />
            : <div className="panel-scroll">
              <table>
                <thead><tr>{['start', 'job', 'state', 'progress', 'duration', 'actions'].map(key => <th key={key}>{t('history.' + key)}</th>)}</tr></thead>
                <tbody>
                  {data.items.map(row => <tr key={row.id}>
                    <td className="copy">{time(row.time, true)}
                      {row.mapId && <div><small>{mapName(row.mapId)}</small></div>}
                    </td>
                    <td className="copy">{row.plugin === 'rewards' ? t(row.routeName, undefined, 'task.rewards')
                      : row.routeName || t('task.' + row.plugin)}</td>
                    <td><span className="tag">{t(row.status)}</span>
                      {row.reason && <div><small>{t(row.reason)}</small></div>}
                    </td>
                    <td>{row.goalCount > 0 ? t('unit.range', {
                      current: Math.min(row.goalIndex, row.goalCount), total: row.goalCount,
                    }) : t('common.empty')}</td>
                    <td>{elapsed(row.durationMs)}</td>
                    <td><button className="link" onClick={() => view(row)} disabled={busy}>
                      <Route size={15} />{t('history.showTrack')}
                    </button></td>
                  </tr>)}
                </tbody>
              </table>
            </div>}
      {data && data.total > 0 && <footer className="panel-footer h-stack">
        <small className="fill">{t('history.total', { n: data.total })}</small>
        <IconButton icon={ChevronLeft} label={t('history.last')} disabled={page <= 1} onClick={() => setPage(page - 1)} />
        <span>{t('history.page', { page, end: pages })}</span>
        <IconButton icon={ChevronRight} label={t('history.next')} disabled={page >= pages} onClick={() => setPage(page + 1)} />
      </footer>}
    </section>
  </div>
}
