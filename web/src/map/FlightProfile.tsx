import { useMemo, useState } from 'react'
import { newWaypoint, validDefaults } from '../routes'
import { metric, t } from '../text'
import { useWorkspace } from '../workspace'
import { useRelief } from './TerrainMap'
import { heightAt } from './relief'
import { clearanceAt, liftProfile, sampleProfile } from './profileMath'
import type { Editor } from './useEditor'
import './flightProfile.css'

export function FlightProfile({ ed }: { ed: Editor }) {
  const { home } = useWorkspace()
  const terrain = useRelief()
  const [input, setInput] = useState('10')
  const route = ed.route
  const relief = route?.mapId === home?.atlas.id && route?.mapVersion === home?.atlas.version ? terrain : undefined
  const points = route?.spatialVersion === 1 && route.flight ? route.points : undefined
  const profile = useMemo(() => points && sampleProfile(points, relief?.elevation, p => heightAt(p, relief)), [points, relief])
  if (!route || !points || points.length < 2) return null
  if (!profile) return <small>{t('profile.limit')}</small>

  const { samples, nodes } = profile
  const clearance = input === '' ? NaN : Number(input)
  const valid = clearance >= 0 && clearance <= 5000
  const locked = !!ed.sketch || ed.busy
  const edit = valid && relief && ed.invalidPoint < 0 && validDefaults(route.defaults) ? liftProfile(route, profile, clearance, newWaypoint) : undefined
  const heights = samples.flatMap(s => [s.flight, s.ground]).filter((z): z is number => z != null)
  const low = Math.min(...heights), high = Math.max(...heights)
  const distance = samples.at(-1)!.distance
  const x = (i: number) => 300 * (distance ? samples[i].distance / distance : i / (samples.length - 1))
  const y = (z: number) => high === low ? 40 : 74 - 68 * (z - low) / (high - low)
  function line(key: 'flight' | 'ground') {
    return samples.map((s, i) => s[key] == null ? '' :
      `${samples[i - 1]?.[key] == null ? 'M' : 'L'}${x(i)},${y(s[key])}`).join(' ')
  }
  let risk = '', missing = '', minimum = Infinity
  samples.forEach((s, i) => {
    const gap = clearanceAt(s)
    if (gap != null) minimum = Math.min(minimum, gap)
    if (!i) return
    const prev = clearanceAt(samples[i - 1])
    const mark = `M${x(i - 1)},80H${x(i)} `
    if (gap == null || prev == null) missing += mark
    if (valid && Math.min(gap ?? Infinity, prev ?? Infinity) < clearance - 1e-8) risk += mark
  })
  const current = nodes[ed.index]
  return <div className="flight-profile">
    <div><strong>{t('profile.title')}</strong><span>{metric(distance)}</span>
      {minimum !== Infinity && <span>{t('profile.minimum', { value: metric(minimum) })}</span>}</div>
    <button type="button" disabled={locked} title={t('profile.locate')} aria-label={t('profile.locate')}
      onClick={e => {
        const box = e.currentTarget.getBoundingClientRect()
        const at = e.detail ? 300 * (e.clientX - box.left) / box.width : x(current ?? 0)
        ed.select(nodes.reduce((best, n, i) => Math.abs(x(n) - at) < Math.abs(x(nodes[best]) - at) ? i : best, 0))
      }}>
      <svg viewBox="0 0 300 84" preserveAspectRatio="none" aria-hidden="true">
        <path className="fp-ground" d={line('ground')} />
        <path className="fp-flight" d={line('flight')} />
        <path className="fp-missing" d={missing} />
        <path className="fp-risk" d={risk} />
        {current != null && <path className="fp-current" d={`M${x(current)},0V76`} />}
        {nodes.map((n, i) => {
          const z = samples[n].flight
          return z == null ? null : <circle key={n} className="fp-flight" cx={x(n)} cy={y(z)} r={i === ed.index ? 4 : 2} />
        })}
      </svg>
    </button>
    <div><span className="fp-ground">{t('profile.ground')}</span><span className="fp-flight">{t('profile.flight')}</span>
      {risk && <span className="fp-risk">{t('profile.risk')}</span>}
      {missing && <span className="fp-missing">{t('profile.missing')}</span>}</div>
    {!points[0].vertical && <small>{t('profile.takeoff')}</small>}
    <div><label>{t('profile.clearance')} <input type="number" min={0} max={5000} step="any" value={input}
      aria-invalid={!valid} onChange={e => setInput(e.target.value)} /></label>
      <button type="button" className="button compact" disabled={locked || !edit || !(edit.raised || edit.inserted) || edit.points.length > 2049}
        onClick={() => edit && ed.commit({ ...route, points: edit.points }, edit.indices[ed.index])}>
        {t('profile.apply', { raised: edit?.raised ?? 0, inserted: edit?.inserted ?? 0 })}</button></div>
    {edit && edit.points.length > 2049 && <small>{t('profile.limit')}</small>}
  </div>
}
