import { useState } from 'react'
import { ImagePlus } from 'lucide-react'
import { request, useActive } from '../bridge'
import { t } from '../text'
import { Dialog, Field, notify, Numeric, useAction, validNumber } from '../ui'
import { useWorkspace } from '../workspace'

const ratioLimits = { min: 0.001, max: 100 }
const ppmLimits = { min: 0.01, max: 1000 }

export default function AtlasDialog() {
  const { home, mapDialog, showMapDialog, setAtlas } = useWorkspace()
  const [version, setVersion] = useState(home?.atlas.version || '')
  const [meters, setMeters] = useState(home?.atlas.metersPerPixel ?? 0)
  const { busy, run } = useAction()
  const active = useActive()
  const close = () => showMapDialog(undefined)
  const choosing = mapDialog === 'import'
  const mapId = home?.atlas.id || ''
  const mapKey = 'atlas.' + mapId
  const mapName = t(mapKey) === mapKey ? mapId : t(mapKey)
  const pxPerMeter = meters > 0 ? Number((1 / meters).toFixed(4)) : 0
  function apply() {
    return run(async () => {
      const atlas = await request(choosing ? 'chooseMap' : 'calibrate', {
        version: version.trim(), metersPerPixel: meters,
      })
      if (!atlas) return
      setAtlas(atlas)
      close()
      notify(t('atlas.done'))
    })
  }
  return <Dialog title={t(choosing ? 'atlas.import' : 'atlas.calibrate') + ' · ' + mapName} close={close} busy={busy} footer={<>
    <button className="button" onClick={close} disabled={busy}>{t('common.cancel')}</button>
    <button className="button primary" onClick={apply} disabled={!home || busy || active || !version.trim() || !validNumber(meters, ratioLimits)}>
      {choosing && <ImagePlus size={16} />}{t(choosing ? 'atlas.pick' : 'common.apply')}
    </button>
  </>}>
    {active && <div className="warning">{t('settings.running')}</div>}
    {choosing && <p>{t('atlas.about')}</p>}
    <div className="three">
      <Field label={t('atlas.version')}><input maxLength={64} value={version} onChange={e => setVersion(e.target.value)} /></Field>
      <Field label={t('atlas.ratio')}><Numeric value={meters} {...ratioLimits} onChange={setMeters} /></Field>
      <Field label={t('atlas.pxPerMeter')}><Numeric value={pxPerMeter} {...ppmLimits}
        onChange={ppm => ppm > 0 && setMeters(Number((1 / ppm).toFixed(6)))} /></Field>
    </div>
    <p>{t('atlas.hint')}</p>
    {home?.atlas.hasImage && <small>{t('atlas.before')}</small>}
  </Dialog>
}
