import { useEffect, useRef, useState, useSyncExternalStore } from 'react'
import { desktop } from '../bridge'
import type { CursorItem } from '../model'
import { t } from '../text'
import './playerCursor.css'

export const builtins: CursorItem[] = [
  { id: '500185', no: '171', name: t('cursor.500185'), variants: ['500185', 'ys500185', 'ys2500185', 'ys3500185'] },
  { id: '500360', no: '175', name: t('cursor.500360'), variants: ['500360', 'ys500360'] },
]
export type Range = 'off' | '60' | '90'
type Preferences = { cursor: string; item?: CursorItem; range: Range }

const key = 'map.player.v1'
const listeners = new Set<() => void>()
function load(): Preferences {
  try {
    const saved = JSON.parse(localStorage.getItem(key) ?? '{}')
    const id = saved?.cursor
    const custom = saved?.item as CursorItem | undefined
    const item = builtins.find(b => b.variants.includes(id) || 'morph_' + b.id === id)
      ?? (custom && /^[0-9]{6}$/.test(custom.id) && typeof custom.name === 'string' && typeof custom.no === 'string'
        && Array.isArray(custom.variants) && custom.variants[0] === custom.id
        && custom.variants.every(v => typeof v === 'string' && /^(ys[0-9]{0,2})?[0-9]{6}$/.test(v) && v.endsWith(custom.id))
        && (custom.variants.includes(id) || id === 'morph_' + custom.id) ? custom : undefined)
    return { item, cursor: item ? id : 'default', range: saved?.range === 'off' || saved?.range === '90' ? saved.range : '60' }
  } catch { return { cursor: 'default', range: '60' } }
}
let preferences = load()
function subscribe(fn: () => void) {
  listeners.add(fn)
  return () => { listeners.delete(fn) }
}
export function usePlayer() {
  return useSyncExternalStore(subscribe, () => preferences)
}
export function savePlayer(patch: Partial<Preferences>) {
  preferences = { ...preferences, ...patch }
  try { localStorage.setItem(key, JSON.stringify(preferences)) } catch { /* Keep the session selection. */ }
  for (const notify of listeners) notify()
}

export function variantLabel(item: CursorItem, id: string) {
  if (id === item.id) return t('cursor.original')
  if (id.startsWith('morph_')) return t('cursor.morph')
  return t('cursor.shiny', { n: item.variants.length > 2 ? item.variants.indexOf(id) : '' })
}

// The browser preview has no WebView resource handler.
export const browserIndex = desktop ? undefined : () => import('../../../content/games/azur-promilia/kibo/v1/cursors.json')
  .then(({ default: index }) => index)

function spriteUrl(id: string, urls?: Record<string, string>) {
  if (!desktop) return urls?.[id]
  const path = builtins.some(b => b.id === id) ? '/icons/cursor-' : '/cursors/'
  return 'https://atlas.next.invalid' + path + id + '.png'
}

// Use the decoded strips only. A missing color must not introduce a blank interval.
function Sprite({ id, item, flip, fallback }: {
  id: string; item: CursorItem; flip?: boolean; fallback: React.ReactNode
}) {
  const wrap = useRef<HTMLSpanElement>(null)
  const [loaded, setLoaded] = useState<string[]>([])
  const [failed, setFailed] = useState<string[]>([])
  const [urls, setUrls] = useState<Record<string, string>>()
  useEffect(() => {
    if (browserIndex) void browserIndex().then(index => setUrls(index.urls), () => setUrls({}))
  }, [])
  const ids = id.startsWith('morph_') ? item.variants : [id]
  const broken = failed.length === ids.length
  useEffect(() => {
    const images = Array.from(wrap.current?.querySelectorAll<HTMLImageElement>('img[data-ready]') ?? [])
    const n = images.length
    if (n < 2) return
    const effects = images.map((image, i) => image.animate([
      { opacity: 1, offset: 0 }, { opacity: 1, offset: .65 / n }, { opacity: 0, offset: 1 / n },
      { opacity: 0, offset: 1 - .35 / n }, { opacity: 1, offset: 1 },
    ], { duration: n * 2400, delay: (i - n) * 2400, iterations: Infinity }))
    return () => effects.forEach(effect => effect.cancel())
  }, [loaded])
  if (broken) return <span className="cursor-unavailable" title={t('cursor.unavailable')}>{fallback}</span>
  return <span className="cursor-frame" ref={wrap} style={{ transform: flip ? 'scaleX(-1)' : undefined }}>
    {!loaded.length && fallback}
    {ids.map(variant => <img key={variant} src={spriteUrl(variant, urls)} alt="" draggable={false}
      referrerPolicy="no-referrer"
      decoding="async" data-ready={loaded.includes(variant) || undefined}
      onLoad={event => {
        const image = event.currentTarget
        image.style.animationTimingFunction = 'steps(' + Math.max(1, Math.round(image.naturalWidth / image.naturalHeight)) + ')'
        setLoaded(prev => [...prev, variant])
      }}
      onError={() => setFailed(prev => [...prev, variant])} />)}
  </span>
}

function Arrow({ angle = 0 }: { angle?: number }) {
  return <svg className="measured-heading" aria-hidden="true" viewBox="0 0 24 24" style={{ transform: 'rotate(' + angle + 'deg)' }}>
    <path d="M11.25 2.9 Q12 .9 12.75 2.9 L20.1 20.5 Q20.7 22.1 19.1 21.3 L12.8 17.6 Q12 17.1 11.2 17.6 L4.9 21.3 Q3.3 22.1 3.9 20.5 Z"
      fill="#f59e0b" stroke="#0b1018" strokeWidth="2" strokeLinejoin="round" />
  </svg>
}

export function PreviewCursor({ id, item }: { id: string; item?: CursorItem }) {
  const arrow = <Arrow />
  return item ? <Sprite key={id} id={id} item={item} fallback={arrow} /> : arrow
}

export function PlayerCursor({ heading, camera }: { heading?: number | null; camera?: number | null }) {
  const { cursor, item } = usePlayer()
  const angle = ((heading ?? 0) % 360 + 360) % 360
  const arrow = <i className={'measured-pin' + (heading == null ? ' stationary' : '')}>
    {heading != null && <Arrow angle={angle} />}
  </i>
  return <i className="map-player" title={item?.name ?? t('cursor.default')}>
    {camera != null && <i className="measured-fov" style={{ transform: 'rotate(' + camera + 'deg)' }} />}
    {item ? <i className="animated-player">
      <Sprite key={cursor} id={cursor} item={item} flip={angle > 0 && angle < 180} fallback={arrow}/>
      {heading != null && <i className="cursor-bearing" style={{ transform: 'rotate(' + angle + 'deg)' }} />}
    </i> : arrow}
  </i>
}
