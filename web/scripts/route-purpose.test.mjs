import test from 'node:test'
import assert from 'node:assert/strict'
import { readdirSync, readFileSync } from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

// Lines are kept apart by purpose in one place, routesFor. A list taken from the route library and
// filtered by map alone would put farm lines back on the patrol page. routeOrder only arranges a
// list it is handed and is not a reader of the library.
const root = fileURLToPath(new URL('..', import.meta.url))
function sources(dir) {
  return readdirSync(dir, { withFileTypes: true }).flatMap(entry =>
    entry.isDirectory() ? sources(path.join(dir, entry.name)) : /\.tsx?$/.test(entry.name) ? [path.join(dir, entry.name)] : [])
}

test('nothing reads the route library by map alone', () => {
  const offenders = sources(path.join(root, 'src'))
    .filter(file => !/[\\/](routes|routeOrder)\.ts$/.test(file))
    .filter(file => /routes\.filter\(\s*(\w+)\s*=>\s*\1\.mapId === /.test(readFileSync(file, 'utf8')))
  assert.deepEqual(offenders.map(file => path.relative(root, file)), [])
})
