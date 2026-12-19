import test from 'node:test'
import assert from 'node:assert/strict'
import { shinyLines } from '../src/map/shinyLines.ts'

test('shiny map combines checked and found routes without leaking patrol, false alarms or other maps', () => {
  const routes = ['selected', 'found', 'hidden', 'patrol', 'false', 'unused', 'other'].map(id =>
    ({ id, mapId: id === 'other' ? 'b' : 'a' }))
  const find = { scope: 'farm_shiny', kind: 'found', line: 'found', state: '' }
  const rows = shinyLines(routes, [routes[0], routes[2], routes[6]], ['hidden'], 'a', [
    find, { ...find, state: 'caught' }, { ...find, line: 'patrol', scope: 'patrol' },
    { ...find, line: 'false', state: 'false' }, { ...find, line: 'other' }, { ...find, line: 'hidden' },
  ])
  assert.deepEqual(rows.map(({ line, events }) => [line.id, events.length]), [['selected', 0], ['found', 1]])
  const caught = { ...find, state: 'caught' }
  assert.deepEqual(shinyLines(routes, [routes[1]], [], 'a', [caught]), [{ line: routes[1], events: [] }])
  assert.deepEqual(shinyLines(routes, [], [], 'a', [caught]), [])
  assert.deepEqual(shinyLines(routes, [], [], 'a', []), [])
})
