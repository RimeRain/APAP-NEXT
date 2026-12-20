import { useMemo, useState } from 'react'
import { newWaypoint, validDefaults } from '../routes'
import { metric, t } from '../text'
import { useRouteRelief } from './TerrainMap'
import { verticalHeight } from './relief'
import { liftProfile, profilePlot, sampleProfile } from './profileMath'
import type { Editor } from './useEditor'
import './flightProfile.css'

export function FlightProfile({ ed }: { ed: Editor }) {
  const ready = (ed.route?.points.length ?? 0) >= 2
  const [open, setOpen] = useState(ready)
  const [input, setInput] = useState('10')
  return <section className="profile-dock">
    <button type="button" className="link" disabled={!ready} aria-expanded={open && ready} onClick={() => setOpen(!open)}>
      {t(!ready ? 'profile.needPoints' : open ? 'profile.hide' : 'profile.show')}
    </button>
    {open && ready && <ProfileChart ed={ed} input={input} setInput={setInput}/>}
  </section>
}

function ProfileChart({ ed, input, setInput }: { ed: Editor; input: string; setInput: (value: string) => void }) {
  const route = ed.route
  const relief = useRouteRelief(route)
  const points = route?.spatialVersion === 1 && route.flight ? route.points : undefined
  const profile = useMemo(() => points && sampleProfile(points, relief?.elevation, verticalHeight), [points, relief])
  const plot = useMemo(() => profile && profilePlot(profile), [profile])
  const clearance = input === '' ? NaN : Number(input)
  const valid = clearance >= 0 && clearance <= 5000
  const risk = useMemo(() => valid && plot?.risk(clearance), [plot, valid, clearance])
  const edit = useMemo(() => route && profile && valid && relief && ed.invalidPoint < 0 && validDefaults(route.defaults)
    ? liftProfile(route, profile, clearance, newWaypoint) : undefined, [route, profile, valid, relief, ed.invalidPoint, clearance])
  if (!route || !points || points.length < 2) return null
  if (!profile || !plot) return <small>{t('profile.limit')}</small>

  const { nodes } = profile
  const { distance, minimum, missing, xs } = plot
  const locked = !!ed.sketch || ed.busy
  const current = nodes[ed.index]
  return <div className="flight-profile">
    <div><strong>{t('profile.title')}</strong><span>{metric(distance)}</span>
      {minimum !== Infinity && <span>{t('profile.minimum', { value: metric(minimum) })}</span>}
      <span className="fp-ground">{t('profile.ground')}</span><span className="fp-flight">{t('profile.flight')}</span>
      {risk && <span className="fp-risk">{t('profile.risk')}</span>}
      {missing && <span className="fp-missing">{t('profile.missing')}</span>}</div>
    <button type="button" disabled={locked} title={t('profile.locate')} aria-label={t('profile.locate')}
      onClick={e => {
        const box = e.currentTarget.getBoundingClientRect()
        ed.select(plot.nearest(e.detail ? 1000 * (e.clientX - box.left) / box.width : xs[current] ?? 0, ed.index))
      }}>
      <svg viewBox="0 0 1000 100" preserveAspectRatio="none" aria-hidden="true">
        <path className="fp-ground" d={plot.ground} />
        <path className="fp-flight" d={plot.flight} />
        <path className="fp-flight fp-dots" d={plot.markers} />
        <path className="fp-missing" d={missing} />
        {risk && <path className="fp-risk" d={risk} />}
        {current != null && <path className="fp-current" d={`M${xs[current]},0V90`} />}
        {plot.dots[ed.index] && <path className="fp-selected" d={plot.dots[ed.index]} />}
      </svg>
    </button>
    <div className="fp-actions"><label>{t('profile.clearance')} <input type="number" min={0} max={5000} step="any" value={input}
      aria-invalid={!valid} onChange={e => setInput(e.target.value)} /></label>
      <button type="button" className="button compact" disabled={locked || !edit || !(edit.raised || edit.inserted) || edit.points.length > 2049}
        onClick={() => edit && ed.commit({ ...route, points: edit.points }, edit.indices[ed.index])}>
        {t('profile.apply', { raised: edit?.raised ?? 0, inserted: edit?.inserted ?? 0 })}</button>
      {!points[0].vertical && <small>{t('profile.takeoff')}</small>}
      {edit && edit.points.length > 2049 && <small>{t('profile.limit')}</small>}
    </div>
  </div>
}
