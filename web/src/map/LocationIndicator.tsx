import { useEffect } from 'react'
import L from 'leaflet'
import type { Discovery, Point } from '../model'
import { latLng, mapPanes } from './Drawing'

// Only draw the original measurement on request, never as a second discovery.
export function LocationIndicator({ map, target, item }: { map: L.Map; target?: Point; item?: Discovery }) {
  const habitat = item?.habitat
  const measured = !!target && target.x === item?.position.x && target.y === item.position.y
  useEffect(() => {
    if (!target) return
    const group = L.layerGroup().addTo(map)
    if (habitat && measured) {
      L.polyline([latLng(habitat), latLng(target)], {
        pane: mapPanes.track, color: '#f5fbfa', dashArray: '4 4', weight: 3, opacity: .95, interactive: false,
      }).addTo(group)
    }
    L.circleMarker(latLng(target), {
      pane: mapPanes.track, radius: 7, color: '#fff', weight: 3, fillOpacity: 1, fillColor: '#13935a', interactive: false,
    }).addTo(group)
    return () => { group.remove() }
  }, [map, target, measured, habitat])
  return null
}
