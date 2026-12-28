export type AwAuiCommentContext = 'markup' | 'code' | 'style';

export interface CommentLineEdit {
    startLine: number;
    endLine: number;
    replacement: string;
}

/**
 * Classifies whether a given 0-based line in an `.awaui` document sits inside
 * `@code { ... }` (`'code'`), `<style> ... </style>` (`'style'`), or markup (`'markup'`).
 */
export function detectAwAuiCommentContext(text: string, targetLine: number): AwAuiCommentContext {
    const lines = text.split(/\r?\n/);
    const clampedLine = Math.max(0, Math.min(targetLine, Math.max(0, lines.length - 1)));

    let mode: AwAuiCommentContext = 'markup';
    let codeBraceDepth = 0;
    let inAwAuiComment = false;
    let inBlockComment = false;

    for (let lineIdx = 0; lineIdx <= clampedLine; lineIdx++) {
        const line = lines[lineIdx];
        if (lineIdx === clampedLine) {
            const trimmed = line.trim();
            if (mode === 'style' && /^<\/style\b/i.test(trimmed)) {
                return 'markup';
            }
            if (mode === 'code' && codeBraceDepth === 1 && trimmed === '}') {
                return 'markup';
            }
            return mode;
        }

        let i = 0;
        while (i < line.length) {
            if (inAwAuiComment) {
                const close = line.indexOf('*@', i);
                if (close < 0) { break; }
                inAwAuiComment = false;
                i = close + 2;
                continue;
            }
            if (inBlockComment) {
                const close = line.indexOf('*/', i);
                if (close < 0) { break; }
                inBlockComment = false;
                i = close + 2;
                continue;
            }

            if (mode === 'markup') {
                if (line.startsWith('@*', i)) {
                    inAwAuiComment = true;
                    i += 2;
                    continue;
                }
                const styleMatch = /^<style\b[^>]*>/i.exec(line.slice(i));
                if (styleMatch) {
                    const tag = styleMatch[0];
                    if (!tag.endsWith('/>')) {
                        mode = 'style';
                    }
                    i += tag.length;
                    continue;
                }
                const codeMatch = /^@code\b\s*\{/.exec(line.slice(i));
                if (codeMatch) {
                    mode = 'code';
                    codeBraceDepth = 1;
                    i += codeMatch[0].length;
                    continue;
                }
                i++;
                continue;
            }

            if (mode === 'style') {
                if (line.startsWith('/*', i)) {
                    inBlockComment = true;
                    i += 2;
                    continue;
                }
                const endStyle = /^<\/style\s*>/i.exec(line.slice(i));
                if (endStyle) {
                    mode = 'markup';
                    i += endStyle[0].length;
                    continue;
                }
                i++;
                continue;
            }

            // mode === 'code'
            const ch = line[i];
            if (line.startsWith('//', i)) {
                break;
            }
            if (line.startsWith('/*', i)) {
                inBlockComment = true;
                i += 2;
                continue;
            }
            if (ch === '"' || ch === '\'') {
                const quote = ch;
                i++;
                while (i < line.length) {
                    if (line[i] === '\\') { i += 2; continue; }
                    if (line[i] === quote) { i++; break; }
                    i++;
                }
                continue;
            }
            if (ch === '{') {
                codeBraceDepth++;
            } else if (ch === '}') {
                codeBraceDepth--;
                if (codeBraceDepth <= 0) {
                    codeBraceDepth = 0;
                    mode = 'markup';
                }
            }
            i++;
        }
    }

    return mode;
}

/**
 * Computes context-aware line comment toggling for `.awaui` files:
 * - markup: `@* ... *@`
 * - `@code { ... }`: `// ...`
 * - `<style> ... </style>`: `/* ... *\/`
 */
export function computeToggleCommentEdit(
    text: string,
    startLine: number,
    endLine: number
): CommentLineEdit | null {
    const eol = text.includes('\r\n') ? '\r\n' : '\n';
    const lines = text.split(/\r?\n/);
    if (lines.length === 0) { return null; }

    const first = Math.max(0, Math.min(startLine, lines.length - 1));
    const last = Math.max(first, Math.min(endLine, lines.length - 1));
    const context = detectAwAuiCommentContext(text, first);
    const slice = lines.slice(first, last + 1);

    const nonEmpty = slice.filter((l) => l.trim().length > 0);
    if (nonEmpty.length === 0) {
        const indent = slice[0].match(/^\s*/)?.[0] ?? '';
        const placeholder = context === 'code'
            ? `${indent}// `
            : context === 'style'
                ? `${indent}/*  */`
                : `${indent}@*  *@`;
        return { startLine: first, endLine: last, replacement: placeholder };
    }

    if (context === 'code') {
        const allCommented = nonEmpty.every((l) => /^\s*\/\//.test(l));
        const updated = slice.map((l) => {
            if (l.trim().length === 0) { return l; }
            if (allCommented) {
                return l.replace(/^(\s*)\/\/\s?/, '$1');
            }
            return l.replace(/^(\s*)/, '$1// ');
        });
        return { startLine: first, endLine: last, replacement: updated.join(eol) };
    }

    const open = context === 'style' ? '/*' : '@*';
    const close = context === 'style' ? '*/' : '*@';
    const openEsc = open.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
    const closeEsc = close.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
    const wrappedLineRe = new RegExp(`^(\\s*)${openEsc}\\s?(.*?)\\s?${closeEsc}(\\s*)$`);

    const allWrapped = nonEmpty.every((l) => wrappedLineRe.test(l));
    const updated = slice.map((l) => {
        if (l.trim().length === 0) { return l; }
        if (allWrapped) {
            return l.replace(wrappedLineRe, '$1$2$3');
        }
        const m = /^(\s*)(.*?)(\s*)$/.exec(l);
        if (!m) { return `${open} ${l} ${close}`; }
        return `${m[1]}${open} ${m[2]} ${close}${m[3]}`;
    });
    return { startLine: first, endLine: last, replacement: updated.join(eol) };
}
