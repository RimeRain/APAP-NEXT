import test from 'node:test'
import assert from 'node:assert/strict'
import { appendJobs, compile, defaultFarmLoop, farmJobLoop, farmJobs, fromJob, readChecked, readFarmLoop, row, valid } from '../src/workflowPlan.ts'
import { parseQueue } from '../src/queueMemory.ts'
import { EARLY_ENGAGE_RADIUS_M, FIGHT_LEASH_M } from '../src/farmShinyRange.ts'
import { readFileSync } from 'node:fs'

const plan = (...rows) => ({ id: 'plan', name: 'test', rows })
const lines = [
  { id: 'a1', name: 'A1', mapId: 'sprout-valley', mapVersion: '1', revision: 'r', source: 'local', pointCount: 3, flight: true, previewOnly: false, manualStart: false, purpose: 'farm_shiny' },
  { id: 'a2', name: 'A2', mapId: 'sprout-valley', mapVersion: '1', revision: 'r', source: 'local', pointCount: 3, flight: true, previewOnly: false, manualStart: false, purpose: 'farm_shiny' },
  { id: 'b1', name: 'B1', mapId: 'felis', mapVersion: '1', revision: 'r', source: 'local', pointCount: 3, flight: true, previewOnly: false, manualStart: false, purpose: 'farm_shiny' },
  { id: 'x', name: 'preview', mapId: 'sprout-valley', mapVersion: '1', revision: 'r', source: 'local', pointCount: 3, flight: true, previewOnly: true, manualStart: false, purpose: 'farm_shiny' },
]
const farm = { lines, loop: { rounds: 3, multi: true, cooldownMin: 10 } }

test('the farm batch is the checked lines of its page, one batch per map', () => {
  const jobs = farmJobs(lines, farm.loop)
  assert.deepEqual(jobs.map(job => [job.lines, job.rounds, job.intervalSec]), [[['a1', 'a2'], 3, 600], [['b1'], 3, 600]])
  assert.ok(jobs.every(job => job.plugin === 'farm_shiny' && job.routeId === ''))
  assert.deepEqual(farmJobs(lines, farm.loop, 'felis').map(job => job.lines), [['b1']])
  assert.deepEqual(farmJobs([], farm.loop), [])
})

test('zero rounds runs the batch without an end on its own and cannot sit in a workflow step', () => {
  const unbounded = { rounds: 0, multi: false, cooldownMin: 10 }
  assert.deepEqual(farmJobs(lines, unbounded).map(job => job.rounds), [0, 0])
  assert.deepEqual(parseQueue(JSON.stringify([{ ...farmJobs(lines, unbounded)[0], intervalSec: 600 }])).jobs,
    [{ ...farmJobs(lines, unbounded)[0], intervalSec: 600 }])
  assert.throws(() => compile(plan(row('farm_shiny')), [], '', [], { lines, loop: unbounded }), /wf.farmShinyUnbounded/)
  const workflow = compile(plan({ ...row('farm_shiny'), loopSource: 'workflow' }), [], '', [], { lines, loop: unbounded }).jobs
  assert.ok(workflow.every(job => job.rounds === 1))
})

test('the loop comes from the settings of the batch or, when the row says so, from the workflow', () => {
  assert.deepEqual(farmJobLoop(farm.loop, 'task'), { rounds: 3, intervalSec: 600 })
  assert.deepEqual(farmJobLoop({ ...farm.loop, multi: false }, 'task'), { rounds: 3, intervalSec: 0 })
  assert.deepEqual(farmJobLoop(farm.loop, 'workflow'), { rounds: 1, intervalSec: 0 })
})

test('a farm batch row in a workflow uses the settings of its page by default and the workflow when told to', () => {
  const jobs = compile(plan(row('farm_shiny')), [], '', [], farm).jobs
  assert.equal(jobs.length, 2)
  assert.ok(jobs.every(job => job.plugin === 'farm_shiny' && job.rounds === 3 && job.intervalSec === 600))
  const workflow = compile(plan({ ...row('farm_shiny'), loopSource: 'workflow' }), [], '', [], farm).jobs
  assert.ok(workflow.every(job => job.rounds === 1 && job.intervalSec === undefined))
  assert.throws(() => compile(plan(row('farm_shiny')), [], '', [], { lines: [], loop: defaultFarmLoop }), /wf.noFarmShinyLines/)
  assert.throws(() => compile(plan({ ...row('farm_shiny'), map: 'felis' }), [], '', [], { lines: lines.slice(0, 2), loop: defaultFarmLoop }), /wf.noFarmShinyLines/)
  // Only the lines of the map the row names are taken.
  assert.deepEqual(compile(plan({ ...row('farm_shiny'), map: 'felis' }), [], '', [], farm).jobs.map(job => job.lines), [['b1']])
})

test('the loop source is kept with a saved plan and a plan without it stays valid', () => {
  const saved = { ...row('loop'), body: [{ ...row('farm_shiny'), loopSource: 'workflow' }] }
  assert.ok(valid({ plans: [plan(saved)], selected: 'plan' }))
  assert.ok(valid({ plans: [plan({ ...row('farm_shiny'), loopSource: 'task' })], selected: 'plan' }))
  assert.equal(valid({ plans: [plan({ ...row('farm_shiny'), loopSource: 'elsewhere' })], selected: 'plan' }), false)
  assert.equal(fromJob({ plugin: 'farm_shiny', routeId: '', lines: ['a1'], rounds: 2, intervalSec: 600, resume: false, category: 'daily' }).loopSource, 'task')
})

test('the farm batch survives the saved queue', () => {
  const job = farmJobs(lines, farm.loop)[0]
  assert.deepEqual(parseQueue(JSON.stringify([job])).jobs, [job])
  assert.deepEqual(parseQueue(JSON.stringify([{ ...job, lines: [] }])).jobs, [])
  assert.deepEqual(parseQueue(JSON.stringify([{ ...job, intervalSec: -1 }])).jobs, [])
})

test('the settings of the batch fall back to their defaults when the stored ones are unusable', () => {
  assert.deepEqual(readFarmLoop(null), defaultFarmLoop)
  assert.deepEqual(readFarmLoop('{"rounds":-1,"multi":"yes","cooldownMin":5000}'), defaultFarmLoop)
  assert.deepEqual(readFarmLoop('{"rounds":4,"multi":true,"cooldownMin":12.5}'), { rounds: 4, multi: true, cooldownMin: 12.5 })
  // Zero rounds is unbounded and survives.
  assert.deepEqual(readFarmLoop('{"rounds":0,"multi":true,"cooldownMin":12}'), { rounds: 0, multi: true, cooldownMin: 12 })
  assert.deepEqual(readChecked('["a","a","b"]'), ['a', 'b'])
  assert.deepEqual(readChecked('{broken'), [])
  assert.deepEqual(readChecked('[1]'), [])
})

test('the ranges drawn on the map are the ones the engine works with', () => {
  const engine = readFileSync(new URL('../../src/Games/AzurPromilia/Farm/FarmMath.cs', import.meta.url), 'utf8')
  const engage = engine.match(/EarlyEngageRadiusM = (\d+)/)
  const leash = engine.match(/MaxLeashM = (\d+)/)
  assert.ok(engage && leash, 'the engine settings name both ranges')
  assert.equal(EARLY_ENGAGE_RADIUS_M, Number(engage[1]))
  assert.equal(FIGHT_LEASH_M, Number(leash[1]))
})

test('adding multiple maps to a workflow expands the checked lines exactly once', () => {
  const data = appendJobs({ selected: 'plan', plans: [plan()] }, farmJobs(lines, farm.loop))
  assert.equal(data.plans[0].rows.length, 1)
  assert.deepEqual(compile(data.plans[0], [], '', [], farm).jobs.map(j => j.lines), [['a1', 'a2'], ['b1']])
  const job = farmJobs(lines, farm.loop)[0]
  for (const invalid of [{ rounds: -1 }, { rounds: 1.5 }, { rounds: 1000 }, { lines: ['a1', 'a1'] }])
    assert.deepEqual(parseQueue(JSON.stringify([{ ...job, ...invalid }])).jobs, [])
})
