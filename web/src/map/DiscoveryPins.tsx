import { useEffect, useRef } from 'react'
import { markerType, portrait, type Category } from './DiscoveryIcon'
import type { Map as LeafletMap } from 'leaflet'
import type { Discovery } from '../model'
import { displayPoint } from '../kibo'
import { pointLabel, t, time } from '../text'
import { pin, useGroup } from './Drawing'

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

export function DiscoveryPins({ map, items, selected, choose }: {
  map: LeafletMap; items: Discovery[]; selected?: number; choose: (item: Discovery) => void
}) {
  const group = useGroup(map)
  const toggle = useRef(new Map<number, (focus: boolean) => void>())
  const latest = useRef(choose)
  latest.current = choose
  useEffect(() => {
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
      const tip = document.createElement('div')
      tip.textContent = title
      marker.bindTooltip(tip, { direction: 'top', offset: [0, -16] })
      marker.on('click', () => latest.current(item))
    }
    return () => { toggle.current.clear(); group.clearLayers() }
  }, [items, group])
  useEffect(() => {
    if (selected == null) return
    const update = toggle.current.get(selected)
    update?.(true)
    return () => update?.(false)
  }, [items, selected, group])
  return null
}
