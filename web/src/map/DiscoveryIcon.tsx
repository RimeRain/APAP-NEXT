import { useState } from 'react'
import { Egg, MapPin, Sparkles } from 'lucide-react'
import type { Discovery } from '../model'

export const categories = ['special', 'egg', 'manual'] as const
export type Category = typeof categories[number]
export function markerType(mark: Discovery): Category {
  return mark.kind === 'discovery.egg' ? 'egg' : mark.kind === 'discovery.special' ? 'special' : 'manual'
}
export function portrait(kind: Category) {
  return 'https://atlas.next.invalid/icons/' + kind + '.webp'
}
export function DiscoveryIcon({ kind }: { kind: Category }) {
  const [failed, fail] = useState<Category>()
  if (kind === 'manual') return <MapPin size={16} />
  if (kind === failed) return kind === 'egg' ? <Egg size={16} /> : <Sparkles size={16} />
  return <img className="discovery-icon" src={portrait(kind)} alt="" onError={() => fail(kind)} />
}
