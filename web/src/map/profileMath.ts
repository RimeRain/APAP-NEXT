import type { Point, Route, VerticalTarget, Waypoint } from '../model'
import type { newWaypoint } from '../routes'

type Sample = Point & { distance: number; ground?: number; flight?: number }
type Profile = { samples: Sample[]; nodes: number[] }

// Reserve endpoints for every leg. Never present a truncated prefix as a complete route.
export function sampleProfile(points: Waypoint[], elevation: ((p: Point) => number | undefined) | undefined,
  target: (p: Waypoint, ground?: number) => number | undefined): Profile | undefined {
  if (points.length < 2 || points.length > 2049) return
  const cap = Math.min(256, Math.floor(4096 / (points.length - 1)))
  const samples: Sample[] = [], nodes: number[] = []
  for (const [i, p] of points.entries()) {
    const prev = samples.at(-1)
    const distance = (prev?.distance ?? 0) + (prev ? Math.hypot(p.x - prev.x, p.y - prev.y) : 0)
    if (!Number.isFinite(distance)) return
    const ground = elevation?.(p)
    const z = p.vertical ? target(p, ground) : undefined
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
    samples.push({ x: p.x, y: p.y, distance, ground, flight })
  }
  return { samples, nodes }
}

export function clearanceAt(s: Sample) {
  return s.flight == null || s.ground == null ? undefined : s.flight - s.ground
}

// A single path for all waypoint dots keeps selection changes independent of route size.
export function profilePlot({ samples, nodes }: Profile) {
  const distance = samples.at(-1)!.distance
  let low = Infinity, high = -Infinity, minimum = Infinity
  const gaps = samples.map(s => {
    low = Math.min(low, s.flight ?? Infinity, s.ground ?? Infinity)
    high = Math.max(high, s.flight ?? -Infinity, s.ground ?? -Infinity)
    const gap = clearanceAt(s)
    minimum = Math.min(minimum, gap ?? Infinity)
    return gap
  })
  const xs = samples.map((s, i) => 1000 * (distance ? s.distance / distance : i / (samples.length - 1)))
  const y = (z: number) => high === low ? 46 : 84 - 76 * (z - low) / (high - low)
  function line(key: 'flight' | 'ground') {
    return samples.map((s, i) => s[key] == null ? '' :
      `${samples[i - 1]?.[key] == null ? 'M' : 'L'}${xs[i].toFixed(2)},${y(s[key]).toFixed(2)}`).join('')
  }
  function bands(mark: (gap: number | undefined) => boolean) {
    let path = '', start = -1
    for (let i = 1; i < gaps.length; i++) {
      const active = mark(gaps[i - 1]) || mark(gaps[i])
      if (active && start < 0) start = i - 1
      if (start >= 0 && (!active || i === gaps.length - 1)) {
        path += `M${xs[start]},95H${xs[active ? i : i - 1]}`
        start = -1
      }
    }
    return path
  }
  const dots = nodes.map(n => {
    const z = samples[n].flight
    return z == null ? '' : `M${xs[n].toFixed(2)},${y(z).toFixed(2)}h0`
  })
  function nearest(x: number, selected = -1) {
    let left = 0, right = nodes.length - 1
    while (left < right) {
      const mid = (left + right) >>> 1
      if (xs[nodes[mid]] < x) left = mid + 1
      else right = mid
    }
    let hit = left && x - xs[nodes[left - 1]] <= xs[nodes[left]] - x ? left - 1 : left
    const column = xs[nodes[hit]]
    if (selected >= 0 && xs[nodes[selected]] === column && xs[nodes[selected + 1]] === column) return selected + 1
    while (hit > 0 && xs[nodes[hit - 1]] === column) hit--
    return hit
  }
  return { distance, minimum, xs, dots, nearest, ground: line('ground'), flight: line('flight'), markers: dots.join(''),
    missing: bands(gap => gap == null), risk: (clearance: number) => bands(gap => gap != null && gap < clearance - 1e-8) }
}

function liftedTarget(z: number, clearance: number, tolerance: number): VerticalTarget {
  return z >= -2000 && z <= 5000 ? { z, tolerance } : { aboveGround: clearance, tolerance }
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
    heights[i] = z
    return { ...p, vertical: v.z != null ? liftedTarget(z, clearance, v.tolerance) : { ...v, aboveGround: clearance } }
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
        const pass = create(route, sample, i, point.layer, 'pass')
        result.push({ ...pass, vertical: liftedTarget(z, clearance, pass.vertical!.tolerance) })
      }
    }
    indices.push(result.length)
    result.push(point)
  }
  return { points: result, indices, raised: adjusted.filter((p, i) => p !== points[i]).length,
    inserted: result.length - points.length }
}
