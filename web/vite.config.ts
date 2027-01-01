import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// البناء يخرج مباشرة إلى wwwroot فيخدمه نفس الـAPI بأمر واحد.
export default defineConfig({
  plugins: [react()],
  server: { proxy: { '/api': 'http://127.0.0.1:5099' } },
  build: { outDir: '../src/Bunyan.Api/wwwroot', emptyOutDir: true },
});
