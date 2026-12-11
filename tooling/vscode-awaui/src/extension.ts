import * as vscode from 'vscode';
import {
    AwAuiLspClient,
    LspDocumentSymbol,
    mapLspCompletionKind,
    mapLspRange,
    mapLspWorkspaceEdit,
} from './lspClient';
import { AwAuiPreviewPanel } from './previewPanel';
import { AwAuiDebugHotReloadManager } from './debugHotReload';

const AWAUI_SELECTOR: vscode.DocumentSelector = [
    { language: 'awaui', scheme: 'file' },
    { language: 'awaui', scheme: 'untitled' },
];

export function activate(context: vscode.ExtensionContext): void {
    const output = vscode.window.createOutputChannel('AwAUI');
    const diagnostics = vscode.languages.createDiagnosticCollection('awaui');
    const client = new AwAuiLspClient(context.extensionPath, diagnostics, output);
    const hotReload = new AwAuiDebugHotReloadManager(client, output);

    context.subscriptions.push(output, diagnostics, client, hotReload);

    void client.ensureStarted();

    // Document lifecycle sync (incremental didChange + didSave + file watcher)
    const watcher = vscode.workspace.createFileSystemWatcher('**/*.{awaui,cs,css,csproj}');
    context.subscriptions.push(
        watcher,
        watcher.onDidChange((uri) => client.didChangeWatchedFiles([uri])),
        watcher.onDidCreate((uri) => client.didChangeWatchedFiles([uri])),
        watcher.onDidDelete((uri) => client.didChangeWatchedFiles([uri])),
        vscode.workspace.onDidOpenTextDocument((doc) => {
            if (doc.languageId === 'awaui') { client.didOpen(doc); }
        }),
        vscode.workspace.onDidChangeTextDocument((event) => {
            if (event.document.languageId === 'awaui') {
                client.didChange(event);
            }
            AwAuiPreviewPanel.onDocumentChanged(event.document);
        }),
        vscode.workspace.onDidSaveTextDocument((doc) => {
            if (doc.languageId === 'awaui') { client.didSave(doc); }
        }),
        vscode.workspace.onDidCloseTextDocument((doc) => {
            if (doc.languageId === 'awaui') { client.didClose(doc); }
        })
    );

    // 1. Completion Provider (Markup + Roslyn C# + CSS4 + Tailwind v4)
    context.subscriptions.push(
        vscode.languages.registerCompletionItemProvider(
            AWAUI_SELECTOR,
            {
                async provideCompletionItems(doc, position): Promise<vscode.CompletionItem[]> {
                    const enabled = vscode.workspace.getConfiguration('awaui').get<boolean>('completion.enabled', true);
                    if (!enabled) { return []; }

                    const items = await client.requestCompletions(doc, position);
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
                },
            },
            '@', '<', ' ', ':', '-', '.', '"', "'", '/', '['
        )
    );

    // 2. Hover Provider
    context.subscriptions.push(
        vscode.languages.registerHoverProvider(AWAUI_SELECTOR, {
            async provideHover(doc, position): Promise<vscode.Hover | null> {
                const hover = await client.requestHover(doc, position);
                if (!hover) { return null; }
                const value = typeof hover.contents === 'string' ? hover.contents : hover.contents.value;
                return new vscode.Hover(
                    new vscode.MarkdownString(value),
                    hover.range ? mapLspRange(hover.range) : undefined
                );
            },
        })
    );

    // 3. Go-to-Definition Provider (.awaui <-> .cs <-> .awaui)
    context.subscriptions.push(
        vscode.languages.registerDefinitionProvider(AWAUI_SELECTOR, {
            async provideDefinition(doc, position): Promise<vscode.Location[]> {
                const locs = await client.requestDefinition(doc, position);
                return locs.map((l) => new vscode.Location(vscode.Uri.parse(l.uri), mapLspRange(l.range)));
            },
        })
    );

    // 4. Find All References Provider
    context.subscriptions.push(
        vscode.languages.registerReferenceProvider(AWAUI_SELECTOR, {
            async provideReferences(doc, position, ctx): Promise<vscode.Location[]> {
                const locs = await client.requestReferences(doc, position, ctx.includeDeclaration);
                return locs.map((l) => new vscode.Location(vscode.Uri.parse(l.uri), mapLspRange(l.range)));
            },
        })
    );

    // 5. Cross-file Rename Provider
    context.subscriptions.push(
        vscode.languages.registerRenameProvider(AWAUI_SELECTOR, {
            async prepareRename(doc, position): Promise<{ range: vscode.Range; placeholder: string } | null> {
                const prep = await client.requestPrepareRename(doc, position);
                return prep ? { range: mapLspRange(prep.range), placeholder: prep.placeholder } : null;
            },
            async provideRenameEdits(doc, position, newName): Promise<vscode.WorkspaceEdit | null> {
                const edit = await client.requestRename(doc, position, newName);
                return edit ? mapLspWorkspaceEdit(edit) : null;
            },
        })
    );

    // 6. Document Formatting Provider (MarkupFormatter)
    context.subscriptions.push(
        vscode.languages.registerDocumentFormattingEditProvider(AWAUI_SELECTOR, {
            async provideDocumentFormattingEdits(doc, options): Promise<vscode.TextEdit[]> {
                const edits = await client.requestFormatting(doc, options);
                return edits.map((e) => new vscode.TextEdit(mapLspRange(e.range), e.newText));
            },
        })
    );

    // 7. Code Action Provider (auto @using, @key, Tailwind conflict removal & sorting)
    context.subscriptions.push(
        vscode.languages.registerCodeActionsProvider(AWAUI_SELECTOR, {
            async provideCodeActions(doc, range): Promise<vscode.CodeAction[]> {
                const actions = await client.requestCodeActions(doc, range);
                return actions.map((a) => {
                    const ca = new vscode.CodeAction(
                        a.title,
                        a.kind ? vscode.CodeActionKind.QuickFix.append(a.kind) : vscode.CodeActionKind.QuickFix
                    );
                    ca.isPreferred = Boolean(a.isPreferred);
                    if (a.edit) { ca.edit = mapLspWorkspaceEdit(a.edit); }
                    return ca;
                });
            },
        })
    );

    // 8. Document Color Swatch & Picker Provider (CSS4 + Tailwind v4 colors)
    context.subscriptions.push(
        vscode.languages.registerColorProvider(AWAUI_SELECTOR, {
            async provideDocumentColors(doc): Promise<vscode.ColorInformation[]> {
                const colors = await client.requestDocumentColors(doc);
                return colors.map(
                    (c) => new vscode.ColorInformation(
                        mapLspRange(c.range),
                        new vscode.Color(c.color.red, c.color.green, c.color.blue, c.color.alpha)
                    )
                );
            },
            async provideColorPresentations(color, ctx): Promise<vscode.ColorPresentation[]> {
                const pres = await client.requestColorPresentations(ctx.document, color, ctx.range);
                return pres.map((p) => {
                    const cp = new vscode.ColorPresentation(p.label);
                    if (p.textEdit) {
                        cp.textEdit = new vscode.TextEdit(mapLspRange(p.textEdit.range), p.textEdit.newText);
                    }
                    return cp;
                });
            },
        })
    );

    // 9. Semantic Tokens Provider
    context.subscriptions.push(
        vscode.languages.registerDocumentSemanticTokensProvider(
            AWAUI_SELECTOR,
            {
                async provideDocumentSemanticTokens(doc): Promise<vscode.SemanticTokens> {
                    const data = await client.requestSemanticTokens(doc);
                    return new vscode.SemanticTokens(new Uint32Array(data));
                },
            },
            client.semanticTokenLegend
        )
    );

    // 10. Linked Editing Range Provider (auto-rename open/close tags)
    context.subscriptions.push(
        vscode.languages.registerLinkedEditingRangeProvider(AWAUI_SELECTOR, {
            async provideLinkedEditingRanges(doc, position): Promise<vscode.LinkedEditingRanges | null> {
                const linked = await client.requestLinkedEditingRanges(doc, position);
                return linked ? new vscode.LinkedEditingRanges(linked.ranges.map(mapLspRange)) : null;
            },
        })
    );

    // 11. Folding Range Provider
    context.subscriptions.push(
        vscode.languages.registerFoldingRangeProvider(AWAUI_SELECTOR, {
            async provideFoldingRanges(doc): Promise<vscode.FoldingRange[]> {
                const folds = await client.requestFoldingRanges(doc);
                return folds.map((f) => new vscode.FoldingRange(
                    f.startLine,
                    f.endLine,
                    f.kind === 'comment' ? vscode.FoldingRangeKind.Comment : vscode.FoldingRangeKind.Region
                ));
            },
        })
    );

    // 12. Document Symbol Provider (Outline)
    context.subscriptions.push(
        vscode.languages.registerDocumentSymbolProvider(AWAUI_SELECTOR, {
            async provideDocumentSymbols(doc): Promise<vscode.DocumentSymbol[]> {
                const syms = await client.requestDocumentSymbols(doc);
                const convert = (s: LspDocumentSymbol): vscode.DocumentSymbol => {
                    const ds = new vscode.DocumentSymbol(
                        s.name,
                        s.detail ?? '',
                        (s.kind - 1) as vscode.SymbolKind,
                        mapLspRange(s.range),
                        mapLspRange(s.selectionRange)
                    );
                    if (s.children) { ds.children = s.children.map(convert); }
                    return ds;
                };
                return syms.map(convert);
            },
        })
    );

    // 13. Commands (Live Preview, Hot Reload Apply, Restart LSP)
    context.subscriptions.push(
        vscode.commands.registerCommand('awaui.openPreview', () => {
            const editor = vscode.window.activeTextEditor;
            if (!editor || editor.document.languageId !== 'awaui') {
                void vscode.window.showInformationMessage('Open an .awaui file to launch AwAUI Live Preview.');
                return;
            }
            AwAuiPreviewPanel.show(client, editor.document);
        }),
        vscode.commands.registerCommand('awaui.hotReloadApply', () => {
            void hotReload.applyActiveEditor();
        }),
        vscode.commands.registerCommand('awaui.restartServer', async () => {
            const ok = await client.restart();
            void vscode.window.showInformationMessage(
                ok ? 'AwAUI Language Server restarted.' : 'Failed to restart AwAUI Language Server. Check the AwAUI output panel.'
            );
        })
    );
}

export function deactivate(): void {
    // Disposed via context.subscriptions
}
