import * as fs from 'fs';
import * as path from 'path';
import * as vscode from 'vscode';
import { AwAuiLspClient } from './lspClient';

const SUPPORTED_DEBUG_TYPES = new Set(['coreclr', 'netcoredbg', 'dotnet']);

function normalizeHookPath(p: string): string {
    const resolved = path.resolve(p.trim());
    return process.platform === 'win32' ? resolved.toLowerCase() : resolved;
}

function mergeStartupHooks(
    configHooks: string | undefined,
    processHooks: string | undefined,
    hookToAdd: string
): string {
    const entries: string[] = [];
    const seen = new Set<string>();

    const addEntries = (raw: string | undefined) => {
        if (!raw) { return; }
        for (const part of raw.split(path.delimiter)) {
            const trimmed = part.trim();
            if (!trimmed) { continue; }
            const key = normalizeHookPath(trimmed);
            if (!seen.has(key)) {
                seen.add(key);
                entries.push(trimmed);
            }
        }
    };

    addEntries(processHooks);
    addEntries(configHooks);
    addEntries(hookToAdd);
    return entries.join(path.delimiter);
}

function csprojReferencesAwaui(dir: string, maxDepth = 3): boolean {
    if (!dir) { return false; }
    let current = dir;
    for (let depth = 0; depth < maxDepth; depth++) {
        try {
            const entries = fs.readdirSync(current, { withFileTypes: true });
            for (const entry of entries) {
                if (entry.isFile() && entry.name.toLowerCase().endsWith('.csproj')) {
                    try {
                        const xml = fs.readFileSync(path.join(current, entry.name), 'utf8');
                        if (/AwAUI/i.test(xml)) {
                            return true;
                        }
                    } catch { /* ignore unreadable csproj */ }
                }
            }
        } catch { /* ignore unreadable dir */ }
        const parent = path.dirname(current);
        if (parent === current) { break; }
        current = parent;
    }
    return false;
}

/**
 * Zero-config F5 Debug Hot Reload integration for VS Code (`coreclr`, `dotnet` C# Dev Kit, & `netcoredbg`).
 * Automatically starts the AwAUI Hot Reload Coordinator on F5 launch for AwAUI projects, injects
 * `AWAUI_HOTRELOAD_ENDPOINT`, `DOTNET_STARTUP_HOOKS`, and `DOTNET_MODIFIABLE_ASSEMBLIES=debug`
 * into the debugged app's environment, and pushes Style / Collectible-ALC Component patches
 * whenever `.awaui` or `.css` files are saved during debugging.
 */
export class AwAuiDebugHotReloadManager implements vscode.Disposable {
    private readonly client: AwAuiLspClient;
    private readonly statusBar: vscode.StatusBarItem;
    private readonly output: vscode.OutputChannel;
    private readonly disposables: vscode.Disposable[] = [];
    private activeDebugSessions = 0;
    private readonly remoteEndpoints = new Set<string>();

    constructor(client: AwAuiLspClient, output: vscode.OutputChannel) {
        this.client = client;
        this.output = output;
        this.statusBar = vscode.window.createStatusBarItem(vscode.StatusBarAlignment.Left, 100);
        this.statusBar.command = 'awaui.hotReloadApply';
        this.disposables.push(this.statusBar);

        // 0. Handle already-running debug session if extension activated mid-debug
        if (vscode.debug.activeDebugSession && SUPPORTED_DEBUG_TYPES.has(vscode.debug.activeDebugSession.type)) {
            this.activeDebugSessions = 1;
            this.updateStatusBar('$(flame) AwAUI Hot Reload: Ready');
            this.statusBar.show();
        }

        // 1. Intercept coreclr, dotnet (C# Dev Kit), and netcoredbg debug launches
        for (const debugType of SUPPORTED_DEBUG_TYPES) {
            this.disposables.push(
                vscode.debug.registerDebugConfigurationProvider(debugType, {
                    resolveDebugConfigurationWithSubstitutedVariables: async (
                        folder: vscode.WorkspaceFolder | undefined,
                        config: vscode.DebugConfiguration
                    ): Promise<vscode.DebugConfiguration> => {
                        if (!config || config.request !== 'launch') {
                            return config;
                        }

                        const enabled = vscode.workspace.getConfiguration('awaui').get<boolean>('hotReload.enabled', true);
                        if (!enabled) { return config; }

                        if (!(await this.isAwauiProject(folder, config))) {
                            return config;
                        }

                        try {
                            const hr = await this.client.startHotReloadServer();
                            if (!hr || !hr.running) { return config; }

                            const env: Record<string, string> = { ...(config.env ?? {}) };
                            env['AWAUI_HOTRELOAD_ENDPOINT'] = hr.endpoint;
                            env['DOTNET_MODIFIABLE_ASSEMBLIES'] = 'debug';
                            env['AWAUI_HOTRELOAD'] = '1';

                            if (hr.startupHookPath) {
                                env['DOTNET_STARTUP_HOOKS'] = mergeStartupHooks(
                                    env['DOTNET_STARTUP_HOOKS'],
                                    process.env['DOTNET_STARTUP_HOOKS'],
                                    hr.startupHookPath
                                );
                            }

                            config.env = env;
                            this.output.appendLine(`[awaui-hotreload] Injected F5 Hot Reload env (${hr.endpoint})`);
                        } catch (err) {
                            this.output.appendLine(`[awaui-hotreload] Skipped env injection: ${String(err)}`);
                        }
                        return config;
                    },
                })
            );
        }

        // 2. Track active debug sessions for status bar visibility & coordinator lifecycle
        this.disposables.push(
            vscode.debug.onDidStartDebugSession((session) => {
                if (SUPPORTED_DEBUG_TYPES.has(session.type)) {
                    this.activeDebugSessions++;
                    this.updateStatusBar('$(flame) AwAUI Hot Reload: Ready');
                    this.statusBar.show();
                }
            }),
            vscode.debug.onDidTerminateDebugSession((session) => {
                if (SUPPORTED_DEBUG_TYPES.has(session.type)) {
                    const prev = this.activeDebugSessions;
                    this.activeDebugSessions = Math.max(0, this.activeDebugSessions - 1);
                    if (prev > 0 && this.activeDebugSessions === 0) {
                        if (this.remoteEndpoints.size === 0) {
                            this.statusBar.hide();
                            void this.client.stopHotReload();
                        } else {
                            this.updateStatusBar(`$(flame) AwAUI Remote Hot Reload (${this.remoteEndpoints.size})`);
                        }
                    }
                }
            })
        );

        // 3. Auto-push Hot Reload patches when saving `.awaui` / `.css` / pure C# component `.cs` during F5 or remote sessions
        this.disposables.push(
            vscode.workspace.onDidSaveTextDocument((doc) => {
                if (this.activeDebugSessions === 0 && this.remoteEndpoints.size === 0) { return; }
                const onSave = vscode.workspace.getConfiguration('awaui').get<boolean>('hotReload.onSave', true);
                if (!onSave) { return; }
                const lower = doc.fileName.toLowerCase();
                if (doc.languageId === 'awaui' || lower.endsWith('.css')) {
                    void this.applyDocument(doc);
                    return;
                }
                if (lower.endsWith('.cs')
                    && !lower.endsWith('.g.cs')
                    && !lower.endsWith('.awaui.cs')
                    && !/[\\/](obj|bin)[\\/]/i.test(doc.fileName)) {
                    void this.applyDocument(doc);
                }
            })
        );
    }

    private async isAwauiProject(
        folder: vscode.WorkspaceFolder | undefined,
        config: vscode.DebugConfiguration
    ): Promise<boolean> {
        // Fast path: check enclosing .csproj of program / cwd / projectPath / folder
        const candidateDirs: string[] = [];
        if (typeof config.projectPath === 'string' && config.projectPath.length > 0) {
            if (config.projectPath.toLowerCase().endsWith('.csproj')) {
                try {
                    const xml = fs.readFileSync(config.projectPath, 'utf8');
                    if (/AwAUI/i.test(xml)) { return true; }
                } catch { /* ignore */ }
                candidateDirs.push(path.dirname(config.projectPath));
            } else {
                candidateDirs.push(config.projectPath);
            }
        }
        if (typeof config.program === 'string' && config.program.length > 0) {
            candidateDirs.push(path.dirname(config.program));
        }
        if (typeof config.cwd === 'string' && config.cwd.length > 0) {
            candidateDirs.push(config.cwd);
        }
        if (folder) {
            candidateDirs.push(folder.uri.fsPath);
        }

        for (const dir of candidateDirs) {
            if (csprojReferencesAwaui(dir, 5)) {
                return true;
            }
        }

        // Workspace check: any `.awaui` file or `.csproj` referencing AwAUI
        try {
            const pattern = folder ? new vscode.RelativePattern(folder, '**/*.awaui') : '**/*.awaui';
            const awauiFiles = await vscode.workspace.findFiles(pattern, '**/node_modules/**', 1);
            if (awauiFiles.length > 0) {
                return true;
            }

            const csprojPattern = folder ? new vscode.RelativePattern(folder, '**/*.csproj') : '**/*.csproj';
            const csprojs = await vscode.workspace.findFiles(csprojPattern, '**/{node_modules,bin,obj}/**', 25);
            for (const uri of csprojs) {
                try {
                    const xml = fs.readFileSync(uri.fsPath, 'utf8');
                    if (/AwAUI/i.test(xml)) {
                        return true;
                    }
                } catch { /* ignore */ }
            }
        } catch {
            // Non-fatal
        }

        return false;
    }

    public async connectRemote(): Promise<void> {
        const endpoint = await vscode.window.showInputBox({
            title: 'Connect AwAUI Remote Hot Reload (Android / Mobile)',
            prompt: 'Enter the remote UseRemoteDevTools() WebSocket URL (run `adb forward tcp:9230 tcp:9230` for Android)',
            value: 'ws://127.0.0.1:9230/devtools',
            validateInput: (val) => {
                const trimmed = val.trim();
                return /^wss?:\/\/.+/i.test(trimmed) ? null : 'URL must start with ws:// or wss://';
            },
        });
        if (!endpoint) { return; }

        this.updateStatusBar('$(sync~spin) AwAUI Remote Hot Reload: Connecting...');
        this.statusBar.show();

        const res = await this.client.connectRemoteHotReload(endpoint.trim());
        if (!res || !res.connected) {
            const err = res?.error ?? 'Unable to connect to remote DevTools endpoint.';
            this.output.appendLine(`[awaui-hotreload] Remote connect failed (${endpoint}): ${err}`);
            if (this.activeDebugSessions === 0 && this.remoteEndpoints.size === 0) {
                this.statusBar.hide();
            } else {
                this.restoreReadyStatusBar();
            }
            void vscode.window.showErrorMessage(`AwAUI Remote Hot Reload: ${err}`);
            return;
        }

        this.remoteEndpoints.add(res.endpoint);
        void vscode.commands.executeCommand('setContext', 'awaui.remoteHotReloadConnected', true);
        const label = res.appName ? `${res.appName}` : res.endpoint;
        this.output.appendLine(
            `[awaui-hotreload] Connected remote target ${label} (${res.endpoint}), dynamicCode=${res.dynamicCodeSupported}, enabled=${res.enabled}, roots=${res.activeRoots}`
        );
        this.restoreReadyStatusBar();

        if (!res.dynamicCodeSupported) {
            void vscode.window.showWarningMessage(
                `AwAUI Remote Hot Reload connected to ${label}, but the runtime reports DynamicCodeSupported=false (NativeAOT). CSS patches will work, while .awaui/.cs component hot-swap requires a non-AOT CoreCLR Debug build.`
            );
        } else {
            void vscode.window.showInformationMessage(
                `AwAUI Remote Hot Reload connected to ${label}. Save any .awaui, .css, or component .cs file to hot-reload on device.`
            );
        }
    }

    public async disconnectRemote(): Promise<void> {
        await this.client.disconnectRemoteHotReload();
        this.remoteEndpoints.clear();
        void vscode.commands.executeCommand('setContext', 'awaui.remoteHotReloadConnected', false);
        this.output.appendLine('[awaui-hotreload] Disconnected remote Hot Reload target(s).');
        if (this.activeDebugSessions === 0) {
            this.statusBar.hide();
        } else {
            this.restoreReadyStatusBar();
        }
        void vscode.window.showInformationMessage('AwAUI Remote Hot Reload disconnected.');
    }

    public async applyActiveEditor(): Promise<void> {
        const editor = vscode.window.activeTextEditor;
        if (!editor) { return; }
        await this.applyDocument(editor.document);
    }

    public async applyDocument(doc: vscode.TextDocument): Promise<void> {
        const name = path.basename(doc.fileName);
        this.updateStatusBar('$(sync~spin) AwAUI Hot Reload: Patching...');
        let finalStatus: string | undefined;

        try {
            const res = await this.client.applyHotReloadFile(doc.uri, doc.getText());
            if (!res) {
                finalStatus = '$(warning) AwAUI Hot Reload: Server offline';
                return;
            }
            if (res.ok) {
                if (res.channel === 'enc-notify') {
                    finalStatus = res.clientsNotified === 0
                        ? `$(warning) AwAUI: No connected app (${name})`
                        : `$(info) AwAUI: ${name} (EnC notification only)`;
                    this.output.appendLine(
                        `[awaui-hotreload] ${name}: enc-notify only (clients=${res.clientsNotified}). No IL sent; use IDE EnC or rebuild for code-behind and inlined constants.`
                    );
                } else if (res.clientsNotified === 0) {
                    finalStatus = `$(warning) AwAUI: No connected app (${name})`;
                    this.output.appendLine(
                        `[awaui-hotreload] Compiled ${name} via ${res.channel} in ${res.elapsedMs}ms, but 0 AwAUI clients are connected.`
                    );
                    void vscode.window.showWarningMessage(
                        `AwAUI Hot Reload (${name}): Patch compiled, but no running AwAUI app is connected to the Hot Reload hub.`
                    );
                } else {
                    finalStatus = `$(flame) AwAUI: ${name} (${res.channel}, ${res.elapsedMs}ms)`;
                    this.output.appendLine(
                        `[awaui-hotreload] Applied ${name} via ${res.channel} in ${res.elapsedMs}ms (clients=${res.clientsNotified})`
                    );
                }
            } else {
                finalStatus = '$(error) AwAUI Hot Reload failed';
                this.output.appendLine(`[awaui-hotreload] Error: ${res.error ?? 'Unknown error'}`);
                void vscode.window.showWarningMessage(
                    `AwAUI Hot Reload (${name}): ${res.error ?? 'Patch failed — structural edits may require restart.'}`,
                    'Restart Debug Session'
                ).then((choice) => {
                    if (choice === 'Restart Debug Session') {
                        void vscode.commands.executeCommand('workbench.action.debug.restart');
                    }
                });
            }
        } catch (err) {
            finalStatus = '$(error) AwAUI Hot Reload: Error';
            this.output.appendLine(`[awaui-hotreload] Exception while applying ${name}: ${String(err)}`);
        } finally {
            if (finalStatus) {
                this.updateStatusBar(finalStatus);
            } else {
                this.restoreReadyStatusBar();
            }
        }
    }

    private restoreReadyStatusBar(): void {
        if (this.remoteEndpoints.size > 0) {
            this.updateStatusBar(`$(flame) AwAUI Remote Hot Reload (${this.remoteEndpoints.size})`);
        } else {
            this.updateStatusBar('$(flame) AwAUI Hot Reload: Ready');
        }
    }

    private updateStatusBar(text: string): void {
        this.statusBar.text = text;
        this.statusBar.tooltip = 'Click to apply AwAUI Hot Reload patch to the running debugged app';
    }

    public dispose(): void {
        while (this.disposables.length > 0) {
            this.disposables.pop()?.dispose();
        }
    }
}
