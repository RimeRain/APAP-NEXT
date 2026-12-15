import { existsSync, readFileSync, readdirSync, writeFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

const root = fileURLToPath(new URL('../', import.meta.url))
const lock = JSON.parse(readFileSync(resolve(root, 'package-lock.json'), 'utf8'))
const accepted = new Set(['MIT', 'ISC', '0BSD', 'Apache-2.0', 'BSD-2-Clause', 'BSD-3-Clause'])
const runtimeCredits = {
  leaflet: 'Volodymyr Agafonkin, CloudMade',
  'lucide-react': 'Lucide Icons and Contributors · Feather icons by Cole Bemis (MIT)',
  react: 'Meta Platforms, Inc. and affiliates',
  'react-dom': 'Meta Platforms, Inc. and affiliates',
  scheduler: 'Meta Platforms, Inc. and affiliates',
}
const shipped = [], tools = [], groups = new Map()
for (const [path, entry] of Object.entries(lock.packages).sort()) {
  if (!path) continue
  const name = path.split('node_modules/').at(-1)
  if (!accepted.has(entry.license)) throw new Error(name + ' · ' + entry.license)
  const directory = resolve(root, path)
  const reference = name + '@' + entry.version
  const label = reference + ' · ' + entry.license
  if (!existsSync(directory) && entry.optional) {
    tools.push(label + ' · optional, not installed')
    continue
  }
  const pkg = JSON.parse(readFileSync(resolve(directory, 'package.json'), 'utf8'))
  if (pkg.version !== entry.version || pkg.name !== name || pkg.license !== entry.license) {
    throw new Error('package-lock.json ≠ ' + reference)
  }
  const author = typeof pkg.author === 'string' ? pkg.author.split(/[<(]/)[0].trim() : pkg.author?.name
  const identity = author ? label + ' · ' + author : label
  if (!entry.dev && !entry.devOptional) shipped.push(runtimeCredits[name] ? label + ' · ' + runtimeCredits[name] : identity)
  else tools.push(identity)
  const licenses = readdirSync(directory).filter(file => /^(licen[cs]e|notice|copying)(\..*)?$/i.test(file))
  if (!entry.dev && !entry.devOptional && !licenses.length) throw new Error('LICENSE · ' + reference)
  for (const file of licenses) {
    const source = readFileSync(resolve(directory, file), 'utf8').replaceAll('\r\n', '\n').trim()
    if (!groups.has(source)) groups.set(source, new Set())
    groups.get(source).add(reference)
  }
}
const sections = [...groups].map(([text, names]) => [...names].join(', ') + '\n\n' + text)
const body = [
  'APAP NEXT · web · Third-party notices',
  'Runtime libraries\n' + shipped.join('\n'),
  'Development dependencies, type definitions and optional binaries\n' + tools.join('\n'),
  ...sections,
].join('\n\n' + '─'.repeat(64) + '\n\n')
writeFileSync(resolve(root, 'dist/third-party.txt'), body + '\n')
console.log('third-party.txt · ' + shipped.length + ' runtime · ' + tools.length + ' build/optional · ' + groups.size + ' unique texts')
