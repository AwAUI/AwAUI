import * as cp from 'child_process';
import * as fs from 'fs';
import * as path from 'path';
import * as vscode from 'vscode';

export interface LspPosition {
    line: number;
    character: number;
}

export interface LspRange {
    start: LspPosition;
    end: LspPosition;
}

export interface LspTextEdit {
    range: LspRange;
    newText: string;
}

export interface LspWorkspaceEdit {
    changes?: Record<string, LspTextEdit[]>;
}

export interface LspLocation {
    uri: string;
    range: LspRange;
}

export interface LspDiagnostic {
    range: LspRange;
    severity?: number;
    code?: string | number;
    source?: string;
    message: string;
}

export interface LspCompletionItem {
    label: string;
    kind?: number;
    detail?: string;
    documentation?: string | { kind: string; value: string };
    insertText?: string;
    insertTextFormat?: number;
    sortText?: string;
    filterText?: string;
    textEdit?: LspTextEdit;
    additionalTextEdits?: LspTextEdit[];
}

export interface LspHover {
    contents: string | { kind?: string; value: string };
    range?: LspRange;
}

export interface LspColor {
    red: number;
    green: number;
    blue: number;
    alpha: number;
}

export interface LspColorInformation {
    range: LspRange;
    color: LspColor;
}

export interface LspColorPresentation {
    label: string;
    textEdit?: LspTextEdit;
}

export interface LspCodeAction {
    title: string;
    kind?: string;
    isPreferred?: boolean;
    edit?: LspWorkspaceEdit;
}

export interface LspDocumentSymbol {
    name: string;
    detail?: string;
    kind: number;
    range: LspRange;
    selectionRange: LspRange;
    children?: LspDocumentSymbol[];
}

export interface LspFoldingRange {
    startLine: number;
    endLine: number;
    kind?: string;
}

export interface LspLinkedEditingRanges {
    ranges: LspRange[];
}

export interface LspPrepareRenameResult {
    range: LspRange;
    placeholder: string;
}

export interface HotReloadStartResult {
    running: boolean;
    endpoint: string;
    token: string;
    port: number;
    startupHookPath?: string;
    connectedClients: number;
}

export interface HotReloadApplyResult {
    ok: boolean;
    channel: string;
    elapsedMs: number;
    clientsNotified: number;
    error?: string;
}

interface PendingRequest {
    resolve: (value: unknown) => void;
    reject: (reason?: unknown) => void;
    timer: ReturnType<typeof setTimeout>;
}

/** Maps LSP 1-based CompletionItemKind to VS Code 0-based CompletionItemKind. */
export function mapLspCompletionKind(lspKind?: number): vscode.CompletionItemKind {
    if (typeof lspKind !== 'number' || lspKind < 1) {
        return vscode.CompletionItemKind.Text;
    }
    return (lspKind - 1) as vscode.CompletionItemKind;
}

export function mapLspRange(r: LspRange): vscode.Range {
    return new vscode.Range(
        new vscode.Position(r.start.line, r.start.character),
        new vscode.Position(r.end.line, r.end.character)
    );
}

export function toLspRange(r: vscode.Range): LspRange {
    return {
        start: { line: r.start.line, character: r.start.character },
        end: { line: r.end.line, character: r.end.character },
    };
}

export function toLspPosition(p: vscode.Position): LspPosition {
    return { line: p.line, character: p.character };
}

export function mapLspWorkspaceEdit(edit: LspWorkspaceEdit): vscode.WorkspaceEdit {
    const wsEdit = new vscode.WorkspaceEdit();
    if (edit.changes) {
        for (const [uriStr, edits] of Object.entries(edit.changes)) {
            const uri = vscode.Uri.parse(uriStr);
            for (const e of edits) {
                wsEdit.replace(uri, mapLspRange(e.range), e.newText);
            }
        }
    }
    return wsEdit;
}

/**
 * Full LSP 3.17 stdio JSON-RPC client for AwAUI.LanguageServer with automatic binary discovery,
 * incremental document synchronization, and custom `awaui/hotReload/*` & `awaui/preview/*` RPCs.
 */
export class AwAuiLspClient implements vscode.Disposable {
    private proc: cp.ChildProcessWithoutNullStreams | undefined;
    private buffer: Buffer = Buffer.alloc(0);
    private nextId = 1;
    private readonly pending = new Map<number, PendingRequest>();
    private initialized = false;
    private starting: Promise<boolean> | undefined;
    private readonly diagnostics: vscode.DiagnosticCollection;
    private readonly output: vscode.OutputChannel;
    private readonly extensionPath: string;
    public semanticTokenLegend = new vscode.SemanticTokensLegend(
        ['namespace', 'type', 'class', 'interface', 'enum', 'struct', 'typeParameter', 'property', 'method', 'variable', 'parameter', 'keyword', 'string', 'decorator'],
        ['declaration', 'readonly', 'static', 'modification']
    );

    constructor(
        extensionPath: string,
        diagnostics: vscode.DiagnosticCollection,
        output: vscode.OutputChannel
    ) {
        this.extensionPath = extensionPath;
        this.diagnostics = diagnostics;
        this.output = output;
    }

    public get isReady(): boolean {
        return this.initialized && this.proc !== undefined && !this.proc.killed;
    }

    public async ensureStarted(): Promise<boolean> {
        if (this.isReady) {
            return true;
        }
        if (this.starting) {
            return this.starting;
        }
        this.starting = this.startInternal().finally(() => {
            this.starting = undefined;
        });
        return this.starting;
    }

    public async restart(): Promise<boolean> {
        this.stop();
        return this.ensureStarted();
    }

    private resolveServerCommand(): { command: string; args: string[] } | undefined {
        const config = vscode.workspace.getConfiguration('awaui');
        const configured = (config.get<string>('lsp.path') ?? '').trim();

        const candidates: string[] = [];
        if (configured.length > 0) {
            candidates.push(configured);
        }

        // 1. Bundled inside the extension (`server/awaui-lsp.dll` or `server/awaui-lsp`)
        candidates.push(path.join(this.extensionPath, 'server', 'awaui-lsp.dll'));
        candidates.push(path.join(this.extensionPath, 'server', process.platform === 'win32' ? 'awaui-lsp.exe' : 'awaui-lsp'));

        // 2. Local workspace build outputs (in-repo development)
        for (const folder of vscode.workspace.workspaceFolders ?? []) {
            const root = folder.uri.fsPath;
            candidates.push(path.join(root, 'src', 'tools', 'AwAUI.LanguageServer', 'bin', 'Debug', 'net11.0', 'awaui-lsp.dll'));
            candidates.push(path.join(root, 'src', 'tools', 'AwAUI.LanguageServer', 'bin', 'Release', 'net11.0', 'awaui-lsp.dll'));
        }

        for (const candidate of candidates) {
            if (!candidate) { continue; }
            if (fs.existsSync(candidate)) {
                if (candidate.endsWith('.dll')) {
                    return { command: 'dotnet', args: [candidate] };
                }
                if (candidate.endsWith('.csproj')) {
                    return { command: 'dotnet', args: ['run', '--no-build', '--project', candidate, '--'] };
                }
                return { command: candidate, args: [] };
            }
        }

        // 3. Fallback to global dotnet tool / PATH `awaui-lsp`
        return { command: process.platform === 'win32' ? 'awaui-lsp.exe' : 'awaui-lsp', args: [] };
    }

    private async startInternal(): Promise<boolean> {
        const resolved = this.resolveServerCommand();
        if (!resolved) {
            return false;
        }

        this.output.appendLine(`[awaui-lsp] Starting: ${resolved.command} ${resolved.args.join(' ')}`);

        try {
            const cwd = vscode.workspace.workspaceFolders?.[0]?.uri.fsPath;
            this.proc = cp.spawn(resolved.command, resolved.args, {
                stdio: ['pipe', 'pipe', 'pipe'],
                cwd,
            });
        } catch (err) {
            this.output.appendLine(`[awaui-lsp] Spawn failed: ${String(err)}`);
            return false;
        }

        this.proc.stdout.on('data', (chunk: Buffer) => this.onStdoutData(chunk));
        this.proc.stderr.on('data', (chunk: Buffer) => {
            this.output.append(`[awaui-lsp stderr] ${chunk.toString('utf8')}`);
        });
        this.proc.on('error', (err) => {
            this.output.appendLine(`[awaui-lsp] Process error: ${err.message}`);
            this.resetProcess();
        });
        this.proc.on('exit', (code, signal) => {
            this.output.appendLine(`[awaui-lsp] Exited (code=${code}, signal=${signal})`);
            this.resetProcess();
        });

        try {
            const folders = (vscode.workspace.workspaceFolders ?? []).map((f) => ({
                uri: f.uri.toString(),
                name: f.name,
            }));
            const initResult = await this.sendRequest<{
                capabilities?: {
                    semanticTokensProvider?: {
                        legend?: { tokenTypes: string[]; tokenModifiers: string[] };
                    };
                };
            }>(
                'initialize',
                {
                    processId: process.pid,
                    rootUri: folders[0]?.uri ?? null,
                    workspaceFolders: folders,
                    capabilities: {
                        textDocument: {
                            synchronization: { didSave: true },
                            completion: { completionItem: { snippetSupport: true } },
                            semanticTokens: { requests: { full: true } },
                        },
                    },
                },
                15000
            );

            const legend = initResult?.capabilities?.semanticTokensProvider?.legend;
            if (legend) {
                this.semanticTokenLegend = new vscode.SemanticTokensLegend(
                    legend.tokenTypes,
                    legend.tokenModifiers
                );
            }

            this.sendNotification('initialized', {});
            this.initialized = true;

            for (const doc of vscode.workspace.textDocuments) {
                if (doc.languageId === 'awaui') {
                    this.didOpen(doc);
                }
            }
            this.output.appendLine('[awaui-lsp] Initialized successfully.');
            return true;
        } catch (err) {
            this.output.appendLine(`[awaui-lsp] Initialize failed: ${String(err)}`);
            this.stop();
            return false;
        }
    }

    public didOpen(doc: vscode.TextDocument): void {
        if (!this.isReady) { return; }
        this.sendNotification('textDocument/didOpen', {
            textDocument: {
                uri: doc.uri.toString(),
                languageId: doc.languageId,
                version: doc.version,
                text: doc.getText(),
            },
        });
    }

    public didChange(event: vscode.TextDocumentChangeEvent): void {
        if (!this.isReady || event.contentChanges.length === 0) { return; }
        this.sendNotification('textDocument/didChange', {
            textDocument: {
                uri: event.document.uri.toString(),
                version: event.document.version,
            },
            contentChanges: event.contentChanges.map((ch) => ({
                range: toLspRange(ch.range),
                text: ch.text,
            })),
        });
    }

    public didSave(doc: vscode.TextDocument): void {
        if (!this.isReady) { return; }
        this.sendNotification('textDocument/didSave', {
            textDocument: { uri: doc.uri.toString() },
            text: doc.getText(),
        });
    }

    public didClose(doc: vscode.TextDocument): void {
        this.diagnostics.delete(doc.uri);
        if (!this.isReady) { return; }
        this.sendNotification('textDocument/didClose', {
            textDocument: { uri: doc.uri.toString() },
        });
    }

    public didChangeWatchedFiles(uris: vscode.Uri[]): void {
        if (!this.isReady || uris.length === 0) { return; }
        this.sendNotification('workspace/didChangeWatchedFiles', {
            changes: uris.map((u) => ({ uri: u.toString(), type: 2 })),
        });
    }

    // ------------------------------------------------------------------
    // LSP 3.17 Requests
    // ------------------------------------------------------------------

    public async requestCompletions(doc: vscode.TextDocument, pos: vscode.Position): Promise<LspCompletionItem[]> {
        if (!(await this.ensureStarted())) { return []; }
        const res = await this.sendRequest<LspCompletionItem[]>('textDocument/completion', {
            textDocument: { uri: doc.uri.toString() },
            position: toLspPosition(pos),
        });
        return Array.isArray(res) ? res : [];
    }

    public async requestHover(doc: vscode.TextDocument, pos: vscode.Position): Promise<LspHover | null> {
        if (!(await this.ensureStarted())) { return null; }
        return this.sendRequest<LspHover | null>('textDocument/hover', {
            textDocument: { uri: doc.uri.toString() },
            position: toLspPosition(pos),
        });
    }

    public async requestDefinition(doc: vscode.TextDocument, pos: vscode.Position): Promise<LspLocation[]> {
        if (!(await this.ensureStarted())) { return []; }
        const res = await this.sendRequest<LspLocation[]>('textDocument/definition', {
            textDocument: { uri: doc.uri.toString() },
            position: toLspPosition(pos),
        });
        return Array.isArray(res) ? res : [];
    }

    public async requestReferences(doc: vscode.TextDocument, pos: vscode.Position, includeDecl: boolean): Promise<LspLocation[]> {
        if (!(await this.ensureStarted())) { return []; }
        const res = await this.sendRequest<LspLocation[]>('textDocument/references', {
            textDocument: { uri: doc.uri.toString() },
            position: toLspPosition(pos),
            context: { includeDeclaration: includeDecl },
        });
        return Array.isArray(res) ? res : [];
    }

    public async requestPrepareRename(doc: vscode.TextDocument, pos: vscode.Position): Promise<LspPrepareRenameResult | null> {
        if (!(await this.ensureStarted())) { return null; }
        return this.sendRequest<LspPrepareRenameResult | null>('textDocument/prepareRename', {
            textDocument: { uri: doc.uri.toString() },
            position: toLspPosition(pos),
        });
    }

    public async requestRename(doc: vscode.TextDocument, pos: vscode.Position, newName: string): Promise<LspWorkspaceEdit | null> {
        if (!(await this.ensureStarted())) { return null; }
        return this.sendRequest<LspWorkspaceEdit | null>('textDocument/rename', {
            textDocument: { uri: doc.uri.toString() },
            position: toLspPosition(pos),
            newName,
        });
    }

    public async requestFormatting(doc: vscode.TextDocument, options: vscode.FormattingOptions): Promise<LspTextEdit[]> {
        if (!(await this.ensureStarted())) { return []; }
        const res = await this.sendRequest<LspTextEdit[]>('textDocument/formatting', {
            textDocument: { uri: doc.uri.toString() },
            options: { tabSize: options.tabSize, insertSpaces: options.insertSpaces },
        });
        return Array.isArray(res) ? res : [];
    }

    public async requestCodeActions(doc: vscode.TextDocument, range: vscode.Range): Promise<LspCodeAction[]> {
        if (!(await this.ensureStarted())) { return []; }
        const res = await this.sendRequest<LspCodeAction[]>('textDocument/codeAction', {
            textDocument: { uri: doc.uri.toString() },
            range: toLspRange(range),
            context: { diagnostics: [] },
        });
        return Array.isArray(res) ? res : [];
    }

    public async requestDocumentColors(doc: vscode.TextDocument): Promise<LspColorInformation[]> {
        if (!(await this.ensureStarted())) { return []; }
        const res = await this.sendRequest<LspColorInformation[]>('textDocument/documentColor', {
            textDocument: { uri: doc.uri.toString() },
        });
        return Array.isArray(res) ? res : [];
    }

    public async requestColorPresentations(doc: vscode.TextDocument, color: vscode.Color, range: vscode.Range): Promise<LspColorPresentation[]> {
        if (!(await this.ensureStarted())) { return []; }
        const res = await this.sendRequest<LspColorPresentation[]>('textDocument/colorPresentation', {
            textDocument: { uri: doc.uri.toString() },
            color: { red: color.red, green: color.green, blue: color.blue, alpha: color.alpha },
            range: toLspRange(range),
        });
        return Array.isArray(res) ? res : [];
    }

    public async requestSemanticTokens(doc: vscode.TextDocument): Promise<number[]> {
        if (!(await this.ensureStarted())) { return []; }
        const res = await this.sendRequest<{ data?: number[] }>('textDocument/semanticTokens/full', {
            textDocument: { uri: doc.uri.toString() },
        });
        return Array.isArray(res?.data) ? res.data : [];
    }

    public async requestLinkedEditingRanges(doc: vscode.TextDocument, pos: vscode.Position): Promise<LspLinkedEditingRanges | null> {
        if (!(await this.ensureStarted())) { return null; }
        return this.sendRequest<LspLinkedEditingRanges | null>('textDocument/linkedEditingRange', {
            textDocument: { uri: doc.uri.toString() },
            position: toLspPosition(pos),
        });
    }

    public async requestFoldingRanges(doc: vscode.TextDocument): Promise<LspFoldingRange[]> {
        if (!(await this.ensureStarted())) { return []; }
        const res = await this.sendRequest<LspFoldingRange[]>('textDocument/foldingRange', {
            textDocument: { uri: doc.uri.toString() },
        });
        return Array.isArray(res) ? res : [];
    }

    public async requestDocumentSymbols(doc: vscode.TextDocument): Promise<LspDocumentSymbol[]> {
        if (!(await this.ensureStarted())) { return []; }
        const res = await this.sendRequest<LspDocumentSymbol[]>('textDocument/documentSymbol', {
            textDocument: { uri: doc.uri.toString() },
        });
        return Array.isArray(res) ? res : [];
    }

    // ------------------------------------------------------------------
    // Custom AwAUI Hot Reload & Live Preview RPCs
    // ------------------------------------------------------------------

    public async startHotReloadServer(): Promise<HotReloadStartResult | null> {
        if (!(await this.ensureStarted())) { return null; }
        return this.sendRequest<HotReloadStartResult>('awaui/hotReload/start', {}, 10000);
    }

    public async applyHotReloadFile(uri: string, text?: string): Promise<HotReloadApplyResult | null> {
        if (!(await this.ensureStarted())) { return null; }
        return this.sendRequest<HotReloadApplyResult>('awaui/hotReload/applyFile', { uri, text }, 15000);
    }

    public async openPreview(uri: string, variantId?: string): Promise<Record<string, unknown> | null> {
        if (!(await this.ensureStarted())) { return null; }
        return this.sendRequest<Record<string, unknown>>('awaui/preview/open', { uri, variantId }, 15000);
    }

    public async sendPreviewCommand(cmd: Record<string, unknown>): Promise<Record<string, unknown> | null> {
        if (!(await this.ensureStarted())) { return null; }
        return this.sendRequest<Record<string, unknown>>('awaui/preview/command', cmd, 10000);
    }

    public async updatePreview(uri: string, text: string): Promise<Record<string, unknown> | null> {
        if (!(await this.ensureStarted())) { return null; }
        return this.sendRequest<Record<string, unknown>>('awaui/preview/update', { uri, text }, 15000);
    }

    public async closePreview(): Promise<void> {
        if (!this.isReady) { return; }
        await this.sendRequest('awaui/preview/close', {}, 5000).catch(() => undefined);
    }

    // ------------------------------------------------------------------
    // JSON-RPC Transport
    // ------------------------------------------------------------------

    public sendRequest<T>(method: string, params: unknown, timeoutMs = 8000): Promise<T> {
        if (!this.proc || !this.proc.stdin.writable) {
            return Promise.reject(new Error('awaui-lsp is not running'));
        }
        const id = this.nextId++;
        const payload = JSON.stringify({ jsonrpc: '2.0', id, method, params });

        return new Promise<T>((resolve, reject) => {
            const timer = setTimeout(() => {
                this.pending.delete(id);
                reject(new Error(`LSP request '${method}' timed out after ${timeoutMs}ms`));
            }, timeoutMs);

            this.pending.set(id, {
                resolve: (v) => resolve(v as T),
                reject,
                timer,
            });
            this.writeFrame(payload);
        });
    }

    private sendNotification(method: string, params: unknown): void {
        if (!this.proc || !this.proc.stdin.writable) { return; }
        this.writeFrame(JSON.stringify({ jsonrpc: '2.0', method, params }));
    }

    private writeFrame(json: string): void {
        if (!this.proc || !this.proc.stdin.writable) { return; }
        const body = Buffer.from(json, 'utf8');
        const header = Buffer.from(`Content-Length: ${body.length}\r\n\r\n`, 'ascii');
        this.proc.stdin.write(Buffer.concat([header, body]));
    }

    private onStdoutData(chunk: Buffer): void {
        this.buffer = Buffer.concat([this.buffer, chunk]);
        while (true) {
            const headerEnd = this.buffer.indexOf('\r\n\r\n');
            if (headerEnd < 0) { return; }
            const headerStr = this.buffer.subarray(0, headerEnd).toString('ascii');
            const match = /Content-Length:\s*(\d+)/i.exec(headerStr);
            if (!match) {
                this.buffer = this.buffer.subarray(headerEnd + 4);
                continue;
            }
            const length = parseInt(match[1], 10);
            const total = headerEnd + 4 + length;
            if (this.buffer.length < total) { return; }

            const payloadStr = this.buffer.subarray(headerEnd + 4, total).toString('utf8');
            this.buffer = this.buffer.subarray(total);

            try {
                this.handleMessage(JSON.parse(payloadStr) as Record<string, unknown>);
            } catch (err) {
                this.output.appendLine(`[awaui-lsp] Invalid JSON: ${String(err)}`);
            }
        }
    }

    private handleMessage(msg: Record<string, unknown>): void {
        if (typeof msg.id === 'number' && this.pending.has(msg.id)) {
            const entry = this.pending.get(msg.id)!;
            this.pending.delete(msg.id);
            clearTimeout(entry.timer);
            if (msg.error) {
                entry.reject(msg.error);
            } else {
                entry.resolve(msg.result);
            }
            return;
        }

        if (msg.method === 'textDocument/publishDiagnostics' && msg.params && typeof msg.params === 'object') {
            const params = msg.params as { uri?: string; diagnostics?: LspDiagnostic[] };
            if (typeof params.uri === 'string' && Array.isArray(params.diagnostics)) {
                const uri = vscode.Uri.parse(params.uri);
                const mapped = params.diagnostics.map((d) => {
                    const severity =
                        d.severity === 1 ? vscode.DiagnosticSeverity.Error
                        : d.severity === 2 ? vscode.DiagnosticSeverity.Warning
                        : d.severity === 3 ? vscode.DiagnosticSeverity.Information
                        : vscode.DiagnosticSeverity.Hint;
                    const diag = new vscode.Diagnostic(mapLspRange(d.range), d.message, severity);
                    if (d.code !== undefined) { diag.code = d.code; }
                    if (d.source) { diag.source = d.source; }
                    return diag;
                });
                this.diagnostics.set(uri, mapped);
            }
        }
    }

    private resetProcess(): void {
        this.initialized = false;
        this.proc = undefined;
        for (const [, p] of this.pending) {
            clearTimeout(p.timer);
            p.reject(new Error('awaui-lsp stopped'));
        }
        this.pending.clear();
    }

    public stop(): void {
        if (this.proc) {
            try { this.sendNotification('exit', null); } catch { /* ignore */ }
            try { this.proc.kill(); } catch { /* ignore */ }
        }
        this.resetProcess();
    }

    public dispose(): void {
        this.stop();
    }
}
