import * as cp from 'child_process';
import * as fs from 'fs';
import * as path from 'path';
import { pathToFileURL } from 'url';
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

export interface HotReloadStatusResult {
    running: boolean;
    endpoint: string;
    connectedClients: number;
    patchCount: number;
    remoteEndpoints?: Array<{
        endpoint: string;
        connected: boolean;
        dynamicCodeSupported: boolean;
        appName?: string;
    }>;
}

export interface HotReloadRemoteConnectResult {
    connected: boolean;
    endpoint: string;
    enabled: boolean;
    dynamicCodeSupported: boolean;
    appName?: string;
    patchCount: number;
    activeRoots: number;
    connectedClients: number;
    error?: string;
}

export interface HotReloadRemoteDisconnectResult {
    disconnected: number;
    connectedClients: number;
}

export interface HotReloadApplyResult {
    ok: boolean;
    channel: string;
    elapsedMs: number;
    clientsNotified: number;
    error?: string;
}

export interface PreviewOpenOptions {
    variantId?: string;
    sessionId?: string;
    text?: string;
    disableProjectCode?: boolean;
}

export interface AwAuiNavigationResult {
    found: boolean;
    uri?: string;
    range?: LspRange;
    kind?: 'generated' | 'codeBehind' | 'markup';
    isGenerated?: boolean;
    sourceUri?: string;
    label?: string;
    reason?: string;
}

export const LspFileChangeType = {
    Created: 1,
    Changed: 2,
    Deleted: 3,
} as const;

export type LspFileChangeType = (typeof LspFileChangeType)[keyof typeof LspFileChangeType];

export interface WatchedFileChange {
    uri: vscode.Uri;
    type: LspFileChangeType;
}

export type LspServerState = 'stopped' | 'starting' | 'ready' | 'error';

export interface LspStatusEvent {
    state: LspServerState;
    detail?: string;
}

export const CANONICAL_SEMANTIC_TOKEN_TYPES: readonly string[] = [
    'namespace',
    'type',
    'class',
    'interface',
    'enum',
    'struct',
    'typeParameter',
    'property',
    'method',
    'variable',
    'parameter',
    'keyword',
    'string',
    'decorator',
];

export const CANONICAL_SEMANTIC_TOKEN_MODIFIERS: readonly string[] = [
    'declaration',
    'readonly',
    'static',
    'modification',
];

export class LspCancelledError extends Error {
    constructor(method: string) {
        super(`LSP request '${method}' was cancelled`);
        this.name = 'LspCancelledError';
    }
}

interface PendingRequest {
    resolve: (value: unknown) => void;
    reject: (reason?: unknown) => void;
    timer: ReturnType<typeof setTimeout>;
    cancelDisp?: vscode.Disposable;
}

const CRASH_WINDOW_MS = 60_000;
const MAX_CRASHES_IN_WINDOW = 5;
const SHUTDOWN_TIMEOUT_MS = 500;

/**
 * Normalizes a VS Code URI or URI string so Windows drive colons are unescaped
 * (`file:///c%3A/...` -> `file:///C:/...`) and `file:` URIs consistently match
 * .NET `Uri` / `AwAuiLanguageService.TryGetLocalPath`.
 */
export function normalizeUri(uri: vscode.Uri | string): string {
    if (typeof uri !== 'string') {
        if (uri.scheme === 'file') {
            return normalizeFileUriString(pathToFileURL(uri.fsPath).href);
        }
        return uri.toString();
    }

    if (uri.startsWith('file://')) {
        try {
            const parsed = vscode.Uri.parse(uri);
            if (parsed.scheme === 'file' && process.platform === 'win32') {
                return normalizeFileUriString(pathToFileURL(parsed.fsPath).href);
            }
        } catch {
            // Fall through to string normalization
        }
        return normalizeFileUriString(uri);
    }

    return uri;
}

function normalizeFileUriString(uriStr: string): string {
    return uriStr.replace(
        /^file:\/\/\/([a-zA-Z])(?:%3[aA]|:)/,
        (_match, drive: string) => `file:///${drive.toUpperCase()}:`
    );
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

export function toLspDiagnostic(d: vscode.Diagnostic): LspDiagnostic {
    const severity =
        d.severity === vscode.DiagnosticSeverity.Error ? 1
        : d.severity === vscode.DiagnosticSeverity.Warning ? 2
        : d.severity === vscode.DiagnosticSeverity.Information ? 3
        : 4;
    let code: string | number | undefined;
    if (typeof d.code === 'string' || typeof d.code === 'number') {
        code = d.code;
    } else if (d.code && typeof d.code === 'object' && 'value' in d.code) {
        code = d.code.value;
    }
    return {
        range: toLspRange(d.range),
        severity,
        ...(code !== undefined ? { code } : {}),
        ...(d.source ? { source: d.source } : {}),
        message: d.message,
    };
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

function isExistingFile(filePath: string): boolean {
    try {
        return fs.statSync(filePath).isFile();
    } catch {
        return false;
    }
}

/**
 * Full LSP 3.17 stdio JSON-RPC client for AwAUI.LanguageServer with automatic binary discovery,
 * incremental document synchronization, cancellation, crash-loop backoff, and custom
 * `awaui/hotReload/*` & `awaui/preview/*` RPCs.
 */
export class AwAuiLspClient implements vscode.Disposable {
    private proc: cp.ChildProcessWithoutNullStreams | undefined;
    private buffer: Buffer = Buffer.alloc(0);
    private chunks: Buffer[] = [];
    private bufferedLength = 0;
    private expectedTotal = -1;
    private bodyOffset = 0;
    private nextId = 1;
    private readonly pending = new Map<number, PendingRequest>();
    private initialized = false;
    private starting: Promise<boolean> | undefined;
    private readonly diagnostics: vscode.DiagnosticCollection;
    private readonly output: vscode.OutputChannel;
    private readonly extensionPath: string;
    private readonly statusEmitter = new vscode.EventEmitter<LspStatusEvent>();
    private state: LspServerState = 'stopped';
    private crashTimestamps: number[] = [];
    private backoffUntil = 0;
    private crashLoopTripped = false;
    private disposed = false;

    public readonly onDidChangeStatus: vscode.Event<LspStatusEvent> = this.statusEmitter.event;
    public semanticTokenLegend = new vscode.SemanticTokensLegend(
        [...CANONICAL_SEMANTIC_TOKEN_TYPES],
        [...CANONICAL_SEMANTIC_TOKEN_MODIFIERS]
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

    public get serverState(): LspServerState {
        return this.state;
    }

    public get isReady(): boolean {
        return this.initialized && this.proc !== undefined && !this.proc.killed;
    }

    private setStatus(state: LspServerState, detail?: string): void {
        this.state = state;
        if (!this.disposed) {
            this.statusEmitter.fire({ state, detail });
        }
    }

    public async ensureStarted(): Promise<boolean> {
        if (this.disposed) {
            return false;
        }
        if (this.isReady) {
            return true;
        }
        if (this.crashLoopTripped) {
            return false;
        }
        if (Date.now() < this.backoffUntil) {
            return false;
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
        this.crashTimestamps = [];
        this.backoffUntil = 0;
        this.crashLoopTripped = false;
        await this.stopGracefully();
        return this.ensureStarted();
    }

    private recordCrash(reason: string): void {
        const now = Date.now();
        this.crashTimestamps = this.crashTimestamps.filter((ts) => now - ts < CRASH_WINDOW_MS);
        this.crashTimestamps.push(now);

        if (this.crashTimestamps.length >= MAX_CRASHES_IN_WINDOW) {
            this.crashLoopTripped = true;
            const msg = `AwAUI Language Server crashed ${MAX_CRASHES_IN_WINDOW} times within 60s (${reason}) and was stopped.`;
            this.output.appendLine(`[awaui-lsp] ${msg}`);
            this.setStatus('error', msg);
            void vscode.window.showErrorMessage(
                msg,
                'Show Output',
                'Restart Server'
            ).then((choice) => {
                if (choice === 'Show Output') {
                    this.output.show(true);
                } else if (choice === 'Restart Server') {
                    void this.restart();
                }
            });
            return;
        }

        const delayMs = Math.min(16_000, 500 * Math.pow(2, this.crashTimestamps.length - 1));
        this.backoffUntil = now + delayMs;
        this.output.appendLine(`[awaui-lsp] Backing off restart for ${delayMs}ms (${this.crashTimestamps.length}/${MAX_CRASHES_IN_WINDOW} crashes in 60s).`);
        this.setStatus('error', `Crashed (${reason}); retry in ${Math.round(delayMs / 1000)}s`);
    }

    private resolveServerCommand(): { command: string; args: string[] } | undefined {
        const config = vscode.workspace.getConfiguration('awaui');
        const configured = (config.get<string>('lsp.path') ?? '').trim();

        const candidates: string[] = [];
        if (configured.length > 0) {
            if (isExistingFile(configured)) {
                candidates.push(configured);
            } else {
                this.output.appendLine(
                    `[awaui-lsp] Warning: configured awaui.lsp.path '${configured}' does not exist or is not a file. Falling back to automatic discovery.`
                );
            }
        }

        // 1. Bundled inside the extension (`server/awaui-lsp.dll` or `server/awaui-lsp`)
        candidates.push(path.join(this.extensionPath, 'server', 'awaui-lsp.dll'));
        candidates.push(path.join(this.extensionPath, 'server', process.platform === 'win32' ? 'awaui-lsp.exe' : 'awaui-lsp'));

        // 2. Local workspace build outputs (in-repo development)
        for (const folder of vscode.workspace.workspaceFolders ?? []) {
            const root = folder.uri.fsPath;
            candidates.push(path.join(root, 'src', 'tools', 'AwAUI.LanguageServer', 'bin', 'Debug', 'net11.0', 'awaui-lsp.dll'));
            candidates.push(path.join(root, 'src', 'tools', 'AwAUI.LanguageServer', 'bin', 'Debug', 'net10.0', 'awaui-lsp.dll'));
            candidates.push(path.join(root, 'src', 'tools', 'AwAUI.LanguageServer', 'bin', 'Release', 'net11.0', 'awaui-lsp.dll'));
            candidates.push(path.join(root, 'src', 'tools', 'AwAUI.LanguageServer', 'bin', 'Release', 'net10.0', 'awaui-lsp.dll'));
        }

        for (const candidate of candidates) {
            if (!candidate) { continue; }
            if (isExistingFile(candidate)) {
                const lower = candidate.toLowerCase();
                if (lower.endsWith('.dll')) {
                    return { command: 'dotnet', args: [candidate] };
                }
                if (lower.endsWith('.csproj')) {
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
            this.setStatus('error', 'Could not resolve awaui-lsp executable');
            return false;
        }

        this.setStatus('starting', `Starting ${resolved.command}`);
        this.output.appendLine(`[awaui-lsp] Starting: ${resolved.command} ${resolved.args.join(' ')}`);

        let child: cp.ChildProcessWithoutNullStreams;
        try {
            const cwd = vscode.workspace.workspaceFolders?.[0]?.uri.fsPath;
            child = cp.spawn(resolved.command, resolved.args, {
                stdio: ['pipe', 'pipe', 'pipe'],
                cwd,
            });
            this.proc = child;
        } catch (err) {
            this.output.appendLine(`[awaui-lsp] Spawn failed: ${String(err)}`);
            this.recordCrash(`spawn failed: ${String(err)}`);
            return false;
        }

        child.stdin.on('error', (err) => {
            if (this.proc !== child) { return; }
            this.output.appendLine(`[awaui-lsp] stdin error: ${err.message}`);
        });
        child.stdout.on('data', (chunk: Buffer) => {
            if (this.proc !== child) { return; }
            this.onStdoutData(chunk);
        });
        child.stderr.on('data', (chunk: Buffer) => {
            if (this.proc !== child) { return; }
            this.output.append(`[awaui-lsp stderr] ${chunk.toString('utf8')}`);
        });
        child.on('error', (err) => {
            if (this.proc !== child) { return; }
            this.output.appendLine(`[awaui-lsp] Process error: ${err.message}`);
            this.resetProcess();
            this.recordCrash(err.message);
        });
        child.on('exit', (code, signal) => {
            if (this.proc !== child) { return; }
            this.output.appendLine(`[awaui-lsp] Exited (code=${code}, signal=${signal})`);
            this.resetProcess();
            this.recordCrash(`exit code=${code ?? 'null'} signal=${signal ?? 'null'}`);
        });

        try {
            const folders = (vscode.workspace.workspaceFolders ?? []).map((f) => ({
                uri: normalizeUri(f.uri),
                name: f.name,
            }));
            const initResult = await this.sendRequest<{
                serverInfo?: { version?: string };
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

            // Guard against stop()/restart() having replaced this child while initializing
            if (this.proc !== child) {
                return false;
            }

            const legend = initResult?.capabilities?.semanticTokensProvider?.legend;
            if (legend) {
                this.semanticTokenLegend = new vscode.SemanticTokensLegend(
                    legend.tokenTypes,
                    legend.tokenModifiers
                );
            }

            this.sendNotification('initialized', {});
            this.initialized = true;
            this.setStatus('ready', 'AwAUI Language Server is running');

            for (const doc of vscode.workspace.textDocuments) {
                if (doc.languageId === 'awaui') {
                    this.didOpen(doc);
                }
            }
            this.output.appendLine(`[awaui-lsp] Initialized successfully (server ${initResult?.serverInfo?.version ?? 'unknown'}).`);
            return true;
        } catch (err) {
            this.output.appendLine(`[awaui-lsp] Initialize failed: ${String(err)}`);
            if (this.proc === child) {
                this.stop();
                this.recordCrash(`initialize failed`);
            }
            return false;
        }
    }

    public didOpen(doc: vscode.TextDocument): void {
        if (!this.isReady) { return; }
        this.sendNotification('textDocument/didOpen', {
            textDocument: {
                uri: normalizeUri(doc.uri),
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
                uri: normalizeUri(event.document.uri),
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
            textDocument: { uri: normalizeUri(doc.uri) },
            text: doc.getText(),
        });
    }

    public didClose(doc: vscode.TextDocument): void {
        this.diagnostics.delete(doc.uri);
        if (!this.isReady) { return; }
        this.sendNotification('textDocument/didClose', {
            textDocument: { uri: normalizeUri(doc.uri) },
        });
    }

    public didChangeWatchedFiles(changes: Array<WatchedFileChange | vscode.Uri>): void {
        if (!this.isReady || changes.length === 0) { return; }
        this.sendNotification('workspace/didChangeWatchedFiles', {
            changes: changes.map((entry) => {
                if ('type' in entry && 'uri' in entry) {
                    return { uri: normalizeUri(entry.uri), type: entry.type };
                }
                return { uri: normalizeUri(entry), type: LspFileChangeType.Changed };
            }),
        });
    }

    // ------------------------------------------------------------------
    // LSP 3.17 Requests (cancellation-aware & error-safe)
    // ------------------------------------------------------------------

    private async safeRequest<T>(
        method: string,
        params: unknown,
        fallback: T,
        token?: vscode.CancellationToken,
        timeoutMs = 8000
    ): Promise<T> {
        if (token?.isCancellationRequested) {
            return fallback;
        }
        if (!(await this.ensureStarted())) {
            return fallback;
        }
        if (token?.isCancellationRequested) {
            return fallback;
        }
        try {
            const res = await this.sendRequest<T>(method, params, timeoutMs, token);
            return res ?? fallback;
        } catch (err) {
            if (!(err instanceof LspCancelledError)) {
                this.output.appendLine(`[awaui-lsp] Request '${method}' failed: ${String(err)}`);
            }
            return fallback;
        }
    }

    public async requestCompletions(
        doc: vscode.TextDocument,
        pos: vscode.Position,
        token?: vscode.CancellationToken
    ): Promise<LspCompletionItem[]> {
        const res = await this.safeRequest<LspCompletionItem[]>(
            'textDocument/completion',
            {
                textDocument: { uri: normalizeUri(doc.uri) },
                position: toLspPosition(pos),
            },
            [],
            token
        );
        return Array.isArray(res) ? res : [];
    }

    public async requestHover(
        doc: vscode.TextDocument,
        pos: vscode.Position,
        token?: vscode.CancellationToken
    ): Promise<LspHover | null> {
        return this.safeRequest<LspHover | null>(
            'textDocument/hover',
            {
                textDocument: { uri: normalizeUri(doc.uri) },
                position: toLspPosition(pos),
            },
            null,
            token
        );
    }

    public async requestDefinition(
        doc: vscode.TextDocument,
        pos: vscode.Position,
        token?: vscode.CancellationToken
    ): Promise<LspLocation[]> {
        const res = await this.safeRequest<LspLocation[]>(
            'textDocument/definition',
            {
                textDocument: { uri: normalizeUri(doc.uri) },
                position: toLspPosition(pos),
            },
            [],
            token
        );
        return Array.isArray(res) ? res : [];
    }

    public async requestReferences(
        doc: vscode.TextDocument,
        pos: vscode.Position,
        includeDecl: boolean,
        token?: vscode.CancellationToken
    ): Promise<LspLocation[]> {
        const res = await this.safeRequest<LspLocation[]>(
            'textDocument/references',
            {
                textDocument: { uri: normalizeUri(doc.uri) },
                position: toLspPosition(pos),
                context: { includeDeclaration: includeDecl },
            },
            [],
            token
        );
        return Array.isArray(res) ? res : [];
    }

    public async requestPrepareRename(
        doc: vscode.TextDocument,
        pos: vscode.Position,
        token?: vscode.CancellationToken
    ): Promise<LspPrepareRenameResult | null> {
        return this.safeRequest<LspPrepareRenameResult | null>(
            'textDocument/prepareRename',
            {
                textDocument: { uri: normalizeUri(doc.uri) },
                position: toLspPosition(pos),
            },
            null,
            token
        );
    }

    public async requestRename(
        doc: vscode.TextDocument,
        pos: vscode.Position,
        newName: string,
        token?: vscode.CancellationToken
    ): Promise<LspWorkspaceEdit | null> {
        return this.safeRequest<LspWorkspaceEdit | null>(
            'textDocument/rename',
            {
                textDocument: { uri: normalizeUri(doc.uri) },
                position: toLspPosition(pos),
                newName,
            },
            null,
            token
        );
    }

    public async requestFormatting(
        doc: vscode.TextDocument,
        options: vscode.FormattingOptions,
        token?: vscode.CancellationToken
    ): Promise<LspTextEdit[]> {
        const res = await this.safeRequest<LspTextEdit[]>(
            'textDocument/formatting',
            {
                textDocument: { uri: normalizeUri(doc.uri) },
                options: { tabSize: options.tabSize, insertSpaces: options.insertSpaces },
            },
            [],
            token
        );
        return Array.isArray(res) ? res : [];
    }

    public async requestCodeActions(
        doc: vscode.TextDocument,
        range: vscode.Range,
        diagnostics?: readonly vscode.Diagnostic[],
        token?: vscode.CancellationToken
    ): Promise<LspCodeAction[]> {
        const lspDiagnostics = diagnostics ? diagnostics.map(toLspDiagnostic) : [];
        const res = await this.safeRequest<LspCodeAction[]>(
            'textDocument/codeAction',
            {
                textDocument: { uri: normalizeUri(doc.uri) },
                range: toLspRange(range),
                context: { diagnostics: lspDiagnostics },
            },
            [],
            token
        );
        return Array.isArray(res) ? res : [];
    }

    public async requestDocumentColors(
        doc: vscode.TextDocument,
        token?: vscode.CancellationToken
    ): Promise<LspColorInformation[]> {
        const res = await this.safeRequest<LspColorInformation[]>(
            'textDocument/documentColor',
            {
                textDocument: { uri: normalizeUri(doc.uri) },
            },
            [],
            token
        );
        return Array.isArray(res) ? res : [];
    }

    public async requestColorPresentations(
        doc: vscode.TextDocument,
        color: vscode.Color,
        range: vscode.Range,
        token?: vscode.CancellationToken
    ): Promise<LspColorPresentation[]> {
        const res = await this.safeRequest<LspColorPresentation[]>(
            'textDocument/colorPresentation',
            {
                textDocument: { uri: normalizeUri(doc.uri) },
                color: { red: color.red, green: color.green, blue: color.blue, alpha: color.alpha },
                range: toLspRange(range),
            },
            [],
            token
        );
        return Array.isArray(res) ? res : [];
    }

    public async requestSemanticTokens(
        doc: vscode.TextDocument,
        token?: vscode.CancellationToken
    ): Promise<number[]> {
        const res = await this.safeRequest<{ data?: number[] } | null>(
            'textDocument/semanticTokens/full',
            {
                textDocument: { uri: normalizeUri(doc.uri) },
            },
            null,
            token
        );
        return Array.isArray(res?.data) ? res.data : [];
    }

    public async requestLinkedEditingRanges(
        doc: vscode.TextDocument,
        pos: vscode.Position,
        token?: vscode.CancellationToken
    ): Promise<LspLinkedEditingRanges | null> {
        return this.safeRequest<LspLinkedEditingRanges | null>(
            'textDocument/linkedEditingRange',
            {
                textDocument: { uri: normalizeUri(doc.uri) },
                position: toLspPosition(pos),
            },
            null,
            token
        );
    }

    public async requestFoldingRanges(
        doc: vscode.TextDocument,
        token?: vscode.CancellationToken
    ): Promise<LspFoldingRange[]> {
        const res = await this.safeRequest<LspFoldingRange[]>(
            'textDocument/foldingRange',
            {
                textDocument: { uri: normalizeUri(doc.uri) },
            },
            [],
            token
        );
        return Array.isArray(res) ? res : [];
    }

    public async requestDocumentSymbols(
        doc: vscode.TextDocument,
        token?: vscode.CancellationToken
    ): Promise<LspDocumentSymbol[]> {
        const res = await this.safeRequest<LspDocumentSymbol[]>(
            'textDocument/documentSymbol',
            {
                textDocument: { uri: normalizeUri(doc.uri) },
            },
            [],
            token
        );
        return Array.isArray(res) ? res : [];
    }

    // ------------------------------------------------------------------
    // Custom AwAUI Hot Reload & Live Preview RPCs
    // ------------------------------------------------------------------

    public async startHotReloadServer(): Promise<HotReloadStartResult | null> {
        return this.safeRequest<HotReloadStartResult | null>('awaui/hotReload/start', {}, null, undefined, 10000);
    }

    public async stopHotReload(): Promise<{ stopped: boolean } | null> {
        if (!this.isReady) { return null; }
        try {
            return await this.sendRequest<{ stopped: boolean }>('awaui/hotReload/stop', {}, 5000);
        } catch (err) {
            this.output.appendLine(`[awaui-lsp] stopHotReload failed: ${String(err)}`);
            return null;
        }
    }

    public async getHotReloadStatus(): Promise<HotReloadStatusResult | null> {
        if (!this.isReady) { return null; }
        try {
            return await this.sendRequest<HotReloadStatusResult>('awaui/hotReload/status', {}, 5000);
        } catch (err) {
            this.output.appendLine(`[awaui-lsp] getHotReloadStatus failed: ${String(err)}`);
            return null;
        }
    }

    public async applyHotReloadFile(uri: vscode.Uri | string, text?: string): Promise<HotReloadApplyResult | null> {
        return this.safeRequest<HotReloadApplyResult | null>(
            'awaui/hotReload/applyFile',
            { uri: normalizeUri(uri), text },
            null,
            undefined,
            15000
        );
    }

    public async connectRemoteHotReload(
        endpoint: string,
        pairingToken?: string
    ): Promise<HotReloadRemoteConnectResult | null> {
        const params: Record<string, unknown> = { endpoint };
        if (pairingToken) { params.pairingToken = pairingToken; }
        return this.safeRequest<HotReloadRemoteConnectResult | null>(
            'awaui/hotReload/connectRemote',
            params,
            null,
            undefined,
            15000
        );
    }

    public async disconnectRemoteHotReload(endpoint?: string): Promise<HotReloadRemoteDisconnectResult | null> {
        if (!this.isReady) { return null; }
        try {
            const params: Record<string, unknown> = endpoint ? { endpoint } : {};
            return await this.sendRequest<HotReloadRemoteDisconnectResult>('awaui/hotReload/disconnectRemote', params, 5000);
        } catch (err) {
            this.output.appendLine(`[awaui-lsp] disconnectRemoteHotReload failed: ${String(err)}`);
            return null;
        }
    }

    public async openPreview(
        uri: vscode.Uri | string,
        options?: PreviewOpenOptions | string
    ): Promise<Record<string, unknown> | null> {
        const opts: PreviewOpenOptions = typeof options === 'string' ? { variantId: options } : (options ?? {});
        const params: Record<string, unknown> = {
            uri: normalizeUri(uri),
        };
        if (opts.variantId !== undefined) { params.variantId = opts.variantId; }
        if (opts.sessionId !== undefined) { params.sessionId = opts.sessionId; }
        if (opts.text !== undefined) { params.text = opts.text; }
        if (opts.disableProjectCode !== undefined) { params.disableProjectCode = opts.disableProjectCode; }

        return this.safeRequest<Record<string, unknown> | null>('awaui/preview/open', params, null, undefined, 20000);
    }

    public async sendPreviewCommand(
        cmd: Record<string, unknown>,
        sessionId?: string
    ): Promise<Record<string, unknown> | null> {
        const payload = sessionId ? { ...cmd, sessionId } : cmd;
        return this.safeRequest<Record<string, unknown> | null>('awaui/preview/command', payload, null, undefined, 10000);
    }

    public async updatePreview(
        uri: vscode.Uri | string,
        text: string,
        sessionId?: string
    ): Promise<Record<string, unknown> | null> {
        const params: Record<string, unknown> = { uri: normalizeUri(uri), text };
        if (sessionId !== undefined) { params.sessionId = sessionId; }
        return this.safeRequest<Record<string, unknown> | null>('awaui/preview/update', params, null, undefined, 15000);
    }

    public async closePreview(sessionId?: string): Promise<void> {
        if (!this.isReady) { return; }
        const params = sessionId ? { sessionId } : {};
        await this.sendRequest('awaui/preview/close', params, 5000).catch(() => undefined);
    }

    public async requestToggleView(
        uri: vscode.Uri | string,
        position: vscode.Position,
        text?: string,
        target?: 'auto' | 'generated' | 'codeBehind' | 'markup'
    ): Promise<AwAuiNavigationResult | null> {
        const params: Record<string, unknown> = {
            uri: normalizeUri(uri),
            position: toLspPosition(position),
        };
        if (text !== undefined) { params.text = text; }
        if (target !== undefined) { params.target = target; }
        return this.safeRequest<AwAuiNavigationResult | null>(
            'awaui/navigate/toggleView',
            params,
            null,
            undefined,
            10000
        );
    }

    // ------------------------------------------------------------------
    // JSON-RPC Transport
    // ------------------------------------------------------------------

    public sendRequest<T>(
        method: string,
        params: unknown,
        timeoutMs = 8000,
        token?: vscode.CancellationToken
    ): Promise<T> {
        if (token?.isCancellationRequested) {
            return Promise.reject(new LspCancelledError(method));
        }
        if (!this.proc || !this.proc.stdin.writable) {
            return Promise.reject(new Error('awaui-lsp is not running'));
        }
        const id = this.nextId++;
        const payload = JSON.stringify({ jsonrpc: '2.0', id, method, params });

        return new Promise<T>((resolve, reject) => {
            const timer = setTimeout(() => {
                const entry = this.pending.get(id);
                if (entry) {
                    this.pending.delete(id);
                    entry.cancelDisp?.dispose();
                }
                reject(new Error(`LSP request '${method}' timed out after ${timeoutMs}ms`));
            }, timeoutMs);

            let cancelDisp: vscode.Disposable | undefined;
            if (token) {
                cancelDisp = token.onCancellationRequested(() => {
                    const entry = this.pending.get(id);
                    if (!entry) { return; }
                    this.pending.delete(id);
                    clearTimeout(entry.timer);
                    entry.cancelDisp?.dispose();
                    this.sendNotification('$/cancelRequest', { id });
                    reject(new LspCancelledError(method));
                });
            }

            this.pending.set(id, {
                resolve: (v) => resolve(v as T),
                reject,
                timer,
                cancelDisp,
            });
            this.writeFrame(payload);
        });
    }

    private sendNotification(method: string, params: unknown): void {
        if (!this.proc || !this.proc.stdin.writable) { return; }
        this.writeFrame(JSON.stringify({ jsonrpc: '2.0', method, params }));
    }

    private writeFrame(json: string, targetProc?: cp.ChildProcessWithoutNullStreams): void {
        const proc = targetProc ?? this.proc;
        if (!proc || !proc.stdin.writable) { return; }
        const body = Buffer.from(json, 'utf8');
        const header = Buffer.from(`Content-Length: ${body.length}\r\n\r\n`, 'ascii');
        try {
            proc.stdin.write(Buffer.concat([header, body]));
        } catch (err) {
            this.output.appendLine(`[awaui-lsp] Write error: ${String(err)}`);
        }
    }

    private clearBuffers(): void {
        this.buffer = Buffer.alloc(0);
        this.chunks = [];
        this.bufferedLength = 0;
        this.expectedTotal = -1;
        this.bodyOffset = 0;
    }

    private onStdoutData(chunk: Buffer): void {
        if (chunk.length === 0) { return; }
        this.chunks.push(chunk);
        this.bufferedLength += chunk.length;

        // Avoid O(N^2) Buffer.concat while accumulating a large multi-chunk frame (e.g. preview PNG)
        if (this.expectedTotal > 0 && this.bufferedLength < this.expectedTotal) {
            return;
        }

        this.buffer = this.chunks.length === 1
            ? this.chunks[0]
            : Buffer.concat(this.chunks, this.bufferedLength);
        this.chunks = [this.buffer];

        while (true) {
            if (this.expectedTotal < 0) {
                const headerEnd = this.buffer.indexOf('\r\n\r\n');
                if (headerEnd < 0) {
                    return;
                }
                const headerStr = this.buffer.subarray(0, headerEnd).toString('ascii');
                const match = /Content-Length:\s*(\d+)/i.exec(headerStr);
                if (!match) {
                    const rem = Buffer.from(this.buffer.subarray(headerEnd + 4));
                    this.buffer = rem;
                    this.chunks = rem.length > 0 ? [rem] : [];
                    this.bufferedLength = rem.length;
                    continue;
                }
                const length = parseInt(match[1], 10);
                this.bodyOffset = headerEnd + 4;
                this.expectedTotal = this.bodyOffset + length;
            }

            if (this.buffer.length < this.expectedTotal) {
                return;
            }

            const total = this.expectedTotal;
            const payloadStr = this.buffer.subarray(this.bodyOffset, total).toString('utf8');

            if (total === this.buffer.length) {
                this.clearBuffers();
            } else {
                // Copy remaining bytes into a fresh Buffer so large parent PNG frame buffers can be GC'd
                const rem = Buffer.from(this.buffer.subarray(total));
                this.buffer = rem;
                this.chunks = [rem];
                this.bufferedLength = rem.length;
                this.expectedTotal = -1;
                this.bodyOffset = 0;
            }

            try {
                this.handleMessage(JSON.parse(payloadStr) as Record<string, unknown>);
            } catch (err) {
                this.output.appendLine(`[awaui-lsp] Invalid JSON: ${String(err)}`);
            }

            if (this.bufferedLength === 0) {
                return;
            }
        }
    }

    private handleMessage(msg: Record<string, unknown>): void {
        if (typeof msg.id === 'number' && this.pending.has(msg.id)) {
            const entry = this.pending.get(msg.id)!;
            this.pending.delete(msg.id);
            clearTimeout(entry.timer);
            entry.cancelDisp?.dispose();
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
        this.clearBuffers();
        for (const [, p] of this.pending) {
            clearTimeout(p.timer);
            p.cancelDisp?.dispose();
            p.reject(new Error('awaui-lsp stopped'));
        }
        this.pending.clear();
    }

    private detachChildListeners(child: cp.ChildProcessWithoutNullStreams): void {
        child.removeAllListeners();
        child.stdout.removeAllListeners();
        child.stderr.removeAllListeners();
        child.stdin.removeAllListeners();
        // Keep a no-op error handler so late EPIPE during shutdown never throws uncaughtException
        child.stdin.on('error', () => undefined);
    }

    private async stopGracefully(): Promise<void> {
        const child = this.proc;
        if (!child) {
            this.resetProcess();
            this.diagnostics.clear();
            this.setStatus('stopped');
            return;
        }

        const wasInitialized = this.initialized;
        // Detach from active slot first so exit/error listeners cannot race with a subsequent start
        this.proc = undefined;
        this.initialized = false;
        this.detachChildListeners(child);

        // Reject any other in-flight requests and clear buffers/diagnostics
        this.clearBuffers();
        for (const [, p] of this.pending) {
            clearTimeout(p.timer);
            p.cancelDisp?.dispose();
            p.reject(new Error('awaui-lsp stopping'));
        }
        this.pending.clear();
        this.diagnostics.clear();
        this.setStatus('stopped');

        await new Promise<void>((resolve) => {
            let done = false;
            const finish = () => {
                if (done) { return; }
                done = true;
                clearTimeout(killTimer);
                child.removeAllListeners('exit');
                resolve();
            };

            child.once('exit', finish);
            const killTimer = setTimeout(() => {
                try {
                    if (child.exitCode === null && !child.killed) {
                        child.kill();
                    }
                } catch { /* ignore */ }
                finish();
            }, SHUTDOWN_TIMEOUT_MS);

            try {
                if (child.stdin.writable) {
                    if (wasInitialized) {
                        const shutdownId = this.nextId++;
                        this.writeFrame(
                            JSON.stringify({ jsonrpc: '2.0', id: shutdownId, method: 'shutdown', params: null }),
                            child
                        );
                    }
                    this.writeFrame(
                        JSON.stringify({ jsonrpc: '2.0', method: 'exit', params: null }),
                        child
                    );
                    child.stdin.end();
                }
            } catch {
                // Fall through to timeout/kill
            }
        });
    }

    public stop(): void {
        const child = this.proc;
        this.proc = undefined;
        this.initialized = false;

        if (child) {
            this.detachChildListeners(child);
            try {
                if (child.stdin.writable) {
                    const shutdownId = this.nextId++;
                    this.writeFrame(
                        JSON.stringify({ jsonrpc: '2.0', id: shutdownId, method: 'shutdown', params: null }),
                        child
                    );
                    this.writeFrame(
                        JSON.stringify({ jsonrpc: '2.0', method: 'exit', params: null }),
                        child
                    );
                    child.stdin.end();
                }
            } catch { /* ignore */ }

            const killTimer = setTimeout(() => {
                try {
                    if (child.exitCode === null && !child.killed) {
                        child.kill();
                    }
                } catch { /* ignore */ }
            }, SHUTDOWN_TIMEOUT_MS);
            killTimer.unref();
        }

        this.resetProcess();
        this.diagnostics.clear();
        this.setStatus('stopped');
    }

    public dispose(): void {
        this.disposed = true;
        this.stop();
        this.statusEmitter.dispose();
    }
}
