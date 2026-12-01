import { defineConfig } from '@playwright/test';
const port = Number(process.env.LUMA_E2E_PORT ?? 5173);
const origin = `http://127.0.0.1:${port}`;
export default defineConfig({ testDir: './tests', timeout: 30000, use: { baseURL: origin, channel: 'msedge', viewport: { width: 1440, height: 1100 }, trace: 'retain-on-failure' }, webServer: { command: `npm run dev -- --port ${port}`, url: origin, reuseExistingServer: true }, workers: 1 });
