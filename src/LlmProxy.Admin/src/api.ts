import type { CreatedManagementKey, ManagementKey, FleetOverview, HostWorkloadList, ModelCapabilityProfile, HuggingFaceDiscoveryResponse, PopularModels, HuggingFaceAccessStatus, HuggingFaceInspectionResponse, ModelRevisionStatus, NodeResourceSnapshot, GgufVariant, CorsSettings } from './types'
import { readChatTestStream, type ChatTestProgress } from './chatTestStream'
import type { EngineJob, EnginePolicy, EngineSchedule, EngineUpdateCheck, EnginesOverview, SuggestedModelProperties, ModelProperties, AdminOperation, CapacityRequest, ModelVerification, ModelRouteDiagnosis, ModelStartJob, ModelInstallJob, AgentDownloads, ManagedBenchmarkJob, AgentPairingInvitation, AgentRecoverySecret, PairedNodeStatus, ModelManagementOverview, ProductUpdateOverview, ProductUpdatePolicy, UpdateJobStatus } from './types'
import type { AdminSession, AdminTestResult, ApiCredential, AuditEvent, CapacityProfileInput, CapacitySnapshot, ContentLogCleanupResult, ContentLogDetail, ContentLogPage, ContentLogSettings, ContentLogSummary, CreatedApiCredential, Deployment, DeploymentPerformanceSnapshot, GovernanceCredential, IdentityUserSummary, MetricsSummary, Model, Node, NodeConnectionTest, NodeHardwareMetricsSnapshot, NodeMaintenanceResponse, NodeMaintenanceStatus, NodeRuntimeMetricsSnapshot, Overview, PlatformUser, PlatformUserAccessSettings, RateLimitPolicy, RequestMetric, RevealedApiCredential, RoutingSettings, RoutingTuningSettings, SystemOneStatus, UsageGroup, UsageGroupRateLimitPolicy, UsageReport, UserRateLimitPolicy, UserUsageSummary } from './types'

/** Never render an upstream HTML error page in an admin alert. */
export function describeHttpError(status: number, contentType: string, rawBody: string): string {
  const body = rawBody.trim()
  if (status === 524 || (/cloudflare/i.test(body) && /524.*timeout|524: A timeout/i.test(body))) {
    return 'Cloudflare 524: the Gateway did not respond before the proxy timeout. ' +
      'For slow models use the streaming diagnostic (short output first) and check Agent/runtime latency.'
  }
  if (/text\/html/i.test(contentType) || /^\s*<(?:!doctype|html)/i.test(body)) {
    return `HTTP ${status}: the server or reverse proxy returned an HTML error page. Check Gateway logs.`
  }
  try {
    const json = JSON.parse(body) as { error?: string | { message?: string; code?: string }; message?: string; detail?: string }
    const error = typeof json.error === 'string' ? json.error : json.error?.message ?? json.error?.code
    const text = json.message || error || json.detail
    if (typeof text === 'string' && text.trim()) return `HTTP ${status}: ${text.slice(0, 400)}`
  } catch { /* plain text response */ }
  return `HTTP ${status}: ${body.replace(/\s+/g, ' ').slice(0, 250) || 'Request failed'}`
}

export async function testChatStream(
  body: { model: string; userPrompt: string; systemPrompt?: string | null; maxTokens?: number; temperature?: number },
  onProgress: (value: ChatTestProgress) => void,
  signal?: AbortSignal
): Promise<AdminTestResult> {
  const response = await fetch('/api/admin/testing/chat/stream', {
    credentials: 'same-origin', method: 'POST', signal,
    headers: { 'Content-Type': 'application/json', 'Accept': 'text/event-stream' },
    body: JSON.stringify(body)
  })
  if (!response.ok) {
    if (response.status === 401) throw new Error('AUTH_REQUIRED')
    if (response.status === 403) throw new Error('FORBIDDEN')
    throw new Error(describeHttpError(response.status,
      response.headers.get('content-type') ?? '', await response.text()))
  }
  if (!(response.headers.get('content-type') ?? '').includes('text/event-stream')) {
    throw new Error(describeHttpError(response.status,
      response.headers.get('content-type') ?? '',
      (await response.text()).slice(0, 4096)))
  }
  return readChatTestStream(response, onProgress)
}

export type ModalityTestResponse = {
  status: number
  latencyMilliseconds: number
  requestId: string | null
  contentType: string
  /** Audio or image bytes; present when the runtime answered with media. */
  blob: Blob | null
  /** Any other answer (JSON), as text. */
  text: string | null
}

/** A long request the gateway runs in the background (songs always do): what the Playground shows while it waits. */
export type BackgroundJob = { id: string; status: string; elapsed_seconds: number; url: string }

/**
 * Playground call for the media endpoints. The body is exactly what the public API takes (JSON, or multipart for audio files);
 * the administrator's session replaces the API key. When the gateway answers 202 (a long song) the job is polled and its
 * result downloaded, so the caller still gets one finished answer; closing the page does not stop the job.
 */
export async function testModality(path: 'images' | 'speech' | 'songs' | 'transcriptions' | 'embeddings', body: unknown, signal?: AbortSignal,
  onJob?: (job: BackgroundJob) => void, pollMilliseconds = (globalThis as { __LLMPROXY_POLL_MS?: number }).__LLMPROXY_POLL_MS ?? 3000): Promise<ModalityTestResponse> {
  const started = performance.now()
  const form = typeof FormData !== 'undefined' && body instanceof FormData
  let response = await fetch(`/api/admin/testing/${path}`, {
    credentials: 'same-origin', method: 'POST', signal,
    headers: form ? undefined : { 'Content-Type': 'application/json' },
    body: form ? body : JSON.stringify(body)
  })
  if (response.status === 202) {
    const job = await response.json() as BackgroundJob
    onJob?.(job)
    for (;;) {
      try { await sleep(pollMilliseconds, signal) } catch (aborted) { void cancelBackgroundJob(job.url); throw aborted }
      const poll = await fetch(job.url, { credentials: 'same-origin', signal })
      if (poll.status === 401) throw new Error('AUTH_REQUIRED')
      if (!poll.ok) throw new Error(describeHttpError(poll.status, poll.headers.get('content-type') ?? '', (await poll.text()).slice(0, 4096)))
      const state = await poll.json() as BackgroundJob
      onJob?.(state)
      if (state.status === 'canceled') throw new Error('The job was canceled.')
      if (state.status === 'completed' || state.status === 'failed') break
    }
    response = await fetch(`${job.url}/result`, { credentials: 'same-origin', signal })
  }
  if (response.status === 401) throw new Error('AUTH_REQUIRED')
  if (response.status === 403) throw new Error('FORBIDDEN')
  const contentType = response.headers.get('content-type') ?? ''
  if (!response.ok) throw new Error(describeHttpError(response.status, contentType, (await response.text()).slice(0, 4096)))
  const media = /^(audio|image|video)\//i.test(contentType) || /octet-stream/i.test(contentType)
  return {
    status: response.status,
    latencyMilliseconds: Math.round(performance.now() - started),
    requestId: response.headers.get('x-llmproxy-request-id'),
    contentType,
    blob: media ? await response.blob() : null,
    text: media ? null : await response.text()
  }
}

function sleep(milliseconds: number, signal?: AbortSignal): Promise<void> {
  return new Promise((resolve, reject) => {
    if (signal?.aborted) { reject(new DOMException('Aborted', 'AbortError')); return }
    const timer = setTimeout(resolve, milliseconds)
    signal?.addEventListener('abort', () => { clearTimeout(timer); reject(new DOMException('Aborted', 'AbortError')) }, { once: true })
  })
}

/** Stops a background job (or deletes a finished one with its stored result). */
export async function cancelBackgroundJob(url: string): Promise<void> {
  try { await fetch(url, { credentials: 'same-origin', method: 'DELETE' }) } catch { /* best effort */ }
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(path, {
    credentials: 'same-origin',
    headers: init?.body ? { 'Content-Type': 'application/json', ...(init.headers ?? {}) } : init?.headers,
    ...init
  })

  if (response.status === 401) {
    throw new Error('AUTH_REQUIRED')
  }

  if (response.status === 403) {
    throw new Error('FORBIDDEN')
  }

  if (!response.ok) {
    const body = await response.text()
    throw new Error(describeHttpError(response.status,
      response.headers.get('content-type') ?? '', body))
  }

  if (response.status === 204) {
    return undefined as T
  }

  return response.json() as Promise<T>
}

export const api = {
  adminSession: () => request<AdminSession>('/api/admin/session'),
  fleetOverview: () => request<FleetOverview>('/api/admin/fleet/overview'),
  hostWorkloads: (nodeId: string) => request<HostWorkloadList>(`/api/admin/host-workloads/nodes/${nodeId}`),
  stopHostWorkload: (nodeId: string, key: string, disableAtBoot: boolean) =>
    request<{ message: string }>(`/api/admin/host-workloads/nodes/${nodeId}/stop`, { method: 'POST', body: JSON.stringify({ key, disableAtBoot }) }),
  restoreHostWorkload: (nodeId: string, key: string) =>
    request<{ message: string }>(`/api/admin/host-workloads/nodes/${nodeId}/restore`, { method: 'POST', body: JSON.stringify({ key }) }),
  managementKeys: () => request<ManagementKey[]>('/api/admin/management-keys'),
  createManagementKey: (body: { name: string; access: 'read' | 'manage'; expiresInDays: number }) =>
    request<CreatedManagementKey>('/api/admin/management-keys', { method: 'POST', body: JSON.stringify(body) }),
  revokeManagementKey: (id: string) => request<void>(`/api/admin/management-keys/${id}/revoke`, { method: 'POST' }),
  productUpdates: () => request<ProductUpdateOverview>('/api/admin/updates'),
  scheduleProductUpdate: (body: { version: string; scheduledForUtc?: string | null; force?: boolean }) =>
    request<UpdateJobStatus>('/api/admin/updates', { method: 'POST', body: JSON.stringify(body) }),
  updateProductUpdatePolicy: (body: Pick<ProductUpdatePolicy, 'mode' | 'timeZoneId' | 'localHour' | 'localMinute' | 'dayOfWeek' | 'dayOfMonth'>) =>
    request<ProductUpdatePolicy>('/api/admin/updates/policy', { method: 'PUT', body: JSON.stringify(body) }),
  cancelProductUpdate: (id: string) => request<void>(`/api/admin/updates/${id}`, { method: 'DELETE' }),
  overview: () => request<Overview>('/api/admin/overview'),
  routing: () => request<RoutingSettings>('/api/admin/routing'),
  routingTuning: () => request<RoutingTuningSettings>('/api/admin/routing/tuning'),
  routingPerformance: () => request<DeploymentPerformanceSnapshot[]>('/api/admin/routing/performance'),
  routingRuntime: () => request<NodeRuntimeMetricsSnapshot[]>('/api/admin/routing/runtime'),
  hardware: () => request<NodeHardwareMetricsSnapshot[]>('/api/admin/hardware'),
  capacity: () => request<CapacitySnapshot>('/api/admin/capacity'),
  updateRouting: (strategy: RoutingSettings['strategy']) =>
    request<RoutingSettings>('/api/admin/routing', { method: 'PUT', body: JSON.stringify({ strategy }) }),
  updateRoutingTuning: (settings: Omit<RoutingTuningSettings, 'updatedAtUtc'>) =>
    request<RoutingTuningSettings>('/api/admin/routing/tuning', { method: 'PUT', body: JSON.stringify(settings) }),
  nodes: () => request<Node[]>('/api/admin/nodes'),
  agentDownloads: () => request<AgentDownloads>('/api/admin/node-enrollment/downloads'),
  createAgentInvitation: () => request<AgentPairingInvitation>('/api/admin/node-enrollment/invitations', { method: 'POST' }),
  pairedAgentNodes: () => request<PairedNodeStatus[]>('/api/admin/node-enrollment/nodes'),
  revealAgentRecovery: (nodeId: string) => request<AgentRecoverySecret>(
    `/api/admin/node-enrollment/nodes/${nodeId}/recovery/reveal`, { method: 'POST' }),
  rotateAgentRecovery: (nodeId: string) => request<AgentRecoverySecret>(
    `/api/admin/node-enrollment/nodes/${nodeId}/recovery/rotate`, { method: 'POST' }),
  abandonAgentUpgrade: (nodeId: string) => request<{ disabledDeployments: number; coordinationPending: boolean }>(
    `/api/admin/node-enrollment/nodes/${nodeId}/update/abandon`, { method: 'POST' }),
  updatePairedAgent: (nodeId: string, version?: string) =>
    request<{ targetVersion: string; maintenanceStage: string }>(`/api/admin/node-enrollment/nodes/${nodeId}/update`, {
      method: 'POST', body: JSON.stringify({ version: version ?? null })
    }),
  models: () => request<Model[]>('/api/admin/models'),
  publicationRuntimeStatus: () => request<{ deploymentId: string; nodeId: string; status: string }[]>('/api/admin/model-publications/runtime-status'),
  renameModel: (modelId: string, publicName: string) => request<Model>(`/api/admin/models/${modelId}/name`, { method: 'PUT', body: JSON.stringify({ publicName }) }),
  deployments: () => request<Deployment[]>('/api/admin/deployments'),
  apiCredentials: () => request<ApiCredential[]>('/api/admin/api-credentials'),
  governanceCredentials: () => request<GovernanceCredential[]>('/api/admin/governance/credentials'),
  usageGroups: () => request<UsageGroup[]>('/api/admin/usage-groups'),
  createUsageGroup: (body: { name: string; description?: string | null }) =>
    request<UsageGroup>('/api/admin/usage-groups', { method: 'POST', body: JSON.stringify(body) }),
  updateUsageGroup: (id: string, body: { name: string; description?: string | null }) =>
    request<UsageGroup>(`/api/admin/usage-groups/${id}`, { method: 'PUT', body: JSON.stringify(body) }),
  assignCredentialUsageGroup: (credentialId: string, usageGroupId: string) =>
    request<void>(`/api/admin/api-credentials/${credentialId}/usage-group`, { method: 'PUT', body: JSON.stringify({ usageGroupId }) }),
  clearCredentialUsageGroup: (credentialId: string) =>
    request<void>(`/api/admin/api-credentials/${credentialId}/usage-group`, { method: 'DELETE' }),
  rateLimits: () => request<RateLimitPolicy[]>('/api/admin/rate-limits'),
  identityUsers: () => request<IdentityUserSummary[]>('/api/admin/identity/users'),
  platformUsers: () => request<PlatformUser[]>('/api/admin/users'),
  platformUserAccessSettings: () => request<PlatformUserAccessSettings>('/api/admin/users/settings'),
  updatePlatformUserAccessSettings: (provisioningMode: 'automatic' | 'manual') =>
    request<PlatformUserAccessSettings>('/api/admin/users/settings', { method: 'PUT', body: JSON.stringify({ provisioningMode }) }),
  createPlatformUser: (body: { objectId: string; tenantId?: string | null; principalName?: string | null; displayName?: string | null; enabled?: boolean; usageGroupId?: string | null }) =>
    request<PlatformUser>('/api/admin/users', { method: 'POST', body: JSON.stringify(body) }),
  assignPlatformUserUsageGroup: (id: string, usageGroupId: string | null) =>
    request<void>('/api/admin/users/' + id + '/usage-group', { method: 'PUT', body: JSON.stringify({ usageGroupId }) }),
  disablePlatformUser: (id: string) => request<void>('/api/admin/users/' + id + '/disable', { method: 'POST' }),
  enablePlatformUser: (id: string) => request<void>('/api/admin/users/' + id + '/enable', { method: 'POST' }),
  userRateLimits: () => request<UserRateLimitPolicy[]>('/api/admin/user-rate-limits'),
  createUserRateLimit: (body: { ownerTenantId: string; ownerObjectId: string; logicalModel?: string | null; requestsPerWindow: number; windowSeconds: number; enabled?: boolean; outputTokensPerWindow?: number | null; maxOutputTokensPerRequest?: number | null }) =>
    request<UserRateLimitPolicy>('/api/admin/user-rate-limits', { method: 'POST', body: JSON.stringify(body) }),
  updateUserRateLimit: (id: string, body: { logicalModel?: string | null; requestsPerWindow: number; windowSeconds: number; enabled: boolean; outputTokensPerWindow?: number | null; maxOutputTokensPerRequest?: number | null }) =>
    request<UserRateLimitPolicy>(`/api/admin/user-rate-limits/${id}`, { method: 'PUT', body: JSON.stringify(body) }),
  clearUserOutputTokenBudget: (id: string) => request<void>(`/api/admin/user-rate-limits/${id}/output-token-budget`, { method: 'DELETE' }),
  deleteUserRateLimit: (id: string) => request<void>(`/api/admin/user-rate-limits/${id}`, { method: 'DELETE' }),
  groupRateLimits: () => request<UsageGroupRateLimitPolicy[]>('/api/admin/group-rate-limits'),
  createGroupRateLimit: (body: { usageGroupId: string; logicalModel?: string | null; requestsPerWindow: number; windowSeconds: number; enabled?: boolean; outputTokensPerWindow?: number | null; maxOutputTokensPerRequest?: number | null }) =>
    request<UsageGroupRateLimitPolicy>('/api/admin/group-rate-limits', { method: 'POST', body: JSON.stringify(body) }),
  updateGroupRateLimit: (id: string, body: { logicalModel?: string | null; requestsPerWindow: number; windowSeconds: number; enabled: boolean; outputTokensPerWindow?: number | null; maxOutputTokensPerRequest?: number | null }) =>
    request<UsageGroupRateLimitPolicy>(`/api/admin/group-rate-limits/${id}`, { method: 'PUT', body: JSON.stringify(body) }),
  clearGroupOutputTokenBudget: (id: string) => request<void>(`/api/admin/group-rate-limits/${id}/output-token-budget`, { method: 'DELETE' }),
  deleteGroupRateLimit: (id: string) => request<void>(`/api/admin/group-rate-limits/${id}`, { method: 'DELETE' }),
  createRateLimit: (body: { apiCredentialId: string; logicalModel?: string | null; requestsPerWindow: number; windowSeconds: number; enabled?: boolean; outputTokensPerWindow?: number | null; maxOutputTokensPerRequest?: number | null }) =>
    request<RateLimitPolicy>('/api/admin/rate-limits', { method: 'POST', body: JSON.stringify(body) }),
  updateRateLimit: (id: string, body: { logicalModel?: string | null; requestsPerWindow: number; windowSeconds: number; enabled: boolean; outputTokensPerWindow?: number | null; maxOutputTokensPerRequest?: number | null }) =>
    request<RateLimitPolicy>(`/api/admin/rate-limits/${id}`, { method: 'PUT', body: JSON.stringify(body) }),
  setOutputTokenBudget: (id: string, outputTokensPerWindow: number, maxOutputTokensPerRequest: number) =>
    request<RateLimitPolicy>(`/api/admin/rate-limits/${id}/output-token-budget`, { method: 'PUT', body: JSON.stringify({ outputTokensPerWindow, maxOutputTokensPerRequest }) }),
  clearOutputTokenBudget: (id: string) => request<void>(`/api/admin/rate-limits/${id}/output-token-budget`, { method: 'DELETE' }),
  deleteRateLimit: (id: string) => request<void>(`/api/admin/rate-limits/${id}`, { method: 'DELETE' }),
  usageSummary: (days = 30) => request<UsageReport>(`/api/admin/usage/summary?days=${days}`),
  usageUsers: (days = 30) => request<UserUsageSummary[]>(`/api/admin/usage/users?days=${days}`),
  updateCredentialCallerGovernance: (id: string, enabled: boolean) => request<{ id: string; name: string; kind: string; enforceCallerGovernance: boolean }>(`/api/admin/api-credentials/${id}/caller-governance`, { method: 'PUT', body: JSON.stringify({ enabled }) }),
  metrics: (take = 100) => request<RequestMetric[]>(`/api/admin/metrics?take=${take}`),
  metricsQuery: (params: { page?: number; pageSize?: number; model?: string; nodeId?: string; apiCredentialId?: string; status?: string }) => {
    const query = new URLSearchParams()
    if (params.page) query.set('page', String(params.page))
    if (params.pageSize) query.set('pageSize', String(params.pageSize))
    if (params.model) query.set('model', params.model)
    if (params.nodeId) query.set('nodeId', params.nodeId)
    if (params.apiCredentialId) query.set('apiCredentialId', params.apiCredentialId)
    if (params.status && params.status !== 'all') query.set('status', params.status)
    return request<{ items: RequestMetric[]; total: number; page: number; pageSize: number }>(`/api/admin/metrics/query?${query.toString()}`)
  },
  metricsSummary: (hours = 24) => request<MetricsSummary>(`/api/admin/metrics/summary?hours=${hours}`),
  audit: (take = 100) => request<AuditEvent[]>('/api/admin/audit?take=' + take),
  contentLogs: (take = 100) => request<ContentLogSummary[]>('/api/admin/content-logs?take=' + take),
  contentLogsQuery: (params: { page?: number; pageSize?: number; model?: string; surface?: string; apiCredentialId?: string; ownerTenantId?: string; ownerObjectId?: string; status?: string; fromUtc?: string; toUtc?: string; requestId?: string }) => {
    const query = new URLSearchParams()
    if (params.page) query.set('page', String(params.page))
    if (params.pageSize) query.set('pageSize', String(params.pageSize))
    if (params.model) query.set('model', params.model)
    if (params.surface) query.set('surface', params.surface)
    if (params.apiCredentialId) query.set('apiCredentialId', params.apiCredentialId)
    if (params.ownerTenantId) query.set('ownerTenantId', params.ownerTenantId)
    if (params.ownerObjectId) query.set('ownerObjectId', params.ownerObjectId)
    if (params.status && params.status !== 'all') query.set('status', params.status)
    if (params.fromUtc) query.set('fromUtc', params.fromUtc)
    if (params.toUtc) query.set('toUtc', params.toUtc)
    if (params.requestId) query.set('requestId', params.requestId)
    return request<ContentLogPage>(`/api/admin/content-logs/query?${query.toString()}`)
  },
  contentLog: (id: number) => request<ContentLogDetail>('/api/admin/content-logs/' + id),
  contentLogSettings: () => request<ContentLogSettings>('/api/admin/content-logs/settings'),
  updateContentLogSettings: (retentionDays: number) => request<ContentLogSettings>('/api/admin/content-logs/settings', { method: 'PUT', body: JSON.stringify({ retentionDays }) }),
  runContentLogRetention: () => request<ContentLogCleanupResult>('/api/admin/content-logs/retention/run', { method: 'POST' }),
  systemOneStatus: () => request<SystemOneStatus>('/api/admin/testing/systemone'),
  testSystemOne: (payload: unknown, model?: string | null) => request<AdminTestResult>('/api/admin/testing/systemone', { method: 'POST', body: JSON.stringify({ payload, model }) }),
  testChat: (body: { model: string; userPrompt: string; systemPrompt?: string | null; maxTokens?: number; temperature?: number }) =>
    request<AdminTestResult>('/api/admin/testing/chat', { method: 'POST', body: JSON.stringify(body) }),
  chatRouteDiagnosis: (model: string) => request<ModelRouteDiagnosis>(`/api/admin/testing/chat/diagnosis?model=${encodeURIComponent(model)}`),
  createNode: (body: { name: string; baseAddress: string; weight: number; maxConcurrency: number; upstreamBearerToken?: string | null }) =>
    request<Node>('/api/admin/nodes', { method: 'POST', body: JSON.stringify(body) }),
  setNodeUpstreamCredential: (id: string, bearerToken: string) =>
    request<{ id: string; hasUpstreamCredential: boolean }>(`/api/admin/nodes/${id}/upstream-credential`, { method: 'PUT', body: JSON.stringify({ bearerToken }) }),
  clearNodeUpstreamCredential: (id: string) =>
    request<void>(`/api/admin/nodes/${id}/upstream-credential`, { method: 'DELETE' }),
  updateNode: (id: string, body: { name: string; baseAddress: string; weight: number; maxConcurrency: number }) =>
    request<Node>(`/api/admin/nodes/${id}`, { method: 'PUT', body: JSON.stringify(body) }),
  consolidateNode: (sourceId: string, targetId: string) =>
    request<{ sourceNodeId?: string; targetNodeId?: string; movedDeployments?: number; code?: string; message?: string; activeRequests?: number }>(`/api/admin/nodes/${sourceId}/consolidate-into/${targetId}`, { method: 'POST' }),
  updateNodeHardwareMetrics: (id: string, baseAddress: string | null) =>
    request<{ id: string; hardwareMetricsBaseAddress: string | null }>(`/api/admin/nodes/${id}/hardware-metrics`, { method: 'PUT', body: JSON.stringify({ baseAddress }) }),
  testNodeConnection: (id: string) => request<NodeConnectionTest>(`/api/admin/nodes/${id}/test-connection`, { method: 'POST' }),
  nodeMaintenance: (id: string) => request<NodeMaintenanceStatus>(`/api/admin/nodes/${id}/maintenance`),
  beginNodeMaintenance: (id: string) => request<NodeMaintenanceResponse>(`/api/admin/nodes/${id}/maintenance/drain`, { method: 'POST' }),
  resumeNodeMaintenance: (id: string) => request<NodeMaintenanceResponse>(`/api/admin/nodes/${id}/maintenance/resume`, { method: 'POST' }),
  drainNode: async (id: string) => {
    await request<NodeMaintenanceResponse>(`/api/admin/nodes/${id}/maintenance/drain`, { method: 'POST' })
  },
  enableNode: async (id: string) => {
    const maintenance = await request<NodeMaintenanceStatus>(`/api/admin/nodes/${id}/maintenance`)
    if (maintenance.nodeStatus === 'Draining') {
      await request<NodeMaintenanceResponse>(`/api/admin/nodes/${id}/maintenance/resume`, { method: 'POST' })
      return
    }
    await request<void>(`/api/admin/nodes/${id}/enable`, { method: 'POST' })
  },
  disableNode: (id: string) => request<void>(`/api/admin/nodes/${id}/disable`, { method: 'POST' }),
  deleteNode: (id: string) => request<void>(`/api/admin/nodes/${id}`, { method: 'DELETE' }),
  unpublishModel: (modelId: string) => request<void>(`/api/admin/models/${modelId}`, { method: 'DELETE' }),
  createModel: (body: { publicName: string; providerModelName: string; supportsStreaming: boolean; supportsTools: boolean; surface?: 'OpenAi' | 'SystemOne' | 'ImageGeneration' | 'SpeechSynthesis' | 'AudioTranscription' | 'Embedding' | 'Realtime' | 'MusicGeneration' }) =>
    request<Model>('/api/admin/models', { method: 'POST', body: JSON.stringify(body) }),
  createDeployment: (body: { nodeId: string; modelId: string; weight: number; maxConcurrency?: number; runtimeBaseAddress?: string | null }) =>
    request<Deployment>('/api/admin/deployments', { method: 'POST', body: JSON.stringify(body) }),
  updateDeployment: (id: string, body: { weight: number; maxConcurrency?: number | null; enabled: boolean }) =>
    request<Deployment>(`/api/admin/deployments/${id}`, { method: 'PUT', body: JSON.stringify(body) }),
  setDeploymentUpstreamCredential: (id: string, bearerToken: string) =>
    request<{ id: string; hasUpstreamCredential: boolean }>(`/api/admin/deployments/${id}/upstream-credential`, { method: 'PUT', body: JSON.stringify({ bearerToken }) }),
  clearDeploymentUpstreamCredential: (id: string) =>
    request<void>(`/api/admin/deployments/${id}/upstream-credential`, { method: 'DELETE' }),
  updateCapacityProfile: (id: string, body: CapacityProfileInput) =>
    request<Deployment>(`/api/admin/deployments/${id}/capacity-profile`, { method: 'PUT', body: JSON.stringify(body) }),
  clearCapacityProfile: (id: string) =>
    request<void>(`/api/admin/deployments/${id}/capacity-profile`, { method: 'DELETE' }),
  applyCapacityProfile: (id: string) =>
    request<Deployment>(`/api/admin/deployments/${id}/capacity-profile/apply`, { method: 'POST' }),
  createApiCredential: (body: { name: string; expiresAtUtc?: string | null; allowedOrigins?: string[] }) =>
    request<CreatedApiCredential>('/api/admin/api-credentials', { method: 'POST', body: JSON.stringify(body) }),
  corsSettings: () => request<CorsSettings>('/api/admin/cors-settings'),
  updateCorsSettings: (body: { allowedOrigins: string[]; maxAgeSeconds: number }) =>
    request<CorsSettings>('/api/admin/cors-settings', { method: 'PUT', body: JSON.stringify(body) }),
  updateCredentialOrigins: (id: string, allowedOrigins: string[]) =>
    request<{ id: string; allowedOrigins: string[] }>(`/api/admin/api-credentials/${id}/allowed-origins`,
      { method: 'PUT', body: JSON.stringify({ allowedOrigins }) }),
  rotateApiCredential: (id: string) => request<CreatedApiCredential>('/api/admin/api-credentials/' + id + '/rotate', { method: 'POST' }),
  revealApiCredential: (id: string) => request<RevealedApiCredential>('/api/admin/api-credentials/' + id + '/secret'),
  revokeApiCredential: (id: string) => request<void>(`/api/admin/api-credentials/${id}/revoke`, { method: 'POST' }),
  benchmarkJobs: (deploymentId: string) =>
    request<ManagedBenchmarkJob[]>(`/api/admin/benchmarks/deployments/${deploymentId}`),
  cancelBenchmark: (jobId: string) => request<void>(`/api/admin/benchmarks/jobs/${jobId}`, { method: 'DELETE' }),
  startBenchmark: (deploymentId: string, body: { maxP95TtftMilliseconds: number; minSuccessRatePercent: number }) =>
    request<ManagedBenchmarkJob>(`/api/admin/benchmarks/deployments/${deploymentId}`, { method: 'POST', body: JSON.stringify(body) }),
  huggingFaceAccess: (nodeId: string) =>
    request<HuggingFaceAccessStatus>(`/api/admin/model-management/nodes/${nodeId}/huggingface-access`),
  setHuggingFaceAccess: (nodeId: string, token: string) =>
    request<HuggingFaceAccessStatus>(`/api/admin/model-management/nodes/${nodeId}/huggingface-access`,
      { method: 'PUT', body: JSON.stringify({ token }) }),
  clearHuggingFaceAccess: (nodeId: string) =>
    request<HuggingFaceAccessStatus>(`/api/admin/model-management/nodes/${nodeId}/huggingface-access`, { method: 'DELETE' }),
  prepareNodeHost: (nodeId: string) =>
    request<{ success: boolean; code: string }>(`/api/admin/model-management/nodes/${nodeId}/prepare`, { method: 'POST' }),
  discoverHuggingFaceModels: (search: string, sort: 'trending' | 'downloads' | 'recent', limit = 20) =>
    request<HuggingFaceDiscoveryResponse>(`/api/admin/model-management/hugging-face?search=${encodeURIComponent(search)}&sort=${sort}&limit=${limit}`),
  popularHuggingFaceModels: (kind: string) =>
    request<PopularModels>(`/api/admin/model-management/hugging-face/popular?kind=${encodeURIComponent(kind)}`),
  huggingFaceGgufVariants: (repository: string) =>
    request<{ repository: string; variants: GgufVariant[] }>(
      `/api/admin/model-management/hugging-face/gguf-variants?repository=${encodeURIComponent(repository)}`),
  inspectHuggingFaceRepository: (repository: string) =>
    request<HuggingFaceInspectionResponse>(
      `/api/admin/model-management/hugging-face/inspect?repository=${encodeURIComponent(repository)}`),
  checkManagedModelUpdates: (nodeId: string) =>
    request<ModelRevisionStatus[]>(`/api/admin/model-management/nodes/${nodeId}/upstream-updates`),
  modelManagementOverview: (nodeId: string) =>
    request<ModelManagementOverview>(`/api/admin/model-management/nodes/${nodeId}/overview`),
  nodeResourceDiagnostics: (nodeId: string) =>
    request<NodeResourceSnapshot>(`/api/admin/model-management/nodes/${nodeId}/resources`),
  inspectModelCapabilities: (providerModelName: string, runtime: string, maxModelLen?: number | null, maxOutputTokens?: number | null) =>
    request<ModelCapabilityProfile>(`/api/admin/model-management/capabilities?providerModelName=${encodeURIComponent(providerModelName)}&runtime=${encodeURIComponent(runtime)}${maxModelLen ? '&maxModelLen=' + maxModelLen : ''}${maxOutputTokens ? '&maxOutputTokens=' + maxOutputTokens : ''}`),
  suggestedModelProperties: (providerModelName: string, runtime: string, maxModelLen: number, maxNumSeqs: number, maxOutputTokens?: number | null) =>
    request<SuggestedModelProperties>(`/api/admin/model-management/suggested-properties?providerModelName=${encodeURIComponent(providerModelName)}&runtime=${encodeURIComponent(runtime)}&maxModelLen=${maxModelLen}&maxNumSeqs=${maxNumSeqs}${maxOutputTokens ? '&maxOutputTokens=' + maxOutputTokens : ''}`),
  updateModelProperties: (modelId: string, body: { supportsStreaming: boolean; supportsTools: boolean; supportsVision: boolean; supportsReasoning: boolean; contextWindowTokens: number | null; maxOutputTokens: number | null }) =>
    request<unknown>(`/api/admin/models/${modelId}/properties`, { method: 'PUT', body: JSON.stringify(body) }),
  configureNodeManagement: (nodeId: string, body: { managementBaseAddress?: string | null; bearerToken?: string | null; clearBearerToken?: boolean }) =>
    request<{ id: string; managementBaseAddress?: string | null; hasManagementCredential: boolean }>(`/api/admin/model-management/nodes/${nodeId}/configuration`, { method: 'PUT', body: JSON.stringify(body) }),
  installManagedModel: (nodeId: string, catalogId: string, body: { publicName?: string | null; port?: number | null; force?: boolean; extraArguments?: string[]; maxNumSeqs?: number; maxModelLen?: number | null; maxOutputTokens?: number | null; kvCacheDtype?: 'auto' | 'fp8' | null; cpuOffloadGiB?: number | null }) =>
    request<unknown>(`/api/admin/model-management/nodes/${nodeId}/models/${encodeURIComponent(catalogId)}/install`, { method: 'POST', body: JSON.stringify(body) }),
  installJobs: (nodeId: string) => request<ModelInstallJob[]>(`/api/admin/model-management/nodes/${nodeId}/install-jobs`),
  engines: (nodeId: string) => request<EnginesOverview>(`/api/admin/engines/nodes/${nodeId}`),
  checkEngineUpdates: (nodeId: string) => request<EngineUpdateCheck[]>(`/api/admin/engines/nodes/${nodeId}/check-updates`, { method: 'POST' }),
  engineJobs: (nodeId: string) => request<EngineJob[]>(`/api/admin/engines/nodes/${nodeId}/jobs`),
  startEngineJob: (nodeId: string, engineId: string, action: 'install' | 'update', restartModels = false) =>
    request<EngineJob>(`/api/admin/engines/nodes/${nodeId}/${encodeURIComponent(engineId)}/jobs`, { method: 'POST', body: JSON.stringify({ action, restartModels }) }),
  cancelEngineJob: (nodeId: string, jobId: string) => request<void>(`/api/admin/engines/nodes/${nodeId}/jobs/${jobId}`, { method: 'DELETE' }),
  removeEngine: (nodeId: string, engineId: string) =>
    request<{ message: string }>(`/api/admin/engines/nodes/${nodeId}/${encodeURIComponent(engineId)}`, { method: 'DELETE' }),
  saveEnginePolicy: (nodeId: string, engineId: string, policy: EngineSchedule) =>
    request<EnginePolicy>(`/api/admin/engines/nodes/${nodeId}/${encodeURIComponent(engineId)}/policy`, { method: 'PUT', body: JSON.stringify(policy) }),
  saveServerEnginePolicy: (nodeId: string, policy: EngineSchedule) =>
    request<EnginePolicy>(`/api/admin/engines/nodes/${nodeId}/policy`, { method: 'PUT', body: JSON.stringify(policy) }),
  modelStartJobs: (nodeId: string) => request<ModelStartJob[]>(`/api/admin/model-management/nodes/${nodeId}/start-jobs`),
  queueManagedStartJob: (deploymentId: string) => request<ModelStartJob>(
    `/api/admin/model-management/deployments/${deploymentId}/start-jobs`, { method: 'POST' }),
  cancelManagedStartJob: (nodeId: string, jobId: string) => request<void>(
    `/api/admin/model-management/nodes/${nodeId}/start-jobs/${jobId}`, { method: 'DELETE' }),
  queueModelInstall: (nodeId: string, catalogId: string, body: { providerModelName?: string | null; publicName?: string | null; port?: number | null; force?: boolean; runtime?: string; extraArguments?: string[]; maxNumSeqs?: number; maxModelLen?: number | null; maxOutputTokens?: number | null; kvCacheDtype?: 'auto' | 'fp8' | null; cpuOffloadGiB?: number | null; tensorParallelSize?: number | null; gpuDevices?: string | null; startAfterInstall?: boolean; declared?: { streaming?: boolean; tools?: boolean; vision?: boolean; reasoning?: boolean; contextWindow?: number | null; maxOutputTokens?: number | null; surface?: string } }) =>
    request<ModelInstallJob>(`/api/admin/model-management/nodes/${nodeId}/models/${encodeURIComponent(catalogId)}/install-jobs`, { method: 'POST', body: JSON.stringify(body) }),
  retryModelInstall: (nodeId: string, jobId: string) => request<ModelInstallJob>(
    `/api/admin/model-management/nodes/${nodeId}/install-jobs/${jobId}/retry`, { method: 'POST' }),
  finalizeModelInstall: (nodeId: string, jobId: string) => request<unknown>(`/api/admin/model-management/nodes/${nodeId}/install-jobs/${jobId}/finalize`, { method: 'POST' }),
  cancelModelInstall: (nodeId: string, jobId: string) => request<void>(`/api/admin/model-management/nodes/${nodeId}/install-jobs/${jobId}`, { method: 'DELETE' }),
  getSystemOneDefault: () => request<{ configuredModel: string | null; effectiveModel: string | null; options: string[] }>(
    '/api/admin/systemone/default'),
  setSystemOneDefault: (model: string | null) => request<{ configuredModel: string | null; effectiveModel: string | null; options: string[] }>(
    '/api/admin/systemone/default', { method: 'PUT', body: JSON.stringify({ model }) }),
  startManagedDeployment: (deploymentId: string) =>
    request<unknown>(`/api/admin/model-management/deployments/${deploymentId}/start`, { method: 'POST' }),
  /** 200 when the limits were only saved (model stopped); 202 with the background operation when the model restarts or starts. */
  configureManagedDeployment: (deploymentId: string, body: CapacityRequest) =>
    request<AdminOperation | { deployment: unknown; state: unknown }>(`/api/admin/model-management/deployments/${deploymentId}/configuration`, { method: 'PUT', body: JSON.stringify(body) }),
  activateManagedDeployment: (deploymentId: string) =>
    request<unknown>(`/api/admin/model-management/deployments/${deploymentId}/activate`, { method: 'POST' }),
  verifyManagedDeployment: (deploymentId: string) =>
    request<ModelVerification>(`/api/admin/model-management/deployments/${deploymentId}/verify`, { method: 'POST' }),
  stopManagedDeployment: (deploymentId: string) =>
    request<unknown>(`/api/admin/model-management/deployments/${deploymentId}/stop`, { method: 'POST' }),
  forceStopManagedDeployment: (deploymentId: string) =>
    request<unknown>(`/api/admin/model-management/deployments/${deploymentId}/force-stop`, { method: 'POST' }),
  queueVerify: (deploymentId: string) =>
    request<AdminOperation>(`/api/admin/model-management/deployments/${deploymentId}/verify-jobs`, { method: 'POST' }),
  queuePrepareHost: (nodeId: string) =>
    request<AdminOperation>(`/api/admin/model-management/nodes/${nodeId}/prepare-jobs`, { method: 'POST' }),
  adminOperations: () => request<AdminOperation[]>('/api/admin/operations'),
  queueManagedOperation: (kind: 'stop' | 'force-stop' | 'remove', deploymentId: string) =>
    request<AdminOperation>(`/api/admin/model-management/deployments/${deploymentId}/${kind}-jobs`, { method: 'POST' }),
  removeManagedDeployment: (deploymentId: string) =>
    request<void>(`/api/admin/model-management/deployments/${deploymentId}`, { method: 'DELETE' })
}
