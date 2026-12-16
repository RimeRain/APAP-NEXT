// node --experimental-strip-types --test web/scripts/route-sketch.test.mjs
import assert from 'node:assert/strict'
import { test } from 'node:test'
import { sketchBox, sketchPath, sketchPosition, sketchWidth, sketchHeight } from '../src/routeSketch.ts'

const a = { x: 725, y: 1810 }, b = { x: 730, y: 1730 }, c = { x: 1112, y: 1516 }
const route = { points: [a, b], loop: false }
const plan = { legs: [{ from: 0, to: 1, path: [a, c, b], gap: false }] }

test('world coordinates follow the same top-left origin and metre scale as the selected atlas', () => {
  const view = sketchBox(route, plan)
  for (const p of [a, b, c]) {
    const { x, y } = view.project(p)
    assert.ok(x >= 24 && x <= sketchWidth - 24 && y >= 24 && y <= sketchHeight - 24)
    assert.ok(Math.abs(x - (view.left + p.x / .25 * view.scale * .25)) < 1e-6)
    assert.ok(Math.abs(y - (view.top + p.y / .3 * view.scale * .3)) < 1e-6)
  }
  assert.ok(view.project(a).y > view.project(b).y)
  assert.deepEqual(sketchPath(route, plan)[0].points, [a, c, b])
})
test('a single waypoint is centered with bounded zoom', () => {
  const view = sketchBox({ points: [a] })
  assert.deepEqual(view.project(a), { x: sketchWidth / 2, y: sketchHeight / 2 })
  assert.ok(view.scale > 0 && view.scale <= 3)
})
test('missing paths and loop fallbacks are visibly different from computed paths', () => {
  assert.deepEqual(sketchPath(route, { legs: [{ from: 0, to: 1, path: [], gap: true }] }),
    [{ points: [a, b], gap: true }])
  assert.deepEqual(sketchPath({ ...route, loop: true }), [{ points: [a, b, a], gap: true }])
  assert.deepEqual(route.points, [a, b])
})
test('preview prefers the other column and clamps against the viewport', () => {
  const left = sketchPosition({ left: 35, right: 622, top: 2, bottom: 50 }, 376, 296, 1280, 720)
  assert.ok(left.left > 622 && left.top === 12)
  const right = sketchPosition({ left: 825, right: 1244, top: 652, bottom: 706 }, 376, 296, 1280, 720)
  assert.ok(right.left + 376 < 825 && right.top + 296 <= 708)
  const narrow = sketchPosition({ left: 22, right: 455, top: 80, bottom: 109 }, 376, 296, 460, 650)
  assert.ok(narrow.left + 376 <= 448 && narrow.top > 109)
})
