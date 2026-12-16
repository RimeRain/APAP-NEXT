import { useEffect, useState } from 'react'
import { createPortal } from 'react-dom'
import { ChevronLeft, ChevronRight, Copy, Crosshair, Expand, ImageOff, Trash2 } from 'lucide-react'
import { request } from '../bridge'
import { displayPoint, localImage, type KiboDetail, type KiboEvidence, type KiboSite } from '../kibo'
import type { Discovery, Point } from '../model'
import { discoveryDetail, mapName, message, metric, pointLabel, t, time } from '../text'
import { Dialog, IconButton, notify, useAction } from '../ui'
import { useWorkspace } from '../workspace'
import { DiscoveryIcon, markerType } from './DiscoveryIcon'
import { Portrait } from './KiboCatalog'

type Locate = (point: Point) => void

const DETAIL_CACHE_LIMIT = 200
const detailCache = new Map<string, Promise<KiboDetail>>()

function evidenceTimestamp(value: string) {
  const parsed = Date.parse(value)
  return Number.isFinite(parsed) ? parsed : -Infinity
}

function bestEvidenceIndex(evidence: KiboEvidence[]): number {
  if (!evidence.length) return -1
  let best = 0
  for (let i = 1; i < evidence.length; i++) {
    const a = evidence[best]
    const b = evidence[i]
    const worldDiff = Number(b.world) - Number(a.world)
    if (worldDiff !== 0) {
      if (worldDiff > 0) best = i
      continue
    }
    const confirmedA = a.reason === 'kibo.passed' || a.reason === 'kibo.confirmation'
    const confirmedB = b.reason === 'kibo.passed' || b.reason === 'kibo.confirmation'
    const confirmDiff = Number(confirmedB) - Number(confirmedA)
    if (confirmDiff !== 0) {
      if (confirmDiff > 0) best = i
      continue
    }
    const timeA = evidenceTimestamp(a.time)
    const timeB = evidenceTimestamp(b.time)
    if (timeB > timeA || (timeB === timeA && b.time >= a.time)) {
      best = i
    }
  }
  return best
}

export function pickBestEvidence(evidence: KiboEvidence[]): KiboEvidence | undefined {
  const index = bestEvidenceIndex(evidence)
  return index >= 0 ? evidence[index] : undefined
}

export function fetchKiboDetail(mapId: string, id: number, force = false): Promise<KiboDetail> {
  const key = mapId + ':' + id
  if (!force) {
    const cached = detailCache.get(key)
    if (cached) {
      detailCache.delete(key)
      detailCache.set(key, cached)
      return cached
    }
  } else {
    detailCache.delete(key)
  }
  const pending = request('kiboDetail', { mapId, id }).catch(err => {
    if (detailCache.get(key) === pending) detailCache.delete(key)
    throw err
  })
  detailCache.set(key, pending)
  while (detailCache.size > DETAIL_CACHE_LIMIT) {
    const oldest = detailCache.keys().next().value
    if (oldest === undefined) break
    detailCache.delete(oldest)
  }
  return pending
}

function Coordinates({ point, center }: { point: Point; center: () => void }) {
  async function copy() {
    try { await navigator.clipboard.writeText(pointLabel(point)); notify(t('find.copied')) }
    catch { notify(t('find.copyHint')) }
  }
  return <div className="finding-position">
    <b className="copy">{pointLabel(point)}</b>
    <IconButton label={t('find.copy')} icon={Copy} onClick={copy}/>
    <IconButton label={t('find.center')} icon={Crosshair} onClick={center}/>
  </div>
}

function Species({ site }: { site: KiboSite }) {
  if (!site.species.length) return null
  return <section className="kibo-species">
    <h3>{t(site.kind === 'special' ? 'kibo.species' : 'kibo.eggSpecies')}</h3>
    {site.species.map((item, index) => {
      const rate = item.probability
      const probability = rate != null && rate >= 0 && rate <= 100 ? rate + '%' : t('kibo.rate')
      return <div key={item.id + '/' + index} className="kibo-profile">
        <Portrait item={item}/>
        <div>
          <b className="copy">{item.name || t('kibo.unknown')}</b>
          {item.number != null && <small>{t('kibo.number', { n: item.number })}</small>}
          <div className="kibo-meta"><span>{item.time || t('kibo.period')}</span>
            <span>{probability}</span><code className="copy">{item.id}</code>
          </div>
        </div>
      </div>
    })}
    {site.species.length > 1 && <small>{t('kibo.noteRate')}</small>}
  </section>
}

function SiteInfo({ site }: { site: KiboSite }) {
  return <dl className="kibo-facts">
    <dt>{t('kibo.category')}</dt><dd>{site.category || t('kibo.' + site.kind)}</dd>
    <dt>{t('kibo.id')}</dt><dd className="copy">{site.id}</dd>
    {site.altitude != null && <><dt>{t('kibo.altitude')}</dt><dd>{site.altitude.toFixed(1)} m</dd></>}
    {site.capacity > 0 && <><dt>{t('kibo.capacity')}</dt><dd>{site.capacity}</dd></>}
    {site.kind === 'boss' && <><dt>{t('kibo.teleport')}</dt><dd>{t(site.teleportable ? 'common.yes' : 'common.no')}</dd></>}
  </dl>
}

export function SiteDetail({ site, locate }: { site: KiboSite; locate: Locate }) {
  return <section className="finding-detail">
    <div className="finding-kind"><i className={'site-symbol ' + site.kind}/>
      <h2 className="copy">{site.label || site.category || t('kibo.' + site.kind)}</h2></div>
    <Coordinates point={site} center={() => locate(site)}/>
    <SiteInfo site={site}/>
    <Species site={site}/>
  </section>
}

function Evidence({ data, locate }: { data: KiboEvidence[]; locate: Locate }) {
  const best = Math.max(0, bestEvidenceIndex(data))
  const [index, setIndex] = useState(best)
  const [expanded, expand] = useState(false)
  const [broken, mark] = useState<string>()
  useEffect(() => { setIndex(Math.max(0, bestEvidenceIndex(data))) }, [data])
  const current = Math.min(index, data.length - 1)
  const row = data[current]
  if (!row) return <small>{t('kibo.emptyEvidence')}</small>
  const src = localImage(row.url)
  const caption = [row.world ? t('kibo.world') : t('kibo.mini'), time(row.time, true)].join(' · ')
  const controls = <div className="kibo-evidence-step">
    <IconButton icon={ChevronLeft} label={t('kibo.previous')} disabled={!current} onClick={() => setIndex(current - 1)}/>
    <small>{t('unit.range', { current: current + 1, total: data.length })}</small>
    <IconButton icon={ChevronRight} label={t('kibo.next')} disabled={current + 1 >= data.length} onClick={() => setIndex(current + 1)}/>
  </div>
  const photo = src && src !== broken
    ? <img src={src} alt={caption} onError={() => mark(src)}/>
    : <small><ImageOff size={16}/> {t('kibo.evidenceLost')}</small>
  return <section className="kibo-evidence">
    <div className="caption">
      <div className="kibo-evidence-title">
        <h3>{t('kibo.evidence')}</h3>
        {current === best && <span className="tag good">{t('find.peakShot')}</span>}
      </div>
      {controls}
    </div>
    <button className="evidence-photo" disabled={!src || src === broken} onClick={() => expand(true)} title={t('kibo.zoom')}>
      {photo}{src && src !== broken && <Expand size={15}/>}
    </button>
    <small>{caption}</small>
    {row.reason && <p className="copy">{t(row.reason)}</p>}
    <button className="link" title={t('kibo.show')} onClick={() => locate(row)}>
      <Crosshair size={14}/>{t('kibo.position')} · {pointLabel(row)}
    </button>
    {expanded && createPortal(<div className="evidence-enlarged" onKeyDown={e => e.stopPropagation()}>
      <Dialog title={caption} close={() => expand(false)} footer={controls}>
        {photo}{row.reason && <p className="copy">{t(row.reason)}</p>}
      </Dialog>
    </div>, document.body)}
  </section>
}

function Observation({ data, item, locate }: { data: KiboDetail; item: Discovery; locate: Locate }) {
  return <>
    <div className="related-sites">
      {data.sites.length ? <>
        <h3>{t(item.habitat ? 'kibo.habitatSpecies' : 'kibo.reference')}</h3>
        <small>{t('kibo.note')}</small>
        {data.sites.map((site, i) =>
          <details key={site.id} open={i === 0}>
            <summary>{site.label || site.category}
              <small>{item.habitat?.id === site.id ? t('kibo.linked') :
                t('kibo.near', { distance: metric(Math.hypot(item.position.x - site.x, item.position.y - site.y)) })}</small>
            </summary>
            <Species site={site}/>
            {item.habitat?.id !== site.id && <Coordinates point={site} center={() => locate(site)}/>}
            <SiteInfo site={site}/>
          </details>)}
      </> : <small>{t('kibo.none')}</small>}
    </div>
    <div className="kibo-source">
      <h3>{t('kibo.journal')}</h3>
      <dl className="kibo-facts">
        {data.routeName && <><dt>{t('kibo.route')}</dt><dd className="copy">{data.routeName}</dd></>}
        {data.runId != null && <><dt>{t('kibo.run')}</dt><dd className="copy">{data.runId}</dd></>}
        {data.source && <><dt>{t('kibo.source')}</dt><dd className="copy">{t(data.source)}</dd></>}
        {data.observations > 0 && <><dt>{t('kibo.evidence')}</dt><dd>{t('kibo.count', { n: data.observations })}</dd></>}
      </dl>
    </div>
    <Evidence data={data.evidence} locate={locate}/>
  </>
}

export function DiscoveryDetail({ item, center, locate, onDeleted }: {
  item: Discovery; center: () => void; locate: Locate; onDeleted?: () => void
}) {
  const { deleteMark } = useWorkspace()
  const deleting = useAction()
  const [detail, setDetail] = useState<KiboDetail>()
  const [failure, setFailure] = useState('')
  const [attempt, retry] = useState(0)
  const manual = markerType(item) === 'manual'
  const destination = displayPoint(item)
  const matched = destination !== item.position ? item.habitat : null
  useEffect(() => {
    if (manual) return
    let live = true
    setFailure('')
    setDetail(undefined)
    fetchKiboDetail(item.mapId, item.id, attempt > 0).then(data => {
      if (live) setDetail(data)
    }, reason => { if (live) setFailure(message(reason)) })
    return () => { live = false }
  }, [item.id, item.mapId, item.time, item.detail, item.habitat?.id, item.association, manual, attempt])
  function remove() {
    void deleting.run(async () => {
      if (await deleteMark(item.id)) {
        notify(t('map.markDeleted'))
        onDeleted?.()
      }
    })
  }
  return <section className="finding-detail">
    <div className="finding-kind"><DiscoveryIcon kind={markerType(item)} /><h2>{t(item.kind)}</h2></div>
    <small>{mapName(item.mapId)} · {time(item.time, true)}</small>
    {matched && <div className="habitat-match">
      <strong>{t('kibo.destination')}</strong>
      <small>{t('kibo.offset', { n: metric(matched.distance) })}</small>
    </div>}
    <Coordinates point={destination} center={center}/>
    {matched ? <div className="measured-point">
      <small>{t('kibo.measured')}</small>
      <Coordinates point={item.position} center={() => locate(item.position)}/>
    </div> : item.association && item.association !== 'matched' && <small className="match-reason">
      {t('kibo.reason.' + item.association)}
    </small>}
    {item.detail && <p className="copy">{discoveryDetail(item)}</p>}
    {manual && <div className="finding-actions">
      <button type="button" className="button danger compact" disabled={deleting.busy} onClick={remove}>
        <Trash2 size={15} />{t('map.deleteMark')}
      </button>
    </div>}
    {!manual && (failure ? <button className="link" onClick={() => retry(n => n + 1)}>{failure} · {t('common.retry')}</button>
      : detail ? <Observation data={detail} item={item} locate={locate}/> : <small>{t('common.loading')}</small>)}
  </section>
}
