import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

export default defineConfig({
  plugins: [react()],
  // While developing, the demo server answers the API calls.
  server: { proxy: { '/api': 'http://localhost:8080' } },
  // Nothing is inlined, so the server's content security policy can refuse all inline code.
  build: { assetsInlineLimit: 0 },
  test: { environment: 'jsdom' },
});
