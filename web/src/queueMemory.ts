import type { Job, Summary } from './model'

// The desktop host gives each local data directory its own persistent WebView2 profile.
const key = 'task.queue.v1'
export const maxJobs = 256
type QueueMemory = { jobs: Job[]; issue: string }

function parseJob(value: unknown): Job | undefined {
  if (!value || typeof value !== 'object') return
  const { plugin, routeId, rounds, resume, category } = value as Record<string, unknown>
  if (typeof rounds !== 'number' || !Number.isInteger(rounds) || rounds < 1 || rounds > 999 ||
      typeof resume !== 'boolean') return
  if (plugin === 'patrol' && typeof routeId === 'string' && routeId.trim()) {
    // A workshop patrol can carry an empty reward category.
    return { plugin, routeId, rounds, resume, category: category === 'mail' ? 'mail' : 'daily' }
  }
  if (plugin === 'rewards' && !routeId && (category === 'daily' || category === 'mail')) {
    return { plugin, routeId: '', rounds, resume, category }
  }
}

export function readQueue(): QueueMemory {
  try { return parseQueue(localStorage.getItem(key)) }
  catch { return { jobs: [], issue: 'queue.readError' } }
}

export function parseQueue(raw: string | null): QueueMemory {
  if (raw == null) return { jobs: [], issue: '' }
  try {
    const rows: unknown = JSON.parse(raw)
    if (Array.isArray(rows)) {
      const jobs = rows.map(parseJob).filter((job): job is Job => !!job)
      return { jobs, issue: rows.length === jobs.length ? '' : 'queue.damaged' }
    }
  } catch { /* A failed read must not replace the saved plan with an empty list. */ }
  return { jobs: [], issue: 'queue.damaged' }
}

export function saveQueue(jobs: Job[]): QueueMemory {
  try {
    if (jobs.length) localStorage.setItem(key, JSON.stringify(jobs))
    else localStorage.removeItem(key)
    return { jobs, issue: '' }
  } catch {
    return { jobs, issue: 'queue.writeError' }
  }
}

// Do not mutate the plan when a map pack is offline, a route goes missing or a run starts.
export function availableJobs(jobs: Job[], routes: Summary[]) {
  const available = new Set(routes.filter(route => !route.previewOnly).map(route => route.id))
  return jobs.filter(job => job.plugin === 'rewards' || available.has(job.routeId))
}
