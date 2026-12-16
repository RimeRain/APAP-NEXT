import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import L from 'leaflet'
import type { Atlas, Point } from '../model'
import { metric, pointLabel, t } from '../text'
import { boundsOf, toPoint } from './Drawing'

// 巡航、线路和发现都使用同一套世界坐标换算与底图比例。
export function useAtlasMap(atlas: Atlas | undefined, imageVisible: boolean) {
  const [map, setMap] = useState<L.Map>()
  const [imageError, setImageError] = useState(false)
  const [attempt, retry] = useState(0)
  const [follow, setFollow] = useState(false)
  const width = atlas?.width, height = atlas?.height, ratio = atlas?.metersPerPixel
  const box = useRef<HTMLDivElement>(null)
  const coords = useRef<HTMLSpanElement>(null)
  const scale = useRef<HTMLSpanElement>(null)
  const click = useRef<(point: Point) => void>(() => {})
  useLayoutEffect(() => {
    if (!box.current || !atlas || !width || !height || !ratio) return
    const bounds = boundsOf(atlas)
    const m = L.map(box.current, {
      crs: L.CRS.Simple, minZoom: -8, maxZoom: 6, zoomSnap: .25, zoomDelta: .5,
      maxBounds: bounds.pad(.3), maxBoundsViscosity: .7, preferCanvas: true,
      zoomControl: false, attributionControl: false, doubleClickZoom: false,
    })
    m.fitBounds(bounds, { animate: false, padding: [18, 18] })
    m.on('dragstart', () => setFollow(false))
    m.on('click', e => click.current(toPoint(e.latlng)))
    m.on('mousemove', e => {
      if (coords.current) coords.current.textContent = bounds.contains(e.latlng)
        ? pointLabel(toPoint(e.latlng)) : t('map.outside')
    })
    // 让网格间距对应一个整刻度，拖动后网格原点仍对齐底图左上角。
    const canvas = m.getContainer().parentElement!
    function alignGrid() {
      const { x, y } = m.latLngToContainerPoint([0, 0])
      canvas.style.backgroundPosition = x + 'px ' + y + 'px, ' + x + 'px ' + y + 'px, center'
    }
    function rescale() {
      const pixels = m.options.crs!.scale(m.getZoom())
      const factor = 10 ** Math.floor(Math.log10(76 / pixels))
      const meters = [1, 2, 5, 10].map(k => k * factor)
        .reduce((a, b) => Math.abs(76 - pixels * a) < Math.abs(76 - pixels * b) ? a : b)
      const spacing = meters * pixels + 'px'
      canvas.style.setProperty('--spacing', spacing)
      if (scale.current) scale.current.textContent = metric(meters)
      alignGrid()
    }
    m.on('zoomend', rescale)
    m.on('move', alignGrid)
    rescale()
    L.rectangle(bounds, { color: '#789888', weight: 1, opacity: .45, fill: false, interactive: false }).addTo(m)
    const size = new ResizeObserver(() => {
      if (box.current?.clientWidth) m.invalidateSize({ animate: false })
    })
    size.observe(box.current)
    setMap(m)
    return () => { size.disconnect(); m.remove(); setMap(undefined) }
  }, [width, height, ratio])

  useEffect(() => {
    if (!map || !atlas?.hasImage || !imageVisible) return
    setImageError(false)
    const url = 'https://atlas.next.invalid/current.png?map=' + encodeURIComponent(atlas.id) +
      '&v=' + encodeURIComponent(atlas.revision)
    const image = L.imageOverlay(url, boundsOf(atlas), { interactive: false, zIndex: 0 })
    const fail = () => { setImageError(true); image.remove() }
    image.on('error', fail).addTo(map)
    return () => { image.off('error', fail); image.remove() }
  }, [map, atlas, imageVisible, attempt])

  return { map, box, click, scale, coords, imageError, retry, follow, setFollow }
}
