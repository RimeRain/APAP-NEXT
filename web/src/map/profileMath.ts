import type { Point, Route, Waypoint } from '../model'
import type { newWaypoint } from '../routes'

type Sample = Point & { distance: number; ground?: number; flight?: number }
type Profile = { samples: Sample[]; nodes: number[] }

// Reserve endpoints for every leg. Never present a truncated prefix as a complete route.
export function sampleProfile(points: Waypoint[], elevation: ((p: Point) => number | undefined) | undefined,
  target: (p: Waypoint) => number | undefined): Profile | undefined {
  if (points.length < 2 || points.length > 2049) return
  const cap = Math.min(256, Math.floor(4096 / (points.length - 1)))
  const samples: Sample[] = [], nodes: number[] = []
  for (const [i, p] of points.entries()) {
    const prev = samples.at(-1)
    const distance = (prev?.distance ?? 0) + (prev ? Math.hypot(p.x - prev.x, p.y - prev.y) : 0)
    if (!Number.isFinite(distance)) return
    const z = p.vertical ? target(p) : undefined
    const flight = Number.isFinite(z) ? z : undefined
    if (prev) {
      const length = distance - prev.distance
      const count = Math.min(cap, Math.ceil(length / 5))
      for (let j = 1; j < count; j++) {
        const f = j / count
        const xy = { x: prev.x + f * (p.x - prev.x), y: prev.y + f * (p.y - prev.y) }
        samples.push({ ...xy, distance: prev.distance + f * length, ground: elevation?.(xy),
          flight: prev.flight == null || flight == null ? undefined : prev.flight + f * (flight - prev.flight) })
      }
    }
    nodes[i] = samples.length
    samples.push({ x: p.x, y: p.y, distance, ground: elevation?.(p), flight })
  }
  return { samples, nodes }
}

export function clearanceAt(s: Sample) {
  return s.flight == null || s.ground == null ? undefined : s.flight - s.ground
}

export function liftProfile(route: Route, { samples, nodes }: Profile, clearance: number,
  create: typeof newWaypoint) {
  const { points } = route
  const result: Waypoint[] = [], indices: number[] = []
  const heights = nodes.map(n => samples[n].flight)
  const adjusted = points.map((p, i) => {
    const s = samples[nodes[i]], v = p.vertical
    if (!i || p.kind !== 'pass' || p.travel !== 'air' || p.station || !v || s.ground == null || s.flight == null
      || s.flight >= s.ground + clearance) return p
    const z = s.ground + clearance
    if ((v.z != null ? z : clearance) > 5000) return p
    heights[i] = z
    return { ...p, vertical: v.z != null ? { ...v, z } : { ...v, aboveGround: clearance } }
  })

  for (const [i, point] of adjusted.entries()) {
    const a = heights[i - 1], b = heights[i]
    if (i && a != null && b != null && point.vertical) {
      // Upper convex chain: drop bends already cleared by the chord between their neighbours.
      const chain: { sample: Sample; z: number }[] = []
      for (let j = nodes[i - 1]; j <= nodes[i]; j++) {
        const s = samples[j]
        if (s.ground == null) { chain.length = 0; break }
        const z = j === nodes[i - 1] ? a : j === nodes[i] ? b : s.ground + clearance
        while (chain.length >= 2) {
          const u = chain.at(-2)!, v = chain.at(-1)!
          if ((v.z - u.z) * (s.distance - u.sample.distance) >
            (z - u.z) * (v.sample.distance - u.sample.distance) + 1e-7) break
          chain.pop()
        }
        chain.push({ sample: s, z })
      }
      for (const { sample, z } of chain.slice(1, -1)) {
        if (z < -2000 || z > 5000) continue
        const pass = create(route, sample, i, point.layer, 'pass')
        result.push({ ...pass, vertical: { z, tolerance: pass.vertical!.tolerance } })
      }
    }
    indices.push(result.length)
    result.push(point)
  }
  return { points: result, indices, raised: adjusted.filter((p, i) => p !== points[i]).length,
    inserted: result.length - points.length }
}
