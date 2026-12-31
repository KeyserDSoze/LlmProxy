import { useCallback, useEffect, useState } from 'react'
import { api } from './api'
import { kindInfo, surfaceOf, urlForModelKind } from './modelKinds'
import { AdminLink } from './UiPrimitives'
import ServerWorkloads from './ServerWorkloads'
import { useT } from './uiPreferences'
import type { TranslationKey } from './uiPreferences'
import type { FleetAdvice, FleetModel, FleetNode, FleetOverview, FleetPool, FleetSegment } from './types'

const REFRESH_MS = 30_000
const modelColors = 6

const gib = (value?: number | null) => value === null || value === undefined ? '—' : value.toFixed(1) + ' GiB'

function fill(template: string, values: Record<string, string>) {
  return template.replace(/\{(\w+)\}/g, (_, key: string) => values[key] ?? '—')
}

function installedUrl(nodeId: string, surface?: string | null) {
  return urlForModelKind(surfaceOf(surface), 'installed') + '&node=' + encodeURIComponent(nodeId)
}

/** One page answering, per server: what is running, what holds the memory, and what could be freed. */
export default function RunningOverview({ canWrite = false }: { canWrite?: boolean }) {
  const t = useT()
  const [overview, setOverview] = useState<FleetOverview | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [loading, setLoading] = useState(true)

  const load = useCallback(async () => {
    setLoading(true)
    try {
      setOverview(await api.fleetOverview())
      setError(null)
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason))
    } finally {
      setLoading(false)
    }
  }, [])

  useEffect(() => {
    void load()
    const timer = window.setInterval(() => { if (!document.hidden) void load() }, REFRESH_MS)
    return () => window.clearInterval(timer)
  }, [load])

  return <div className="stack compactPage">
    <div className="workspaceSummary" role="group" aria-label={t('running.summary')}>
      {overview && <span className="muted">{t('running.observed')} {new Date(overview.observedAtUtc).toLocaleTimeString()}</span>}
      <span className="workspaceSummarySpacer" />
      <button className="secondary" disabled={loading} onClick={() => void load()}>
        {loading ? t('running.loading') : t('running.refresh')}</button>
    </div>
    {error && <div className="error" role="alert">{error}</div>}
    {overview && overview.nodes.length === 0 && <section className="panel emptyState">
      <strong>{t('running.noServers')}</strong>
      <AdminLink className="buttonLink secondary" href="/admin/infrastructure?section=fleet">{t('nav.infrastructure')} →</AdminLink>
    </section>}
    {overview?.nodes.map(node => <ServerCard key={node.id} node={node} canWrite={canWrite} readAt={overview.observedAtUtc} />)}
  </div>
}

function ServerCard({ node, canWrite, readAt }: { node: FleetNode; canWrite: boolean; readAt: string }) {
  const t = useT()
  const active = node.models.filter(model => model.active)
  const inactive = node.models.filter(model => !model.active)
  const names = node.pools[0]?.segments.filter(segment => segment.kind === 'model').map(segment => segment.label) ?? []
  const tone = !node.managed ? 'pill-neutral' : node.agentOnline ? 'pill-success' : 'pill-danger'
  return <section className="panel runningServer" aria-label={node.name}>
    <div className="panelTitle">
      <div>
        <h2>{node.name}</h2>
        <span>{[node.accelerator, node.agentVersion && 'Agent ' + node.agentVersion].filter(Boolean).join(' · ')}</span>
      </div>
      <span className={'pill ' + tone}><i aria-hidden="true" />
        {t(!node.managed ? 'running.noAgent' : node.agentOnline ? 'running.online' : 'running.offline')}</span>
    </div>
    {node.error && <div className="notice runningInset" role="status">{node.error}</div>}
    {node.pools.map(pool => <MemoryBar key={pool.kind} pool={pool} names={names} />)}
    {node.pools.length > 0 && <p className="runningFacts">
      {t('running.headroom')} <strong>{gib(node.headroomGiB)}</strong>
      {node.diskFreeGiB != null && <> · {t('running.disk')} <strong>{gib(node.diskFreeGiB)}</strong></>}
    </p>}

    {node.advice.length > 0 && <div className="runningSection">
      <h3>{t('running.advice')}</h3>
      <ul className="runningAdvice">{node.advice.map((item, index) =>
        <Advice key={item.code + (item.model ?? '') + index} node={node} item={item} />)}</ul>
    </div>}

    <div className="runningSection">
      <h3>{t('running.models')} ({active.length})</h3>
      {active.length === 0 ? <p className="muted">{t('running.noModels')}</p> : <div className="tableScroll"><table>
        <thead><tr>
          <th>{t('running.model')}</th><th>{t('running.memory')}</th><th>{t('running.reservedBy')}</th>
          <th>{t('running.state')}</th><th>{t('running.usage')}</th><th>{t('catalog.actions')}</th>
        </tr></thead>
        <tbody>{active.map(model => <ModelRow key={model.deploymentId ?? model.installationId} node={node} model={model} />)}</tbody>
      </table></div>}
    </div>

    {node.managed && node.agentOnline
      ? <ServerWorkloads nodeId={node.id} nodeName={node.name} canWrite={canWrite} readAt={readAt} fallback={<OtherMemory node={node} />} />
      : <OtherMemory node={node} />}

    {inactive.length > 0 && <details className="runningSection">
      <summary>{t('running.inactive')} ({inactive.length})</summary>
      <ul className="runningInactive">{inactive.map(model => <li key={model.deploymentId ?? model.installationId}>
        <strong>{model.name}</strong> <span className="muted">{t(kindInfo(surfaceOf(model.surface)).label)} · {model.status}</span>
        {model.installationId && <AdminLink href={installedUrl(node.id, model.surface)}>{t('running.manage')}</AdminLink>}
      </li>)}</ul>
    </details>}
  </section>
}

function OtherMemory({ node }: { node: FleetNode }) {
  const t = useT()
  if (node.others.length === 0) return null
  return <div className="runningSection">
    <h3>{t('running.others')}</h3>
    <p className="muted">{t(node.memoryAttributed ? 'running.othersDesc' : 'running.othersUnmatched')}</p>
    <div className="tableScroll"><table>
      <thead><tr><th>{t('running.process')}</th><th>{t('running.service')}</th><th>{t('running.kindOfMemory')}</th><th>{t('running.memory')}</th></tr></thead>
      <tbody>{node.others.map((process, index) => <tr key={process.source + process.name + index}>
        <td className="mono">{process.name}</td><td className="mono">{process.unit ?? '—'}</td>
        <td>{t(('running.source.' + process.source) as TranslationKey)}</td><td>{gib(process.gib)}</td>
      </tr>)}</tbody>
    </table></div>
  </div>
}

function MemoryBar({ pool, names }: { pool: FleetPool; names: (string | null | undefined)[] }) {
  const t = useT()
  const label = (segment: FleetSegment) => segment.kind === 'model' ? segment.label ?? ''
    : t(('running.segment.' + segment.kind) as TranslationKey)
  const color = (segment: FleetSegment) => segment.kind === 'model'
    ? 'runningSegment--model' + (Math.max(0, names.indexOf(segment.label)) % modelColors) : 'runningSegment--' + segment.kind
  const title = t(('running.pool.' + pool.kind) as TranslationKey)
  const used = pool.totalGiB - pool.freeGiB
  return <div className="runningMemory">
    <div className="runningMemoryTitle"><strong>{title}</strong>
      <span>{gib(used)} {t('running.usedOf')} {gib(pool.totalGiB)}</span></div>
    <div className="runningBar" role="img" aria-label={title + ': ' + pool.segments.map(segment => label(segment) + ' ' + gib(segment.gib)).join(', ')}>
      {pool.segments.map((segment, index) => <span key={index} className={color(segment)}
        style={{ width: (100 * segment.gib / pool.totalGiB) + '%' }} title={label(segment) + ' · ' + gib(segment.gib)} />)}
    </div>
    <ul className="runningLegend">{pool.segments.map((segment, index) => <li key={index}>
      <i className={color(segment)} aria-hidden="true" />{label(segment)} <strong>{gib(segment.gib)}</strong></li>)}</ul>
  </div>
}

function ModelRow({ node, model }: { node: FleetNode; model: FleetModel }) {
  const t = useT()
  const reserved = [
    model.contextTokens != null && fill(t('running.context'), { value: new Intl.NumberFormat().format(model.contextTokens) }),
    model.parallel != null && fill(t('running.parallel'), { value: String(model.parallel) }),
    model.gpuMemoryFraction != null && fill(t('running.gpuShare'), { value: String(Math.round(model.gpuMemoryFraction * 100)) })
  ].filter(Boolean)
  return <tr>
    <td><strong>{model.name}</strong>
      <div className="muted">{t(kindInfo(surfaceOf(model.surface)).label)}{model.runtime ? ' · ' + model.runtime : ''}</div></td>
    <td>{gib(model.memoryGiB)}</td>
    <td>{reserved.length > 0 ? reserved.map(item => <div key={String(item)}>{item}</div>) : '—'}</td>
    <td>{model.status}<div className="muted">{t(model.routed ? 'running.apiOn' : 'running.apiOff')}</div></td>
    <td>{fill(t('running.requests'), { value: String(model.requestsLast7Days) })}
      <div className="muted">{model.lastRequestAtUtc ? new Date(model.lastRequestAtUtc).toLocaleString() : t('running.never')}</div>
      {model.cacheUsageRatio != null && <div className="muted">{fill(t('running.cache'), { value: String(Math.round(model.cacheUsageRatio * 100)) })}</div>}
    </td>
    <td>{model.installationId
      ? <AdminLink className="buttonLink secondary" href={installedUrl(node.id, model.surface)}>{t('running.manage')}</AdminLink> : '—'}</td>
  </tr>
}

function Advice({ node, item }: { node: FleetNode; item: FleetAdvice }) {
  const t = useT()
  const values = { model: item.model ?? '', memory: gib(item.gib), ...(item.values ?? {}) }
  const key = item.code === 'reservation' && !item.values?.percent ? 'reservationDefault' : item.code
  const href = item.code === 'agent_update' || item.code === 'agent_offline' ? '/admin/infrastructure?section=fleet'
    : item.model ? installedUrl(node.id, item.surface) : null
  return <li className={'runningAdvice--' + item.severity}>
    <span>{fill(t(('running.advice.' + key) as TranslationKey), values)}</span>
    {href && <AdminLink href={href}>{t('running.open')} →</AdminLink>}
  </li>
}
