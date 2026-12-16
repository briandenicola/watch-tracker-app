import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import tailwindcss from '@tailwindcss/vite'
import { VitePWA } from 'vite-plugin-pwa'
import { fileURLToPath } from 'url'

export default defineConfig({
  plugins: [
    vue(),
    tailwindcss(),
    VitePWA({
      registerType: 'autoUpdate',
      manifest: {
        name: 'Watch Tracker',
        short_name: 'Watches',
        description: 'Track your watch collection',
        theme_color: '#1a1a1a',
        background_color: '#1a1a1a',
        display: 'standalone',
        icons: [
          { src: '/pwa-192x192.png', sizes: '192x192', type: 'image/png' },
          { src: '/pwa-512x512.png', sizes: '512x512', type: 'image/png' },
          { src: '/pwa-512x512.png', sizes: '512x512', type: 'image/png', purpose: 'maskable' },
        ],
      },
      workbox: {
        navigateFallbackDenylist: [/^\/api\//, /^\/uploads\//, /^\/hubs\//],
        runtimeCaching: [
          {
            urlPattern: ({ url }) => url.pathname.startsWith('/api/advisor/watchpatrol'),
            handler: 'NetworkOnly',
          },
          {
            // A cached "still running" job would leave a page waiting on news it
            // already has; job status is only worth reading fresh.
            urlPattern: ({ url }) => url.pathname.startsWith('/api/jobs'),
            handler: 'NetworkOnly',
          },
          {
            urlPattern: /^.*\/api\/.*/i,
            handler: 'NetworkFirst',
            options: { cacheName: 'api-cache', expiration: { maxEntries: 100, maxAgeSeconds: 300 } },
          },
          {
            urlPattern: /^.*\/uploads\/.+\.(jpg|jpeg|png|gif|webp)$/i,
            handler: 'CacheFirst',
            options: { cacheName: 'image-cache', expiration: { maxEntries: 200, maxAgeSeconds: 60 * 60 * 24 * 30 } },
          },
        ],
      },
    }),
  ],
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
    },
  },
  server: {
    port: 5173,
    proxy: {
      '/api': { target: 'http://localhost:5062', changeOrigin: true },
      '/uploads': { target: 'http://localhost:5062', changeOrigin: true },
      '/hubs': { target: 'http://localhost:5062', changeOrigin: true, ws: true },
      // A share link is rendered by Vite in dev, except for ?format=json, which
      // only the API can answer — so that one variant is proxied through.
      '/s': {
        target: 'http://localhost:5062',
        changeOrigin: true,
        bypass: (req) => (/[?&]format=json(&|$)/i.test(req.url ?? '') ? undefined : '/index.html'),
      },
    },
  },
})
