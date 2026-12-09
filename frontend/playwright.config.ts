import { defineConfig } from '@playwright/test'
export default defineConfig({
  testDir: './tests',
  workers: 1,
  reporter: process.env.CI ? [["list"], ["junit", { outputFile: "test-results/browser.xml" }]] : "list",
  use: {
    baseURL: process.env.MEDBRIDGE_BROWSER_URL,
    launchOptions: process.env.MEDBRIDGE_CHROMIUM
      ? { executablePath: process.env.MEDBRIDGE_CHROMIUM, args: ['--no-sandbox', '--disable-dev-shm-usage'] }
      : {},
  },
})
