import { useEffect, useState } from 'react'
import { api } from './api'
import { useT, useUiPreferences } from './uiPreferences'
import type { ModelKind } from './modelKinds'
import type { PopularModel, PopularModels } from './types'

/** Kinds with an engine that can load repositories from the Hub. */
export const RANKED_KINDS: ModelKind[] = ['OpenAi', 'ImageGeneration', 'SpeechSynthesis', 'MusicGeneration', 'AudioTranscription', 'Embedding']

/** The most downloaded repositories of one kind that can be installed, and the popular ones that cannot, with why. */
export default function PopularModelsPanel({ kind, canInstall, onInstall }: {
  kind: ModelKind
  canInstall: boolean
  onInstall: (model: PopularModel) => void
}) {
  const t = useT()
  const { locale } = useUiPreferences()
  const [result, setResult] = useState<PopularModels | null>(null)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    let live = true
    setResult(null); setError(null)
    api.popularHuggingFaceModels(kind)
      .then(next => { if (live) setResult(next) })
      .catch(reason => { if (live) setError(reason instanceof Error ? reason.message : String(reason)) })
    return () => { live = false }
  }, [kind])

  const identity = (model: PopularModel) => <td>
    <strong>{model.id}</strong>
    <div className="muted">{model.license ?? t('hf.licenseUnknown')}{model.gated ? ' · ' + t('popular.gated') : ''}</div>
    <a href={model.url} target="_blank" rel="noreferrer">{t('hf.modelCard')}</a>
  </td>
  const downloads = (model: PopularModel) => <td>{model.downloads.toLocaleString(locale)}
    <div className="muted">{model.likes.toLocaleString(locale)} {t('hf.likes')}</div></td>

  return <section className="panel" aria-label={t('popular.title')}>
    <div className="panelTitle"><div>
      <h2>{t('popular.title')}</h2>
      <span>{t(kind === 'MusicGeneration' ? 'popular.subtitleMusic' : 'popular.subtitle')}</span>
    </div></div>
    {error && <div className="error" role="alert">{error}</div>}
    {!error && !result && <p className="muted" role="status">{t('hf.loading')}</p>}
    {result && <>
      {result.installable.length === 0 ? <p className="muted">{t('popular.empty')}</p> : <div className="tableScroll"><table>
        <thead><tr><th>#</th><th>{t('hf.model')}</th><th>{t('popular.downloads')}</th><th>{t('popular.engine')}</th><th>{t('hf.action')}</th></tr></thead>
        <tbody>{result.installable.map((model, index) => <tr key={model.id}>
          <td>{index + 1}</td>
          {identity(model)}
          {downloads(model)}
          <td><code>{model.runtime}</code>{model.catalogModelId && <div className="muted">{t('popular.curated')}</div>}</td>
          <td><button type="button" disabled={!canInstall} aria-label={t('catalog.install') + ' ' + model.id}
            onClick={() => onInstall(model)}>{t('catalog.install')}</button></td>
        </tr>)}</tbody>
      </table></div>}
      {result.other.length > 0 && <details className="notice" open={kind === 'MusicGeneration'}>
        <summary><strong>{t('popular.other')}</strong> ({result.other.length})</summary>
        <div className="tableScroll"><table>
          <thead><tr><th>{t('hf.model')}</th><th>{t('popular.downloads')}</th><th>{t('popular.why')}</th></tr></thead>
          <tbody>{result.other.map(model => <tr key={model.id}>
            {identity(model)}
            {downloads(model)}
            <td>{t(`popular.reason.${model.reason ?? 'no_engine'}`)}</td>
          </tr>)}</tbody>
        </table></div>
      </details>}
    </>}
  </section>
}
