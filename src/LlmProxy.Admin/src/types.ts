/** Never contains the token itself, only where it comes from and the verified account. */
export type HuggingFaceAccessStatus = {
  configured: boolean
  source: 'none' | 'environment' | 'admin'
  account?: string | null
  verified: boolean
  updatedAtUtc?: string | null
}

export type Overview = {
  nodes: { total: number; healthy: number; degraded: number; unhealthy: number; draining: number }
  models: number
  deployments: number
  activeRequests: number
  requestsToday: number
}

export type RoutingSettings = {
  strategy: 'WeightedLeastLoaded' | 'RoundRobin' | 'WeightedRoundRobin'
  supportedStrategies: Array<'WeightedLeastLoaded' | 'RoundRobin' | 'WeightedRoundRobin'>
  updatedAtUtc?: string
}

export type RoutingTuningSettings = {
  warmupSamples: number
  ttftTargetMilliseconds: number
  ttftPenaltyWeight: number
  failurePenaltyWeight: number
  externalLoadPenaltyWeight: number
  queuePenaltyWeight: number
  kvCacheThreshold: number
  kvCachePenaltyWeight: number
  degradedNodePenalty: number
  unknownNodePenalty: number
  updatedAtUtc?: string
}

export type DeploymentPerformanceSnapshot = {
  deploymentId: string
  sampleCount: number
  ewmaTimeToFirstByteMilliseconds?: number | null
  ewmaDurationMilliseconds?: number | null
  infrastructureFailureScore: number
  lastObservedAtUtc?: string | null
}

export type NodeRuntimeMetricsSnapshot = {
  nodeId: string
  available: boolean
  modelName?: string | null
  runningRequests: number
  waitingRequests: number
  kvCacheUsageRatio?: number | null
  promptTokensTotal?: number | null
  generationTokensTotal?: number | null
  collectedAtUtc?: string | null
  lastAttemptAtUtc?: string | null
  error?: string | null
}

export type NodeHardwareMetricsSnapshot = {
  nodeId: string
  available: boolean
  gpuCount: number
  averageGpuUtilizationPercent?: number | null
  maxGpuUtilizationPercent?: number | null
  framebufferUsedMiB?: number | null
  framebufferFreeMiB?: number | null
  framebufferUsageRatio?: number | null
  maxTemperatureCelsius?: number | null
  totalPowerUsageWatts?: number | null
  collectedAtUtc?: string | null
  lastAttemptAtUtc?: string | null
  error?: string | null
}

export type EndpointProbe = {
  url: string
  success: boolean
  statusCode?: number | null
  latencyMilliseconds: number
  error?: string | null
}

export type NodeConnectionTest = {
  nodeId: string
  nodeName: string
  serviceRoot: string
  probeMode?: 'agent' | 'inference'
  healthUrl: string
  modelsUrl: string | null
  chatCompletionsUrl: string | null
  responsesUrl: string | null
  success: boolean
  health: EndpointProbe
  openAi: EndpointProbe
}

export type NodeMaintenanceStatus = {
  nodeId: string
  nodeName: string
  nodeStatus: string
  enabled: boolean
  provider: string
  coordinationAvailable: boolean
  admissionBlocked: boolean
  activeRequests: number
  drained: boolean
}

export type NodeMaintenanceResponse = {
  status: NodeMaintenanceStatus
  coordinationPending?: boolean
  repairedCoordination?: boolean
  health?: EndpointProbe
  models?: EndpointProbe
  warmups?: EndpointProbe[]
}

export type AgentDownloads = {
  version: string
  bootstrap: string
  bootstrapChecksum: string
  x64: string
  x64Checksum: string
  arm64: string
  arm64Checksum: string
}

export type AgentPairingInvitation = { enrollmentToken: string; expiresAtUtc: string }
export type PairedNodeStatus = { nodeId: string; mode: 'direct' | 'outbound'; lastHeartbeatAtUtc?: string | null; agentVersion?: string | null; desiredAgentVersion?: string | null; agentUpdateStatus?: string | null; agentUpgradeTargetVersion?: string | null; agentUpgradeMaintenanceStage?: string | null; tunnelConnected?: boolean; hasRecoverySecret?: boolean; recoverySecretCreatedAtUtc?: string | null }
export type AgentRecoverySecret = { nodeId: string; recoveryToken: string; recoverySecretCreatedAtUtc?: string | null }

export type ManagedBenchmarkJob = {
  id: string
  deploymentId: string
  status: 'pending' | 'running' | 'completed' | 'failed' | 'cancelled'
  requestedAtUtc: string
  startedAtUtc?: string | null
  completedAtUtc?: string | null
  reportJson?: string | null
  error?: string | null
}

export type Node = {
  id: string
  name: string
  baseAddress: string
  hardwareMetricsBaseAddress?: string | null
  managementBaseAddress?: string | null
  hasManagementCredential?: boolean
  hasUpstreamCredential?: boolean
  enabled: boolean
  status: string
  weight: number
  maxConcurrency: number
  lastHealthCheckUtc?: string | null
  lastHealthyAtUtc?: string | null
  lastHealthLatencyMilliseconds?: number | null
  lastHealthError?: string | null
  consecutiveHealthSuccesses: number
  consecutiveHealthFailures: number
}

export type Model = {
  id: string
  publicName: string
  providerModelName: string
  supportsStreaming: boolean
  supportsTools: boolean
  surface: 'OpenAi' | 'SystemOne' | 'ImageGeneration' | 'SpeechSynthesis' | 'AudioTranscription' | 'Embedding' | 'Realtime' | 'MusicGeneration'
  enabled: boolean
  /** Declared properties clients read on GET /v1/models/details; null when nobody declared them. */
  supportsVision?: boolean
  supportsReasoning?: boolean
  contextWindowTokens?: number | null
  maxOutputTokens?: number | null
}

export type Deployment = {
  id: string
  nodeId: string
  modelId: string
  enabled: boolean
  routingDesired?: boolean
  activationStartJobId?: string | null
  weight: number
  maxConcurrency?: number | null
  runtimeBaseAddress?: string | null
  catalogModelId?: string | null
  managedInstallationId?: string | null
  recommendedMaxConcurrency?: number | null
  benchmarkP95TtftMilliseconds?: number | null
  benchmarkP95DurationMilliseconds?: number | null
  sustainableOutputTokensPerSecond?: number | null
  benchmarkSource?: string | null
  benchmarkMeasuredAtUtc?: string | null
}

export type NodeCapacitySnapshot = {
  id: string
  name: string
  maxConcurrency: number
  activeRequests: number
  localActiveRequests?: number
  remaining: number
  capacityProvider?: string
  coordinationAvailable?: boolean
  admissionBlocked?: boolean
}

export type DeploymentCapacitySnapshot = {
  id: string
  nodeId: string
  modelId: string
  enabled: boolean
  maxConcurrency?: number | null
  effectiveMaxConcurrency: number
  activeRequests: number
  recommendedMaxConcurrency?: number | null
  benchmarkP95TtftMilliseconds?: number | null
  benchmarkP95DurationMilliseconds?: number | null
  sustainableOutputTokensPerSecond?: number | null
  benchmarkSource?: string | null
  benchmarkMeasuredAtUtc?: string | null
}

export type CapacitySnapshot = {
  nodes: NodeCapacitySnapshot[]
  deployments: DeploymentCapacitySnapshot[]
}

export type CapacityProfileInput = {
  recommendedMaxConcurrency: number
  p95TtftMilliseconds?: number | null
  p95DurationMilliseconds?: number | null
  sustainableOutputTokensPerSecond?: number | null
  benchmarkSource: string
  measuredAtUtc: string
}

export type ApiCredential = {
  id: string
  name: string
  keyPrefix: string
  enabled: boolean
  createdAtUtc: string
  expiresAtUtc?: string | null
  lastUsedAtUtc?: string | null
  usageGroupId?: string | null
  kind?: 'organization' | 'personal'
  enforceCallerGovernance?: boolean
  ownerTenantId?: string | null
  ownerObjectId?: string | null
  ownerPrincipalName?: string | null
  secretAvailable?: boolean
  /** Browser origins (CORS) allowed to use this key, in addition to the site-wide list. */
  allowedOrigins?: string[]
}

export type CorsSettings = {
  allowedOrigins: string[]
  maxAgeSeconds: number
  updatedAtUtc?: string | null
}

export type GovernanceCredential = ApiCredential & {
  usageGroupId?: string | null
}

export type CreatedApiCredential = ApiCredential & {
  secret: string
}

export type IdentityUserSummary = {
  tenantId: string
  objectId: string
  principalName?: string | null
  credentialCount: number
  activeCredentialCount: number
  lastUsedAtUtc?: string | null
  firstCredentialCreatedAtUtc: string
}

export type UserRateLimitPolicy = {
  id: string
  ownerTenantId: string
  ownerObjectId: string
  principalName?: string | null
  logicalModel?: string | null
  requestsPerWindow: number
  windowSeconds: number
  outputTokensPerWindow?: number | null
  maxOutputTokensPerRequest?: number | null
  enabled: boolean
  createdAtUtc: string
  updatedAtUtc: string
}

export type UsageGroup = {
  id: string
  name: string
  description?: string | null
  createdAtUtc: string
  updatedAtUtc: string
  credentialCount: number
  userCount: number
}

export type RateLimitPolicy = {
  id: string
  apiCredentialId: string
  credentialName?: string | null
  keyPrefix?: string | null
  logicalModel?: string | null
  requestsPerWindow: number
  windowSeconds: number
  outputTokensPerWindow?: number | null
  maxOutputTokensPerRequest?: number | null
  enabled: boolean
  createdAtUtc: string
  updatedAtUtc: string
}

export type UsageGroupSummary = {
  usageGroupId?: string | null
  name: string
  requestCount: number
  errorCount: number
  inputTokens: number
  outputTokens: number
  totalTokens: number
  rateLimitedRequests: number
  averageTtftMilliseconds?: number | null
  averageDurationMilliseconds?: number | null
}

export type UsageCredentialSummary = {
  apiCredentialId: string
  name: string
  keyPrefix?: string | null
  usageGroupId?: string | null
  requestCount: number
  errorCount: number
  inputTokens: number
  outputTokens: number
  totalTokens: number
  rateLimitedRequests: number
}

export type UsageModelSummary = {
  logicalModel: string
  requestCount: number
  errorCount: number
  inputTokens: number
  outputTokens: number
  totalTokens: number
  rateLimitedRequests: number
}

export type UsageReport = {
  windowDays: number
  sinceUtc: string
  windowGranularity: 'utc_day'
  rawRetentionDays: number
  rollupRetentionDays: number
  rawRequestCount: number
  rolledUpRequestCount: number
  historicalRollupsUsed: boolean
  requestCount: number
  errorCount: number
  inputTokens: number
  outputTokens: number
  totalTokens: number
  rateLimitedRequests: number
  capacityExhaustedRequests: number
  groups: UsageGroupSummary[]
  credentials: UsageCredentialSummary[]
  models: UsageModelSummary[]
}

export type RequestMetric = {
  id: number
  requestId: string
  startedAtUtc: string
  logicalModel: string
  surface: string
  deploymentId?: string | null
  nodeId?: string | null
  apiCredentialId?: string | null
  usageGroupId?: string | null
  statusCode: number
  durationMilliseconds: number
  attemptCount: number
  isStreaming: boolean
  upstreamHeaderMilliseconds?: number | null
  timeToFirstByteMilliseconds?: number | null
  inputTokens?: number | null
  outputTokens?: number | null
  totalTokens?: number | null
  errorCode?: string | null
}

export type ModelMetricSummary = {
  logicalModel: string
  requestCount: number
  errorCount: number
  averageDurationMilliseconds?: number | null
  averageTimeToFirstByteMilliseconds?: number | null
  outputTokens: number
}

export type NodeMetricSummary = {
  nodeId: string
  requestCount: number
  errorCount: number
  averageDurationMilliseconds?: number | null
  p95DurationMilliseconds?: number | null
  outputTokens: number
}

export type MetricsSummary = {
  windowHours: number
  sinceUtc: string
  requestCount: number
  successCount: number
  errorCount: number
  successRatePercent: number
  p50DurationMilliseconds?: number | null
  p95DurationMilliseconds?: number | null
  p50TimeToFirstByteMilliseconds?: number | null
  p95TimeToFirstByteMilliseconds?: number | null
  averageUpstreamHeaderMilliseconds?: number | null
  inputTokens: number
  outputTokens: number
  totalTokens: number
  tokenObservedRequests: number
  failoverRequests: number
  streamingRequests: number
  byModel: ModelMetricSummary[]
  byNode: NodeMetricSummary[]
}

export type AuditEvent = {
  id: number
  occurredAtUtc: string
  actor: string
  action: string
  entityType: string
  entityId: string
  sourceIp?: string | null
  detailsJson?: string | null
}


export type AdminSession = {
  canWrite: boolean
  roles: string[]
}

export type RevealedApiCredential = {
  id: string
  name: string
  keyPrefix: string
  secret: string
}

export type SystemOneStatus = {
  enabled: boolean
  baseAddress?: string | null
  upstreamEndpoint?: string | null
  publicEndpoint: string
  apiKeyConfigured: boolean
  timeoutSeconds: number
  configurationError?: string | null
  models?: string[]
  defaultModel?: string | null
}

export type AdminTestResult = {
  requestId: string
  success: boolean
  statusCode: number
  latencyMilliseconds: number
  requestBody?: string
  responseBody?: string
  responseContentType?: string | null
  upstreamEndpoint?: string
  logicalModel?: string
  providerModel?: string
  deploymentId?: string
  nodeId?: string
  nodeName?: string
  error?: string
  message?: string
}

export type ContentLogSummary = {
  id: number
  requestId: string
  startedAtUtc: string
  completedAtUtc: string
  surface: string
  method: string
  path: string
  logicalModel?: string | null
  apiCredentialId?: string | null
  statusCode: number
  requestContentType?: string | null
  responseContentType?: string | null
}

export type ContentLogPage = {
  items: ContentLogSummary[]
  total: number
  page: number
  pageSize: number
}

export type ContentLogDetail = ContentLogSummary & {
  requestBody: string
  responseBody: string
  deploymentId?: string | null
  nodeId?: string | null
  usageGroupId?: string | null
  attemptCount?: number | null
  isStreaming?: boolean | null
  timeToFirstByteMilliseconds?: number | null
  inputTokens?: number | null
  outputTokens?: number | null
  totalTokens?: number | null
  errorCode?: string | null
}

export type ContentLogSettings = {
  retentionDays: number
  updatedAtUtc: string
  minimumRetentionDays: number
  maximumRetentionDays: number
  cleanupIntervalHours: number
}

export type ContentLogCleanupResult = {
  startedAtUtc: string
  completedAtUtc: string
  retentionDays: number
  cutoffUtc: string
  deletedLogs: number
}


export type PlatformUserAccessSettings = {
  provisioningMode: 'automatic' | 'manual'
  updatedAtUtc: string
  configuredTenantId?: string | null
}

export type PlatformUser = {
  id: string
  tenantId: string
  objectId: string
  principalName?: string | null
  displayName?: string | null
  usageGroupId?: string | null
  usageGroupName?: string | null
  enabled: boolean
  provisioningSource: 'automatic' | 'admin' | 'migration' | string
  createdAtUtc: string
  lastSeenAtUtc?: string | null
  disabledAtUtc?: string | null
  credentialCount: number
  activeCredentialCount: number
  lastCredentialUsedAtUtc?: string | null
  requestCount30d: number
  errorCount30d: number
}


export type UsageGroupRateLimitPolicy = {
  id: string
  usageGroupId: string
  usageGroupName?: string | null
  logicalModel?: string | null
  requestsPerWindow: number
  windowSeconds: number
  outputTokensPerWindow?: number | null
  maxOutputTokensPerRequest?: number | null
  enabled: boolean
  createdAtUtc: string
  updatedAtUtc: string
}

export type UserUsageSummary = {
  tenantId: string
  objectId: string
  principalName?: string | null
  displayName?: string | null
  usageGroupId?: string | null
  requestCount: number
  errorCount: number
  inputTokens: number
  outputTokens: number
  totalTokens: number
  rateLimitedRequests: number
}


export type ModelCapabilityFeature = {
  model: 'supported' | 'unsupported' | 'unknown' | 'not-applicable'
  serving: 'supported' | 'unsupported' | 'partial' | 'unverified' | 'unknown'
  explanation: string
}
export type ModelCapabilityProfile = {
  providerModelName: string
  runtime: string
  source: string
  modelCardUrl?: string | null
  chat: ModelCapabilityFeature
  toolCalling: ModelCapabilityFeature
  streaming: ModelCapabilityFeature
  vision: ModelCapabilityFeature
  thinking: ModelCapabilityFeature
  audioTranscription?: ModelCapabilityFeature | null
  nativeContextTokens?: number | null
  extendedContextTokens?: number | null
  servingContextTokens?: number | null
  maximumOutputTokens?: number | null
  notes: string
}

export type DeployableModel = {
  runtime?: 'vllm' | 'llama.cpp' | 'sglang' | 'airllm' | 'faster-whisper' | 'laya' | 'kokoro' | 'qwen-tts' | 'diffusers' | 'acestep'
  id: string
  displayName: string
  providerModelName: string
  family: string
  license: string
  sourceUrl: string
  parameterBillions: number
  contextTokens: number
  precision: string
  minimumGpuMemoryGiB: number
  recommendedGpuMemoryGiB: number
  minimumSystemMemoryGiB: number
  recommendedSystemMemoryGiB: number
  diskGiB: number
  minimumGpuCount: number
  recommendedGpuCount: number
  supportsStreaming: boolean
  supportsTools: boolean
  tags: string[]
  surface?: 'OpenAi' | 'SystemOne' | 'ImageGeneration' | 'SpeechSynthesis' | 'AudioTranscription' | 'Embedding' | 'Realtime' | 'MusicGeneration'
  notes: string
}

export type ModelCompatibility = {
  status: 'unknown' | 'insufficient' | 'tight' | 'fits'
  summary: string
  reasons: string[]
  suggestedTensorParallelSize: number
}

export type GpuInventory = {
  name: string
  memoryTotalGiB: number
  memoryFreeGiB: number
  driverVersion?: string | null
  computeCapability?: string | null
  memoryType?: 'dedicated' | 'unified' | 'unknown'
  utilizationPercent?: number | null
  temperatureCelsius?: number | null
  powerWatts?: number | null
}

export type HardwareInventory = {
  hostname: string
  operatingSystem?: string | null
  architecture?: string | null
  cpuLogicalCores: number
  cpuUtilizationPercent?: number | null
  systemMemoryTotalGiB: number
  systemMemoryAvailableGiB: number
  diskTotalGiB: number
  diskAvailableGiB: number
  gpus?: GpuInventory[] | null
  runtime?: string | null
  runtimeVersion?: string | null
  readiness?: {
    dockerInstalled: boolean
    dockerDaemonReady: boolean
    nvidiaDriverDetected: boolean
    nvidiaToolkitReady: boolean
    issues: string[]
  } | null
}

export type FamilyProfileInfo = {
  id: string
  title: string
  source: string
  verifiedOn: string
  appliedArguments: string[]
  overriddenByOperator: string[]
  requirement?: string | null
  enabled: boolean
}

export type ProbeCheck = { id: 'chat' | 'reasoning' | 'streaming' | 'tools' | string; status: 'ok' | 'warning' | 'failed' | 'inconclusive' | string; detail: string }

export type ModelVerification = {
  deploymentId: string
  model: string
  checkedAtUtc: string
  durationMilliseconds: number
  checks: ProbeCheck[]
}

export type ManagedModelState = {
  familyProfile?: FamilyProfileInfo | null
  runtime?: string
  maxNumSeqs?: number | null
  maxModelLen?: number | null
  maxOutputTokens?: number | null
  sourceRevision?: string | null
  modelFile?: string | null
  kvCacheDtype?: string | null
  cpuOffloadGiB?: number | null
  gpuMemoryUtilization?: number | null
  gpuDevices?: string | null
  installationId: string
  catalogModelId?: string | null
  providerModelName?: string | null
  status: string
  runtimeBaseAddress?: string | null
  port?: number | null
  error?: string | null
  /** What the operator last asked for; a reboot leaves it true, which is why the Agent starts the model again. */
  desiredRunning?: boolean | null
  /** Set while the Agent restarts a model that should be running. */
  autoStart?: 'waiting' | 'starting' | 'retrying' | 'gave_up' | null
  autoStartDetail?: string | null
}

export type DeploymentRuntimeMetricsSnapshot = {
  deploymentId: string
  nodeId: string
  available: boolean
  runtime?: string | null
  modelName?: string | null
  runningRequests: number
  waitingRequests: number
  cacheUsageRatio?: number | null
  promptTokensTotal?: number | null
  generationTokensTotal?: number | null
  collectedAtUtc?: string | null
  error?: string | null
}

export type ManagedInstallation = {
  runtime?: string
  id: string
  modelId: string
  logicalModel?: string | null
  providerModelName?: string | null
  catalogModelId?: string | null
  managedInstallationId?: string | null
  runtimeBaseAddress?: string | null
  enabled: boolean
  agentStatus: string
  runtimeMetrics?: DeploymentRuntimeMetricsSnapshot | null
  agentState?: ManagedModelState | null
  capabilities?: ModelCapabilityProfile | null
  /** Kind of model: OpenAi (text), Embedding, ImageGeneration, SpeechSynthesis, MusicGeneration, AudioTranscription, Realtime. */
  surface?: string
  /** What /v1/models/details publishes for this model. */
  properties?: ModelProperties | null
}

export type ModelRouteDiagnosis = {
  model: string
  code: string
  message: string
  nextAction: 'models' | 'installations' | 'servers' | 'routing' | string
  logicalModelEnabled: boolean
  deployments: Array<{
    deploymentId: string
    nodeId: string
    nodeName: string
    nodeStatus: string
    nodeEnabled: boolean
    routingEnabled: boolean
    managed: boolean
    code: string
    message: string
    nextAction: string
    lastHealthError?: string | null
  }>
}

export type ModelStartJob = {
  id: string
  installationId: string
  status: 'queued' | 'starting' | 'completed' | 'failed' | 'cancelled' | 'interrupted'
  detail: string
  error?: string | null
  result?: { status: string; runtimeBaseAddress?: string | null } | null
  createdAtUtc: string
  completedAtUtc?: string | null
}

export type ModelInstallJob = {
  id: string
  request: { catalogModelId: string; providerModelName: string; runtime: string; publicName?: string | null; port?: number | null; extraArguments?: string[]; maxNumSeqs?: number | null; maxModelLen?: number | null; maxOutputTokens?: number | null; tensorParallelSize?: number; gpuDevices?: string | null; startAfterInstall?: boolean }
  status: 'queued' | 'running' | 'completed' | 'failed' | 'cancelled' | 'interrupted'
  stage: string
  percent?: number | null
  detail: string
  completedBytes?: number | null
  totalBytes?: number | null
  result?: ManagedModelState | null
  error?: string | null
  createdAtUtc: string
  completedAtUtc?: string | null
  /** Kind of model this job installs (set by the gateway). */
  surface?: string | null
}
export type GgufVariant = {
  quantization: string
  fileName: string
  parts?: number
  sizeBytes?: number | null
}
export type HuggingFaceEngineSuggestion = { runtime: 'vllm' | 'llama.cpp'; reason: string; contextTokens: number }
export type HuggingFaceInspection = {
  id: string
  found: boolean
  gated: boolean
  private: boolean
  license?: string | null
  pipelineTag?: string | null
  libraryName?: string | null
  architecture?: string | null
  parameterCount?: number | null
  precision?: string | null
  weightsBytes?: number | null
  contextLength?: number | null
  quantization?: string | null
  multimodal: boolean
  hasGguf: boolean
  hasSafetensors: boolean
  ggufVariants: GgufVariant[]
  suggestion?: HuggingFaceEngineSuggestion | null
  url: string
}
export type HuggingFaceQuantizedBuild = {
  id: string
  format: string
  downloads: number
  likes: number
  parameterCount?: number | null
  lastModified?: string | null
}
export type HuggingFaceInspectionResponse = {
  inspection: HuggingFaceInspection
  quantizedBuilds: HuggingFaceQuantizedBuild[]
}
export type HuggingFaceModel = {
  id: string
  revision?: string | null
  lastModified?: string | null
  downloads: number
  likes: number
  trendingScore?: number | null
  pipelineTag?: string | null
  gated: boolean
  private: boolean
  license?: string | null
  url: string
  hasGguf?: boolean
}
export type HuggingFaceDiscoveryResponse = {
  source: string
  discoveredAtUtc: string
  verifiedForLocalRuntime: boolean
  models: HuggingFaceModel[]
}
export type PopularModel = {
  id: string
  downloads: number
  likes: number
  lastModified?: string | null
  license?: string | null
  gated: boolean
  url: string
  runtime?: NonNullable<DeployableModel['runtime']> | null
  catalogModelId?: string | null
  reason?: 'adapter' | 'format' | 'newer_engine' | 'no_engine' | null
}
export type PopularModels = { kind: string; installable: PopularModel[]; other: PopularModel[] }
export type ModelRevisionStatus = {
  installationId: string
  providerModelName: string
  sourceRevision?: string | null
  update: {
    id: string
    cachedRevision?: string | null
    latestRevision?: string | null
    updatedUpstream?: boolean | null
    message: string
    lastModified?: string | null
  }
}

export type ManagementKey = {
  id: string; name: string; keyPrefix: string; access: 'read' | 'manage'; status: 'active' | 'expired' | 'revoked'
  createdAtUtc: string; createdBy: string; expiresAtUtc: string; revokedAtUtc?: string | null; lastUsedAtUtc?: string | null
}
export type CreatedManagementKey = { id: string; name: string; access: 'read' | 'manage'; expiresAtUtc: string; secret: string }

export type FleetSegment = { kind: 'model' | 'other' | 'system' | 'reserve' | 'free'; label?: string | null; gib: number }
export type FleetPool = { kind: 'unified' | 'system' | 'gpu'; totalGiB: number; freeGiB: number; segments: FleetSegment[] }
export type FleetModel = {
  deploymentId?: string | null
  installationId?: string | null
  name: string
  providerModelName?: string | null
  surface: string
  runtime?: string | null
  status: string
  active: boolean
  routed: boolean
  memoryGiB?: number | null
  contextTokens?: number | null
  parallel?: number | null
  gpuMemoryFraction?: number | null
  requestsLast7Days: number
  lastRequestAtUtc?: string | null
  runningRequests?: number | null
  waitingRequests?: number | null
  cacheUsageRatio?: number | null
}
export type FleetAdvice = { code: string; severity: 'warning' | 'info'; model?: string | null; surface?: string | null; gib?: number | null; values?: Record<string, string> | null }
export type FleetNode = {
  id: string
  name: string
  status: string
  enabled: boolean
  managed: boolean
  agentOnline: boolean
  agentVersion?: string | null
  error?: string | null
  memoryAttributed: boolean
  accelerator?: string | null
  diskFreeGiB?: number | null
  diskTotalGiB?: number | null
  headroomGiB?: number | null
  pools: FleetPool[]
  models: FleetModel[]
  others: Array<{ name: string; unit?: string | null; gib: number; source: 'gpu' | 'process' | 'container' }>
  advice: FleetAdvice[]
}
export type FleetOverview = { observedAtUtc: string; nodes: FleetNode[] }

export type NodeResourceSnapshot = {
  observedAtUtc: string
  containers: Array<{ name: string; installationId?: string | null; modelName?: string | null; runtime?: string | null; dockerMemoryGiB?: number | null }>
  recentVllmMemoryFailures: Array<{ installationId: string; modelName: string; gpuIndex: number; freeAtStartupGiB: number; requestedAtStartupGiB: number; shortfallAtStartupGiB: number }>
  gpuProcesses: Array<{ gpuIndex: number; pid: number; processName: string; processType: string; reportedGpuMemoryGiB?: number | null }>
  thermal?: {
    checkedAtUtc: string
    sensorAvailable: boolean
    startupLimitCelsius: number
    maximumObservedCelsius?: number | null
    startupBlocked: boolean
    explanation: string
  }
  warnings: string[]
}
export type ModelManagementOverview = {
  node: {
    id: string
    name: string
    managementBaseAddress?: string | null
    hasManagementCredential: boolean
  }
  agentAvailable: boolean
  inventoryStale?: boolean
  agentError?: string | null
  hardware?: HardwareInventory | null
  catalog: Array<{ model: DeployableModel; compatibility: ModelCompatibility; capabilities?: ModelCapabilityProfile }>
  installations: ManagedInstallation[]
}

export type UpdateJobStatus = {
  id: string
  version: string
  requestedAtUtc: string
  scheduledForUtc: string
  status: 'Pending' | 'Running' | 'Succeeded' | 'Failed' | 'Cancelled' | string
  startedAtUtc?: string | null
  completedAtUtc?: string | null
  error?: string | null
  exitCode?: number | null
  upgradePath?: string[] | null
  currentStep?: string | null
}

export type AvailableProductRelease = {
  version: string
  title: string
  publishedAtUtc: string
  releaseUrl: string
  isNewer: boolean
  updateMode: 'standard' | 'custom' | string
  updateTitle: string
  updateDescription: string
  requiresHostRestart: boolean
  operatorCommand: string
}

export type ProductUpdatePolicy = {
  mode: 'manual' | 'asap' | 'nightly' | 'weekly' | 'monthly'
  timeZoneId: string
  localHour: number
  localMinute: number
  dayOfWeek: number
  dayOfMonth: number
  lastCheckedAtUtc?: string | null
  lastScheduledAtUtc?: string | null
  lastScheduledVersion?: string | null
  lastError?: string | null
  updatedAtUtc: string
}

export type ProductUpdateOverview = {
  currentVersion: string
  agentAvailable: boolean
  policy: ProductUpdatePolicy
  agent?: {
    installedVersion?: string | null
    activeJob?: UpdateJobStatus | null
    recentJobs: UpdateJobStatus[]
  } | null
  releases: AvailableProductRelease[]
}

/** What Installed → Capacity sends. A missing output cap or GPU fraction keeps the runtime's current value. */
export type CapacityRequest = {
  maxModelLen: number
  maxNumSeqs: number
  maxOutputTokens: number | null
  gpuMemoryUtilization?: number | null
  /** Restart (or start) the model now with the new limits; otherwise they are saved for the next start. */
  applyNow?: boolean
  /** With applyNow, a stopped model is only updated, not started. */
  keepStopped?: boolean
  /** Also change the context clients read on /v1/models/details. */
  syncPublishedContext?: boolean
}

export type AdminOperation = {
  id: string
  kind: string
  title: string
  nodeId?: string | null
  deploymentId?: string | null
  status: 'Running' | 'Succeeded' | 'Failed'
  detail: string
  error?: string | null
  startedAtUtc: string
  finishedAtUtc?: string | null
  /** Result payload of an operation that produces one (capability checks). */
  data?: unknown
}

/** What API clients are told about a model: capabilities and limits, declared by the operator. */
export type ModelProperties = {
  streaming: boolean
  tools: boolean
  vision: boolean
  reasoning: boolean
  contextWindow?: number | null
  maxOutputTokens?: number | null
}

export type SuggestedModelProperties = {
  repository: string
  quantization?: string | null
  properties: ModelProperties
  source: string
  evidence: string[]
  hubContextTokens?: number | null
}

export type EngineSchedule = {
  autoUpdate: boolean
  updateAtLocal: string
  timeZone: string
  restartModels: boolean
  frequency: 'daily' | 'weekly' | 'interval'
  intervalMinutes: number
  /** 0 (Sunday) to 6, for a weekly schedule. */
  weekday: number
  checkOnly: boolean
}

export type HostPort = { address: string; port: number; network: boolean }
export type HostWorkload = {
  key: string
  kind: 'service' | 'user-service' | 'container' | 'process'
  name: string
  programs?: string | null
  user?: string | null
  memoryGiB: number
  startsAtBoot?: boolean | null
  ports: HostPort[]
  protected?: string | null
}
export type StoppedWorkload = { key: string; kind: string; name: string; user?: string | null; disabledAtBoot: boolean; stoppedAtUtc: string }
export type HostWorkloadList = { supported: boolean; message?: string | null; workloads: HostWorkload[]; stopped: StoppedWorkload[] }

export type EnginePolicy = {
  autoUpdate: boolean
  frequency?: 'daily' | 'weekly' | 'interval' | string
  intervalMinutes?: number
  weekday?: number
  checkOnly?: boolean
  /** Local time of day, HH:mm, in `timeZone`. */
  updateAtLocal: string
  timeZone: string
  lastRunAtUtc?: string | null
  lastResult?: 'updated' | 'up_to_date' | 'skipped' | 'failed' | 'waiting' | string | null
  lastMessage?: string | null
  /** After an update that changed the image, restart the running models that use the engine. */
  restartModels?: boolean
}

export type RuntimeEngine = {
  id: string
  label: string
  description: string
  /** `pulled` from a registry, or `built` by the Agent from its bundled adapter. */
  source: 'pulled' | 'built'
  image: string
  installed: boolean
  version?: string | null
  revision?: string | null
  imageId?: string | null
  createdAtUtc?: string | null
  sizeBytes?: number | null
  runningContainers: number
  installations: number
  serves: string[]
}

export type EngineEntry = { engine: RuntimeEngine; policy: EnginePolicy }

export type EngineJob = {
  id: string
  engineId: string
  engineLabel?: string | null
  action: 'install' | 'update'
  status: 'queued' | 'running' | 'completed' | 'failed' | 'cancelled' | 'interrupted'
  detail: string
  error?: string | null
  result?: { changed: boolean; message: string } | null
  createdAtUtc: string
  completedAtUtc?: string | null
}

export type EnginesOverview = {
  agentConfigured: boolean
  agentAvailable: boolean
  agentError?: string | null
  serverPolicy?: EnginePolicy
  engines: EngineEntry[]
  jobs: EngineJob[]
}

export type EngineUpdateCheck = { id: string; status: 'up_to_date' | 'update_available' | 'unknown' | 'not_installed' | 'not_applicable'; detail?: string | null }
