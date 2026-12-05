// Bundles the editor into one offline HTML file and copies it into the desk and phone apps.
import { build } from 'esbuild';
import { mkdirSync, writeFileSync } from 'node:fs';

const out = await build({
  entryPoints: ['src/main.js'], bundle: true, minify: true, write: false, outdir: 'dist', format: 'iife',
  loader: { '.woff': 'dataurl', '.woff2': 'dataurl', '.ttf': 'dataurl', '.svg': 'dataurl', '.png': 'dataurl' },
  legalComments: 'none',
});
const js = out.outputFiles.find((f) => f.path.endsWith('.js')).text;
const css = out.outputFiles.find((f) => f.path.endsWith('.css'))?.text ?? '';
const html = `<!doctype html><html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Note</title><style>${css}</style></head><body><div id="editor"></div><script>${js.replaceAll('</script', '<\/script')}</script></body></html>`;
for (const dir of ['dist', '../SideCarDesk/Assets', '../../android/app/src/main/assets']) {
  mkdirSync(dir, { recursive: true });
  writeFileSync(`${dir}/notes-editor.html`, html);
}
console.log(`notes-editor.html: ${(html.length / 1024).toFixed(0)} KB`);
