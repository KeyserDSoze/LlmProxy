import { expect, test } from '@playwright/test'
import { installMockAdmin, models, deployments } from './support/mockAdmin'

test('each kind shows its most downloaded installable models and why the others are not offered', async ({ page }) => {
  await installMockAdmin(page)
  await page.goto('/admin/models?kind=SpeechSynthesis&panel=catalog')

  const ranking = page.getByRole('region', { name: 'Most downloaded on Hugging Face' })
  await expect(ranking.getByRole('row', { name: /Qwen3-TTS-12Hz-1.7B-Base/ })).toContainText('qwen-tts')
  await ranking.getByText('Popular but not installable here').click()
  await expect(ranking.getByRole('row', { name: /XTTS-v2/ })).toContainText('No engine here serves this model family yet')
  // Voice has no managed engine, so there is nothing to rank.
  await page.goto('/admin/models?kind=Realtime&panel=catalog')
  await expect(page.getByRole('heading', { name: 'Deployable model catalog' })).toBeVisible()
  await expect(ranking).toHaveCount(0)
})

test('a repository from the ranking installs on its media engine without chat settings', async ({ page }) => {
  await installMockAdmin(page)
  let posted: { url: string; body: Record<string, unknown> } | null = null
  await page.route('**/api/admin/model-management/nodes/*/models/custom/install-jobs', route => {
    posted = { url: route.request().url(), body: route.request().postDataJSON() }
    return route.fulfill({ status: 202, contentType: 'application/json', body: JSON.stringify({
      id: 'job-tts', status: 'queued', stage: 'queued', detail: 'Queued', createdAtUtc: '2026-10-11T10:00:00Z',
      surface: 'SpeechSynthesis', request: { catalogModelId: 'custom', providerModelName: 'someone/qwen3-tts-italian', runtime: 'qwen-tts' } }) })
  })
  await page.goto('/admin/models?kind=SpeechSynthesis&panel=catalog')
  await page.getByRole('button', { name: 'Install someone/qwen3-tts-italian' }).click()

  const dialog = page.getByRole('dialog')
  await expect(dialog.getByLabel('Inference engine')).toHaveValue('qwen-tts')
  await expect(dialog.getByRole('textbox', { name: 'Custom Hugging Face repository' })).toHaveValue('someone/qwen3-tts-italian')
  await expect(dialog.getByRole('spinbutton', { name: 'Maximum context' })).toHaveCount(0)
  await dialog.getByRole('checkbox', { name: /reviewed the model license/ }).check()
  await dialog.getByRole('button', { name: 'Download & install' }).click()

  await expect.poll(() => posted).not.toBeNull()
  expect(posted!.body).toMatchObject({ providerModelName: 'someone/qwen3-tts-italian', runtime: 'qwen-tts', force: true,
    gpuDevices: '0', maxModelLen: null, maxNumSeqs: 1, extraArguments: [], startAfterInstall: false })
  expect(posted!.body.declared).toBeUndefined()
})

test('custom installs are offered for every kind with a general engine', async ({ page }) => {
  await installMockAdmin(page)
  for (const [kind, label, engine] of [
    ['SpeechSynthesis', 'Install custom Qwen3-TTS model', 'qwen-tts'],
    ['ImageGeneration', 'Install custom Diffusers model', 'diffusers'],
    ['AudioTranscription', 'Install custom Whisper model', 'faster-whisper']
  ]) {
    await page.goto(`/admin/models?kind=${kind}&panel=catalog`)
    await page.getByRole('button', { name: label }).click()
    await expect(page.getByRole('dialog').getByLabel('Inference engine')).toHaveValue(engine)
  }
  await page.goto('/admin/models?kind=MusicGeneration&panel=catalog')
  await expect(page.getByRole('heading', { name: 'Deployable model catalog' })).toBeVisible()
  await expect(page.getByRole('button', { name: /Install custom/ })).toHaveCount(0)
})

test('the playground sends a voice description to a VoiceDesign model', async ({ page }) => {
  await installMockAdmin(page)
  await page.route('**/api/admin/models', route => route.request().method() === 'GET' ? route.fulfill({ contentType: 'application/json',
    body: JSON.stringify([...models, { id: 'model-design', publicName: 'design', providerModelName: 'Qwen/Qwen3-TTS-12Hz-1.7B-VoiceDesign', supportsStreaming: false, supportsTools: false, surface: 'SpeechSynthesis', enabled: true }]) }) : route.fallback())
  await page.route('**/api/admin/deployments', route => route.request().method() === 'GET' ? route.fulfill({ contentType: 'application/json',
    body: JSON.stringify([...deployments, { id: 'deployment-design', nodeId: 'node-1', modelId: 'model-design', enabled: true, weight: 1, maxConcurrency: 1 }]) }) : route.fallback())
  let body: Record<string, unknown> | null = null
  await page.route('**/api/admin/testing/speech', route => {
    body = route.request().postDataJSON()
    return route.fulfill({ contentType: 'audio/wav', body: Buffer.from('RIFF....WAVE') })
  })
  await page.goto('/admin/playground?tab=speech')
  await page.getByLabel('Voice instructions').fill('An elderly man, hoarse and ironic')
  await page.getByRole('button', { name: 'Run speech test' }).click()

  await expect(page.getByLabel('Generated speech')).toBeVisible()
  expect(body).toMatchObject({ model: 'design', voice: 'default', instructions: 'An elderly man, hoarse and ironic' })
})
