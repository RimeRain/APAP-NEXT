// Run from the repository root. Generate independent, editable local routes only.
import { existsSync, mkdirSync, readFileSync, readdirSync, writeFileSync } from 'node:fs'
import { projectRelief } from '../web/src/map/relief.ts'
import { insideAtlas, validDraft, validVertical } from '../web/src/routes.ts'

const root = 'content/games/azur-promilia'
const output = `${root}/routes/local`
const read = file => JSON.parse(readFileSync(file, 'utf8').replace(/^\uFEFF/, ''))
const maps = new Map()
const files = new Map()

// Nominal displacement, using FlightSpeed.DurationCore's unscaled calibration.
function displacement(seconds, smooth) {
  const up = seconds > 0
  const dead = smooth ? (up ? .28 : .19) : (up ? .06 : .03)
  const rate = smooth ? (up ? 6.21 : 6.06) : 9
  return Math.sign(seconds) * Math.max(0, Math.abs(seconds) - dead) * rate
}

function migrate(route, id) {
  const { mapId, mapVersion, points } = route
  const shiny = route.purpose === 'farm_shiny'
  const cave = id === 'felis-010' // The surface grid describes the roof, not the tunnel.
  const atlas = { id: mapId, version: mapVersion, width: 8192, height: 8192, metersPerPixel: .256348 }
  if (!maps.has(mapId)) maps.set(mapId, projectRelief(atlas, read(`${root}/kibo/v1/relief-${mapId}.json`)))
  const field = maps.get(mapId)
  if (!field || field.mapVersion !== mapVersion || !route.flight || route.loop || route.spatialVersion ||
      !points[0].teleport || !insideAtlas(points[0].teleport, atlas)) throw Error(id)
  const floor = points.map(p => field.elevation(p))
  if (!floor.every(Number.isFinite)) throw Error(`Missing terrain: ${id}`)
  let level = floor[0] + 4.03
  let pending = 0
  const heights = points.map((p, i) => {
    if (shiny) return Math.max(floor[i], p.altitude ?? floor[i]) + 6
    level += pending
    const smooth = p.altitudeMode === 'smooth'
    const delta = displacement(p.altitudeSeconds, smooth)
    // Smooth movements start on departure; stationary holds finish at this point.
    pending = smooth && i + 1 < points.length ? delta : 0
    level += delta - pending
    return cave ? level : Math.max(level, floor[i] + 6)
  })
  // XYZ climbs before horizontal travel and descends after it. Check the higher end
  // of each leg against the sampled surface, without accumulating clearance offsets.
  let ridges = 0
  for (let i = 1; !cave && i < points.length; i++) {
    const a = points[i - 1], b = points[i]
    const dx = b.x - a.x, dy = b.y - a.y
    const steps = Math.ceil(Math.hypot(dx, dy) / 5)
    let peak = Math.max(heights[i - 1], heights[i])
    for (let j = 1; j < steps; j++) {
      const ground = field.elevation({ x: a.x + dx * j / steps, y: a.y + dy * j / steps })
      peak = Math.max(peak, ground + 6)
    }
    if (peak > Math.max(heights[i - 1], heights[i])) {
      heights[heights[i - 1] > heights[i] ? i - 1 : i] = peak
      ridges++
    }
  }
  const suffix = cave ? ' · 洞内待核' : shiny && points.every(p => p.altitude == null) ? ' · 地形估算' : ''
  const xyz = { ...route, id: `xyz-${id}`, sourceId: `xyz-${id}`, name: `${route.name} [XYZ${suffix}]`,
    spatialVersion: 1, previewOnly: true, revision: 1, purpose: shiny ? 'farm_shiny' : 'patrol',
    points: points.map(({ altitude, height, altitudeSeconds, altitudeMode, ...p }, i) => ({
      ...p, radius: shiny && i ? 6.5 : p.radius, vertical: { z: +heights[i].toFixed(2), tolerance: 1 }
    })) }
  if (!validDraft(xyz, mapId) || !xyz.points.every((p, i) => validVertical(p, i) && insideAtlas(p, atlas) &&
      p.radius >= .5 && p.radius <= 60 && p.layer === points[0].layer && (i === 0
        ? p.kind === 'takeoff' && p.travel === 'ground'
        : !p.teleport && ['pass', 'stop'].includes(p.kind) && p.travel === 'air'))) throw Error(id)
  console.log(`${xyz.id}: ${points.length} points, ${ridges} ridge adjustments${suffix}`)
  return xyz
}

for (const dir of [`${root}/routes/felis`, `${root}/routes/sprout-valley`, 'tests/fixtures/farm_shiny']) {
  for (const file of readdirSync(dir).filter(f => f.endsWith('.json')).sort()) {
    const route = read(`${dir}/${file}`)
    const xyz = migrate(route, route.id || file.slice(0, -5))
    const path = `${output}/${xyz.id}.json`
    if (files.has(path) || (existsSync(path) && JSON.stringify(read(path)) !== JSON.stringify(xyz)))
      throw Error(`Refusing to overwrite ${path}`)
    files.set(path, xyz)
  }
}
mkdirSync(output, { recursive: true })
for (const [path, route] of files) {
  if (!existsSync(path)) writeFileSync(path, JSON.stringify(route, null, 2) + '\n', { flag: 'wx' })
}
console.log(`${files.size} XYZ routes in ${output}`)
