import crypto from 'node:crypto';
import { expect, test } from '@playwright/test';

const API_BASE = 'http://127.0.0.1:5095';
const ADMIN_EMAIL = process.env.E2E_ADMIN_EMAIL ?? 'e2e.superadmin@gateway.test';
const ADMIN_PASSWORD = process.env.E2E_ADMIN_PASSWORD ?? 'E2e_Synthetic_Test_Pass!99';

function base32ToBytes(base32: string): Buffer {
  const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
  const cleaned = base32.trim().replace(/=+$/, '').toUpperCase().replace(/\s+/g, '');
  let bits = 0;
  let value = 0;
  const bytes: number[] = [];

  for (const ch of cleaned) {
    const idx = alphabet.indexOf(ch);
    if (idx < 0) throw new Error(`Invalid Base32 char: ${ch}`);
    value = (value << 5) | idx;
    bits += 5;
    if (bits >= 8) {
      bytes.push((value >> (bits - 8)) & 0xff);
      bits -= 8;
    }
  }
  return Buffer.from(bytes);
}

function computeTotp(base32Secret: string, timestampMs: number = Date.now()): string {
  const step = Math.floor(timestampMs / 1000 / 30);
  const counter = Buffer.alloc(8);
  counter.writeBigInt64BE(BigInt(step), 0);
  const key = base32ToBytes(base32Secret);
  const hmac = crypto.createHmac('sha1', key).update(counter).digest();
  const offset = hmac[19] & 0x0f;
  const binary =
    ((hmac[offset] & 0x7f) << 24) |
    ((hmac[offset + 1] & 0xff) << 16) |
    ((hmac[offset + 2] & 0xff) << 8) |
    (hmac[offset + 3] & 0xff);
  return String(binary % 1_000_000).padStart(6, '0');
}

test('full Payment Gateway browser E2E workflow across Auth, MFA, Dashboard, Merchant, Mock Payment, Refund, Webhooks, Audit Logs and Logout', async ({
  page,
  request,
}) => {
  // 1. Admin login with seeded Development SuperAdmin
  await page.goto('/login');
  await page.getByLabel('Administrator Email').fill(ADMIN_EMAIL);
  await page.locator('#password-input').fill(ADMIN_PASSWORD);
  await page.getByRole('button', { name: /Sign In/i }).click();

  await expect(page.getByRole('heading', { name: 'Platform Dashboard' })).toBeVisible();
  await expect(page.getByText('API Live')).toBeVisible();

  // 2. MFA enrollment and verification
  await page.getByRole('link', { name: 'Security & MFA' }).click();
  await expect(page.getByRole('heading', { name: 'Security & Multi-Factor Authentication' })).toBeVisible();

  await page.getByRole('button', { name: /Enable Two-Factor Authentication/i }).click();
  await expect(page.getByAltText('MFA TOTP QR Code')).toBeVisible();
  await page.getByRole('button', { name: /Show Manual Key/i }).click();

  const manualSecret = (await page.getByTestId('manual-totp-secret').textContent())!.trim();
  expect(manualSecret.length).toBeGreaterThanOrEqual(32);

  // Enroll with T-30s step so our next login step can use current step without same-step replay collision
  const enrollCode = computeTotp(manualSecret, Date.now() - 30_000);
  await page.getByLabel(/Verification Code/i).fill(enrollCode);
  await page.getByRole('button', { name: /Verify & Enable MFA/i }).click();

  await expect(page.getByTestId('recovery-codes-list')).toBeVisible();

  // Logout & verify MFA challenge on subsequent Admin login
  await page.getByRole('button', { name: 'Logout' }).click();
  await expect(page.getByRole('heading', { name: 'Payment Gateway Console' })).toBeVisible();

  await page.getByLabel('Administrator Email').fill(ADMIN_EMAIL);
  await page.locator('#password-input').fill(ADMIN_PASSWORD);
  await page.getByRole('button', { name: /Sign In/i }).click();

  await expect(page.getByText('Two-Factor Verification Required')).toBeVisible();
  const loginTotp = computeTotp(manualSecret, Date.now());
  await page.getByLabel(/Authenticator Code/i).fill(loginTotp);
  await page.getByRole('button', { name: /Verify & Complete Sign In/i }).click();

  // 3. Dashboard access after MFA-verified sign in (login preserves last route `/admin/mfa`, so navigate to Dashboard)
  await page.getByRole('link', { name: 'Dashboard' }).click();
  await expect(page.getByRole('heading', { name: 'Platform Dashboard' })).toBeVisible();

  // 4. Merchant creation via UI
  await page.goto('/admin/merchants/new');
  await page.locator('#m-name').fill('Playwright E2E Shop');
  await page.locator('#m-curr').fill('USD, INR');
  await page.locator('#m-prov').fill('mock');
  await page.getByRole('button', { name: 'Create Merchant' }).click();

  await expect(page.getByRole('heading', { name: 'Playwright E2E Shop' })).toBeVisible();
  await expect(page.getByText('Active').first()).toBeVisible();

  // 5. Generate API Key via UI & create Mock Provider Payment
  await page.getByRole('link', { name: 'API Credentials' }).click();
  await page.getByRole('button', { name: /Generate API Key/i }).click();

  await page.locator('#cred-name').fill('Playwright E2E Key');
  for (const scope of ['refunds:read', 'refunds:write', 'webhooks:read', 'webhooks:write']) {
    await page.locator('label.checkbox-pill', { hasText: scope }).locator('input[type="checkbox"]').check();
  }
  await page.getByRole('button', { name: 'Generate Key' }).click();

  const secretBox = page.locator('.secret-reveal-box code');
  await expect(secretBox).toBeVisible();
  const merchantApiKey = (await secretBox.textContent())!.trim();
  expect(merchantApiKey.startsWith('pg_test_')).toBe(true);

  const paymentResp = await request.post(`${API_BASE}/api/v1/payments`, {
    headers: {
      Authorization: `Bearer ${merchantApiKey}`,
      'Idempotency-Key': `e2e-pay-${Date.now()}`,
    },
    data: {
      amount: 1200,
      currency: 'USD',
      merchantReference: `E2E-ORD-${Date.now()}`,
      description: 'Playwright E2E Mock Payment',
      captureImmediately: true,
    },
  });
  expect(paymentResp.ok()).toBe(true);
  const paymentDto = (await paymentResp.json()) as { publicId: string; status: string };
  expect(paymentDto.status).toBe('Captured');

  // Register a valid non-SSRF merchant webhook endpoint so Webhook Management UI shows live data
  const webhookResp = await request.post(`${API_BASE}/api/v1/webhooks/endpoints`, {
    headers: {
      Authorization: `Bearer ${merchantApiKey}`,
    },
    data: {
      url: 'https://webhooks.example.com/e2e-events',
      subscribedEvents: ['payment.captured', 'refund.succeeded'],
    },
  });
  expect(webhookResp.ok()).toBe(true);

  // Verify Payment in Admin Payments page
  await page.getByRole('link', { name: 'Payments' }).click();
  await expect(page.getByText(paymentDto.publicId).first()).toBeVisible();

  // 6. Refund workflow via UI
  await page.getByRole('link', { name: 'Refunds' }).click();
  await page.getByRole('button', { name: /Initiate Refund/i }).click();
  await page.getByLabel('Select payment to refund').selectOption(paymentDto.publicId);
  await expect(page.getByText('Remaining Refundable:')).toBeVisible();
  await page.getByPlaceholder('Partial minor units (optional)').fill('400');
  await page.getByPlaceholder('Customer returned order').fill('Playwright E2E Partial Refund');
  await page.getByRole('button', { name: /Review & Confirm Refund/i }).click();
  await page.getByRole('button', { name: 'Confirm Refund', exact: true }).click();

  await expect(page.getByText(/ref_/).first()).toBeVisible();

  // 7. Webhook Management UI inspection
  await page.getByRole('link', { name: 'Webhooks' }).click();
  await expect(page.getByText('https://webhooks.example.com/e2e-events').first()).toBeVisible();

  // 8. Audit Log Access UI inspection
  await page.getByRole('link', { name: 'Logs & Monitoring' }).click();
  await page.getByRole('link', { name: 'Audit Logs' }).click();
  await expect(page.getByRole('heading', { name: 'Security & Operational Audit Logs' })).toBeVisible();
  await expect(page.getByText('auth.mfa_enrolled').first()).toBeVisible();

  // 9. Logout clears authenticated session & protects routes
  await page.getByRole('button', { name: 'Logout' }).click();
  await expect(page.getByRole('heading', { name: 'Payment Gateway Console' })).toBeVisible();

  await page.goto('/admin/dashboard');
  await expect(page).toHaveURL(/\/login/);
});
