import type { Atlas, Point, Route, VerticalTarget } from '../model'
import type { KiboSite } from '../kibo'

export type ReliefData = {
  mapId: string; mapVersion?: string | null; width: number; height: number; cols: number; rows: number; decimeters: string
  tiers: Record<string, 'minor' | 'elite' | 'world'>
  teleports: KiboSite[]
}

export function reliefKey(atlas: Atlas) {
  return JSON.stringify([atlas.id, atlas.version, atlas.revision, atlas.width, atlas.height, atlas.metersPerPixel])
}

export function projectRelief(atlas: Atlas, data: ReliefData) {
  if (data.mapId !== atlas.id || atlas.width !== data.width || atlas.height !== data.height) return
  const mpp = atlas.metersPerPixel
  const teleports = data.teleports.map(site => ({ ...site, x: site.x * mpp, y: site.y * mpp, z: site.altitude }))
  const markers = { mapId: data.mapId, teleports, tiers: data.tiers }
  // Bundled v1 grids omit mapVersion. Catalogue markers are independent of the grid.
  if ((data.mapVersion ?? '1') !== atlas.version) return { ...markers, mapVersion: undefined, elevation: () => undefined }
  const raw = atob(data.decimeters)
  const { rows, cols } = data
  if (rows < 2 || cols < 2 || raw.length !== 2 * rows * cols) return
  const grid = new DataView(Uint8Array.from(raw, ch => ch.charCodeAt(0)).buffer)
  const width = atlas.width * mpp, height = atlas.height * mpp
  const sample = (i: number, j: number) => grid.getInt16((j * cols + i) * 2, true)
  // Fused grid is north-up. Both axes span the full image, including the final sample.
  function elevation({ x, y }: Point) {
    if (!(x >= 0 && x <= width && y >= 0 && y <= height)) return
    const u = x / width * (cols - 1), v = y / height * (rows - 1)
    const i = Math.min(cols - 2, Math.floor(u)), j = Math.min(rows - 2, Math.floor(v))
    const row = (n: number) => sample(i, n) * (1 - (u - i)) + sample(i + 1, n) * (u - i)
    return Math.round(row(j) * (1 - (v - j)) + row(j + 1) * (v - j)) / 10
  }
  return { ...markers, mapVersion: atlas.version, elevation }
}
export type Relief = ReturnType<typeof projectRelief>

export function routeRelief(route: Pick<Route, 'mapId' | 'mapVersion'> | undefined, field: Relief) {
  return route && field && field.mapId === route.mapId && field.mapVersion === route.mapVersion ? field : undefined
}

export function verticalHeight({ vertical: target }: { vertical?: VerticalTarget | null }, ground?: number) {
  if (!target) return
  if (target.z != null) return target.z
  return ground == null ? undefined : ground + target.aboveGround
}

export function heightAt(point: Point & { height?: number | null; altitude?: number | null; vertical?: VerticalTarget | null }, relief: Relief) {
  if (point.vertical) return point.vertical.z ?? verticalHeight(point, relief?.elevation(point))
  return point.z ?? point.altitude ?? point.height ?? relief?.elevation(point)
}
