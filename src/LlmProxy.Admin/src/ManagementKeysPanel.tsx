import { FormEvent, useCallback, useEffect, useState } from 'react'
import { api } from './api'
import { CopyButton, Modal } from './UiPrimitives'
import type { CreatedManagementKey, ManagementKey } from './types'

const formatDate = (value?: string | null) => value ? new Date(value).toLocaleString() : '—'

/** Keys for scripts and agents on the administration API and MCP server. Separate from inference keys. */
export default function ManagementKeysPanel({ canWrite }: { canWrite: boolean }) {
  const [keys, setKeys] = useState<ManagementKey[]>([])
  const [open, setOpen] = useState(false)
  const [name, setName] = useState('')
  const [access, setAccess] = useState<'read' | 'manage'>('read')
  const [days, setDays] = useState(30)
  const [created, setCreated] = useState<CreatedManagementKey | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const load = useCallback(async () => {
    try { setKeys(await api.managementKeys()) }
    catch (reason) { setError(reason instanceof Error ? reason.message : String(reason)) }
  }, [])
  useEffect(() => { void load() }, [load])

  async function submit(event: FormEvent) {
    event.preventDefault(); setBusy(true); setError(null)
    try { setCreated(await api.createManagementKey({ name, access, expiresInDays: days })); setOpen(false); setName(''); await load() }
    catch (reason) { setError(reason instanceof Error ? reason.message : String(reason)) } finally { setBusy(false) }
  }
  async function revoke(item: ManagementKey) {
    if (!window.confirm(`Revoke "${item.name}"? Whatever uses it loses access immediately.`)) return
    setError(null)
    try { await api.revokeManagementKey(item.id); await load() }
    catch (reason) { setError(reason instanceof Error ? reason.message : String(reason)) }
  }

  const origin = window.location.origin
  const mcpConfig = JSON.stringify({
    mcp: { servers: { llmproxy: { type: 'remote', url: origin + '/mcp', oauth: false, headers: { Authorization: 'Bearer {env:LLMPROXY_ADMIN_KEY}' } } } }
  }, null, 2)

  return <section className="panel" aria-label="Administration keys">
    <div className="panelTitle">
      <div><h2>Administration keys (API &amp; MCP)</h2>
        <span>Let a script or an agent run this gateway. Inference keys never get this permission.</span></div>
      {canWrite && <button className="secondary" onClick={() => { setError(null); setOpen(true) }}>Create administration key</button>}
    </div>
    {error && <div className="error" role="alert">{error}</div>}
    <p className="managementFacts">API <code>{origin}/api/admin</code> · MCP <code>{origin}/mcp</code>. Changes need an explicit
      confirmation and are written to the audit trail. No key can read prompts or answers, show stored secrets or create other keys.</p>
    <div className="tableScroll"><table>
      <thead><tr><th>Name</th><th>Access</th><th>Prefix</th><th>State</th><th>Expires</th><th>Last used</th><th>Created by</th><th>Actions</th></tr></thead>
      <tbody>
        {keys.map(item => <tr key={item.id}>
          <td><strong>{item.name}</strong></td>
          <td>{item.access === 'manage' ? 'Read and manage' : 'Read only'}</td>
          <td className="mono nowrapCell">{item.keyPrefix}…</td>
          <td>{item.status}</td>
          <td>{formatDate(item.expiresAtUtc)}</td>
          <td>{formatDate(item.lastUsedAtUtc)}</td>
          <td>{item.createdBy}</td>
          <td><div className="actions">{canWrite && item.status === 'active' &&
            <button className="danger" onClick={() => void revoke(item)}>Revoke</button>}</div></td>
        </tr>)}
        {keys.length === 0 && <tr><td colSpan={8} className="muted">No administration key: the API and MCP are reachable only by signed-in administrators.</td></tr>}
      </tbody>
    </table></div>
    {created && <div className="secretBox managementSecret">
      <strong>{created.name} · copy it now, it cannot be shown again</strong>
      <code>{created.secret}</code>
      <CopyButton className="secondary" value={created.secret}>Copy key</CopyButton>
      <p>OpenCode configuration (<code>opencode.json</code>; keep the key in the <code>LLMPROXY_ADMIN_KEY</code> environment variable):</p>
      <code className="managementConfig">{mcpConfig}</code>
      <CopyButton className="secondary" value={mcpConfig}>Copy configuration</CopyButton>
      <button className="secondary" onClick={() => setCreated(null)}>Close</button>
    </div>}
    <Modal open={open} title="Create administration key"
      description="The key acts on this production gateway. Give the least access that does the job." onClose={() => setOpen(false)}>
      <form className="formPanel" onSubmit={event => void submit(event)}>
        <label>Name<input value={name} onChange={event => setName(event.target.value)} maxLength={100} required placeholder="Maskyr agent" /></label>
        <label>Access<select value={access} onChange={event => setAccess(event.target.value as 'read' | 'manage')}>
          <option value="read">Read only: see servers, models, usage and jobs</option>
          <option value="manage">Read and manage: also install, start, stop, publish and update</option>
        </select></label>
        <label>Expires after (days)<input type="number" min={1} max={365} value={days} onChange={event => setDays(Number(event.target.value))} required /></label>
        <div className="modalActions">
          <button type="button" className="secondary" onClick={() => setOpen(false)}>Cancel</button>
          <button className="primary" disabled={busy || !name.trim()}>Create key</button>
        </div>
      </form>
    </Modal>
  </section>
}
