import * as path from 'path';
import * as vscode from 'vscode';
import { AwAuiLspClient } from './lspClient';

/**
 * Zero-config F5 Debug Hot Reload integration for VS Code (`coreclr` & `netcoredbg`).
 * Automatically starts the AwAUI Hot Reload Coordinator on F5 launch, injects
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

    constructor(client: AwAuiLspClient, output: vscode.OutputChannel) {
        this.client = client;
        this.output = output;
        this.statusBar = vscode.window.createStatusBarItem(vscode.StatusBarAlignment.Left, 100);
        this.statusBar.command = 'awaui.hotReloadApply';
        this.disposables.push(this.statusBar);

        // 1. Intercept both coreclr (C# / C# Dev Kit) and netcoredbg debug launches
        for (const debugType of ['coreclr', 'netcoredbg']) {
            this.disposables.push(
                vscode.debug.registerDebugConfigurationProvider(debugType, {
                    resolveDebugConfigurationWithSubstitutedVariables: async (
                        _folder: vscode.WorkspaceFolder | undefined,
                        config: vscode.DebugConfiguration
                    ): Promise<vscode.DebugConfiguration> => {
                        const enabled = vscode.workspace.getConfiguration('awaui').get<boolean>('hotReload.enabled', true);
                        if (!enabled) { return config; }

                        try {
                            const hr = await this.client.startHotReloadServer();
                            if (!hr || !hr.running) { return config; }

                            const env: Record<string, string> = { ...(config.env ?? {}) };
                            env['AWAUI_HOTRELOAD_ENDPOINT'] = hr.endpoint;
                            env['DOTNET_MODIFIABLE_ASSEMBLIES'] = 'debug';
                            env['AwAUI_HOTRELOAD'] = '1';

                            if (hr.startupHookPath) {
                                const existing = env['DOTNET_STARTUP_HOOKS'];
                                env['DOTNET_STARTUP_HOOKS'] = existing
                                    ? `${existing}${path.delimiter}${hr.startupHookPath}`
                                    : hr.startupHookPath;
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

        // 2. Track active debug sessions for status bar visibility
        this.disposables.push(
            vscode.debug.onDidStartDebugSession((session) => {
                if (session.type === 'coreclr' || session.type === 'netcoredbg') {
                    this.activeDebugSessions++;
                    this.updateStatusBar('$(flame) AwAUI Hot Reload: Ready');
                    this.statusBar.show();
                }
            }),
            vscode.debug.onDidTerminateDebugSession((session) => {
                if (session.type === 'coreclr' || session.type === 'netcoredbg') {
                    this.activeDebugSessions = Math.max(0, this.activeDebugSessions - 1);
                    if (this.activeDebugSessions === 0) {
                        this.statusBar.hide();
                    }
                }
            })
        );

        // 3. Auto-push Hot Reload patches when saving `.awaui` / `.css` during F5 debugging
        this.disposables.push(
            vscode.workspace.onDidSaveTextDocument((doc) => {
                if (this.activeDebugSessions === 0) { return; }
                const onSave = vscode.workspace.getConfiguration('awaui').get<boolean>('hotReload.onSave', true);
                if (!onSave) { return; }
                if (doc.languageId === 'awaui' || doc.fileName.endsWith('.css')) {
                    void this.applyDocument(doc);
                }
            })
        );
    }

    public async applyActiveEditor(): Promise<void> {
        const editor = vscode.window.activeTextEditor;
        if (!editor) { return; }
        await this.applyDocument(editor.document);
    }

    public async applyDocument(doc: vscode.TextDocument): Promise<void> {
        this.updateStatusBar('$(sync~spin) AwAUI Hot Reload: Patching...');
        const res = await this.client.applyHotReloadFile(doc.uri.toString(), doc.getText());
        if (!res) {
            this.updateStatusBar('$(warning) AwAUI Hot Reload: Server offline');
            return;
        }
        if (res.ok) {
            const name = path.basename(doc.fileName);
            this.updateStatusBar(`$(flame) AwAUI: ${name} (${res.channel}, ${res.elapsedMs}ms)`);
            this.output.appendLine(`[awaui-hotreload] Applied ${name} via ${res.channel} in ${res.elapsedMs}ms (clients=${res.clientsNotified})`);
        } else {
            this.updateStatusBar('$(error) AwAUI Hot Reload failed');
            this.output.appendLine(`[awaui-hotreload] Error: ${res.error ?? 'Unknown error'}`);
            void vscode.window.showWarningMessage(
                `AwAUI Hot Reload (${path.basename(doc.fileName)}): ${res.error ?? 'Patch failed — structural edits may require restart.'}`,
                'Restart Debug Session'
            ).then((choice) => {
                if (choice === 'Restart Debug Session') {
                    void vscode.commands.executeCommand('workbench.action.debug.restart');
                }
            });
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
