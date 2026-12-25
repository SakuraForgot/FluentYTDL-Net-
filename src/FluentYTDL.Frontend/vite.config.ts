import path from 'node:path'
import tailwindcss from '@tailwindcss/vite'
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

export default defineConfig({
  base: './',
  plugins: [react(), tailwindcss()],
  resolve: {
    alias: {
      '@': path.resolve(import.meta.dirname, './src'),
      '#': path.resolve(import.meta.dirname, './src'),
    },
  },
  server: {
    port: 5190,
    strictPort: true,
    host: '127.0.0.1',
  },
  build: {
    outDir: '../../out/dev-build/frontend-dist',
    emptyOutDir: true,
    sourcemap: false,
  },
})
