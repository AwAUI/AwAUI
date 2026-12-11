import * as path from 'path';
import * as vscode from 'vscode';
import { AwAuiLspClient } from './lspClient';

/**
 * Interactive Side-by-Side Live Preview Webview Panel for `.awaui` components (Phase 3).
 * Renders PNG frames streamed from `AwAUI.PreviewWorker` via `awaui-lsp`, forwards pointer/wheel/
 * keyboard/text input, syncs CSS cursors, toggles Dark/HC/ReducedMotion/RTL/Viewport presets,
 * supports Inspect click-to-source, Live Props editing, and live-as-you-type updates.
 */
export class AwAuiPreviewPanel implements vscode.Disposable {
    private static current: AwAuiPreviewPanel | undefined;

    private readonly panel: vscode.WebviewPanel;
    private readonly client: AwAuiLspClient;
    private activeDocumentUri: string;
    private updateTimer: ReturnType<typeof setTimeout> | undefined;
    private readonly disposables: vscode.Disposable[] = [];

    private constructor(client: AwAuiLspClient, document: vscode.TextDocument) {
        this.client = client;
        this.activeDocumentUri = document.uri.toString();

        this.panel = vscode.window.createWebviewPanel(
            'awauiPreview',
            `Preview: ${path.basename(document.fileName)}`,
            vscode.ViewColumn.Beside,
            {
                enableScripts: true,
                retainContextWhenHidden: true,
            }
        );

        this.panel.webview.html = this.buildHtml();

        this.panel.webview.onDidReceiveMessage(
            (msg: Record<string, unknown>) => { void this.handleWebviewMessage(msg); },
            undefined,
            this.disposables
        );

        this.panel.onDidDispose(() => this.dispose(), undefined, this.disposables);
        void this.openDocument(document);
    }

    public static show(client: AwAuiLspClient, document: vscode.TextDocument): AwAuiPreviewPanel {
        if (AwAuiPreviewPanel.current) {
            AwAuiPreviewPanel.current.panel.reveal(vscode.ViewColumn.Beside, true);
            void AwAuiPreviewPanel.current.openDocument(document);
            return AwAuiPreviewPanel.current;
        }
        AwAuiPreviewPanel.current = new AwAuiPreviewPanel(client, document);
        return AwAuiPreviewPanel.current;
    }

    public static onDocumentChanged(doc: vscode.TextDocument): void {
        if (!AwAuiPreviewPanel.current) { return; }
        const cfg = vscode.workspace.getConfiguration('awaui');
        if (!cfg.get<boolean>('preview.liveUpdate', true)) { return; }
        if (doc.languageId !== 'awaui' && !doc.fileName.endsWith('.css')) { return; }
        AwAuiPreviewPanel.current.scheduleLiveUpdate(doc);
    }

    private async openDocument(doc: vscode.TextDocument, variantId?: string): Promise<void> {
        this.activeDocumentUri = doc.uri.toString();
        this.panel.title = `Preview: ${path.basename(doc.fileName)}`;
        const result = await this.client.openPreview(this.activeDocumentUri, variantId);
        if (result) {
            void this.panel.webview.postMessage(result);
            if (doc.isDirty && result.type === 'frame') {
                await this.applyLiveUpdate(doc);
            }
        }
    }

    private scheduleLiveUpdate(doc: vscode.TextDocument): void {
        if (this.updateTimer) {
            clearTimeout(this.updateTimer);
        }
        this.updateTimer = setTimeout(() => {
            void this.applyLiveUpdate(doc);
        }, 120);
    }

    private async applyLiveUpdate(doc: vscode.TextDocument): Promise<void> {
        const result = await this.client.updatePreview(doc.uri.toString(), doc.getText());
        if (result) {
            void this.panel.webview.postMessage(result);
        }
    }

    private async handleWebviewMessage(msg: Record<string, unknown>): Promise<void> {
        const cmd = String(msg.cmd ?? '');
        if (cmd === 'selectVariant') {
            const doc = vscode.workspace.textDocuments.find((d) => d.uri.toString() === this.activeDocumentUri);
            if (doc) {
                await this.openDocument(doc, typeof msg.variantId === 'string' ? msg.variantId : undefined);
            }
            return;
        }

        if (cmd === 'jumpToSource') {
            const relPath = typeof msg.sourcePath === 'string' ? msg.sourcePath : '';
            if (relPath) {
                const folder = vscode.workspace.workspaceFolders?.[0]?.uri.fsPath;
                const full = path.isAbsolute(relPath) ? relPath : (folder ? path.join(folder, relPath) : relPath);
                try {
                    const targetDoc = await vscode.workspace.openTextDocument(vscode.Uri.file(full));
                    await vscode.window.showTextDocument(targetDoc, vscode.ViewColumn.One);
                } catch { /* ignore */ }
            }
            return;
        }

        const result = await this.client.sendPreviewCommand(msg);
        if (result) {
            void this.panel.webview.postMessage(result);
        }
    }

    public dispose(): void {
        if (this.updateTimer) {
            clearTimeout(this.updateTimer);
        }
        AwAuiPreviewPanel.current = undefined;
        void this.client.closePreview();
        while (this.disposables.length > 0) {
            this.disposables.pop()?.dispose();
        }
        try { this.panel.dispose(); } catch { /* ignore */ }
    }

    private buildHtml(): string {
        return `<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="UTF-8" />
<style>
  :root { color-scheme: light dark; }
  body { margin: 0; padding: 0; font-family: var(--vscode-font-family, system-ui); background: var(--vscode-editor-background); color: var(--vscode-foreground); display: flex; flex-direction: column; height: 100vh; overflow: hidden; }
  .toolbar { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; padding: 6px 10px; border-bottom: 1px solid var(--vscode-panel-border); background: var(--vscode-editorWidget-background); font-size: 12px; }
  .toolbar select, .toolbar button { background: var(--vscode-button-secondaryBackground); color: var(--vscode-button-secondaryForeground); border: 1px solid var(--vscode-panel-border); border-radius: 4px; padding: 3px 8px; cursor: pointer; font-size: 12px; }
  .toolbar button.active { background: var(--vscode-button-background); color: var(--vscode-button-foreground); }
  .badge { margin-left: auto; opacity: 0.75; font-family: monospace; font-size: 11px; }
  .workspace { flex: 1; display: flex; overflow: hidden; position: relative; }
  .stage { flex: 1; display: flex; align-items: center; justify-content: center; overflow: auto; padding: 20px; background-image: radial-gradient(rgba(128,128,128,0.18) 1px, transparent 1px); background-size: 16px 16px; position: relative; }
  .frame-wrap { position: relative; box-shadow: 0 8px 30px rgba(0,0,0,0.28); border-radius: 6px; overflow: hidden; border: 1px solid var(--vscode-panel-border); }
  canvas { display: block; outline: none; }
  .inspect-box { position: absolute; pointer-events: none; border: 2px solid #38bdf8; background: rgba(56,189,248,0.15); display: none; box-sizing: border-box; }
  .inspect-tip { position: absolute; bottom: 8px; left: 8px; background: rgba(15,23,42,0.92); color: #f8fafc; padding: 4px 8px; border-radius: 4px; font-family: monospace; font-size: 11px; display: none; }
  .error-banner { position: absolute; top: 8px; left: 12px; right: 12px; background: rgba(185,28,28,0.94); color: #fff; padding: 8px 12px; border-radius: 6px; font-family: monospace; font-size: 12px; display: none; z-index: 10; white-space: pre-wrap; max-height: 140px; overflow: auto; }
  .props-drawer { width: 220px; border-left: 1px solid var(--vscode-panel-border); background: var(--vscode-sideBar-background); padding: 10px; overflow-y: auto; display: none; font-size: 12px; }
  .props-drawer.open { display: block; }
  .prop-row { margin-bottom: 8px; }
  .prop-row label { display: block; font-size: 11px; opacity: 0.8; margin-bottom: 2px; }
  .prop-row input { width: 100%; box-sizing: border-box; background: var(--vscode-input-background); color: var(--vscode-input-foreground); border: 1px solid var(--vscode-input-border); border-radius: 3px; padding: 3px 6px; }
</style>
</head>
<body>
  <div class="toolbar">
    <select id="variantSelect" title="Preview Variant"></select>
    <select id="sizeSelect" title="Viewport Preset">
      <option value="640x420">Default (640×420)</option>
      <option value="375x812">Mobile (375×812)</option>
      <option value="768x1024">Tablet (768×1024)</option>
      <option value="1280x800">Desktop (1280×800)</option>
    </select>
    <select id="scaleSelect" title="Device Pixel Ratio">
      <option value="1">1×</option>
      <option value="2">2×</option>
    </select>
    <button id="btnDark" title="Toggle Dark Mode">Dark</button>
    <button id="btnHc" title="Toggle High Contrast">HC</button>
    <button id="btnRtl" title="Toggle RTL">RTL</button>
    <button id="btnInspect" title="Inspect & Click-to-Source">Inspect</button>
    <button id="btnProps" title="Live Props">Props</button>
    <button id="btnStep" title="Step Animation +16ms">Step 16ms</button>
    <span class="badge" id="statusBadge">Loading preview...</span>
  </div>
  <div class="workspace">
    <div class="error-banner" id="errorBanner"></div>
    <div class="stage">
      <div class="frame-wrap">
        <canvas id="canvas" tabindex="0" width="640" height="420"></canvas>
        <div class="inspect-box" id="inspectBox"></div>
        <div class="inspect-tip" id="inspectTip"></div>
      </div>
    </div>
    <div class="props-drawer" id="propsDrawer"></div>
  </div>
<script>
  const vscode = acquireVsCodeApi();
  const canvas = document.getElementById('canvas');
  const ctx = canvas.getContext('2d');
  const errorBanner = document.getElementById('errorBanner');
  const statusBadge = document.getElementById('statusBadge');
  const variantSelect = document.getElementById('variantSelect');
  const sizeSelect = document.getElementById('sizeSelect');
  const scaleSelect = document.getElementById('scaleSelect');
  const inspectBox = document.getElementById('inspectBox');
  const inspectTip = document.getElementById('inspectTip');
  const propsDrawer = document.getElementById('propsDrawer');

  let dark = false, highContrast = false, rtl = false, inspectMode = false, currentScale = 1.0, lastInspect = null;
  let moveInFlight = false, pendingMove = null;

  function setError(msg) {
    if (msg) { errorBanner.textContent = msg; errorBanner.style.display = 'block'; }
    else { errorBanner.style.display = 'none'; }
  }

  window.addEventListener('message', (ev) => {
    const msg = ev.data || {};
    if (moveInFlight && (msg.type === 'frame' || msg.type === 'inspectResult' || msg.type === 'error')) {
      moveInFlight = false;
      if (pendingMove) {
        const next = pendingMove;
        pendingMove = null;
        moveInFlight = true;
        vscode.postMessage(next);
      }
    }
    if (msg.type === 'error' || msg.type === 'compileError') {
      setError(msg.error || 'Preview error');
      return;
    }
    if (msg.type === 'inspectResult') {
      const info = msg.info;
      lastInspect = info;
      if (info && info.Found) {
        inspectBox.style.display = 'block';
        inspectBox.style.left = info.X + 'px';
        inspectBox.style.top = info.Y + 'px';
        inspectBox.style.width = info.Width + 'px';
        inspectBox.style.height = info.Height + 'px';
        inspectTip.style.display = 'block';
        inspectTip.textContent = '<' + info.Tag + '> ' + (info.ComponentName || '') + (info.SourcePath ? ' (' + info.SourcePath + ')' : '');
      } else {
        inspectBox.style.display = 'none';
        inspectTip.style.display = 'none';
      }
      return;
    }
    if (msg.type === 'frame') {
      setError(msg.error || null);
      if (msg.pngBase64) {
        const img = new Image();
        img.onload = () => {
          currentScale = msg.scale || 1.0;
          canvas.width = img.width;
          canvas.height = img.height;
          canvas.style.width = (img.width / currentScale) + 'px';
          canvas.style.height = (img.height / currentScale) + 'px';
          ctx.drawImage(img, 0, 0);
        };
        img.src = 'data:image/png;base64,' + msg.pngBase64;
      }
      if (msg.cursor) { canvas.style.cursor = inspectMode ? 'crosshair' : msg.cursor; }
      statusBadge.textContent = (msg.width || 0) + '×' + (msg.height || 0) + ' · ' + (msg.frameMs ?? 0) + 'ms';
      if (Array.isArray(msg.variants) && msg.variants.length > 0) {
        variantSelect.innerHTML = '';
        for (const v of msg.variants) {
          const opt = document.createElement('option');
          opt.value = v.Id;
          opt.textContent = v.Name + ' (' + v.Width + '×' + v.Height + ')';
          variantSelect.appendChild(opt);
        }
      }
      if (Array.isArray(msg.props)) {
        propsDrawer.innerHTML = '<strong>Live Props</strong><hr/>';
        for (const p of msg.props) {
          const row = document.createElement('div');
          row.className = 'prop-row';
          const lbl = document.createElement('label');
          lbl.textContent = p.Name + ' (' + p.TypeName + ')';
          const inp = document.createElement('input');
          if (p.TypeName === 'Boolean') {
            inp.type = 'checkbox';
            inp.style.width = 'auto';
            inp.checked = String(p.CurrentValue).toLowerCase() === 'true';
            inp.addEventListener('change', () => vscode.postMessage({ cmd: 'setProp', name: p.Name, value: String(inp.checked) }));
          } else {
            inp.value = p.CurrentValue ?? '';
            inp.addEventListener('change', () => vscode.postMessage({ cmd: 'setProp', name: p.Name, value: inp.value }));
          }
          row.appendChild(lbl);
          row.appendChild(inp);
          propsDrawer.appendChild(row);
        }
      }
    }
  });

  function canvasCoords(e) {
    const r = canvas.getBoundingClientRect();
    return { x: e.clientX - r.left, y: e.clientY - r.top };
  }

  canvas.addEventListener('mousemove', (e) => {
    const pt = canvasCoords(e);
    const payload = inspectMode
      ? { cmd: 'inspect', x: pt.x, y: pt.y }
      : { cmd: 'pointer', kind: 'move', x: pt.x, y: pt.y, button: -1, buttons: e.buttons };
    if (moveInFlight) {
      pendingMove = payload;
      return;
    }
    moveInFlight = true;
    vscode.postMessage(payload);
  });
  canvas.addEventListener('mousedown', (e) => {
    canvas.focus();
    const pt = canvasCoords(e);
    if (inspectMode && lastInspect && lastInspect.SourcePath) {
      vscode.postMessage({ cmd: 'jumpToSource', sourcePath: lastInspect.SourcePath });
      return;
    }
    vscode.postMessage({ cmd: 'pointer', kind: 'down', x: pt.x, y: pt.y, button: e.button, buttons: e.buttons });
  });
  canvas.addEventListener('mouseup', (e) => {
    if (inspectMode) return;
    const pt = canvasCoords(e);
    vscode.postMessage({ cmd: 'pointer', kind: 'up', x: pt.x, y: pt.y, button: e.button, buttons: e.buttons });
  });
  canvas.addEventListener('mouseleave', () => {
    vscode.postMessage({ cmd: 'pointer', kind: 'leave', x: 0, y: 0, button: -1, buttons: 0 });
  });
  canvas.addEventListener('wheel', (e) => {
    e.preventDefault();
    const pt = canvasCoords(e);
    vscode.postMessage({ cmd: 'wheel', x: pt.x, y: pt.y, deltaY: e.deltaY, deltaX: e.deltaX });
  }, { passive: false });
  canvas.addEventListener('keydown', (e) => {
    vscode.postMessage({ cmd: 'key', kind: 'down', key: e.key, shift: e.shiftKey, ctrl: e.ctrlKey, alt: e.altKey, meta: e.metaKey });
    if (e.key.length === 1 && !e.ctrlKey && !e.metaKey) {
      vscode.postMessage({ cmd: 'text', text: e.key });
    }
  });

  variantSelect.addEventListener('change', () => vscode.postMessage({ cmd: 'selectVariant', variantId: variantSelect.value }));
  sizeSelect.addEventListener('change', () => {
    const [w, h] = sizeSelect.value.split('x').map(Number);
    vscode.postMessage({ cmd: 'env', width: w, height: h });
  });
  scaleSelect.addEventListener('change', () => {
    vscode.postMessage({ cmd: 'env', scale: Number(scaleSelect.value) });
  });
  document.getElementById('btnDark').addEventListener('click', (e) => {
    dark = !dark;
    e.target.classList.toggle('active', dark);
    vscode.postMessage({ cmd: 'env', dark });
  });
  document.getElementById('btnHc').addEventListener('click', (e) => {
    highContrast = !highContrast;
    e.target.classList.toggle('active', highContrast);
    vscode.postMessage({ cmd: 'env', highContrast });
  });
  document.getElementById('btnRtl').addEventListener('click', (e) => {
    rtl = !rtl;
    e.target.classList.toggle('active', rtl);
    vscode.postMessage({ cmd: 'env', rtl });
  });
  document.getElementById('btnInspect').addEventListener('click', (e) => {
    inspectMode = !inspectMode;
    e.target.classList.toggle('active', inspectMode);
    if (!inspectMode) { inspectBox.style.display = 'none'; inspectTip.style.display = 'none'; }
  });
  document.getElementById('btnProps').addEventListener('click', (e) => {
    propsDrawer.classList.toggle('open');
    e.target.classList.toggle('active', propsDrawer.classList.contains('open'));
  });
  document.getElementById('btnStep').addEventListener('click', () => vscode.postMessage({ cmd: 'stepAnimation', deltaMs: 16 }));
</script>
</body>
</html>`;
    }
}
