import * as vscode from 'vscode';
import { spawn, type ChildProcessWithoutNullStreams } from 'node:child_process';

interface DirectiveItem {
    label: string;
    insertText: string;
    detail: string;
    textInputOnly?: boolean;
}

const DIRECTIVES: DirectiveItem[] = [
    { label: '@code', insertText: 'code {\n\t$0\n}', detail: 'C# component members block' },
    { label: '@using', insertText: 'using $0', detail: 'Import C# namespace' },
    { label: '@namespace', insertText: 'namespace $0', detail: 'Override generated namespace' },
    { label: '@inherits', insertText: 'inherits $0', detail: 'Specify base component class' },
    { label: '@implements', insertText: 'implements $0', detail: 'Implement interface' },
    { label: '@typeparam', insertText: 'typeparam $0', detail: 'Declare generic type parameter' },
    { label: '@attribute', insertText: 'attribute [$0]', detail: 'Apply C# attribute to generated class' },
    { label: '@if', insertText: 'if ($1)\n{\n\t$0\n}', detail: 'Conditional markup block' },
    { label: '@foreach', insertText: 'foreach (var ${1:item} in ${2:items})\n{\n\t$0\n}', detail: 'Foreach loop block' },
    { label: '@for', insertText: 'for (var ${1:i} = 0; ${1:i} < ${2:count}; ${1:i}++)\n{\n\t$0\n}', detail: 'For loop block' },
    { label: '@while', insertText: 'while ($1)\n{\n\t$0\n}', detail: 'While loop block' },
    { label: '@switch', insertText: 'switch ($1)\n{\n\tcase $2:\n\t\t$0\n\t\tbreak;\n}', detail: 'Switch statement block' },
    { label: '@bind', insertText: 'bind="$0"', detail: 'Two-way state binding' },
    { label: '@bind-', insertText: 'bind-${1:Value}="$0"', detail: 'Named property two-way binding' },
    { label: '@onclick', insertText: 'onclick="$0"', detail: 'Pointer click event handler' },
    { label: '@onsubmit', insertText: 'onsubmit="$0"', detail: 'Submit event handler', textInputOnly: true },
    { label: '@oninput', insertText: 'oninput="$0"', detail: 'Input change event handler', textInputOnly: true },
    { label: '@onchange', insertText: 'onchange="$0"', detail: 'Change event handler', textInputOnly: true },
    { label: '@ref', insertText: 'ref="$0"', detail: 'Capture element or component reference' },
    { label: '@key', insertText: 'key="$0"', detail: 'Reconciliation key for list items' },
    { label: '@attributes', insertText: 'attributes="$0"', detail: 'Splat unmatched attributes dictionary' },
];

const BUILTIN_ELEMENTS: { label: string; detail: string; selfClosing?: boolean }[] = [
    { label: 'div', detail: 'AwAUI intrinsic container element' },
    { label: 'span', detail: 'AwAUI intrinsic inline element' },
    { label: 'text', detail: 'AwAUI intrinsic text element' },
    { label: 'img', detail: 'AwAUI intrinsic image element', selfClosing: true },
    { label: 'input', detail: 'AwAUI intrinsic input element', selfClosing: true },
    { label: 'textarea', detail: 'AwAUI intrinsic multi-line text input' },
    { label: 'canvas', detail: 'AwAUI intrinsic 2D drawing canvas' },
    { label: 'svg', detail: 'AwAUI intrinsic inline SVG element' },
    { label: 'path', detail: 'AwAUI SVG path element', selfClosing: true },
    { label: 'Div', detail: 'AwAUI.UI.Div element node' },
    { label: 'Span', detail: 'AwAUI.UI.Span element node' },
    { label: 'Text', detail: 'AwAUI.UI.Text element node' },
    { label: 'Image', detail: 'AwAUI.UI.Image element node', selfClosing: true },
    { label: 'Button', detail: 'AwAUI.UI / AwAUI.Controls Button' },
    { label: 'Input', detail: 'AwAUI.UI.Input element node', selfClosing: true },
    { label: 'TextArea', detail: 'AwAUI.UI.TextArea element node' },
    { label: 'Canvas', detail: 'AwAUI.UI.Canvas element node' },
    { label: 'Svg', detail: 'AwAUI.UI.Svg element node' },
    { label: 'style', detail: 'Scoped component stylesheet (<style global> for global)' },
];

const COMMON_ATTRIBUTES: { label: string; insertText: string; detail: string }[] = [
    { label: 'class', insertText: 'class="$0"', detail: 'CSS / Tailwind utility classes' },
    { label: 'Class', insertText: 'Class="$0"', detail: 'Component CSS / Tailwind class prop' },
    { label: 'style', insertText: 'style="$0"', detail: 'Inline CSS declarations' },
    { label: 'id', insertText: 'id="$0"', detail: 'Element identifier' },
    { label: 'role', insertText: 'role="$0"', detail: 'ARIA role' },
    { label: 'tabindex', insertText: 'tabindex="$0"', detail: 'Keyboard focus order' },
    { label: 'title', insertText: 'title="$0"', detail: 'Tooltip / advisory title' },
    { label: 'disabled', insertText: 'disabled', detail: 'Disable interactive element' },
    { label: 'hidden', insertText: 'hidden', detail: 'Hide element' },
    { label: 'placeholder', insertText: 'placeholder="$0"', detail: 'Input placeholder text' },
    { label: 'type', insertText: 'type="$0"', detail: 'Input type' },
    { label: 'value', insertText: 'value="$0"', detail: 'Element value' },
    { label: 'src', insertText: 'src="$0"', detail: 'Image source URI' },
    { label: 'alt', insertText: 'alt="$0"', detail: 'Alternative text' },
    { label: 'width', insertText: 'width="$0"', detail: 'Element width' },
    { label: 'height', insertText: 'height="$0"', detail: 'Element height' },
    { label: 'aria-label', insertText: 'aria-label="$0"', detail: 'Accessible label' },
    { label: 'aria-labelledby', insertText: 'aria-labelledby="$0"', detail: 'ID of labelling element' },
    { label: 'aria-describedby', insertText: 'aria-describedby="$0"', detail: 'ID of describing element' },
    { label: 'aria-hidden', insertText: 'aria-hidden="${1|true,false|}"', detail: 'Hide from accessibility tree' },
    { label: 'aria-expanded', insertText: 'aria-expanded="${1|true,false|}"', detail: 'Expanded state' },
    { label: 'aria-selected', insertText: 'aria-selected="${1|true,false|}"', detail: 'Selected state' },
    { label: 'aria-disabled', insertText: 'aria-disabled="${1|true,false|}"', detail: 'Disabled state for assistive tech' },
    { label: 'aria-invalid', insertText: 'aria-invalid="${1|true,false|}"', detail: 'Validation error state' },
    { label: 'data-', insertText: 'data-$1="$0"', detail: 'Custom data attribute' },
];

interface JsonRpcPosition {
    line: number;
    character: number;
}

interface JsonRpcRange {
    start: JsonRpcPosition;
    end: JsonRpcPosition;
}

interface LspDiagnosticItem {
    range: JsonRpcRange;
    severity?: number;
    code?: string;
    source?: string;
    message: string;
}

interface LspCompletionItem {
    label: string;
    kind?: number;
    detail?: string;
    insertText?: string;
    insertTextFormat?: number;
}

interface LspHoverResult {
    contents?: { kind?: string; value?: string } | string;
    range?: JsonRpcRange;
}

interface PendingRequest {
    resolve: (value: unknown) => void;
    reject: (reason?: unknown) => void;
    timer: ReturnType<typeof setTimeout>;
}

class AwAuiLspClient {
    private process: ChildProcessWithoutNullStreams | undefined;
    private nextId = 1;
    private readonly pending = new Map<number, PendingRequest>();
    private buffer: Buffer = Buffer.alloc(0);
    private ready = false;
    private readonly outputChannel: vscode.OutputChannel;
    private readonly diagnostics: vscode.DiagnosticCollection;

    constructor(outputChannel: vscode.OutputChannel, diagnostics: vscode.DiagnosticCollection) {
        this.outputChannel = outputChannel;
        this.diagnostics = diagnostics;
    }

    public get isReady(): boolean {
        return this.ready && this.process !== undefined;
    }

    public async start(lspPath: string): Promise<void> {
        await this.stop();

        const trimmed = lspPath.trim();
        if (trimmed.length === 0) {
            return;
        }

        let command = trimmed;
        let args: string[] = [];
        if (trimmed.endsWith('.csproj')) {
            command = 'dotnet';
            args = ['run', '--project', trimmed];
        } else if (trimmed.endsWith('.dll')) {
            command = 'dotnet';
            args = [trimmed];
        }

        this.outputChannel.appendLine(`[AwAUI] Starting LSP: ${command} ${args.join(' ')}`.trim());
        const proc = spawn(command, args, { stdio: ['pipe', 'pipe', 'pipe'] });
        this.process = proc;

        proc.stdout.on('data', (chunk: Buffer) => this.onData(chunk));
        proc.stderr.on('data', (chunk: Buffer) => {
            this.outputChannel.appendLine(`[AwAUI LSP stderr] ${chunk.toString('utf8').trimEnd()}`);
        });
        proc.on('exit', (code) => {
            this.outputChannel.appendLine(`[AwAUI] LSP exited with code ${code ?? 'null'}`);
            this.ready = false;
            this.process = undefined;
            for (const req of this.pending.values()) {
                clearTimeout(req.timer);
                req.reject(new Error('LSP process exited'));
            }
            this.pending.clear();
        });

        try {
            await this.sendRequest('initialize', {
                processId: process.pid,
                rootUri: vscode.workspace.workspaceFolders?.[0]?.uri.toString() ?? null,
                capabilities: {},
            });
            this.sendNotification('initialized', {});
            this.ready = true;

            for (const doc of vscode.workspace.textDocuments) {
                if (doc.languageId === 'awaui') {
                    this.didOpen(doc);
                }
            }
        } catch (err) {
            this.outputChannel.appendLine(`[AwAUI] LSP initialize failed: ${String(err)}`);
            await this.stop();
        }
    }

    public async stop(): Promise<void> {
        const proc = this.process;
        this.ready = false;
        if (!proc) {
            this.diagnostics.clear();
            return;
        }

        try {
            await this.sendRequest('shutdown', null, 1500);
            this.sendNotification('exit', null);
        } catch {
            // Ignore errors during shutdown
        }

        this.process = undefined;
        proc.kill();
        this.diagnostics.clear();
    }

    public didOpen(doc: vscode.TextDocument): void {
        if (!this.isReady) {
            return;
        }
        this.sendNotification('textDocument/didOpen', {
            textDocument: {
                uri: doc.uri.toString(),
                languageId: doc.languageId,
                version: doc.version,
                text: doc.getText(),
            },
        });
    }

    public didChange(doc: vscode.TextDocument): void {
        if (!this.isReady) {
            return;
        }
        this.sendNotification('textDocument/didChange', {
            textDocument: {
                uri: doc.uri.toString(),
                version: doc.version,
            },
            contentChanges: [{ text: doc.getText() }],
        });
    }

    public didClose(doc: vscode.TextDocument): void {
        this.diagnostics.delete(doc.uri);
        if (!this.isReady) {
            return;
        }
        this.sendNotification('textDocument/didClose', {
            textDocument: {
                uri: doc.uri.toString(),
            },
        });
    }

    public async completion(doc: vscode.TextDocument, position: vscode.Position): Promise<LspCompletionItem[] | undefined> {
        if (!this.isReady) {
            return undefined;
        }
        const result = await this.sendRequest('textDocument/completion', {
            textDocument: { uri: doc.uri.toString() },
            position: { line: position.line, character: position.character },
        });
        return Array.isArray(result) ? (result as LspCompletionItem[]) : undefined;
    }

    public async hover(doc: vscode.TextDocument, position: vscode.Position): Promise<LspHoverResult | undefined> {
        if (!this.isReady) {
            return undefined;
        }
        const result = await this.sendRequest('textDocument/hover', {
            textDocument: { uri: doc.uri.toString() },
            position: { line: position.line, character: position.character },
        });
        return result && typeof result === 'object' ? (result as LspHoverResult) : undefined;
    }

    private sendNotification(method: string, params: unknown): void {
        this.writeMessage({ jsonrpc: '2.0', method, params });
    }

    private sendRequest(method: string, params: unknown, timeoutMs = 5000): Promise<unknown> {
        const id = this.nextId++;
        return new Promise((resolve, reject) => {
            const timer = setTimeout(() => {
                this.pending.delete(id);
                reject(new Error(`LSP request '${method}' timed out`));
            }, timeoutMs);
            this.pending.set(id, { resolve, reject, timer });
            this.writeMessage({ jsonrpc: '2.0', id, method, params });
        });
    }

    private writeMessage(payload: unknown): void {
        if (!this.process || !this.process.stdin.writable) {
            return;
        }
        const json = JSON.stringify(payload);
        const body = Buffer.from(json, 'utf8');
        const header = Buffer.from(`Content-Length: ${body.length}\r\n\r\n`, 'ascii');
        this.process.stdin.write(Buffer.concat([header, body]));
    }

    private onData(chunk: Buffer): void {
        this.buffer = Buffer.concat([this.buffer, chunk]);

        while (true) {
            const headerEnd = this.buffer.indexOf('\r\n\r\n');
            if (headerEnd < 0) {
                break;
            }

            const headerText = this.buffer.subarray(0, headerEnd).toString('ascii');
            const match = /Content-Length:\s*(\d+)/i.exec(headerText);
            if (!match) {
                this.buffer = this.buffer.subarray(headerEnd + 4);
                continue;
            }

            const length = Number.parseInt(match[1], 10);
            const messageStart = headerEnd + 4;
            if (this.buffer.length < messageStart + length) {
                break;
            }

            const bodyText = this.buffer.subarray(messageStart, messageStart + length).toString('utf8');
            this.buffer = this.buffer.subarray(messageStart + length);

            try {
                const msg = JSON.parse(bodyText) as {
                    id?: number;
                    method?: string;
                    params?: unknown;
                    result?: unknown;
                    error?: { message?: string };
                };
                this.handleIncoming(msg);
            } catch (err) {
                this.outputChannel.appendLine(`[AwAUI] Failed to parse LSP message: ${String(err)}`);
            }
        }
    }

    private handleIncoming(msg: {
        id?: number;
        method?: string;
        params?: unknown;
        result?: unknown;
        error?: { message?: string };
    }): void {
        if (typeof msg.id === 'number') {
            const req = this.pending.get(msg.id);
            if (req) {
                this.pending.delete(msg.id);
                clearTimeout(req.timer);
                if (msg.error) {
                    req.reject(new Error(msg.error.message ?? 'LSP error'));
                } else {
                    req.resolve(msg.result);
                }
            }
            return;
        }

        if (msg.method === 'textDocument/publishDiagnostics' && msg.params && typeof msg.params === 'object') {
            const p = msg.params as { uri?: string; diagnostics?: LspDiagnosticItem[] };
            if (typeof p.uri === 'string' && Array.isArray(p.diagnostics)) {
                const uri = vscode.Uri.parse(p.uri);
                const vsDiags = p.diagnostics.map((d) => {
                    const range = toVsCodeRange(d.range);
                    const severity =
                        d.severity === 1
                            ? vscode.DiagnosticSeverity.Error
                            : d.severity === 2
                              ? vscode.DiagnosticSeverity.Warning
                              : vscode.DiagnosticSeverity.Information;
                    const diag = new vscode.Diagnostic(range, d.message, severity);
                    if (d.code) {
                        diag.code = d.code;
                    }
                    if (d.source) {
                        diag.source = d.source;
                    }
                    return diag;
                });
                this.diagnostics.set(uri, vsDiags);
            }
        }
    }
}

function toVsCodeRange(r: JsonRpcRange): vscode.Range {
    return new vscode.Range(
        new vscode.Position(r.start.line, r.start.character),
        new vscode.Position(r.end.line, r.end.character)
    );
}

function isInsideOpenTag(linePrefix: string): boolean {
    const lastOpen = linePrefix.lastIndexOf('<');
    const lastClose = linePrefix.lastIndexOf('>');
    return lastOpen > lastClose;
}

function openTagName(linePrefix: string): string | undefined {
    if (!isInsideOpenTag(linePrefix)) {
        return undefined;
    }
    const afterOpen = linePrefix.slice(linePrefix.lastIndexOf('<') + 1);
    const match = /^([A-Za-z][A-Za-z0-9_.-]*)/.exec(afterOpen);
    return match?.[1];
}

function isTextInputTag(tagName: string | undefined): boolean {
    return tagName === 'input' || tagName === 'textarea';
}

function provideFallbackCompletions(
    document: vscode.TextDocument,
    position: vscode.Position
): vscode.CompletionItem[] {
    const linePrefix = document.lineAt(position).text.slice(0, position.character);
    const items: vscode.CompletionItem[] = [];

    if (linePrefix.endsWith('@') || /@[a-zA-Z-]*$/.test(linePrefix)) {
        const tagName = openTagName(linePrefix);
        for (const directive of DIRECTIVES) {
            if (directive.textInputOnly && !isTextInputTag(tagName)) {
                continue;
            }
            const item = new vscode.CompletionItem(
                directive.label,
                vscode.CompletionItemKind.Keyword
            );
            item.insertText = new vscode.SnippetString(directive.insertText);
            item.detail = directive.detail;
            items.push(item);
        }
        return items;
    }

    if (linePrefix.endsWith('<') || /<[a-zA-Z0-9_]*$/.test(linePrefix)) {
        for (const el of BUILTIN_ELEMENTS) {
            const item = new vscode.CompletionItem(
                el.label,
                el.label[0] === el.label[0].toUpperCase()
                    ? vscode.CompletionItemKind.Class
                    : vscode.CompletionItemKind.Property
            );
            item.insertText = new vscode.SnippetString(
                el.selfClosing ? `${el.label} $0 />` : `${el.label}>$0</${el.label}>`
            );
            item.detail = el.detail;
            items.push(item);
        }
        return items;
    }

    if (isInsideOpenTag(linePrefix)) {
        for (const attr of COMMON_ATTRIBUTES) {
            const item = new vscode.CompletionItem(
                attr.label,
                vscode.CompletionItemKind.Property
            );
            item.insertText = new vscode.SnippetString(attr.insertText);
            item.detail = attr.detail;
            items.push(item);
        }
    }

    return items;
}

let activeClient: AwAuiLspClient | undefined;

export function activate(context: vscode.ExtensionContext): void {
    const outputChannel = vscode.window.createOutputChannel('AwAUI');
    const diagnosticCollection = vscode.languages.createDiagnosticCollection('awaui');
    context.subscriptions.push(outputChannel, diagnosticCollection);

    const client = new AwAuiLspClient(outputChannel, diagnosticCollection);
    activeClient = client;

    const restartLsp = (): void => {
        const config = vscode.workspace.getConfiguration('awaui');
        const lspPath = config.get<string>('lsp.path', '').trim();
        void client.start(lspPath);
    };

    restartLsp();

    context.subscriptions.push(
        vscode.workspace.onDidChangeConfiguration((event) => {
            if (event.affectsConfiguration('awaui.lsp.path')) {
                restartLsp();
            }
        }),
        vscode.workspace.onDidOpenTextDocument((doc) => {
            if (doc.languageId === 'awaui') {
                client.didOpen(doc);
            }
        }),
        vscode.workspace.onDidChangeTextDocument((event) => {
            if (event.document.languageId === 'awaui') {
                client.didChange(event.document);
            }
        }),
        vscode.workspace.onDidCloseTextDocument((doc) => {
            if (doc.languageId === 'awaui') {
                client.didClose(doc);
            }
        })
    );

    const completionProvider = vscode.languages.registerCompletionItemProvider(
        { language: 'awaui', scheme: 'file' },
        {
            async provideCompletionItems(document, position) {
                const enabled = vscode.workspace
                    .getConfiguration('awaui')
                    .get<boolean>('completion.enabled', true);
                if (!enabled) {
                    return [];
                }

                if (client.isReady) {
                    try {
                        const lspItems = await client.completion(document, position);
                        if (lspItems && lspItems.length > 0) {
                            return lspItems.map((it) => {
                                const item = new vscode.CompletionItem(it.label, it.kind);
                                item.detail = it.detail;
                                if (it.insertText) {
                                    item.insertText =
                                        it.insertTextFormat === 2
                                            ? new vscode.SnippetString(it.insertText)
                                            : it.insertText;
                                }
                                return item;
                            });
                        }
                    } catch {
                        // Fall back to built-in completions
                    }
                }

                return provideFallbackCompletions(document, position);
            },
        },
        '@',
        '<',
        ' ',
        ':',
        '-'
    );

    const hoverProvider = vscode.languages.registerHoverProvider(
        { language: 'awaui', scheme: 'file' },
        {
            async provideHover(document, position) {
                if (!client.isReady) {
                    return undefined;
                }
                try {
                    const result = await client.hover(document, position);
                    if (!result || !result.contents) {
                        return undefined;
                    }
                    const value =
                        typeof result.contents === 'string'
                            ? result.contents
                            : result.contents.value ?? '';
                    if (!value) {
                        return undefined;
                    }
                    const range = result.range ? toVsCodeRange(result.range) : undefined;
                    return new vscode.Hover(new vscode.MarkdownString(value), range);
                } catch {
                    return undefined;
                }
            },
        }
    );

    context.subscriptions.push(completionProvider, hoverProvider);
}

export async function deactivate(): Promise<void> {
    if (activeClient) {
        await activeClient.stop();
        activeClient = undefined;
    }
}
