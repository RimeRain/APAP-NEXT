import type { PatrolDuration } from '../model'

export function patrolTotal(lines: { id: string }[], rounds: number, estimates: Record<string, PatrolDuration>) {
  if (!Number.isInteger(rounds) || rounds < 1 || rounds > 999 || lines.length > 256) return
  let durationMs = 0, rough = 0
  for (const line of lines) {
    const estimate = estimates[line.id]
    if (!estimate || !Number.isFinite(estimate.durationMs) || estimate.durationMs <= 0) return
    durationMs += estimate.durationMs * rounds
    if (!estimate.samples) rough++
  }
  return { durationMs, rough }
}
