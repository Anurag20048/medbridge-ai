import { defineConfig } from 'vite'
import tailwindcss from '@tailwindcss/vite'
const backend = process.env.MEDBRIDGE_API_TARGET ?? "http://127.0.0.1:5080"
export default defineConfig({
  plugins: [tailwindcss()],
  server: {
    strictPort: true,
    host: "127.0.0.1",
    proxy: {
      '/api': backend,
      '/openapi': backend,
      '/updates': { target: backend, ws: true },
    },
  },
})
