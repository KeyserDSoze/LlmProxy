import { expect, test } from '@playwright/test'
import { installMockAdmin } from './support/mockAdmin'

test.beforeEach(async ({ page }) => { await installMockAdmin(page) })

test('an administrator creates an administration key and sees its value only once', async ({ page }) => {
  let sent: unknown
  await page.route('**/api/admin/management-keys', route => {
    if (route.request().method() !== 'POST') return route.fallback()
    sent = route.request().postDataJSON()
    return route.fulfill({ contentType: 'application/json', body: JSON.stringify({ id: 'mkey-2', name: 'Release agent', access: 'manage', expiresAtUtc: '2026-12-19T09:00:00Z', secret: 'lpm_0123456789abcdef' }) })
  })
  await page.goto('/admin/credentials')
  const panel = page.getByRole('region', { name: 'Administration keys' })
  await expect(panel.getByRole('row', { name: /Maskyr agent.*Read and manage.*lpm_3f9a21bc.*active/ })).toBeVisible()

  await panel.getByRole('button', { name: 'Create administration key' }).click()
  const dialog = page.getByRole('dialog', { name: 'Create administration key' })
  await expect(dialog.getByLabel('Access')).toHaveValue('read')
  await dialog.getByLabel('Name').fill('Release agent')
  await dialog.getByLabel('Access').selectOption('manage')
  await dialog.getByLabel('Expires after (days)').fill('7')
  await dialog.getByRole('button', { name: 'Create key' }).click()

  expect(sent).toEqual({ name: 'Release agent', access: 'manage', expiresInDays: 7 })
  await expect(panel.getByText('lpm_0123456789abcdef', { exact: true })).toBeVisible()
  await expect(panel.locator('.managementConfig')).toContainText('/mcp')
  await expect(panel.locator('.managementConfig')).not.toContainText('lpm_0123456789abcdef')
  await panel.getByRole('button', { name: 'Close' }).click()
  await expect(panel.getByText('lpm_0123456789abcdef', { exact: true })).toHaveCount(0)
})

test('revoking asks first', async ({ page }) => {
  let revoked = false
  await page.route('**/api/admin/management-keys/mkey-1/revoke', route => { revoked = true; return route.fulfill({ status: 204 }) })
  await page.goto('/admin/credentials')
  page.once('dialog', dialog => void dialog.accept())
  await page.getByRole('region', { name: 'Administration keys' }).getByRole('button', { name: 'Revoke' }).click()
  await expect.poll(() => revoked).toBe(true)
})
