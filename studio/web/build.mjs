import { build } from 'esbuild'
import { copyFile, mkdir, readFile, writeFile, rm } from 'node:fs/promises'
await rm('dist', { recursive: true, force: true })
await mkdir('dist')
await build({
  entryPoints: {
    studio: 'src/main.tsx',
    worker: 'node_modules/monaco-editor/esm/vs/editor/editor.worker.js',
  },
  outdir: 'dist',
  format: 'esm',
  splitting: true,
  target: 'chrome120',
  bundle: true,
  loader: { '.ttf': 'file', '.woff2': 'file', '.svg': 'dataurl' },
  minify: true,
  legalComments: 'eof',
  define: { 'process.env.NODE_ENV': '"production"' },
})
const notices = []
for (const library of [
  'react',
  'react-dom',
  'scheduler',
  'lucide-react',
  'dompurify',
  '@fontsource-variable/geist',
  'monaco-editor',
  '@vscode/diff',
  'marked',
]) {
  const prefix = `node_modules/${library}/`
  const { version } = JSON.parse(await readFile(prefix + 'package.json', 'utf8'))
  const license = await readFile(prefix + (library === 'marked' ? 'LICENSE.md' : 'LICENSE'), 'utf8')
  notices.push(`${library} ${version}\n\n${license}`)
}
notices.push(await readFile('node_modules/monaco-editor/ThirdPartyNotices.txt', 'utf8'))
await writeFile('dist/THIRD-PARTY-NOTICES.txt', notices.join('\n\n'))
await copyFile('index.html', 'dist/index.html')
