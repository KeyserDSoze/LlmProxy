import { expect, test } from '@playwright/test'
import { installMockAdmin } from './support/mockAdmin'

test.beforeEach(async ({ page }) => { await installMockAdmin(page) })

test("shows, per server, what runs, what holds the memory and what could be freed", async ({ page }) => {
  await page.goto('/admin/dashboard')
  await page.getByRole('navigation', { name: 'Admin navigation' }).getByRole('button', { name: "What's running" }).click()
  await expect(page).toHaveURL(/\/admin\/running$/)

  const spark = page.getByRole('region', { name: 'spark-01' })
  await expect(spark.getByRole('img', { name: /Memory \(shared by CPU and GPU\): agic-code-fast 38\.5 GiB.*Other processes 30\.4 GiB/ })).toBeVisible()
  await expect(spark.getByText('Room for a new model:')).toContainText('21.8 GiB')
  await expect(spark.getByRole('row', { name: /agic-code-fast.*38\.5 GiB.*context 131[.,]072 tokens.*8 parallel requests.*30% of GPU memory reserved.*API on.*1840 requests/ })).toBeVisible()
  await expect(spark.getByRole('row', { name: 'ollama.service' })).toContainText('30.4 GiB')
  await expect(spark.getByRole('row', { name: 'ollama.service' })).toContainText('0.0.0.0:11434')
  await expect(spark.getByText('laya-english had no API requests in the last 7 days and holds 3.2 GiB', { exact: false })).toBeVisible()

  await spark.getByText('Installed but not running (1)').click()
  await expect(spark.getByText('qwen3-tts-base')).toBeVisible()

  await expect(page.getByRole('region', { name: 'spark-02' })).toContainText('Agent not answering')

  await spark.getByRole('row', { name: /^agic-code-fast/ }).getByRole('link', { name: 'Manage' }).click()
  await expect(page).toHaveURL(/\/admin\/models\?kind=OpenAi&panel=installed&node=node-1$/)
})

test('a failing overview is shown instead of an empty page', async ({ page }) => {
  await page.route('**/api/admin/fleet/overview', route => route.fulfill({ status: 500, contentType: 'application/json', body: '{"error":"boom"}' }))
  await page.goto('/admin/running')
  await expect(page.getByRole('alert')).toBeVisible()
})

test('a program LlmProxy did not start can be stopped, kept from starting at boot and brought back', async ({ page }) => {
  const sent: { path: string; body: unknown }[] = []
  let stopped = false
  const llama = { key: 'service:llmproxy-llama.service', kind: 'service', name: 'llmproxy-llama.service', programs: 'llama-server', user: 'root',
    memoryGiB: 57.5, startsAtBoot: true, ports: [{ address: '0.0.0.0', port: 8080, network: true }], protected: null }
  const ssh = { key: 'service:ssh.service', kind: 'service', name: 'ssh.service', programs: 'sshd', user: 'root', memoryGiB: 0,
    startsAtBoot: true, ports: [{ address: '0.0.0.0', port: 22, network: true }], protected: 'Needed to reach the server over the network.' }
  await page.route('**/api/admin/host-workloads/nodes/node-1**', route => {
    const request = route.request()
    if (request.method() === 'POST') {
      const path = new URL(request.url()).pathname.split('/').pop()!
      sent.push({ path, body: request.postDataJSON() })
      stopped = path === 'stop'
      return route.fulfill({ contentType: 'application/json', body: JSON.stringify({ message: stopped ? 'llmproxy-llama.service stopped and will not start at boot.' : 'llmproxy-llama.service started again.' }) })
    }
    return route.fulfill({ contentType: 'application/json', body: JSON.stringify({ supported: true, message: null,
      workloads: stopped ? [ssh] : [llama, ssh],
      stopped: stopped ? [{ key: llama.key, kind: 'service', name: llama.name, user: 'root', disabledAtBoot: true, stoppedAtUtc: '2026-11-12T10:00:00Z' }] : [] }) })
  })
  await page.goto('/admin/running')
  const spark = page.getByRole('region', { name: 'spark-01' })
  const row = spark.getByRole('row', { name: 'llmproxy-llama.service' })
  await expect(row).toContainText('57.5 GiB')
  await expect(row).toContainText('0.0.0.0:8080')
  await expect(row).toContainText('network')
  await expect(spark.getByRole('row', { name: 'ssh.service' })).toContainText('Needed to reach the server')
  await expect(spark.getByRole('row', { name: 'ssh.service' }).getByRole('button')).toHaveCount(0)

  await row.getByRole('button', { name: 'Stop…' }).click()
  const dialog = page.getByRole('dialog', { name: /Stop llmproxy-llama.service/ })
  await expect(dialog.getByLabel('Do not start it again when the server boots')).toBeChecked()
  await dialog.getByRole('button', { name: 'Stop it' }).click()

  await expect(spark.getByText('will not start at boot.')).toBeVisible()
  await spark.getByRole('button', { name: 'Start again' }).click()
  await expect(spark.getByRole('row', { name: 'llmproxy-llama.service' })).toBeVisible()
  expect(sent).toEqual([{ path: 'stop', body: { key: llama.key, disableAtBoot: true } }, { path: 'restore', body: { key: llama.key } }])
})

test('an Agent that cannot list programs keeps the plain memory list and says what to do', async ({ page }) => {
  await page.route('**/api/admin/host-workloads/nodes/**', route => route.fulfill({ contentType: 'application/json',
    body: JSON.stringify({ supported: false, message: "Update this server's Agent to see ports and to stop programs from here.", workloads: [], stopped: [] }) }))
  await page.goto('/admin/running')
  const spark = page.getByRole('region', { name: 'spark-01' })
  await expect(spark.getByRole('row', { name: /ollama.*ollama\.service.*GPU memory.*30\.4 GiB/ })).toBeVisible()
  await expect(spark.getByText("Update this server's Agent")).toBeVisible()
})
