import { useEffect, useState } from 'react'
import { BookMarked, ChevronLeft, ChevronRight, Compass, MapPin, MapPinPlus, RefreshCw, Route } from 'lucide-react'
import { desktop, request } from './bridge'
import type { Discovery, HistoryRow, PageResult } from './model'
import { t, elapsed, time, message, pointLabel } from './text'
import { Blank, IconButton, Loading, notify, Segments, useAction } from './ui'
import { useWorkspace } from './workspace'
import './history.css'

const tabs = [
  { key: 'history', title: t('history.history'), icon: BookMarked },
  { key: 'discoveries', title: t('history.discoveries'), icon: MapPin },
] as const
const size = 20

export default function History() {
  const { historyTab, setHistory, go, inspect } = useWorkspace()
  const [page, setPage] = useState(1)
  const [version, reload] = useState(0)
  const [error, setError] = useState('')
  const [data, setData] = useState<PageResult<HistoryRow | Discovery>>()
  const { busy, run } = useAction()
  const records = historyTab === 'history'
  const pages = Math.max(1, Math.ceil((data?.total ?? 0) / size))
  const refresh = () => reload(value => value + 1)
  useEffect(() => {
    if (!desktop) return
    let live = true
    setData(undefined)
    setError('')
    request(historyTab, { page, size }).then(result => {
      if (live) setData(result)
    }, err => { if (live) setError(message(err)) })
    return () => { live = false }
  }, [historyTab, page, version])
  function view(item: HistoryRow | Discovery) {
    if ('kind' in item) {
      inspect({ discovery: item })
    } else {
      void run(async () => {
        const chunk = await request('track', { id: item.id })
        if (chunk.points.length) inspect({ row: item, track: [chunk] })
        else notify(t('history.noTrack'))
      })
    }
  }
  return <div className="page">
    <div className="toolbar">
      <Segments label={t('history.sections')} items={tabs} value={historyTab}
        onChange={tab => { setPage(1); setHistory(tab) }} />
      <div className="fill" />
      <button className="button compact" disabled={!desktop} onClick={refresh}>
        <RefreshCw size={14} />{t('common.refresh')}
      </button>
    </div>
    <section className="panel records fill">
      {error ? <div className="problem">{error}<button className="button" onClick={refresh}>{t('common.retry')}</button></div>
        : desktop && !data ? <Loading />
          : !data?.items.length ? <Blank icon={records ? BookMarked : MapPinPlus}
            title={t(records ? 'history.emptyHistory' : 'history.emptyDiscoveries')}
            text={t(records ? 'history.emptyHistoryInfo' : 'history.emptyDiscoveriesInfo')}
            action={<button className="button" onClick={() => go('map')}><Compass size={15} />{t('history.goMap')}</button>} />
            : <div className="panel-scroll">
              <table>
                <thead><tr>{(records ? ['start', 'job', 'state', 'progress', 'duration', 'actions'] :
                  ['when', 'kind', 'note', 'coords', 'actions']).map(key => <th key={key}>{t('history.' + key)}</th>)}</tr></thead>
                <tbody>
                  {data.items.map(row => <tr key={row.id}>
                    <td className="copy">{time(row.time, true)}</td>
                    {'kind' in row ? <>
                      <td>{t(row.kind)}</td>
                      <td className="copy">{row.detail || t('common.empty')}</td>
                      <td className="copy">{pointLabel(row.position)}</td>
                      <td><button className="link" onClick={() => view(row)}>
                        <MapPin size={15} />{t('common.viewMap')}
                      </button></td>
                    </> : <>
                      <td className="copy">{row.plugin === 'rewards' ? t(row.routeName, undefined, 'task.rewards')
                        : row.routeName || t('task.' + row.plugin)}</td>
                      <td><span className="tag">{t(row.status)}</span></td>
                      <td>{row.goalCount > 0 ? t('unit.range', {
                        current: Math.min(row.goalIndex, row.goalCount), total: row.goalCount,
                      }) : t('common.empty')}</td>
                      <td>{elapsed(row.durationMs)}</td>
                      <td><button className="link" onClick={() => view(row)} disabled={busy}>
                        <Route size={15} />{t('history.showTrack')}
                      </button></td>
                    </>}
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
