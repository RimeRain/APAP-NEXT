import assert from 'node:assert/strict'
import { test } from 'node:test'
import { patrolTotal } from '../src/map/patrolTime.ts'

const selected = [{ id: 'valley' }, { id: 'city' }]
const estimates = { valley: { durationMs: 10000, samples: 2 }, city: { durationMs: 20000, samples: 0 } }

test('includes every map and round, and distinguishes approximate totals', () => {
  assert.deepEqual(patrolTotal(selected, 3, estimates), { durationMs: 90000, rough: 1 })
  assert.deepEqual(patrolTotal(selected.slice(0, 1), 2, estimates), { durationMs: 20000, rough: 0 })
  assert.deepEqual(patrolTotal([], 1, estimates), { durationMs: 0, rough: 0 })
})

test('never presents a partial total as the full duration', () => {
  assert.equal(patrolTotal(selected, 2, { valley: estimates.valley }), undefined)
  assert.equal(patrolTotal(selected, 1, { ...estimates, city: { durationMs: 0, samples: 0 } }), undefined)
  for (const rounds of [0, 1.5, 1000]) assert.equal(patrolTotal(selected, rounds, estimates), undefined)
  assert.equal(patrolTotal(Array(257).fill(selected[0]), 1, estimates), undefined)
})
