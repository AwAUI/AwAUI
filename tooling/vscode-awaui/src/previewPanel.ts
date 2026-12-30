import * as crypto from 'crypto';
import * as fs from 'fs';
import * as path from 'path';
import * as vscode from 'vscode';
import { AwAuiLspClient, normalizeUri } from './lspClient';

const AWAUI_PREVIEW_ATTR_REGEX = /\[\s*(?:[\w.:]+\.)?AwAuiPreview(?:Attribute)?\b/;

export function isCSharpDocument(doc: vscode.TextDocument): boolean {
    return doc.languageId === 'csharp' || doc.fileName.toLowerCase().endsWith('.cs');
}

export function isCSharpPreviewDocument(doc: vscode.TextDocument): boolean {
    if (!isCSharpDocument(doc)) { return false; }
    const text = doc.getText();
    return text.includes('AwAuiPreview') && AWAUI_PREVIEW_ATTR_REGEX.test(text);
}

export function isPreviewableDocument(doc: vscode.TextDocument): boolean {
    return doc.languageId === 'awaui' || isCSharpPreviewDocument(doc);
}

/**
 * Interactive Side-by-Side Live Preview Webview Panel for `.awaui` and pure C# (`[AwAuiPreview]`) components (Phase 3).
 * Renders PNG frames streamed from `AwAUI.PreviewWorker` via `awaui-lsp`, forwards pointer/wheel/
 * keyboard/text/IME/paste input, syncs CSS cursors, toggles Dark/HC/ReducedMotion/RTL/SafeMode/Pin/Viewport,
 * supports Inspect box-model & click-to-source, Live Props editing, PNG screenshot export, and live updates.
 */
export class AwAuiPreviewPanel implements vscode.Disposable {
    private static current: AwAuiPreviewPanel | undefined;

    private readonly panel: vscode.WebviewPanel;
    private readonly client: AwAuiLspClient;
    private readonly sessionId: string;
    private activeDocumentUri: string;
    private activeDocumentFsPath: string;
    private activeVariantId: string | undefined;
    private disableProjectCode = false;
    private pinned = false;
    private webviewReady = false;
    private pendingOpen: { doc: vscode.TextDocument; variantId?: string } | undefined;
    private updateTimer: ReturnType<typeof setTimeout> | undefined;
    private updateInFlight = false;
    private queuedUpdateDoc: vscode.TextDocument | undefined;
    private disposed = false;
    private readonly disposables: vscode.Disposable[] = [];

    private constructor(client: AwAuiLspClient, document: vscode.TextDocument) {
        this.client = client;
        this.sessionId = `vscode-${Date.now()}-${Math.random().toString(36).slice(2, 8)}`;
        this.activeDocumentUri = normalizeUri(document.uri);
        this.activeDocumentFsPath = document.uri.scheme === 'file' ? document.uri.fsPath : '';

        this.panel = vscode.window.createWebviewPanel(
            'awauiPreview',
            `Preview: ${path.basename(document.fileName)}`,
            vscode.ViewColumn.Beside,
            {
                enableScripts: true,
                retainContextWhenHidden: true,
                localResourceRoots: [],
            }
        );

        this.panel.webview.html = this.buildHtml();

        this.panel.webview.onDidReceiveMessage(
            (msg: Record<string, unknown>) => { void this.handleWebviewMessage(msg); },
            undefined,
            this.disposables
        );

        this.panel.onDidDispose(() => this.dispose(), undefined, this.disposables);
        this.pendingOpen = { doc: document };
    }

    public static show(client: AwAuiLspClient, document: vscode.TextDocument): AwAuiPreviewPanel {
        if (AwAuiPreviewPanel.current && !AwAuiPreviewPanel.current.disposed) {
            AwAuiPreviewPanel.current.panel.reveal(vscode.ViewColumn.Beside, true);
            void AwAuiPreviewPanel.current.openDocument(document);
            return AwAuiPreviewPanel.current;
        }
        AwAuiPreviewPanel.current = new AwAuiPreviewPanel(client, document);
        return AwAuiPreviewPanel.current;
    }

    public static disposeCurrent(): void {
        if (AwAuiPreviewPanel.current) {
            AwAuiPreviewPanel.current.dispose();
        }
    }

    public static onActiveEditorChanged(editor: vscode.TextEditor | undefined): void {
        const current = AwAuiPreviewPanel.current;
        if (!current || current.disposed || current.pinned) { return; }
        if (!editor || !isPreviewableDocument(editor.document)) { return; }
        const uri = normalizeUri(editor.document.uri);
        if (uri !== current.activeDocumentUri) {
            void current.openDocument(editor.document);
        }
    }

    public static onDocumentChanged(event: vscode.TextDocumentChangeEvent): void {
        if (event.contentChanges.length === 0) { return; }
        const current = AwAuiPreviewPanel.current;
        if (!current || current.disposed) { return; }

        const cfg = vscode.workspace.getConfiguration('awaui');
        if (!cfg.get<boolean>('preview.liveUpdate', true)) { return; }

        const doc = event.document;
        const isCss = doc.fileName.toLowerCase().endsWith('.css');
        const isActivePreviewDoc =
            (doc.languageId === 'awaui' || isCSharpDocument(doc))
            && normalizeUri(doc.uri) === current.activeDocumentUri;
        if (!isCss && !isActivePreviewDoc) { return; }

        current.scheduleLiveUpdate(doc);
    }

    private postMessageSafe(msg: unknown): void {
        if (this.disposed) { return; }
        void this.panel.webview.postMessage(msg);
    }

    private async openDocument(doc: vscode.TextDocument, variantId?: string): Promise<void> {
        if (this.disposed) { return; }

        const docUri = normalizeUri(doc.uri);
        const docChanged = docUri !== this.activeDocumentUri;
        this.activeDocumentUri = docUri;
        this.activeDocumentFsPath = doc.uri.scheme === 'file' ? doc.uri.fsPath : '';
        if (variantId !== undefined) {
            this.activeVariantId = variantId;
        } else if (docChanged) {
            this.activeVariantId = undefined;
        }
        this.panel.title = `Preview: ${path.basename(doc.fileName)}`;

        if (!this.webviewReady) {
            this.pendingOpen = { doc, variantId: this.activeVariantId };
            return;
        }

        try {
            const result = await this.client.openPreview(doc.uri, {
                variantId: this.activeVariantId,
                sessionId: this.sessionId,
                text: doc.getText(),
                disableProjectCode: this.disableProjectCode,
            });
            if (this.disposed) { return; }
            if (result) {
                this.postMessageSafe(result);
            } else {
                this.postMessageSafe({ type: 'error', error: 'AwAUI Language Server is not available.' });
            }
        } catch (err) {
            this.postMessageSafe({ type: 'error', error: String(err) });
        }
    }

    private scheduleLiveUpdate(doc: vscode.TextDocument): void {
        if (this.disposed) { return; }
        if (this.updateTimer) {
            clearTimeout(this.updateTimer);
        }
        this.updateTimer = setTimeout(() => {
            this.updateTimer = undefined;
            void this.applyLiveUpdate(doc);
        }, 120);
    }

    private async applyLiveUpdate(doc: vscode.TextDocument): Promise<void> {
        if (this.disposed || !this.webviewReady) { return; }
        if (this.updateInFlight) {
            this.queuedUpdateDoc = doc;
            return;
        }

        this.updateInFlight = true;
        try {
            const result = await this.client.updatePreview(doc.uri, doc.getText(), this.sessionId);
            if (result && !this.disposed) {
                this.postMessageSafe(result);
            }
        } catch (err) {
            if (!this.disposed) {
                this.postMessageSafe({ type: 'error', error: String(err) });
            }
        } finally {
            this.updateInFlight = false;
            const nextDoc = this.queuedUpdateDoc;
            this.queuedUpdateDoc = undefined;
            if (nextDoc && !this.disposed) {
                void this.applyLiveUpdate(nextDoc);
            }
        }
    }

    private findActiveDocument(): vscode.TextDocument | undefined {
        return vscode.workspace.textDocuments.find((d) => normalizeUri(d.uri) === this.activeDocumentUri);
    }

    private resolveSourcePath(relPath: string): string {
        if (path.isAbsolute(relPath)) {
            return relPath;
        }

        // 1. Active previewed document's workspace folder
        const activeDoc = this.findActiveDocument();
        if (activeDoc) {
            const docFolder = vscode.workspace.getWorkspaceFolder(activeDoc.uri);
            if (docFolder) {
                const candidate = path.resolve(docFolder.uri.fsPath, relPath);
                if (fs.existsSync(candidate)) { return candidate; }
            }
        }

        // 2. Active previewed document's enclosing directory (walking up to project/workspace root)
        if (this.activeDocumentFsPath) {
            let dir = path.dirname(this.activeDocumentFsPath);
            for (let i = 0; i < 6; i++) {
                const candidate = path.resolve(dir, relPath);
                if (fs.existsSync(candidate)) { return candidate; }
                const parent = path.dirname(dir);
                if (parent === dir) { break; }
                dir = parent;
            }
        }

        // 3. Any workspace folder in multi-root workspaces
        for (const folder of vscode.workspace.workspaceFolders ?? []) {
            const candidate = path.resolve(folder.uri.fsPath, relPath);
            if (fs.existsSync(candidate)) { return candidate; }
        }

        const fallbackRoot = vscode.workspace.workspaceFolders?.[0]?.uri.fsPath;
        return fallbackRoot ? path.resolve(fallbackRoot, relPath) : relPath;
    }

    private findNearestCsproj(): { csprojPath?: string; cwd: string } | undefined {
        if (this.activeDocumentFsPath) {
            let dir = path.dirname(this.activeDocumentFsPath);
            for (let i = 0; i < 8; i++) {
                try {
                    const entries = fs.readdirSync(dir, { withFileTypes: true });
                    const csproj = entries.find((e) => e.isFile() && e.name.toLowerCase().endsWith('.csproj'));
                    if (csproj) {
                        return { csprojPath: path.join(dir, csproj.name), cwd: dir };
                    }
                } catch { /* ignore */ }
                const parent = path.dirname(dir);
                if (parent === dir) { break; }
                dir = parent;
            }
        }

        const activeDoc = this.findActiveDocument();
        const folder = (activeDoc ? vscode.workspace.getWorkspaceFolder(activeDoc.uri) : undefined)
            ?? vscode.workspace.workspaceFolders?.[0];
        return folder ? { cwd: folder.uri.fsPath } : undefined;
    }

    private async buildProjectAndRefresh(): Promise<void> {
        const target = this.findNearestCsproj();
        if (!target) {
            void vscode.window.showWarningMessage('Could not locate a .csproj or workspace folder to build.');
            return;
        }

        const args = target.csprojPath ? ['build', target.csprojPath] : ['build'];
        const exec = new vscode.ProcessExecution('dotnet', args, { cwd: target.cwd });
        const task = new vscode.Task(
            { type: 'awaui', task: 'build' },
            vscode.TaskScope.Workspace,
            'Build AwAUI Project',
            'AwAUI',
            exec
        );

        const taskExecution = await vscode.tasks.executeTask(task);
        const listener = vscode.tasks.onDidEndTaskProcess((ev) => {
            if (ev.execution !== taskExecution) { return; }
            listener.dispose();
            if (this.disposed) { return; }
            if (ev.exitCode === 0) {
                const doc = this.findActiveDocument();
                if (doc) {
                    void this.openDocument(doc, this.activeVariantId);
                }
            }
        });
        this.disposables.push(listener);
    }

    private async saveScreenshot(pngBase64: string): Promise<void> {
        if (!pngBase64) { return; }
        const baseName = this.activeDocumentFsPath
            ? path.basename(this.activeDocumentFsPath, path.extname(this.activeDocumentFsPath))
            : 'awaui-preview';
        const defaultDir = this.activeDocumentFsPath
            ? path.dirname(this.activeDocumentFsPath)
            : vscode.workspace.workspaceFolders?.[0]?.uri.fsPath;
        const defaultUri = defaultDir
            ? vscode.Uri.file(path.join(defaultDir, `${baseName}-preview.png`))
            : undefined;

        const targetUri = await vscode.window.showSaveDialog({
            defaultUri,
            filters: { 'PNG Image': ['png'] },
            saveLabel: 'Save Preview Screenshot',
        });
        if (!targetUri) { return; }

        const bytes = Buffer.from(pngBase64, 'base64');
        await vscode.workspace.fs.writeFile(targetUri, bytes);
        void vscode.window.showInformationMessage(`Saved AwAUI preview screenshot to ${path.basename(targetUri.fsPath)}.`);
    }

    private async handleWebviewMessage(msg: Record<string, unknown>): Promise<void> {
        if (this.disposed) { return; }
        const cmd = String(msg.cmd ?? '');

        if (cmd === 'ready') {
            this.webviewReady = true;
            const pending = this.pendingOpen;
            this.pendingOpen = undefined;
            if (pending) {
                await this.openDocument(pending.doc, pending.variantId);
            }
            return;
        }

        if (cmd === 'selectVariant') {
            const doc = this.findActiveDocument();
            const variantId = typeof msg.variantId === 'string' ? msg.variantId : undefined;
            this.activeVariantId = variantId;
            if (doc) {
                await this.openDocument(doc, variantId);
            }
            return;
        }

        if (cmd === 'toggleSafeMode') {
            this.disableProjectCode = Boolean(msg.enabled);
            const doc = this.findActiveDocument();
            if (doc) {
                await this.openDocument(doc, this.activeVariantId);
            }
            return;
        }

        if (cmd === 'refresh') {
            const doc = this.findActiveDocument();
            if (doc) {
                await this.openDocument(doc, this.activeVariantId);
            }
            return;
        }

        if (cmd === 'setPinned') {
            this.pinned = Boolean(msg.pinned);
            return;
        }

        if (cmd === 'buildProject') {
            await this.buildProjectAndRefresh();
            return;
        }

        if (cmd === 'saveScreenshot') {
            if (typeof msg.pngBase64 === 'string') {
                await this.saveScreenshot(msg.pngBase64);
            }
            return;
        }

        if (cmd === 'jumpToSource') {
            const relPath = typeof msg.sourcePath === 'string' ? msg.sourcePath : '';
            const sourceLine = typeof msg.sourceLine === 'number' && Number.isFinite(msg.sourceLine) ? Math.max(0, Math.floor(msg.sourceLine)) : undefined;
            const sourceCol = typeof msg.sourceColumn === 'number' && Number.isFinite(msg.sourceColumn) ? Math.max(0, Math.floor(msg.sourceColumn)) : 0;
            if (relPath) {
                const full = this.resolveSourcePath(relPath);
                try {
                    const targetDoc = await vscode.workspace.openTextDocument(vscode.Uri.file(full));
                    const editor = await vscode.window.showTextDocument(targetDoc, vscode.ViewColumn.One);
                    if (sourceLine !== undefined) {
                        const clampedLine = Math.min(sourceLine, Math.max(0, targetDoc.lineCount - 1));
                        const pos = new vscode.Position(clampedLine, sourceCol);
                        editor.selection = new vscode.Selection(pos, pos);
                        editor.revealRange(new vscode.Range(pos, pos), vscode.TextEditorRevealType.InCenter);
                    }
                } catch { /* ignore */ }
            }
            return;
        }

        // Forward interactive preview commands and ALWAYS reply so webview moveInFlight never deadlocks
        let replied = false;
        try {
            const result = await this.client.sendPreviewCommand(msg, this.sessionId);
            if (result) {
                this.postMessageSafe(result);
                replied = true;
            }
        } catch (err) {
            this.postMessageSafe({ type: 'error', error: String(err) });
            replied = true;
        } finally {
            if (!replied) {
                this.postMessageSafe({ type: 'noop' });
            }
        }
    }

    public dispose(): void {
        if (this.disposed) { return; }
        this.disposed = true;

        if (this.updateTimer) {
            clearTimeout(this.updateTimer);
            this.updateTimer = undefined;
        }
        this.queuedUpdateDoc = undefined;
        this.pendingOpen = undefined;

        if (AwAuiPreviewPanel.current === this) {
            AwAuiPreviewPanel.current = undefined;
        }
        void this.client.closePreview(this.sessionId);

        while (this.disposables.length > 0) {
            this.disposables.pop()?.dispose();
        }
        try { this.panel.dispose(); } catch { /* ignore */ }
    }

    private buildHtml(): string {
        const nonce = crypto.randomBytes(16).toString('base64');
        return `<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="UTF-8" />
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data:; style-src 'unsafe-inline'; script-src 'nonce-${nonce}';">
<style>
  :root { color-scheme: light dark; }
  body { margin: 0; padding: 0; font-family: var(--vscode-font-family, system-ui); background: var(--vscode-editor-background); color: var(--vscode-foreground); display: flex; flex-direction: column; height: 100vh; overflow: hidden; }
  .toolbar { display: flex; flex-wrap: wrap; gap: 5px; align-items: center; padding: 6px 10px; border-bottom: 1px solid var(--vscode-panel-border); background: var(--vscode-editorWidget-background); font-size: 12px; }
  .toolbar select, .toolbar button { background: var(--vscode-button-secondaryBackground); color: var(--vscode-button-secondaryForeground); border: 1px solid var(--vscode-panel-border); border-radius: 4px; padding: 3px 7px; cursor: pointer; font-size: 11px; }
  .toolbar button.active { background: var(--vscode-button-background); color: var(--vscode-button-foreground); }
  .badge { margin-left: auto; opacity: 0.78; font-family: monospace; font-size: 11px; }
  .workspace { flex: 1; display: flex; overflow: hidden; position: relative; }
  .stage { flex: 1; display: flex; overflow: auto; padding: 16px; background-image: radial-gradient(rgba(128,128,128,0.18) 1px, transparent 1px); background-size: 16px 16px; position: relative; box-sizing: border-box; }
  .frame-wrap { position: relative; margin: auto; flex: none; box-shadow: 0 8px 30px rgba(0,0,0,0.28); border-radius: 6px; overflow: hidden; border: 1px solid var(--vscode-panel-border); }
  canvas { display: block; outline: none; image-rendering: auto; }
  .inspect-margin { position: absolute; pointer-events: none; border: 1px dashed #f97316; background: rgba(249,115,22,0.18); display: none; box-sizing: border-box; }
  .inspect-box { position: absolute; pointer-events: none; border: 2px solid #38bdf8; background: rgba(34,197,94,0.20); display: none; box-sizing: border-box; }
  .inspect-content { position: absolute; pointer-events: none; background: rgba(56,189,248,0.22); display: none; box-sizing: border-box; }
  .inspect-tip { position: absolute; bottom: 8px; left: 8px; right: 8px; max-width: calc(100% - 16px); background: rgba(15,23,42,0.94); color: #f8fafc; padding: 5px 8px; border-radius: 4px; font-family: monospace; font-size: 11px; display: none; pointer-events: none; white-space: pre-wrap; word-break: break-word; z-index: 6; }
  .error-banner { position: absolute; top: 8px; left: 12px; right: 12px; background: rgba(185,28,28,0.94); color: #fff; padding: 8px 12px; border-radius: 6px; font-family: monospace; font-size: 12px; display: none; z-index: 10; white-space: pre-wrap; max-height: 160px; overflow: auto; }
  .error-banner-actions { margin-top: 8px; display: flex; gap: 8px; }
  .error-banner-actions button { background: #fff; color: #991b1b; border: none; border-radius: 4px; padding: 4px 10px; font-weight: 600; cursor: pointer; font-size: 11px; }
  .props-drawer { width: 230px; border-left: 1px solid var(--vscode-panel-border); background: var(--vscode-sideBar-background); padding: 10px; overflow-y: auto; display: none; font-size: 12px; }
  .props-drawer.open { display: block; }
  .prop-row { margin-bottom: 8px; }
  .prop-row label { display: block; font-size: 11px; opacity: 0.8; margin-bottom: 2px; }
  .prop-row input, .prop-row select { width: 100%; box-sizing: border-box; background: var(--vscode-input-background); color: var(--vscode-input-foreground); border: 1px solid var(--vscode-input-border); border-radius: 3px; padding: 3px 6px; }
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
    <button id="btnZoomOut" title="Zoom Out (Ctrl/Cmd + Wheel)">−</button>
    <select id="zoomSelect" title="Preview Zoom (Auto-Fit or Manual)">
      <option value="fit" selected>Fit</option>
      <option value="0.25">25%</option>
      <option value="0.5">50%</option>
      <option value="0.75">75%</option>
      <option value="1">100%</option>
      <option value="1.25">125%</option>
      <option value="1.5">150%</option>
      <option value="2">200%</option>
    </select>
    <button id="btnZoomIn" title="Zoom In (Ctrl/Cmd + Wheel)">+</button>
    <button id="btnDark" title="Toggle Dark Mode">Dark</button>
    <button id="btnHc" title="Toggle High Contrast">HC</button>
    <button id="btnMotion" title="Toggle Reduced Motion">Motion</button>
    <button id="btnRtl" title="Toggle RTL">RTL</button>
    <button id="btnSafe" title="Safe Mode (Disable Project Code)">Safe</button>
    <button id="btnPin" title="Pin Preview (Unpinned follows active .awaui editor)">Pin</button>
    <button id="btnRefresh" title="Refresh / Remount Preview">Refresh</button>
    <button id="btnInspect" title="Inspect Box Model & Click-to-Source">Inspect</button>
    <button id="btnProps" title="Live Props">Props</button>
    <button id="btnStep" title="Step Animation +16ms">Step 16ms</button>
    <button id="btnCopyPng" title="Copy PNG Screenshot to Clipboard">Copy PNG</button>
    <button id="btnSavePng" title="Save PNG Screenshot">Save PNG</button>
    <span class="badge" id="statusBadge">Loading preview...</span>
  </div>
  <div class="workspace">
    <div class="error-banner" id="errorBanner"></div>
    <div class="stage">
      <div class="frame-wrap">
        <canvas id="canvas" tabindex="0" width="640" height="420"></canvas>
        <div class="inspect-margin" id="inspectMargin"></div>
        <div class="inspect-box" id="inspectBox"></div>
        <div class="inspect-content" id="inspectContent"></div>
        <div class="inspect-tip" id="inspectTip"></div>
      </div>
    </div>
    <div class="props-drawer" id="propsDrawer"></div>
  </div>
<script nonce="${nonce}">
  const vscode = acquireVsCodeApi();
  const stage = document.querySelector('.stage');
  const canvas = document.getElementById('canvas');
  const ctx = canvas.getContext('2d');
  const errorBanner = document.getElementById('errorBanner');
  const statusBadge = document.getElementById('statusBadge');
  const variantSelect = document.getElementById('variantSelect');
  const sizeSelect = document.getElementById('sizeSelect');
  const scaleSelect = document.getElementById('scaleSelect');
  const zoomSelect = document.getElementById('zoomSelect');
  const inspectMargin = document.getElementById('inspectMargin');
  const inspectBox = document.getElementById('inspectBox');
  const inspectContent = document.getElementById('inspectContent');
  const inspectTip = document.getElementById('inspectTip');
  const propsDrawer = document.getElementById('propsDrawer');

  let dark = false, highContrast = false, reducedMotion = false, rtl = false;
  let safeMode = false, pinned = false, inspectMode = false;
  let currentScale = 1.0, lastInspect = null, lastPngBase64 = '';
  let logicalWidth = 640, logicalHeight = 420, lastFrameMs = 0;
  let zoomMode = 'fit', currentZoom = 1.0;
  let moveInFlight = false, pendingMove = null;
  let pointerDown = false;
  let frameSeq = 0;
  let selectedVariantId = '';
  let lastPropsSchemaKey = '';

  const PREVENT_DEFAULT_KEYS = new Set([
    'Tab', 'ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight',
    ' ', 'PageUp', 'PageDown', 'Home', 'End', 'Backspace'
  ]);

  function updateStatusBadge(extra) {
    const base = logicalWidth + '×' + logicalHeight + ' · ' + Math.round(currentZoom * 100) + '% · ' + lastFrameMs + 'ms';
    statusBadge.textContent = extra ? (base + ' · ' + extra) : base;
  }

  function hideInspectOverlays() {
    inspectMargin.style.display = 'none';
    inspectBox.style.display = 'none';
    inspectContent.style.display = 'none';
    inspectTip.style.display = 'none';
  }

  function renderInspectOverlay(info) {
    if (!inspectMode || !info || !info.Found) {
      hideInspectOverlays();
      return;
    }
    const z = currentZoom;
    const x = info.X || 0;
    const y = info.Y || 0;
    const w = info.Width || 0;
    const h = info.Height || 0;
    const mt = info.MarginTop || 0, mr = info.MarginRight || 0, mb = info.MarginBottom || 0, ml = info.MarginLeft || 0;
    const pt = info.PaddingTop || 0, pr = info.PaddingRight || 0, pb = info.PaddingBottom || 0, pl = info.PaddingLeft || 0;

    if (mt || mr || mb || ml) {
      inspectMargin.style.display = 'block';
      inspectMargin.style.left = ((x - ml) * z) + 'px';
      inspectMargin.style.top = ((y - mt) * z) + 'px';
      inspectMargin.style.width = ((w + ml + mr) * z) + 'px';
      inspectMargin.style.height = ((h + mt + mb) * z) + 'px';
    } else {
      inspectMargin.style.display = 'none';
    }

    inspectBox.style.display = 'block';
    inspectBox.style.left = (x * z) + 'px';
    inspectBox.style.top = (y * z) + 'px';
    inspectBox.style.width = (w * z) + 'px';
    inspectBox.style.height = (h * z) + 'px';

    const cw = Math.max(0, w - pl - pr);
    const ch = Math.max(0, h - pt - pb);
    inspectContent.style.display = 'block';
    inspectContent.style.left = ((x + pl) * z) + 'px';
    inspectContent.style.top = ((y + pt) * z) + 'px';
    inspectContent.style.width = (cw * z) + 'px';
    inspectContent.style.height = (ch * z) + 'px';

    let sel = '<' + (info.Tag || 'el');
    if (info.Id) sel += '#' + info.Id;
    if (info.Classes) sel += '.' + String(info.Classes).trim().split(/\\s+/).slice(0, 3).join('.');
    sel += '>';

    const parts = [sel];
    if (info.ComponentName) parts.push(info.ComponentName);
    parts.push(Math.round(w) + '×' + Math.round(h));
    if (info.Display) parts.push(info.Display);
    if (mt || mr || mb || ml) parts.push('M[' + [mt, mr, mb, ml].map(Math.round).join(',') + ']');
    if (pt || pr || pb || pl) parts.push('P[' + [pt, pr, pb, pl].map(Math.round).join(',') + ']');
    if (info.SourcePath) {
      const loc = typeof info.SourceLine === 'number' ? info.SourcePath + ':' + (info.SourceLine + 1) : info.SourcePath;
      parts.push('(' + loc + ')');
    }

    inspectTip.style.display = 'block';
    inspectTip.textContent = parts.join(' · ');
  }

  function applyZoom() {
    if (zoomMode === 'fit') {
      const availW = Math.max(120, stage.clientWidth - 36);
      const availH = Math.max(120, stage.clientHeight - 36);
      const fit = Math.min(1.0, availW / Math.max(1, logicalWidth), availH / Math.max(1, logicalHeight));
      currentZoom = Math.max(0.15, Math.min(4.0, fit));
    }
    canvas.style.width = Math.round(logicalWidth * currentZoom) + 'px';
    canvas.style.height = Math.round(logicalHeight * currentZoom) + 'px';
    renderInspectOverlay(lastInspect);
    updateStatusBadge();
  }

  function setManualZoom(z) {
    zoomMode = 'manual';
    currentZoom = Math.max(0.15, Math.min(4.0, z));
    const exact = Array.from(zoomSelect.options).find(o => o.value !== 'fit' && Math.abs(Number(o.value) - currentZoom) < 0.01);
    if (exact) {
      zoomSelect.value = exact.value;
    } else {
      let custom = zoomSelect.querySelector('option[data-custom="1"]');
      if (!custom) {
        custom = document.createElement('option');
        custom.dataset.custom = '1';
        zoomSelect.appendChild(custom);
      }
      custom.value = String(currentZoom);
      custom.textContent = Math.round(currentZoom * 100) + '%';
      zoomSelect.value = custom.value;
    }
    applyZoom();
  }

  if (typeof ResizeObserver !== 'undefined') {
    new ResizeObserver(() => {
      if (zoomMode === 'fit') applyZoom();
    }).observe(stage);
  }
  window.addEventListener('resize', () => { if (zoomMode === 'fit') applyZoom(); });

  function setError(msg, needsBuild) {
    errorBanner.textContent = '';
    if (!msg) {
      errorBanner.style.display = 'none';
      return;
    }
    const textEl = document.createElement('div');
    textEl.textContent = msg;
    errorBanner.appendChild(textEl);
    if (needsBuild) {
      const actions = document.createElement('div');
      actions.className = 'error-banner-actions';
      const btn = document.createElement('button');
      btn.textContent = 'Build Project';
      btn.addEventListener('click', () => vscode.postMessage({ cmd: 'buildProject' }));
      actions.appendChild(btn);
      errorBanner.appendChild(actions);
    }
    errorBanner.style.display = 'block';
  }

  function releaseMoveInFlight() {
    if (!moveInFlight) return;
    moveInFlight = false;
    if (pendingMove) {
      const next = pendingMove;
      pendingMove = null;
      moveInFlight = true;
      vscode.postMessage(next);
    }
  }

  function getEnumValues(prop) {
    if (Array.isArray(prop.EnumValues) && prop.EnumValues.length > 0) return prop.EnumValues;
    if (Array.isArray(prop.AllowedValues) && prop.AllowedValues.length > 0) return prop.AllowedValues;
    return null;
  }

  function updatePropsDrawer(props) {
    const schemaKey = JSON.stringify(props.map(p => ({
      n: p.Name,
      t: p.TypeName,
      e: getEnumValues(p)
    })));

    if (schemaKey === lastPropsSchemaKey) {
      for (const p of props) {
        const control = propsDrawer.querySelector('[data-prop-name="' + CSS.escape(p.Name) + '"]');
        if (!control || document.activeElement === control) continue;
        if (control.type === 'checkbox') {
          control.checked = String(p.CurrentValue).toLowerCase() === 'true';
        } else {
          control.value = p.CurrentValue ?? '';
        }
      }
      return;
    }

    lastPropsSchemaKey = schemaKey;
    propsDrawer.textContent = '';
    const title = document.createElement('strong');
    title.textContent = 'Live Props';
    propsDrawer.appendChild(title);
    propsDrawer.appendChild(document.createElement('hr'));

    if (props.length === 0) {
      const empty = document.createElement('div');
      empty.style.opacity = '0.7';
      empty.textContent = 'No editable props on this component.';
      propsDrawer.appendChild(empty);
      return;
    }

    for (const p of props) {
      const row = document.createElement('div');
      row.className = 'prop-row';
      const lbl = document.createElement('label');
      lbl.textContent = p.Name + ' (' + p.TypeName + ')';
      row.appendChild(lbl);

      const enumValues = getEnumValues(p);
      let control;
      if (enumValues) {
        control = document.createElement('select');
        for (const ev of enumValues) {
          const opt = document.createElement('option');
          opt.value = String(ev);
          opt.textContent = String(ev);
          control.appendChild(opt);
        }
        control.value = p.CurrentValue ?? '';
        control.addEventListener('change', () => vscode.postMessage({ cmd: 'setProp', name: p.Name, value: control.value }));
      } else if (p.TypeName === 'Boolean') {
        control = document.createElement('input');
        control.type = 'checkbox';
        control.style.width = 'auto';
        control.checked = String(p.CurrentValue).toLowerCase() === 'true';
        control.addEventListener('change', () => vscode.postMessage({ cmd: 'setProp', name: p.Name, value: String(control.checked) }));
      } else {
        control = document.createElement('input');
        control.value = p.CurrentValue ?? '';
        control.addEventListener('change', () => vscode.postMessage({ cmd: 'setProp', name: p.Name, value: control.value }));
      }
      control.dataset.propName = p.Name;
      row.appendChild(control);
      propsDrawer.appendChild(row);
    }
  }

  const MOVE_RELEASE_TYPES = new Set([
    'frame', 'inspectResult', 'error', 'compileError', 'ignored', 'treeResult', 'visualTree', 'noop'
  ]);

  window.addEventListener('message', (ev) => {
    const msg = ev.data || {};
    if (MOVE_RELEASE_TYPES.has(msg.type)) {
      releaseMoveInFlight();
    }
    if (msg.type === 'noop' || msg.type === 'ignored') return;
    if (msg.type === 'error' || msg.type === 'compileError') {
      setError(msg.error || 'Preview error', Boolean(msg.needsBuild));
      return;
    }
    if (msg.type === 'inspectResult') {
      lastInspect = msg.info;
      renderInspectOverlay(lastInspect);
      return;
    }
    if (msg.type === 'frame') {
      setError(msg.error || null, Boolean(msg.needsBuild));
      const scale = Number(msg.scale) || currentScale || 1.0;
      currentScale = scale;
      if (msg.width) logicalWidth = Math.round(msg.width / scale);
      if (msg.height) logicalHeight = Math.round(msg.height / scale);
      lastFrameMs = msg.frameMs ?? 0;

      if (msg.pngBase64) {
        lastPngBase64 = msg.pngBase64;
        const seq = ++frameSeq;
        const img = new Image();
        img.onload = () => {
          if (seq !== frameSeq) return;
          canvas.width = img.width;
          canvas.height = img.height;
          logicalWidth = Math.round(img.width / scale);
          logicalHeight = Math.round(img.height / scale);
          ctx.drawImage(img, 0, 0);
          applyZoom();
        };
        img.src = 'data:image/png;base64,' + msg.pngBase64;
      } else {
        applyZoom();
      }

      if (msg.cursor) { canvas.style.cursor = inspectMode ? 'crosshair' : msg.cursor; }
      updateStatusBadge();

      if (Array.isArray(msg.variants) && msg.variants.length > 0) {
        const prev = selectedVariantId || variantSelect.value;
        variantSelect.textContent = '';
        for (const v of msg.variants) {
          const opt = document.createElement('option');
          opt.value = v.Id;
          opt.textContent = v.Name + ' (' + v.Width + '×' + v.Height + ')';
          variantSelect.appendChild(opt);
        }
        if (prev && msg.variants.some(v => v.Id === prev)) {
          variantSelect.value = prev;
          selectedVariantId = prev;
        } else {
          selectedVariantId = variantSelect.value;
        }
      }

      if (Array.isArray(msg.props)) {
        updatePropsDrawer(msg.props);
      }
    }
  });

  function canvasCoords(e) {
    const r = canvas.getBoundingClientRect();
    const x = (e.clientX - r.left) / Math.max(0.01, currentZoom);
    const y = (e.clientY - r.top) / Math.max(0.01, currentZoom);
    return {
      x: Math.max(0, Math.min(logicalWidth, x)),
      y: Math.max(0, Math.min(logicalHeight, y)),
    };
  }

  canvas.addEventListener('contextmenu', (e) => e.preventDefault());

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
      vscode.postMessage({
        cmd: 'jumpToSource',
        sourcePath: lastInspect.SourcePath,
        sourceLine: typeof lastInspect.SourceLine === 'number' ? lastInspect.SourceLine : undefined,
        sourceColumn: typeof lastInspect.SourceColumn === 'number' ? lastInspect.SourceColumn : undefined
      });
      return;
    }
    pointerDown = true;
    vscode.postMessage({ cmd: 'pointer', kind: 'down', x: pt.x, y: pt.y, button: e.button, buttons: e.buttons });
  });

  window.addEventListener('mouseup', (e) => {
    if (!pointerDown) return;
    pointerDown = false;
    if (inspectMode) return;
    const pt = canvasCoords(e);
    vscode.postMessage({ cmd: 'pointer', kind: 'up', x: pt.x, y: pt.y, button: e.button, buttons: e.buttons });
  });

  canvas.addEventListener('mouseleave', () => {
    pendingMove = null;
    if (!pointerDown) {
      vscode.postMessage({ cmd: 'pointer', kind: 'leave', x: 0, y: 0, button: -1, buttons: 0 });
    }
  });

  stage.addEventListener('wheel', (e) => {
    if (e.ctrlKey || e.metaKey) {
      e.preventDefault();
      const factor = e.deltaY < 0 ? 1.15 : 1 / 1.15;
      setManualZoom(currentZoom * factor);
    }
  }, { passive: false });

  canvas.addEventListener('wheel', (e) => {
    if (e.ctrlKey || e.metaKey) return;
    e.preventDefault();
    const pt = canvasCoords(e);
    vscode.postMessage({ cmd: 'wheel', x: pt.x, y: pt.y, deltaY: e.deltaY, deltaX: e.deltaX });
  }, { passive: false });

  canvas.addEventListener('keydown', (e) => {
    if (PREVENT_DEFAULT_KEYS.has(e.key)) {
      e.preventDefault();
    }
    if (e.isComposing || e.key === 'Process') {
      return;
    }
    const isPrintableChar = e.key.length === 1 && !e.ctrlKey && !e.altKey && !e.metaKey;
    if (isPrintableChar) {
      vscode.postMessage({ cmd: 'text', text: e.key });
    } else {
      vscode.postMessage({ cmd: 'key', kind: 'down', key: e.key, shift: e.shiftKey, ctrl: e.ctrlKey, alt: e.altKey, meta: e.metaKey });
    }
  });

  canvas.addEventListener('keyup', (e) => {
    if (e.isComposing || e.key === 'Process') {
      return;
    }
    const isPrintableChar = e.key.length === 1 && !e.ctrlKey && !e.altKey && !e.metaKey;
    if (!isPrintableChar) {
      vscode.postMessage({ cmd: 'key', kind: 'up', key: e.key, shift: e.shiftKey, ctrl: e.ctrlKey, alt: e.altKey, meta: e.metaKey });
    }
  });

  canvas.addEventListener('compositionend', (e) => {
    if (e.data) {
      vscode.postMessage({ cmd: 'text', text: e.data });
    }
  });

  window.addEventListener('paste', (e) => {
    if (document.activeElement !== canvas) return;
    const text = e.clipboardData && e.clipboardData.getData('text/plain');
    if (text) {
      e.preventDefault();
      vscode.postMessage({ cmd: 'text', text });
    }
  });

  variantSelect.addEventListener('change', () => {
    selectedVariantId = variantSelect.value;
    vscode.postMessage({ cmd: 'selectVariant', variantId: selectedVariantId });
  });
  sizeSelect.addEventListener('change', () => {
    const [w, h] = sizeSelect.value.split('x').map(Number);
    vscode.postMessage({ cmd: 'env', width: w, height: h });
  });
  scaleSelect.addEventListener('change', () => {
    vscode.postMessage({ cmd: 'env', scale: Number(scaleSelect.value) });
  });
  zoomSelect.addEventListener('change', () => {
    if (zoomSelect.value === 'fit') {
      zoomMode = 'fit';
      applyZoom();
    } else {
      zoomMode = 'manual';
      currentZoom = Number(zoomSelect.value) || 1.0;
      applyZoom();
    }
  });
  document.getElementById('btnZoomOut').addEventListener('click', () => setManualZoom(currentZoom / 1.2));
  document.getElementById('btnZoomIn').addEventListener('click', () => setManualZoom(currentZoom * 1.2));
  document.getElementById('btnDark').addEventListener('click', (e) => {
    dark = !dark;
    e.currentTarget.classList.toggle('active', dark);
    vscode.postMessage({ cmd: 'env', dark });
  });
  document.getElementById('btnHc').addEventListener('click', (e) => {
    highContrast = !highContrast;
    e.currentTarget.classList.toggle('active', highContrast);
    vscode.postMessage({ cmd: 'env', highContrast });
  });
  document.getElementById('btnMotion').addEventListener('click', (e) => {
    reducedMotion = !reducedMotion;
    e.currentTarget.classList.toggle('active', reducedMotion);
    vscode.postMessage({ cmd: 'env', reducedMotion });
  });
  document.getElementById('btnRtl').addEventListener('click', (e) => {
    rtl = !rtl;
    e.currentTarget.classList.toggle('active', rtl);
    vscode.postMessage({ cmd: 'env', rtl });
  });
  document.getElementById('btnSafe').addEventListener('click', (e) => {
    safeMode = !safeMode;
    e.currentTarget.classList.toggle('active', safeMode);
    vscode.postMessage({ cmd: 'toggleSafeMode', enabled: safeMode });
  });
  document.getElementById('btnPin').addEventListener('click', (e) => {
    pinned = !pinned;
    e.currentTarget.classList.toggle('active', pinned);
    vscode.postMessage({ cmd: 'setPinned', pinned });
  });
  document.getElementById('btnRefresh').addEventListener('click', () => {
    vscode.postMessage({ cmd: 'refresh' });
  });
  document.getElementById('btnInspect').addEventListener('click', (e) => {
    inspectMode = !inspectMode;
    e.currentTarget.classList.toggle('active', inspectMode);
    if (!inspectMode) { hideInspectOverlays(); }
  });
  document.getElementById('btnProps').addEventListener('click', (e) => {
    propsDrawer.classList.toggle('open');
    e.currentTarget.classList.toggle('active', propsDrawer.classList.contains('open'));
  });
  document.getElementById('btnStep').addEventListener('click', () => vscode.postMessage({ cmd: 'stepAnimation', deltaMs: 16 }));
  document.getElementById('btnCopyPng').addEventListener('click', async () => {
    if (!lastPngBase64) return;
    try {
      const bin = atob(lastPngBase64);
      const bytes = new Uint8Array(bin.length);
      for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
      const blob = new Blob([bytes], { type: 'image/png' });
      await navigator.clipboard.write([new ClipboardItem({ 'image/png': blob })]);
      updateStatusBadge('Copied PNG');
      setTimeout(() => updateStatusBadge(), 1500);
    } catch {
      vscode.postMessage({ cmd: 'saveScreenshot', pngBase64: lastPngBase64 });
    }
  });
  document.getElementById('btnSavePng').addEventListener('click', () => {
    if (!lastPngBase64) return;
    vscode.postMessage({ cmd: 'saveScreenshot', pngBase64: lastPngBase64 });
  });

  // Notify extension host that webview script is initialized and ready for initial frame
  vscode.postMessage({ cmd: 'ready' });
</script>
</body>
</html>`;
    }
}
