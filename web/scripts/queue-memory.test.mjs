// node --experimental-strip-types --test web/scripts/queue-memory.test.mjs
import assert from 'node:assert/strict'
import { beforeEach, test } from 'node:test'
import { availableJobs, maxJobs, readQueue, saveQueue } from '../src/queueMemory.ts'

const a = { plugin: 'patrol', routeId: 'first', rounds: 4, resume: true, category: 'daily' }
const b = { plugin: 'patrol', routeId: 'second', rounds: 999, resume: false, category: 'mail' }
const mail = { plugin: 'rewards', routeId: '', rounds: 1, resume: false, category: 'mail' }
const daily = { ...mail, category: 'daily' }
const first = { id: 'first', mapId: 'map-a', previewOnly: false }
const second = { id: 'second', mapId: 'map-b', previewOnly: false }
let db
beforeEach(() => {
  db = new Map()
  Object.defineProperty(globalThis, 'localStorage', {
    configurable: true,
    value: {
      getItem: key => db.get(key) ?? null,
      setItem: (key, value) => db.set(key, value),
      removeItem: key => db.delete(key),
    },
  })
})

test('opening a blank plan leaves storage untouched', () => {
  assert.deepEqual(readQueue(), { jobs: [], issue: '' })
  assert.equal(db.size, 0)
})

test('restores cross-map order, repeats, round counts, resume and reward type', () => {
  const plan = [b, mail, a, daily, a]
  assert.equal(saveQueue(plan).issue, '')
  assert.deepEqual(readQueue(), { jobs: plan, issue: '' })
  const launch = availableJobs(readQueue().jobs, [first, second])
  assert.deepEqual(launch, plan)
  launch.shift()
  assert.deepEqual(readQueue().jobs, plan)
})

test('reordering, deleting one occurrence and clearing supersede old data', () => {
  localStorage.setItem('appearance', 'dark')
  saveQueue([a, b, b])
  saveQueue([b, a, b])
  assert.deepEqual(readQueue().jobs, [b, a, b])
  saveQueue([b, a])
  assert.deepEqual(readQueue().jobs, [b, a])
  saveQueue([])
  assert.deepEqual(readQueue().jobs, [])
  assert.equal(localStorage.getItem('appearance'), 'dark')
})

test('missing and preview-only routes are retained until the route is available', () => {
  saveQueue([a, mail, b, a])
  const restored = readQueue().jobs
  assert.deepEqual(availableJobs(restored, [second]), [mail, b])
  assert.deepEqual(availableJobs(restored, [{ ...second, previewOnly: true }]), [mail])
  assert.deepEqual(availableJobs(restored, [first, second]), [a, mail, b, a])
  assert.deepEqual(readQueue().jobs, restored)
})

test('corrupt payloads and invalid rows do not erase valid tasks', () => {
  saveQueue([a])
  const key = db.keys().next().value
  for (const raw of ['{', 'null', '{}']) {
    db.set(key, raw)
    assert.deepEqual(readQueue(), { jobs: [], issue: 'queue.damaged' })
    assert.equal(db.get(key), raw)
  }
  db.set(key, JSON.stringify([a, null, {}, { ...a, rounds: 0 }, { ...b, rounds: 1000 },
    { ...b, rounds: 1.2 }, { ...a, resume: 'yes' }, { ...a, plugin: 'unknown' },
    { ...a, routeId: '' }, { ...mail, category: 'unknown' }, mail]))
  assert.deepEqual(readQueue(), { jobs: [a, mail], issue: 'queue.damaged' })
})

test('workshop patrols with no category restore and oversized plans are never truncated', () => {
  saveQueue(Array(maxJobs + 1).fill({ ...a, category: '' }))
  assert.deepEqual(readQueue().jobs, Array(maxJobs + 1).fill(a))
})

test('read denial and a full profile fall back to the in-memory plan and support retry', () => {
  const denied = () => { throw new Error('denied') }
  const storage = localStorage
  Object.defineProperty(globalThis, 'localStorage', { configurable: true, get: denied })
  assert.deepEqual(readQueue(), { jobs: [], issue: 'queue.readError' })
  assert.deepEqual(saveQueue([a]), { jobs: [a], issue: 'queue.writeError' })
  assert.equal(saveQueue([]).issue, 'queue.writeError')
  Object.defineProperty(globalThis, 'localStorage', { configurable: true, value: storage })
  saveQueue([a])
  const write = storage.setItem
  storage.setItem = denied
  const failed = saveQueue([b])
  assert.equal(failed.issue, 'queue.writeError')
  assert.deepEqual(readQueue().jobs, [a])
  storage.setItem = write
  assert.equal(saveQueue(failed.jobs).issue, '')
  assert.deepEqual(readQueue().jobs, [b])
})
