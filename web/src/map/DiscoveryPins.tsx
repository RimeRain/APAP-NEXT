import { useEffect, useRef } from 'react'
import { markerType, portrait, type Category } from './DiscoveryIcon'
import type { Map as LeafletMap, Marker as LeafletMarker } from 'leaflet'
import type { Discovery, Point } from '../model'
import { displayPoint, localImage, type KiboDetail } from '../kibo'
import { discoveryDetail, pointLabel, t, time } from '../text'
import { pin, useGroup } from './Drawing'
import { fetchKiboDetail, pickBestEvidence } from './KiboDetail'

// 标记、图层开关和详情都读取用户本地的图标。无素材时保留形状和可访问名称。
function symbol(kind: Category) {
  const node = document.createElement('i')
  node.className = 'discovery-pin ' + kind
  if (kind !== 'manual') {
    const image = document.createElement('img')
    image.alt = t('discovery.' + kind)
    image.addEventListener('load', () => node.classList.add('illustrated'), { once: true })
    image.addEventListener('error', () => image.remove(), { once: true })
    image.src = portrait(kind)
    node.append(image)
  }
  return node
}

function createMeta(point: Point, timestamp: string) {
  const meta = document.createElement('div')
  meta.className = 'dhc-meta'
  const coords = document.createElement('code')
  coords.className = 'dhc-coords'
  coords.textContent = pointLabel(point)
  const when = document.createElement('span')
  when.className = 'dhc-time'
  when.textContent = time(timestamp, true)
  meta.append(coords, when)
  return meta
}

function buildManualCard(item: Discovery, point: Point) {
  const root = document.createElement('div')
  root.className = 'dhc dhc-manual'
  const body = document.createElement('div')
  body.className = 'dhc-body'
  const head = document.createElement('div')
  head.className = 'dhc-head'
  const title = document.createElement('strong')
  title.className = 'dhc-title'
  title.textContent = t(item.kind)
  head.append(title)
  body.append(head)
  const note = item.detail.trim()
  if (note) {
    const summary = document.createElement('p')
    summary.className = 'dhc-summary'
    summary.textContent = note
    body.append(summary)
  }
  body.append(createMeta(point, item.time))
  root.append(body)
  return root
}

function buildDiscoveryCard(
  item: Discovery,
  kind: 'special' | 'egg',
  point: Point,
  marker: LeafletMarker,
  isDisposed: () => boolean,
) {
  const root = document.createElement('div')
  root.className = 'dhc'

  const shot = document.createElement('div')
  shot.className = 'dhc-shot loading'
  const status = document.createElement('span')
  status.className = 'dhc-shot-empty'
  status.textContent = t('common.loading')
  shot.append(status)

  const body = document.createElement('div')
  body.className = 'dhc-body'

  const head = document.createElement('div')
  head.className = 'dhc-head'
  const kindLabel = t(item.kind)
  const title = document.createElement('strong')
  title.className = 'dhc-title'
  const initialLabel = item.habitat?.label || ''
  title.textContent = initialLabel || kindLabel
  const badge = document.createElement('span')
  badge.className = 'dhc-badge ' + kind
  badge.textContent = kindLabel
  badge.hidden = !initialLabel || initialLabel === kindLabel
  head.append(title, badge)

  const summary = document.createElement('p')
  summary.className = 'dhc-summary'
  const initialDetail = discoveryDetail(item)
  if (initialDetail) {
    summary.textContent = initialDetail
  } else if (item.counts && item.counts.mini + item.counts.world > 0) {
    summary.textContent = t('find.observations', { n: item.counts.mini + item.counts.world })
  } else {
    summary.hidden = true
  }

  body.append(head, summary, createMeta(point, item.time))
  root.append(shot, body)

  function refreshTooltip() {
    if (!isDisposed()) marker.getTooltip()?.update()
  }

  function showNoShot() {
    shot.className = 'dhc-shot empty'
    const fallback = document.createElement('span')
    fallback.className = 'dhc-shot-empty'
    fallback.textContent = t('find.noShot')
    shot.replaceChildren(fallback)
  }

  function applyDetail(detail: KiboDetail) {
    const resolvedLabel = item.habitat?.label || detail.habitat?.label || detail.sites[0]?.label || ''
    if (resolvedLabel) {
      title.textContent = resolvedLabel
      badge.hidden = resolvedLabel === kindLabel
    }

    if (!initialDetail && detail.observations > 0) {
      summary.textContent = t('find.observations', { n: detail.observations })
      summary.hidden = false
    }

    const best = pickBestEvidence(detail.evidence)
    const src = best ? localImage(best.url) : undefined
    if (!src) {
      showNoShot()
      refreshTooltip()
      return
    }

    const img = document.createElement('img')
    img.alt = t('find.peakShot')
    img.addEventListener('load', () => {
      if (isDisposed()) return
      shot.className = 'dhc-shot ready'
      refreshTooltip()
    }, { once: true })
    img.addEventListener('error', () => {
      if (isDisposed()) return
      showNoShot()
      refreshTooltip()
    }, { once: true })
    img.src = src

    const shotBadge = document.createElement('span')
    shotBadge.className = 'dhc-shot-badge'
    shotBadge.textContent = detail.observations > 0
      ? t('find.peakShot') + ' · ' + t('find.observations', { n: detail.observations })
      : t('find.peakShot')

    shot.className = 'dhc-shot ready'
    shot.replaceChildren(img, shotBadge)
    refreshTooltip()
  }

  let started = false
  function load() {
    if (started || isDisposed()) return
    started = true
    void fetchKiboDetail(item.mapId, item.id).then(detail => {
      if (isDisposed()) return
      applyDetail(detail)
    }, () => {
      if (isDisposed()) return
      started = false
      showNoShot()
      refreshTooltip()
    })
  }

  return { root, load }
}

export function DiscoveryPins({ map, items, selected, choose }: {
  map: LeafletMap; items: Discovery[]; selected?: number; choose: (item: Discovery) => void
}) {
  const group = useGroup(map)
  const toggle = useRef(new Map<number, (focus: boolean) => void>())
  const latest = useRef(choose)
  latest.current = choose
  useEffect(() => {
    let disposed = false
    const isDisposed = () => disposed
    for (const item of items) {
      const kind = markerType(item)
      const node = symbol(kind)
      const order = kind === 'special' ? 920 : 900
      const point = displayPoint(item)
      const destination = point !== item.position ? ' · ' + t('kibo.destination') : ''
      const title = t(item.kind) + destination + ' · ' + pointLabel(point) + ' · ' + time(item.time, true)
      const marker = pin(group, point, node, title, {
        zIndexOffset: order,
        interactive: true, keyboard: true, bubblingMouseEvents: false, riseOnHover: true,
      }, kind === 'special' ? 32 : kind === 'egg' ? 26 : 20)
      toggle.current.set(item.id, focus => {
        marker.setZIndexOffset(focus ? 2400 : order)
        node.classList.toggle('focused', focus)
      })
      if (kind === 'manual') {
        marker.bindTooltip(buildManualCard(item, point), {
          direction: 'top', offset: [0, -16], opacity: 1, className: 'discovery-hover-card manual-tip',
        })
      } else {
        const card = buildDiscoveryCard(item, kind, point, marker, isDisposed)
        marker.bindTooltip(card.root, {
          direction: 'top', offset: [0, -18], opacity: 1, className: 'discovery-hover-card',
        })
        marker.on('mouseover', card.load)
        marker.on('tooltipopen', card.load)
      }
      marker.on('click', () => latest.current(item))
    }
    return () => {
      disposed = true
      toggle.current.clear()
      group.clearLayers()
    }
  }, [items, group])
  useEffect(() => {
    if (selected == null) return
    const update = toggle.current.get(selected)
    update?.(true)
    return () => update?.(false)
  }, [items, selected, group])
  return null
}
