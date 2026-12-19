import { useEffect, useMemo, useState } from 'react'
import type { Home, Job, Summary } from './model'
import { farmJobs, farmShinyLoopKey, farmShinyRoutesKey, readChecked, readFarmLoop, type FarmLoop, type LoopSource } from './workflowPlan'
import { routesFor } from './routes'

// The page of the farm batch keeps its own state. Checked lines and the loop live in the browser beside the patrol page's,
// under keys of their own, so neither page changes the other.
const farmShinyHiddenKey = 'farmShiny.hidden.v1'

export function useFarmShiny(home?: Home) {
  const [ids, setIds] = useState(() => readChecked(localStorage.getItem(farmShinyRoutesKey)))
  const [loop, setLoop] = useState<FarmLoop>(() => readFarmLoop(localStorage.getItem(farmShinyLoopKey)))
  const [hidden, setHidden] = useState<string[]>(() => readChecked(localStorage.getItem(farmShinyHiddenKey)))
  useEffect(() => {
    try { localStorage.setItem(farmShinyRoutesKey, JSON.stringify(ids)) } catch { /* Keep the in-memory choice. */ }
  }, [ids])
  useEffect(() => {
    try { localStorage.setItem(farmShinyLoopKey, JSON.stringify(loop)) } catch { /* Keep the in-memory choice. */ }
  }, [loop])
  useEffect(() => {
    try { localStorage.setItem(farmShinyHiddenKey, JSON.stringify(hidden)) } catch { /* Keep the in-memory choice. */ }
  }, [hidden])
  const routes = useMemo(() => routesFor(home?.routes, 'farm_shiny'), [home?.routes])
  const byId = useMemo(() => new Map(routes.map(item => [item.id, item])), [routes])
  // A checked line that is missing for now stays checked in memory and comes back when it returns.
  const checked = useMemo(() => ids.map(id => byId.get(id)).filter((item): item is Summary => !!item && !item.previewOnly), [ids, byId])
  const order = useMemo(() => farmJobs(checked, loop).flatMap(job => job.lines ?? []), [checked, loop])
  return {
    routes,
    checked,
    order,
    toggle(id: string) { setIds(list => list.includes(id) ? list.filter(v => v !== id) : [...list, id]) },
    loop,
    setLoop,
    // Lines hidden on the map keep their place in the batch.
    hidden,
    visibility(id: string) { setHidden(list => list.includes(id) ? list.filter(v => v !== id) : list.concat(id)) },
    // The batch runs its lines in the order they were checked; a line can be moved up by one.
    raise(id: string) {
      setIds(list => {
        const at = list.indexOf(id)
        const previous = list.slice(0, at).findLastIndex(key => byId.get(key)?.mapId === byId.get(id)?.mapId && !byId.get(key)?.previewOnly)
        if (at <= 0 || previous < 0) return list
        const next = [...list]
        ;[next[previous], next[at]] = [next[at], next[previous]]
        return next
      })
    },
    check(ids: string[], on: boolean) {
      setIds(list => on ? [...new Set([...list, ...ids])] : list.filter(id => !ids.includes(id)))
    },
    jobs(mapId?: string, source: LoopSource = 'task'): Job[] { return farmJobs(checked, loop, mapId, source) },
  }
}

export type FarmShiny = ReturnType<typeof useFarmShiny>
