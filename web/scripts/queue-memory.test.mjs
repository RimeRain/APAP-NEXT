// node --experimental-strip-types --test web/scripts/queue-memory.test.mjs
import assert from 'node:assert/strict'
import { test } from 'node:test'
import { availableJobs, maxJobs, parseQueue } from '../src/queueMemory.ts'

const a = { plugin: 'patrol', routeId: 'first', rounds: 4, resume: true, category: 'daily' }
const b = { plugin: 'patrol', routeId: 'second', rounds: 999, resume: false, category: 'mail' }
const mail = { plugin: 'rewards', routeId: '', rounds: 1, resume: false, category: 'mail' }
const daily = { ...mail, category: 'daily' }
const first = { id: 'first', mapId: 'map-a', previewOnly: false }
const second = { id: 'second', mapId: 'map-b', previewOnly: false }

test('empty and malformed plans have different outcomes', () => {
  for (const raw of [null, '[]']) assert.deepEqual(parseQueue(raw), { jobs: [], issue: '' })
  for (const raw of ['{', 'null', '{}']) assert.deepEqual(parseQueue(raw), { jobs: [], issue: 'queue.damaged' })
})

test('preserves cross-map order, repeats, rounds, resume and reward type', () => {
  const plan = [b, mail, a, daily, a]
  const restored = parseQueue(JSON.stringify(plan))
  assert.deepEqual(restored, { jobs: plan, issue: '' })
  const launch = availableJobs(restored.jobs, [first, second])
  assert.deepEqual(launch, plan)
  launch.shift()
  assert.deepEqual(restored.jobs, plan)
})

test('missing and preview-only routes are retained until the route is available', () => {
  const restored = [a, mail, b, a]
  assert.deepEqual(availableJobs(restored, [second]), [mail, b])
  assert.deepEqual(availableJobs(restored, [{ ...second, previewOnly: true }]), [mail])
  assert.deepEqual(availableJobs(restored, [first, second]), [a, mail, b, a])
})

test('invalid rows do not erase valid tasks', () => {
  const raw = JSON.stringify([a, null, {}, { ...a, rounds: 0 }, { ...b, rounds: 1000 },
    { ...b, rounds: 1.2 }, { ...a, resume: 'yes' }, { ...a, plugin: 'unknown' },
    { ...a, routeId: '' }, { ...mail, category: 'unknown' }, mail])
  assert.deepEqual(parseQueue(raw), { jobs: [a, mail], issue: 'queue.damaged' })
})

test('empty reward categories normalize without truncating oversized plans', () => {
  const raw = JSON.stringify(Array(maxJobs + 1).fill({ ...a, category: '' }))
  assert.deepEqual(parseQueue(raw).jobs, Array(maxJobs + 1).fill(a))
})
