import { build } from 'esbuild'
import { copyFile, mkdir, rm } from 'node:fs/promises'
await rm('dist', { recursive: true, force: true })
await mkdir('dist')
await build({
  entryPoints: {
    studio: 'src/main.tsx',
    worker: 'node_modules/monaco-editor/esm/vs/editor/editor.worker.js',
  }, outdir: 'dist', format: 'esm', splitting: true, target: 'chrome120', bundle: true,
  loader: { '.ttf': 'file', '.woff2': 'file', '.svg': 'dataurl' }, minify: true,
  legalComments: 'eof', define: { 'process.env.NODE_ENV': '"production"' }
})
await copyFile('index.html', 'dist/index.html')
