import test from 'node:test'
import assert from 'node:assert/strict'
import { changePointKind, fixedRadius, flightDraft, insideAtlas, newWaypoint, routesFor, validDefaults, validDraft, validVertical } from '../src/routes.ts'
import { compile, patrolResumeHint, patrolSelection, row } from '../src/workflowPlan.ts'
import { clearSelection } from '../src/map/routeOrder.ts'

test('clear removes stored checks and hides checked and previewed XYZ across maps', () => {
  const lines = [{ id: 'old' }, { id: 'xyz', spatialVersion: 1 },
    { id: 'offline', spatialVersion: 1, previewOnly: true }, { id: 'preview', spatialVersion: 1 }]
  assert.deepEqual(clearSelection(lines, ['old', 'xyz', 'offline'], ['other', 'xyz'], 'preview'),
    { checked: [], hidden: ['other', 'xyz', 'offline', 'preview'] })
})

test('legacy shiny radius is fixed after takeoff only', () => {
  const shiny = { purpose: 'farm_shiny' }
  assert.equal(fixedRadius(shiny, 0), undefined)
  assert.equal(fixedRadius(shiny, 1), 6.5)
  assert.equal(fixedRadius({ ...shiny, spatialVersion: 1 }, 1), undefined)
  assert.equal(fixedRadius({ purpose: 'patrol' }, 1), undefined)
})

test('XYZ never resumes via explicit, inherited or bound workflow settings', () => {
  const lines = [{ id: 'old', mapId: 'a' }, { id: 'xyz', spatialVersion: 1, mapId: 'b' }]
  const jobs = lines.map(s => ({ plugin: 'patrol', routeId: s.id, rounds: 1, resume: true }))
  const source = row('daily')
  const binding = { source: source.id, field: 'ok', op: 'bind', value: '' }
  const fixed = { ...row('patrol'), route: 'xyz', resume: true }
  assert.equal(patrolResumeHint(patrolSelection(fixed, lines, [])), 'patrol.xyzRestart')
  assert.equal(patrolResumeHint(patrolSelection(row('patrol'), lines, lines)), 'patrol.mixedResume')
  assert.equal(patrolResumeHint(patrolSelection({ map: 'a' }, lines, lines)), undefined)
  const rows = [source, row('patrol'), { ...fixed, bindings: { resume: binding } },
    { ...fixed, id: 'legacy', binding, target: 'resume' }]
  const result = compile({ id: 'test', name: 'test', rows }, jobs, '', lines)
  assert.deepEqual(result.jobs.slice(1).map(j => j.resume), [true, false, false, false])
  for (const step of result.workflow.groups.flatMap(g => g.steps)) {
    assert.equal(step.bindings?.resume, undefined)
    assert.notEqual(step.target, 'resume')
  }
})

test('XYZ patrol selection does not feed the ordinary farm task', () => {
  const legacy = { id: 'old' }
  const xyz = { id: 'xyz', purpose: 'patrol', spatialVersion: 1, previewOnly: false }
  const lines = [legacy, xyz]
  assert.deepEqual(routesFor(lines, 'farm'), [legacy])
  const jobs = routesFor(lines, 'patrol').map(line => ({ plugin: 'patrol', routeId: line.id, rounds: 1 }))
  const plan = { id: 'test', name: 'test', rows: [row('patrol'), row('farm')] }
  assert.deepEqual(compile(plan, jobs, '', lines).jobs.map(j => [j.plugin, j.routeId]),
    [['patrol', 'old'], ['patrol', 'xyz'], ['farm', 'old']])
})

test('XYZ touchdown requires an air stop and keeps its arrival target across kind changes', () => {
  const draft = flightDraft({ points: [] }, 'patrol')
  const stop = newWaypoint(draft, { x: 1, y: 2 }, 1, 0, 'stop')
  assert.equal(stop.calibrateGround, undefined)
  const marked = { ...stop, calibrateGround: true, dwellSeconds: 3 }
  assert.ok(validVertical(marked, 1))
  assert.ok(!validVertical(marked, 0))
  assert.ok(!validVertical({ ...marked, travel: 'ground' }, 1))
  assert.ok(!validVertical({ ...marked, kind: 'pass' }, 1))
  assert.ok(!validVertical({ ...marked, vertical: null }, 1))
  const pass = { ...marked, ...changePointKind('pass') }
  assert.ok(validVertical(pass, 1))
  assert.equal(pass.calibrateGround, undefined)
  assert.equal(pass.dwellSeconds, undefined)
  assert.deepEqual(pass.vertical, stop.vertical)
})

test('a draft can only be saved on its own atlas even when coordinates fit both maps', () => {
  const route = { mapId: 'b', name: 'import', points: [{ x: 10, y: 10 }] }
  assert.ok(!validDraft(route, 'a'))
  assert.ok(validDraft(route, 'b'))
  assert.ok(!validDraft(flightDraft(route, 'farm_shiny'), 'b'))
})

test('legacy flight additions remain stops without XYZ targets, including shiny combat stops', () => {
  for (const purpose of ['patrol', 'farm_shiny']) {
    const point = newWaypoint({ flight: true, purpose }, { x: 20, y: 10 }, 1, 0)
    assert.equal(point.kind, 'stop')
    assert.equal(point.travel, 'air')
    assert.equal(point.vertical, undefined)
  }
})

test('XYZ patrol and shiny drafts share points while task lists remain separate', () => {
  const drafts = ['patrol', 'farm_shiny'].map(purpose => flightDraft({ points: [], loop: true }, purpose))
  for (const draft of drafts) {
    const start = newWaypoint(draft, { x: 5, y: 10 }, 0, 0)
    const air = newWaypoint(draft, { x: 12, y: 13, z: 30 }, 1, 0)
    assert.equal(start.kind, 'takeoff')
    assert.equal(start.travel, 'ground')
    assert.equal(air.kind, draft.purpose === 'patrol' ? 'pass' : 'stop')
    assert.equal(air.travel, 'air')
    assert.ok(draft.previewOnly && !draft.loop && draft.spatialVersion === 1)
    assert.ok(validVertical(start, 0) && validVertical(air, 1))
    assert.ok(!validVertical({ ...air, vertical: null }, 1))
    assert.ok(validVertical({ ...air, vertical: { z: 0, tolerance: 2 } }, 1))
    assert.ok(!validVertical({ ...air, vertical: { z: 10, aboveGround: 5, tolerance: 1 } }, 1))
    assert.ok(!validVertical({ ...air, vertical: { aboveGround: 5, tolerance: 0 } }, 1))
    draft.points.push(start, air)
  }
  assert.deepEqual(drafts[0].points[1], { ...drafts[1].points[1], kind: 'pass' })
  assert.deepEqual(routesFor(drafts, 'farm_shiny'), [drafts[1]])
})

test('inserting a detour does not create combat or reuse terrain Z as a flight target', () => {
  const route = flightDraft({ points: [] }, 'farm_shiny')
  const first = newWaypoint(route, { x: 0, y: 0 }, 0, 2)
  const stop = newWaypoint(route, { x: 100, y: 100 }, 1, 2)
  route.defaults = { aboveGround: 18, radius: 4, tolerance: 2 }
  const pass = newWaypoint(route, { x: 22, y: 22, z: 99 }, 1, 2, 'pass')
  assert.equal(first.vertical, undefined)
  assert.equal(stop.vertical.aboveGround, 30)
  assert.deepEqual(pass.vertical, { aboveGround: 18, tolerance: 2 })
  assert.equal(pass.kind, 'pass')
  assert.equal(pass.z, undefined)
  assert.equal(pass.radius, 4)
  assert.ok(!validDefaults({ ...route.defaults, tolerance: 0 }))
  const atlas = { width: 200, height: 100, metersPerPixel: .5 }
  assert.ok(insideAtlas(first, atlas) && insideAtlas(pass, atlas))
  assert.ok(!insideAtlas({ x: 100, y: 0 }, atlas) && !insideAtlas({ x: 0, y: 50 }, atlas))
})
