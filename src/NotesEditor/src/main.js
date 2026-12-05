// The Notes editor page. The host app (desk: WebView2, phone: Android WebView) loads a note into it and gets
// the Markdown back as you type. Messages are plain objects:
//   host -> editor: { type: 'load', doc, markdown, assetBase, readOnly }   { type: 'image', req, url | error }
//   editor -> host: { type: 'ready' }  { type: 'changed', doc, markdown }  { type: 'image', req, name, mime, data }
//                   { type: 'link', href }
import { Crepe } from '@milkdown/crepe';
import '@milkdown/crepe/theme/common/style.css';
import '@milkdown/crepe/theme/frame-dark.css';
import './sidecar.css';

const root = document.getElementById('editor');
let crepe = null;
let doc = null;        // the note being edited (the host's id for it)
let assetBase = '';    // where the note's relative image paths are served from
let lastSent = '';
let timer = null;
let nextReq = 1;
const pending = new Map();

function post(msg) {
  if (window.chrome?.webview) window.chrome.webview.postMessage(msg);
  else if (window.SideCarHost) window.SideCarHost.post(JSON.stringify(msg));
}

// Pasted or dropped images: the host saves them next to the note and returns the relative path to put in the Markdown.
function upload(file) {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onerror = () => reject(reader.error);
    reader.onload = () => {
      const req = nextReq++;
      pending.set(req, { resolve, reject });
      post({ type: 'image', req, name: file.name || 'image', mime: file.type, data: String(reader.result).split(',')[1] });
    };
    reader.readAsDataURL(file);
  });
}

// Relative paths (assets/x.png) are shown from the note's folder; full URLs as they are.
const proxy = (url) => (/^[a-z][a-z0-9+.-]*:/i.test(url) || url.startsWith('/') ? url : assetBase + url);

async function load(msg) {
  clearTimeout(timer);
  if (crepe) { await crepe.destroy(); crepe = null; }
  root.innerHTML = '';
  doc = msg.doc;
  assetBase = msg.assetBase || '';
  lastSent = msg.markdown || '';
  const c = new Crepe({
    root,
    defaultValue: lastSent,
    featureConfigs: {
      [Crepe.Feature.ImageBlock]: { onUpload: upload, inlineOnUpload: upload, blockOnUpload: upload, proxyDomURL: proxy },
      [Crepe.Feature.Placeholder]: { text: "Type '/' for commands", mode: 'block' },
    },
    features: { [Crepe.Feature.AI]: false, [Crepe.Feature.TopBar]: false },
  });
  c.on((l) => l.markdownUpdated((_, markdown) => {
    if (markdown === lastSent) return;
    clearTimeout(timer);
    const forDoc = doc;
    timer = setTimeout(() => { lastSent = markdown; post({ type: 'changed', doc: forDoc, markdown }); }, 500);
  }));
  await c.create();
  c.setReadonly(!!msg.readOnly);
  crepe = c;
  if (msg.focus) root.querySelector('.ProseMirror')?.focus();
}

// Flush a pending save right away (the host asks before switching notes or closing).
function flush() {
  if (!crepe || !timer) return;
  clearTimeout(timer);
  timer = null;
  const markdown = crepe.getMarkdown();
  if (markdown !== lastSent) { lastSent = markdown; post({ type: 'changed', doc, markdown }); }
}

function receive(msg) {
  if (typeof msg === 'string') msg = JSON.parse(msg);
  if (msg.type === 'load') load(msg);
  else if (msg.type === 'flush') flush();
  else if (msg.type === 'image') {
    const p = pending.get(msg.req);
    pending.delete(msg.req);
    if (p) msg.url ? p.resolve(msg.url) : p.reject(new Error(msg.error || 'Image not saved'));
  }
}

window.sidecar = { receive };
window.chrome?.webview?.addEventListener('message', (e) => receive(e.data));

// Ctrl/Cmd+click (or a tap on the phone's link tooltip) opens links in the host's browser, not in the editor.
document.addEventListener('click', (e) => {
  const a = e.target.closest?.('a[href]');
  if (!a || !(e.ctrlKey || e.metaKey || !a.closest('.ProseMirror'))) return;
  e.preventDefault();
  post({ type: 'link', href: a.getAttribute('href') });
}, true);

post({ type: 'ready' });
