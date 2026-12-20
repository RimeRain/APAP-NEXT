import test from 'node:test'
import assert from 'node:assert/strict'
import { flightDraft, newWaypoint, routesFor, validVertical } from '../src/routes.ts'

test('XYZ patrol and shiny drafts share points while task lists remain separate', () => {
  const drafts = ['patrol', 'farm_shiny'].map(purpose => flightDraft({ points: [], loop: true }, purpose))
  for (const draft of drafts) {
    const start = newWaypoint(draft, { x: 5, y: 10 }, 0, 0)
    const air = newWaypoint(draft, { x: 12, y: 13, z: 30 }, 1, 0)
    assert.equal(start.kind, 'takeoff')
    assert.equal(start.travel, 'ground')
    assert.equal(air.kind, 'pass')
    assert.equal(air.travel, 'air')
    assert.ok(draft.previewOnly && !draft.loop && draft.spatialVersion === 1)
    assert.ok(validVertical(start, 0) && !validVertical(air, 1))
    assert.ok(validVertical({ ...air, vertical: { z: 0, tolerance: 2 } }, 1))
    assert.ok(!validVertical({ ...air, vertical: { z: 10, aboveGround: 5, tolerance: 1 } }, 1))
    assert.ok(!validVertical({ ...air, vertical: { aboveGround: 5, tolerance: 0 } }, 1))
    draft.points.push(start, air)
  }
  assert.deepEqual(drafts[0].points, drafts[1].points)
  assert.deepEqual(routesFor(drafts, 'farm_shiny'), [drafts[1]])
})
