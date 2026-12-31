import { FormEvent, useCallback, useEffect, useState } from 'react'
import { api } from './api'
import { Modal } from './UiPrimitives'
import { useT } from './uiPreferences'
import type { TranslationKey } from './uiPreferences'
import type { HostWorkload, HostWorkloadList } from './types'

/**
 * What runs on a server without LlmProxy having started it: memory, open ports, whether it starts at boot, and the way to
 * stop it or bring it back. Falls back to the plain memory list while the Agent cannot report it.
 */
export default function ServerWorkloads({ nodeId, nodeName, canWrite, readAt, fallback }: {
  nodeId: string; nodeName: string; canWrite: boolean; readAt: string; fallback: React.ReactNode
}) {
  const t = useT()
  const [list, setList] = useState<HostWorkloadList | null>(null)
  const [target, setTarget] = useState<HostWorkload | null>(null)
  const [disable, setDisable] = useState(true)
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)

  const load = useCallback(async () => {
    try { setList(await api.hostWorkloads(nodeId)) }
    catch (reason) { setList({ supported: false, message: reason instanceof Error ? reason.message : String(reason), workloads: [], stopped: [] }) }
  }, [nodeId])

  useEffect(() => { void load() }, [load, readAt])

  async function act(work: () => Promise<{ message: string }>) {
    setBusy(true); setError(null); setMessage(null)
    try { setMessage((await work()).message) }
    catch (reason) { setError(reason instanceof Error ? reason.message : String(reason)) }
    finally { setBusy(false); await load() }
  }

  function stop(event: FormEvent) {
    event.preventDefault()
    const workload = target
    setTarget(null)
    if (workload) void act(() => api.stopHostWorkload(nodeId, workload.key, workload.kind !== 'process' && disable))
  }

  if (!list?.supported) return <>
    {fallback}
    {list?.message && <p className="muted runningInset">{list.message}</p>}
  </>
  if (list.workloads.length === 0 && list.stopped.length === 0 && !message && !error) return null

  return <div className="runningSection">
    <h3>{t('workloads.title')}</h3>
    <p className="muted">{t('workloads.description')}</p>
    {error && <div className="error" role="alert">{error}</div>}
    {message && <div className="notice" role="status">{message}</div>}
    {list.workloads.length > 0 && <div className="tableScroll"><table>
      <thead><tr>
        <th>{t('running.process')}</th><th>{t('running.memory')}</th><th>{t('workloads.ports')}</th>
        <th>{t('workloads.boot')}</th>{canWrite && <th>{t('catalog.actions')}</th>}
      </tr></thead>
      <tbody>{list.workloads.map(item => <tr key={item.key} aria-label={item.name}>
        <td><strong className="mono">{item.name}</strong>
          <div className="muted">{[t(('workloads.kind.' + item.kind) as TranslationKey), item.programs, item.user].filter(Boolean).join(' · ')}</div></td>
        <td>{item.memoryGiB.toFixed(1)} GiB</td>
        <td>{item.ports.length === 0 ? '—' : item.ports.map(port => <div key={port.address + ':' + port.port}>
          <span className="mono">{port.address}:{port.port}</span>{' '}
          <span className={'pill ' + (port.network ? 'pill-warning' : 'pill-neutral')}><i aria-hidden="true" />
            {t(port.network ? 'workloads.network' : 'workloads.local')}</span></div>)}</td>
        <td>{item.startsAtBoot == null ? '—' : t(item.startsAtBoot ? 'workloads.yes' : 'workloads.no')}</td>
        {canWrite && <td>{item.protected
          ? <span className="muted">{item.protected}</span>
          : <button className="secondary" disabled={busy} onClick={() => { setDisable(true); setTarget(item) }}>{t('workloads.stop')}</button>}</td>}
      </tr>)}</tbody>
    </table></div>}

    {list.stopped.length > 0 && <>
      <h3>{t('workloads.stopped')}</h3>
      <ul className="runningInactive">{list.stopped.map(item => <li key={item.key}>
        <strong className="mono">{item.name}</strong>{' '}
        <span className="muted">{t(item.disabledAtBoot ? 'workloads.disabled' : 'workloads.untilBoot')} · {new Date(item.stoppedAtUtc).toLocaleString()}</span>
        {canWrite && <button className="secondary" disabled={busy} onClick={() => void act(() => api.restoreHostWorkload(nodeId, item.key))}>{t('workloads.restore')}</button>}
      </li>)}</ul>
    </>}

    <Modal open={target !== null} title={t('workloads.confirmTitle') + ' ' + (target?.name ?? '')}
      description={nodeName} onClose={() => setTarget(null)}>
      <form className="formPanel" onSubmit={stop}>
        <p>{t('workloads.confirmText')}</p>
        {target?.kind === 'process'
          ? <p className="muted">{t('workloads.processNote')}</p>
          : <label className="inlineCheck"><input type="checkbox" checked={disable} onChange={event => setDisable(event.target.checked)} /> {t('workloads.disable')}</label>}
        <div className="actions"><button className="primary" disabled={busy}>{t('workloads.confirm')}</button>
          <button type="button" className="secondary" onClick={() => setTarget(null)}>{t('workloads.cancel')}</button></div>
      </form>
    </Modal>
  </div>
}
