import * as fs from 'fs';
import * as vscode from 'vscode';
import {
    AwAuiLspClient,
    CANONICAL_SEMANTIC_TOKEN_MODIFIERS,
    CANONICAL_SEMANTIC_TOKEN_TYPES,
    LspDocumentSymbol,
    LspFileChangeType,
    LspStatusEvent,
    mapLspCompletionKind,
    mapLspRange,
    mapLspWorkspaceEdit,
} from './lspClient';
import { AwAuiPreviewPanel, isCSharpDocument, isCSharpPreviewDocument } from './previewPanel';
import { AwAuiDebugHotReloadManager } from './debugHotReload';
import { computeToggleCommentEdit } from './comments';

const AWAUI_SELECTOR: vscode.DocumentSelector = [
    { language: 'awaui', scheme: 'file' },
    { language: 'awaui', scheme: 'untitled' },
];

const MAX_VSCODE_SYMBOL_KIND = 25;

async function safeProvider<T>(
    token: vscode.CancellationToken | undefined,
    fallback: T,
    work: () => Promise<T>
): Promise<T> {
    if (token?.isCancellationRequested) {
        return fallback;
    }
    try {
        const result = await work();
        return token?.isCancellationRequested ? fallback : result;
    } catch {
        return fallback;
    }
}

export function activate(context: vscode.ExtensionContext): void {
    const output = vscode.window.createOutputChannel('AwAUI');
    const diagnostics = vscode.languages.createDiagnosticCollection('awaui');
    const client = new AwAuiLspClient(context.extensionPath, diagnostics, output);
    const hotReload = new AwAuiDebugHotReloadManager(client, output);

    // LSP Status Bar item (starting / ready / error / stopped)
    const lspStatusBar = vscode.window.createStatusBarItem(vscode.StatusBarAlignment.Right, 100);
    lspStatusBar.command = 'awaui._statusBarClick';
    const updateLspStatusBar = (ev: LspStatusEvent): void => {
        switch (ev.state) {
            case 'starting':
                lspStatusBar.text = '$(sync~spin) AwAUI';
                lspStatusBar.tooltip = ev.detail ?? 'AwAUI Language Server is starting...';
                lspStatusBar.backgroundColor = undefined;
                break;
            case 'ready':
                lspStatusBar.text = '$(check) AwAUI';
                lspStatusBar.tooltip = 'AwAUI Language Server is ready (click to open Output or restart)';
                lspStatusBar.backgroundColor = undefined;
                break;
            case 'error':
                lspStatusBar.text = '$(error) AwAUI';
                lspStatusBar.tooltip = `${ev.detail ?? 'AwAUI Language Server error'} (click to view Output or restart)`;
                lspStatusBar.backgroundColor = new vscode.ThemeColor('statusBarItem.errorBackground');
                break;
            case 'stopped':
            default:
                lspStatusBar.text = '$(circle-slash) AwAUI';
                lspStatusBar.tooltip = 'AwAUI Language Server is stopped (click to restart)';
                lspStatusBar.backgroundColor = undefined;
                break;
        }
    };
    updateLspStatusBar({ state: client.serverState });
    lspStatusBar.show();

    context.subscriptions.push(
        output,
        diagnostics,
        client,
        hotReload,
        lspStatusBar,
        client.onDidChangeStatus(updateLspStatusBar),
        { dispose: () => AwAuiPreviewPanel.disposeCurrent() },
        vscode.commands.registerCommand('awaui._statusBarClick', async () => {
            if (client.serverState === 'error' || client.serverState === 'stopped') {
                const pick = await vscode.window.showQuickPick(
                    [
                        { label: '$(refresh) Restart AwAUI Language Server', action: 'restart' },
                        { label: '$(output) Show AwAUI Output', action: 'output' },
                    ],
                    { placeHolder: 'AwAUI Language Server' }
                );
                if (pick?.action === 'restart') {
                    await vscode.commands.executeCommand('awaui.restartServer');
                } else if (pick?.action === 'output') {
                    output.show(true);
                }
            } else {
                output.show(true);
            }
        })
    );

    const isAwAuiCodeBehindDoc = (doc: vscode.TextDocument): boolean => {
        const lower = doc.fileName.toLowerCase();
        if (!lower.endsWith('.awaui.cs')) { return false; }
        const siblingMarkup = doc.fileName.slice(0, -3);
        return fs.existsSync(siblingMarkup);
    };

    const isAwAuiGeneratedDoc = (doc: vscode.TextDocument): boolean => {
        const lower = doc.fileName.toLowerCase();
        if (lower.endsWith('.awaui.g.cs')) { return true; }
        if (!lower.endsWith('.g.cs')) { return false; }
        const head = doc.getText(new vscode.Range(0, 0, Math.min(40, doc.lineCount), 0));
        return head.includes('.awaui"') || (head.includes('ComponentSource(') && head.includes('.awaui'));
    };

    const hasSiblingCodeBehind = (doc: vscode.TextDocument): boolean => {
        if (doc.uri.scheme !== 'file') { return false; }
        if (doc.languageId === 'awaui' || doc.fileName.toLowerCase().endsWith('.awaui')) {
            return fs.existsSync(`${doc.fileName}.cs`);
        }
        return false;
    };

    const updatePreviewContext = (editor: vscode.TextEditor | undefined): void => {
        const doc = editor?.document;
        const hasPreview = Boolean(doc && isCSharpPreviewDocument(doc));
        const isCodeBehind = Boolean(doc && isAwAuiCodeBehindDoc(doc));
        const isGenerated = Boolean(doc && isAwAuiGeneratedDoc(doc));
        const hasCodeBehind = Boolean(doc && hasSiblingCodeBehind(doc));
        void vscode.commands.executeCommand('setContext', 'awaui.activeFileHasPreview', hasPreview);
        void vscode.commands.executeCommand('setContext', 'awaui.isAwAuiCodeBehind', isCodeBehind);
        void vscode.commands.executeCommand('setContext', 'awaui.isAwAuiGeneratedFile', isGenerated);
        void vscode.commands.executeCommand('setContext', 'awaui.isAwAuiCompanionFile', isCodeBehind || isGenerated);
        void vscode.commands.executeCommand('setContext', 'awaui.hasCodeBehind', hasCodeBehind);
        if (hasPreview || isCodeBehind || isGenerated) {
            void client.ensureStarted();
        }
    };

    const navigateToggleView = async (explicitTarget?: 'auto' | 'generated' | 'codeBehind'): Promise<void> => {
        const editor = vscode.window.activeTextEditor;
        if (!editor) { return; }

        const doc = editor.document;
        const cfg = vscode.workspace.getConfiguration('awaui');
        let target: 'auto' | 'generated' | 'codeBehind' = explicitTarget ?? 'auto';
        if (target === 'auto' && doc.languageId === 'awaui') {
            const pref = cfg.get<string>('navigation.toggleTarget', 'generated');
            if (pref === 'codeBehind' && hasSiblingCodeBehind(doc)) {
                target = 'codeBehind';
            } else {
                target = 'generated';
            }
        }

        const res = await client.requestToggleView(doc.uri, editor.selection.active, doc.getText(), target);
        if (!res || !res.found || !res.uri) {
            if (res?.reason) {
                void vscode.window.setStatusBarMessage(`AwAUI: ${res.reason}`, 3500);
            }
            return;
        }

        try {
            const targetUri = vscode.Uri.parse(res.uri);
            const targetDoc = await vscode.workspace.openTextDocument(targetUri);
            const openBeside = cfg.get<boolean>('navigation.openBeside', false);
            const existingVisible = vscode.window.visibleTextEditors.find(
                (ed) => ed.document.uri.toString() === targetDoc.uri.toString()
            );
            const viewColumn = existingVisible?.viewColumn
                ?? (openBeside && res.kind !== 'markup' ? vscode.ViewColumn.Beside : editor.viewColumn);
            const shown = await vscode.window.showTextDocument(targetDoc, {
                viewColumn,
                preserveFocus: false,
                preview: false,
            });
            if (res.range) {
                const range = mapLspRange(res.range);
                shown.selection = new vscode.Selection(range.start, range.start);
                shown.revealRange(range, vscode.TextEditorRevealType.InCenterIfOutsideViewport);
            }
        } catch (err) {
            void vscode.window.showWarningMessage(`AwAUI: Failed to open navigation target: ${String(err)}`);
        }
    };

    void ensureAwauiFileNestingConfigured();
    updatePreviewContext(vscode.window.activeTextEditor);
    if (vscode.workspace.textDocuments.some((d) => d.languageId === 'awaui' || isCSharpPreviewDocument(d))) {
        void client.ensureStarted();
    } else {
        void vscode.workspace.findFiles('**/*.awaui', '**/node_modules/**', 1).then((found) => {
            if (found.length > 0) {
                void client.ensureStarted();
            }
        });
    }

    // Document lifecycle sync (incremental didChange + didSave + file watcher with real FileChangeType)
    const watcher = vscode.workspace.createFileSystemWatcher('**/*.{awaui,cs,css,csproj}');
    context.subscriptions.push(
        watcher,
        watcher.onDidCreate((uri) => client.didChangeWatchedFiles([{ uri, type: LspFileChangeType.Created }])),
        watcher.onDidChange((uri) => client.didChangeWatchedFiles([{ uri, type: LspFileChangeType.Changed }])),
        watcher.onDidDelete((uri) => client.didChangeWatchedFiles([{ uri, type: LspFileChangeType.Deleted }])),
        vscode.workspace.onDidOpenTextDocument((doc) => {
            if (doc.languageId === 'awaui') { client.didOpen(doc); }
            if (vscode.window.activeTextEditor?.document === doc) {
                updatePreviewContext(vscode.window.activeTextEditor);
            }
        }),
        vscode.workspace.onDidChangeTextDocument((event) => {
            if (event.document.languageId === 'awaui') {
                client.didChange(event);
            }
            if (vscode.window.activeTextEditor?.document === event.document && isCSharpDocument(event.document)) {
                updatePreviewContext(vscode.window.activeTextEditor);
            }
            AwAuiPreviewPanel.onDocumentChanged(event);
        }),
        vscode.workspace.onDidSaveTextDocument((doc) => {
            if (doc.languageId === 'awaui') { client.didSave(doc); }
        }),
        vscode.workspace.onDidCloseTextDocument((doc) => {
            if (doc.languageId === 'awaui') { client.didClose(doc); }
        }),
        vscode.window.onDidChangeActiveTextEditor((editor) => {
            updatePreviewContext(editor);
            AwAuiPreviewPanel.onActiveEditorChanged(editor);
        })
    );

    // 1. Completion Provider (Markup + Roslyn C# + CSS4 + Tailwind v4)
    context.subscriptions.push(
        vscode.languages.registerCompletionItemProvider(
            AWAUI_SELECTOR,
            {
                provideCompletionItems(doc, position, token): Promise<vscode.CompletionItem[]> {
                    return safeProvider(token, [], async () => {
                        const enabled = vscode.workspace.getConfiguration('awaui').get<boolean>('completion.enabled', true);
                        if (!enabled) { return []; }

                        const items = await client.requestCompletions(doc, position, token);
                        return items.map((it) => {
                            const ci = new vscode.CompletionItem(it.label, mapLspCompletionKind(it.kind));
                            if (it.detail) { ci.detail = it.detail; }
                            if (it.sortText) { ci.sortText = it.sortText; }
                            if (it.filterText) { ci.filterText = it.filterText; }
                            if (it.documentation) {
                                const md = typeof it.documentation === 'string'
                                    ? it.documentation
                                    : it.documentation.value;
                                ci.documentation = new vscode.MarkdownString(md);
                            }
                            if (it.textEdit) {
                                ci.range = mapLspRange(it.textEdit.range);
                                ci.insertText = it.insertTextFormat === 2
                                    ? new vscode.SnippetString(it.textEdit.newText)
                                    : it.textEdit.newText;
                            } else if (it.insertText) {
                                ci.insertText = it.insertTextFormat === 2
                                    ? new vscode.SnippetString(it.insertText)
                                    : it.insertText;
                            }
                            if (it.additionalTextEdits && it.additionalTextEdits.length > 0) {
                                ci.additionalTextEdits = it.additionalTextEdits.map(
                                    (e) => new vscode.TextEdit(mapLspRange(e.range), e.newText)
                                );
                            }
                            return ci;
                        });
                    });
                },
            },
            '@', '<', ' ', ':', '-', '.', '"', "'", '/', '['
        )
    );

    // 2. Hover Provider
    context.subscriptions.push(
        vscode.languages.registerHoverProvider(AWAUI_SELECTOR, {
            provideHover(doc, position, token): Promise<vscode.Hover | null> {
                return safeProvider(token, null, async () => {
                    const hover = await client.requestHover(doc, position, token);
                    if (!hover) { return null; }
                    const value = typeof hover.contents === 'string' ? hover.contents : hover.contents.value;
                    return new vscode.Hover(
                        new vscode.MarkdownString(value),
                        hover.range ? mapLspRange(hover.range) : undefined
                    );
                });
            },
        })
    );

    // 3. Go-to-Definition Provider (.awaui <-> .cs <-> .awaui)
    context.subscriptions.push(
        vscode.languages.registerDefinitionProvider(AWAUI_SELECTOR, {
            provideDefinition(doc, position, token): Promise<vscode.Location[]> {
                return safeProvider(token, [], async () => {
                    const locs = await client.requestDefinition(doc, position, token);
                    return locs.map((l) => new vscode.Location(vscode.Uri.parse(l.uri), mapLspRange(l.range)));
                });
            },
        })
    );

    // 4. Find All References Provider
    context.subscriptions.push(
        vscode.languages.registerReferenceProvider(AWAUI_SELECTOR, {
            provideReferences(doc, position, ctx, token): Promise<vscode.Location[]> {
                return safeProvider(token, [], async () => {
                    const locs = await client.requestReferences(doc, position, ctx.includeDeclaration, token);
                    return locs.map((l) => new vscode.Location(vscode.Uri.parse(l.uri), mapLspRange(l.range)));
                });
            },
        })
    );

    // 5. Cross-file Rename Provider
    context.subscriptions.push(
        vscode.languages.registerRenameProvider(AWAUI_SELECTOR, {
            prepareRename(doc, position, token): Promise<{ range: vscode.Range; placeholder: string } | null> {
                return safeProvider(token, null, async () => {
                    const prep = await client.requestPrepareRename(doc, position, token);
                    return prep ? { range: mapLspRange(prep.range), placeholder: prep.placeholder } : null;
                });
            },
            provideRenameEdits(doc, position, newName, token): Promise<vscode.WorkspaceEdit | null> {
                return safeProvider(token, null, async () => {
                    const edit = await client.requestRename(doc, position, newName, token);
                    return edit ? mapLspWorkspaceEdit(edit) : null;
                });
            },
        })
    );

    // 6. Document Formatting Provider (MarkupFormatter)
    context.subscriptions.push(
        vscode.languages.registerDocumentFormattingEditProvider(AWAUI_SELECTOR, {
            provideDocumentFormattingEdits(doc, options, token): Promise<vscode.TextEdit[]> {
                return safeProvider(token, [], async () => {
                    const edits = await client.requestFormatting(doc, options, token);
                    return edits.map((e) => new vscode.TextEdit(mapLspRange(e.range), e.newText));
                });
            },
        })
    );

    // 7. Code Action Provider (auto @using, @key, Tailwind conflict removal & sorting)
    context.subscriptions.push(
        vscode.languages.registerCodeActionsProvider(
            AWAUI_SELECTOR,
            {
                provideCodeActions(doc, range, ctx, token): Promise<vscode.CodeAction[]> {
                    return safeProvider(token, [], async () => {
                        const actions = await client.requestCodeActions(doc, range, ctx.diagnostics, token);
                        return actions.map((a) => {
                            const kind = a.kind
                                ? vscode.CodeActionKind.Empty.append(a.kind)
                                : vscode.CodeActionKind.QuickFix;
                            const ca = new vscode.CodeAction(a.title, kind);
                            ca.isPreferred = Boolean(a.isPreferred);
                            if (a.edit) { ca.edit = mapLspWorkspaceEdit(a.edit); }
                            return ca;
                        });
                    });
                },
            },
            {
                providedCodeActionKinds: [
                    vscode.CodeActionKind.QuickFix,
                    vscode.CodeActionKind.SourceOrganizeImports,
                ],
            }
        )
    );

    // 8. Document Color Swatch & Picker Provider (CSS4 + Tailwind v4 colors)
    context.subscriptions.push(
        vscode.languages.registerColorProvider(AWAUI_SELECTOR, {
            provideDocumentColors(doc, token): Promise<vscode.ColorInformation[]> {
                return safeProvider(token, [], async () => {
                    const colors = await client.requestDocumentColors(doc, token);
                    return colors.map(
                        (c) => new vscode.ColorInformation(
                            mapLspRange(c.range),
                            new vscode.Color(c.color.red, c.color.green, c.color.blue, c.color.alpha)
                        )
                    );
                });
            },
            provideColorPresentations(color, ctx, token): Promise<vscode.ColorPresentation[]> {
                return safeProvider(token, [], async () => {
                    const pres = await client.requestColorPresentations(ctx.document, color, ctx.range, token);
                    return pres.map((p) => {
                        const cp = new vscode.ColorPresentation(p.label);
                        if (p.textEdit) {
                            cp.textEdit = new vscode.TextEdit(mapLspRange(p.textEdit.range), p.textEdit.newText);
                        }
                        return cp;
                    });
                });
            },
        })
    );

    // 9. Semantic Tokens Provider (initialized with canonical legend matching SemanticTokensProvider.cs)
    const canonicalLegend = new vscode.SemanticTokensLegend(
        [...CANONICAL_SEMANTIC_TOKEN_TYPES],
        [...CANONICAL_SEMANTIC_TOKEN_MODIFIERS]
    );
    context.subscriptions.push(
        vscode.languages.registerDocumentSemanticTokensProvider(
            AWAUI_SELECTOR,
            {
                provideDocumentSemanticTokens(doc, token): Promise<vscode.SemanticTokens> {
                    return safeProvider(token, new vscode.SemanticTokens(new Uint32Array(0)), async () => {
                        const data = await client.requestSemanticTokens(doc, token);
                        return new vscode.SemanticTokens(new Uint32Array(data));
                    });
                },
            },
            canonicalLegend
        )
    );

    // 10. Linked Editing Range Provider (auto-rename open/close tags)
    context.subscriptions.push(
        vscode.languages.registerLinkedEditingRangeProvider(AWAUI_SELECTOR, {
            provideLinkedEditingRanges(doc, position, token): Promise<vscode.LinkedEditingRanges | null> {
                return safeProvider(token, null, async () => {
                    const linked = await client.requestLinkedEditingRanges(doc, position, token);
                    return linked ? new vscode.LinkedEditingRanges(linked.ranges.map(mapLspRange)) : null;
                });
            },
        })
    );

    // 11. Folding Range Provider
    context.subscriptions.push(
        vscode.languages.registerFoldingRangeProvider(AWAUI_SELECTOR, {
            provideFoldingRanges(doc, _ctx, token): Promise<vscode.FoldingRange[]> {
                return safeProvider(token, [], async () => {
                    const folds = await client.requestFoldingRanges(doc, token);
                    return folds.map((f) => new vscode.FoldingRange(
                        f.startLine,
                        f.endLine,
                        f.kind === 'comment' ? vscode.FoldingRangeKind.Comment : vscode.FoldingRangeKind.Region
                    ));
                });
            },
        })
    );

    // 12. Document Symbol Provider (Outline)
    context.subscriptions.push(
        vscode.languages.registerDocumentSymbolProvider(AWAUI_SELECTOR, {
            provideDocumentSymbols(doc, token): Promise<vscode.DocumentSymbol[]> {
                return safeProvider(token, [], async () => {
                    const syms = await client.requestDocumentSymbols(doc, token);
                    const convert = (s: LspDocumentSymbol): vscode.DocumentSymbol => {
                        const kindIdx = Math.max(0, Math.min(MAX_VSCODE_SYMBOL_KIND, (s.kind ?? 1) - 1));
                        const ds = new vscode.DocumentSymbol(
                            s.name,
                            s.detail ?? '',
                            kindIdx as vscode.SymbolKind,
                            mapLspRange(s.range),
                            mapLspRange(s.selectionRange)
                        );
                        if (s.children) { ds.children = s.children.map(convert); }
                        return ds;
                    };
                    return syms.map(convert);
                });
            },
        })
    );

    // 13. Commands (Live Preview, Hot Reload Apply, Restart LSP)
    context.subscriptions.push(
        vscode.commands.registerCommand('awaui.openPreview', () => {
            const editor = vscode.window.activeTextEditor;
            if (!editor || (editor.document.languageId !== 'awaui' && !isCSharpDocument(editor.document))) {
                void vscode.window.showInformationMessage('Open an .awaui file or a C# file containing a Component / [AwAuiPreview] to launch AwAUI Live Preview.');
                return;
            }
            void client.ensureStarted();
            AwAuiPreviewPanel.show(client, editor.document);
        }),
        vscode.commands.registerCommand('awaui.hotReloadApply', () => {
            void hotReload.applyActiveEditor();
        }),
        vscode.commands.registerCommand('awaui.hotReloadConnectRemote', () => {
            void hotReload.connectRemote();
        }),
        vscode.commands.registerCommand('awaui.hotReloadDisconnectRemote', () => {
            void hotReload.disconnectRemote();
        }),
        vscode.commands.registerCommand('awaui.restartServer', async () => {
            const ok = await client.restart();
            void vscode.window.showInformationMessage(
                ok ? 'AwAUI Language Server restarted.' : 'Failed to restart AwAUI Language Server. Check the AwAUI output panel.'
            );
        }),
        vscode.commands.registerCommand('awaui.toggleCodeView', () => {
            void navigateToggleView('auto');
        }),
        vscode.commands.registerCommand('awaui.openGeneratedCode', () => {
            void navigateToggleView('generated');
        }),
        vscode.commands.registerCommand('awaui.openCodeBehind', () => {
            void navigateToggleView('codeBehind');
        }),
        vscode.commands.registerCommand('awaui.toggleComment', async () => {
            const editor = vscode.window.activeTextEditor;
            if (!editor || editor.document.languageId !== 'awaui') {
                return;
            }
            const doc = editor.document;
            const fullText = doc.getText();
            const edits = editor.selections
                .map((sel) => {
                    const startLine = sel.start.line;
                    const endLine = sel.end.line > sel.start.line && sel.end.character === 0
                        ? sel.end.line - 1
                        : sel.end.line;
                    return computeToggleCommentEdit(fullText, startLine, endLine);
                })
                .filter((e): e is NonNullable<typeof e> => e !== null);

            if (edits.length === 0) {
                return;
            }

            await editor.edit((builder) => {
                for (const edit of edits) {
                    const lastLineLen = doc.lineAt(edit.endLine).text.length;
                    const range = new vscode.Range(edit.startLine, 0, edit.endLine, lastLineLen);
                    builder.replace(range, edit.replacement);
                }
            });
        })
    );
}

const AWAUI_NESTING_PATTERN = '${capture}.awaui.cs, ${capture}.awaui.css, ${capture}.awaui.global.css';

async function ensureAwauiFileNestingConfigured(): Promise<void> {
    try {
        const awauiCfg = vscode.workspace.getConfiguration('awaui');
        if (!awauiCfg.get<boolean>('fileNesting.enabled', true)) {
            return;
        }

        const explorerCfg = vscode.workspace.getConfiguration('explorer');
        const enabledInspect = explorerCfg.inspect<boolean>('fileNesting.enabled');
        const userExplicitlyDisabled =
            enabledInspect?.globalValue === false ||
            enabledInspect?.workspaceValue === false ||
            enabledInspect?.workspaceFolderValue === false;
        if (!userExplicitlyDisabled && enabledInspect?.globalValue === undefined && explorerCfg.get<boolean>('fileNesting.enabled') !== true) {
            await explorerCfg.update('fileNesting.enabled', true, vscode.ConfigurationTarget.Global);
        }

        const patternsInspect = explorerCfg.inspect<Record<string, string>>('fileNesting.patterns');
        const currentGlobal = { ...(patternsInspect?.globalValue ?? {}) };
        if (currentGlobal['*.awaui'] === undefined && patternsInspect?.workspaceValue?.['*.awaui'] === undefined) {
            currentGlobal['*.awaui'] = AWAUI_NESTING_PATTERN;
            await explorerCfg.update('fileNesting.patterns', currentGlobal, vscode.ConfigurationTarget.Global);
        }
    } catch {
        // Non-fatal if workspace settings are read-only
    }
}

export function deactivate(): void {
    AwAuiPreviewPanel.disposeCurrent();
}
