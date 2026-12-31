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
  await expect(spark.getByRole('row', { name: /ollama.*ollama\.service.*GPU memory.*30\.4 GiB/ })).toBeVisible()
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
