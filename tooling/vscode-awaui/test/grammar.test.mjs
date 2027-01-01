import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { execFileSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const root = path.resolve(__dirname, '..');

function readJson(relPath) {
    const fullPath = path.join(root, relPath);
    const raw = fs.readFileSync(fullPath, 'utf8');
    return JSON.parse(raw);
}

/**
 * Checks that a TextMate regex pattern does not use Oniguruma-incompatible
 * variable-length lookbehinds such as `(?<=...*...)`, `(?<=...+...)`, `(?<!...*...)`,
 * `(?<=...?)`, or `(?<=...{m,n})` where m !== n.
 */
function findVariableLengthLookbehind(pattern) {
    let inCharClass = false;
    for (let i = 0; i < pattern.length; i++) {
        const ch = pattern[i];
        if (ch === '\\') {
            i++;
            continue;
        }
        if (inCharClass) {
            if (ch === ']') { inCharClass = false; }
            continue;
        }
        if (ch === '[') {
            inCharClass = true;
            continue;
        }
        if (
            ch === '(' &&
            pattern[i + 1] === '?' &&
            pattern[i + 2] === '<' &&
            (pattern[i + 3] === '=' || pattern[i + 3] === '!')
        ) {
            const start = i;
            let depth = 1;
            let j = i + 4;
            let innerCharClass = false;
            while (j < pattern.length && depth > 0) {
                const c = pattern[j];
                if (c === '\\') {
                    j += 2;
                    continue;
                }
                if (innerCharClass) {
                    if (c === ']') { innerCharClass = false; }
                    j++;
                    continue;
                }
                if (c === '[') {
                    innerCharClass = true;
                    j++;
                    continue;
                }
                if (c === '(') {
                    depth++;
                } else if (c === ')') {
                    depth--;
                    if (depth === 0) { break; }
                }
                j++;
            }
            const body = pattern.slice(i + 4, j);
            const offending = checkLookbehindBody(body);
            if (offending) {
                return `${pattern.slice(start, j + 1)} (${offending})`;
            }
        }
    }
    return null;
}

function checkLookbehindBody(body) {
    let inCharClass = false;
    for (let i = 0; i < body.length; i++) {
        const ch = body[i];
        if (ch === '\\') {
            i++;
            continue;
        }
        if (inCharClass) {
            if (ch === ']') { inCharClass = false; }
            continue;
        }
        if (ch === '[') {
            inCharClass = true;
            continue;
        }
        if (ch === '*' || ch === '+') {
            return `variable quantifier '${ch}'`;
        }
        if (ch === '?' && body[i - 1] !== '(') {
            return `variable quantifier '?'`;
        }
        if (ch === '{') {
            const m = /^\{(\d+)(?:,(\d*))?\}/.exec(body.slice(i));
            if (m) {
                const min = Number(m[1]);
                const hasComma = m[0].includes(',');
                const max = m[2] ? Number(m[2]) : Infinity;
                if (hasComma && min !== max) {
                    return `variable quantifier '${m[0]}'`;
                }
                i += m[0].length - 1;
            }
        }
    }
    return null;
}

// Self-test lookbehind detector
assert.ok(findVariableLengthLookbehind('(?<=^\\s*|[{;])'), 'Should reject (?<=^\\s*|[{;])');
assert.ok(findVariableLengthLookbehind('(?<=foo+)'), 'Should reject (?<=foo+)');
assert.ok(findVariableLengthLookbehind('(?<!bar*)'), 'Should reject (?<!bar*)');
assert.ok(findVariableLengthLookbehind('(?<=a?)'), 'Should reject (?<=a?)');
assert.ok(findVariableLengthLookbehind('(?<=a{1,3})'), 'Should reject (?<=a{1,3})');
assert.equal(findVariableLengthLookbehind('(?:^\\s*|(?<=[{;]))'), null, 'Should accept fixed-length (?<=[{;])');
assert.equal(findVariableLengthLookbehind('(?<=/>|>)'), null, 'Should accept fixed-length alternation (?<=/>|>)');
assert.equal(findVariableLengthLookbehind('(?<![A-Za-z0-9_@])'), null, 'Should accept fixed-length negative char class');

// 1. Validate package.json & packaging assets
const pkg = readJson('package.json');
assert.equal(pkg.name, 'vscode-awaui');
assert.equal(pkg.icon, 'icon.png');
assert.ok(fs.existsSync(path.join(root, pkg.icon)), 'Extension icon.png must exist');
assert.equal(pkg.scripts?.['vscode:prepublish'], 'npm run compile');
assert.ok(pkg.activationEvents?.includes('onDebugResolve:dotnet'), 'Missing onDebugResolve:dotnet activation event');
assert.ok(pkg.contributes?.languages?.some((l) => l.id === 'awaui' && l.extensions?.includes('.awaui')));
assert.ok(pkg.contributes?.grammars?.some((g) => g.language === 'awaui' && g.scopeName === 'source.awaui'));
assert.ok(pkg.contributes?.configuration?.properties?.['awaui.lsp.path']);
assert.ok(pkg.contributes?.keybindings?.some((k) => k.command === 'awaui.openPreview'), 'Missing keybinding for awaui.openPreview');
assert.ok(pkg.contributes?.keybindings?.some((k) => k.command === 'awaui.hotReloadApply'), 'Missing keybinding for awaui.hotReloadApply');
assert.ok(pkg.contributes?.commands?.some((c) => c.command === 'awaui.toggleCodeView'), 'Missing awaui.toggleCodeView command');
assert.ok(pkg.contributes?.commands?.some((c) => c.command === 'awaui.openGeneratedCode'), 'Missing awaui.openGeneratedCode command');
assert.ok(pkg.contributes?.commands?.some((c) => c.command === 'awaui.openCodeBehind'), 'Missing awaui.openCodeBehind command');
assert.ok(
    pkg.contributes?.keybindings?.some((k) => k.command === 'awaui.toggleCodeView' && k.key === 'f7' && k.when?.includes('!isInDiffEditor')),
    'Missing non-conflicting F7 keybinding for awaui.toggleCodeView'
);
assert.ok(pkg.contributes?.menus?.['editor/context']?.some((m) => m.command === 'awaui.toggleCodeView'), 'Missing editor/context menu for awaui.toggleCodeView');
assert.ok(pkg.contributes?.configuration?.properties?.['awaui.navigation.toggleTarget'], 'Missing awaui.navigation.toggleTarget setting');
assert.ok(pkg.contributes?.configuration?.properties?.['awaui.navigation.openBeside'], 'Missing awaui.navigation.openBeside setting');

// Validate .vscodeignore order and package-lock exclusion
const vscodeignore = fs.readFileSync(path.join(root, '.vscodeignore'), 'utf8').split(/\r?\n/).map((l) => l.trim());
const outAllowIdx = vscodeignore.indexOf('!out/**');
const mapIgnoreIdx = vscodeignore.indexOf('**/*.map');
assert.ok(outAllowIdx >= 0 && mapIgnoreIdx > outAllowIdx, '.vscodeignore must place **/*.map after !out/**');
assert.ok(vscodeignore.includes('package-lock.json'), '.vscodeignore must ignore package-lock.json');

// 2. Validate language-configuration.json
const langConfig = readJson('language-configuration.json');
assert.equal(langConfig.comments?.lineComment, undefined);
assert.deepEqual(langConfig.comments?.blockComment, ['@*', '*@']);
assert.ok(Array.isArray(langConfig.brackets) && langConfig.brackets.length >= 4);
assert.ok(Array.isArray(langConfig.autoClosingPairs) && langConfig.autoClosingPairs.length >= 6);
assert.ok(Array.isArray(langConfig.surroundingPairs) && langConfig.surroundingPairs.length >= 4);

const incIndent = new RegExp(langConfig.indentationRules.increaseIndentPattern);
assert.ok(incIndent.test('  <div class="card">'), 'Opening tag should increase indent');
assert.ok(incIndent.test('  <Card<User> title="Hello">'), 'Generic component opening tag should increase indent');
assert.ok(incIndent.test('  @code {'), 'Opening brace should increase indent');
for (const noIndent of [
    '  <br>',
    '  <hr>',
    '  <img src="a.png">',
    '  <input type="text">',
    '  <meta charset="utf-8">',
    '  <link rel="stylesheet">',
    '  <div />',
    '  <div>inline</div>',
    '  List<string>',
    '  private State<int>',
    '  Task<Dictionary<string, int>>',
]) {
    assert.ok(!incIndent.test(noIndent), `increaseIndentPattern must not over-indent: ${noIndent}`);
}

// 3. Validate syntaxes/awaui.tmLanguage.json
const grammar = readJson('syntaxes/awaui.tmLanguage.json');
assert.equal(grammar.scopeName, 'source.awaui');
assert.ok(Array.isArray(grammar.patterns) && grammar.patterns.length > 0);
assert.ok(grammar.repository && typeof grammar.repository === 'object');

const repoKeys = new Set(Object.keys(grammar.repository));
const requiredKeys = [
    'comments',
    'directives',
    'code-block',
    'statement-block',
    'control-flow',
    'explicit-expression',
    'implicit-expression',
    'style-block',
    'tags',
    'tag-attributes',
];
for (const key of requiredKeys) {
    assert.ok(repoKeys.has(key), `Missing repository rule: #${key}`);
}

function walkGrammar(node, ctx = 'root') {
    if (Array.isArray(node)) {
        node.forEach((item, idx) => walkGrammar(item, `${ctx}[${idx}]`));
        return;
    }
    if (!node || typeof node !== 'object') {
        return;
    }
    if (typeof node.include === 'string' && node.include.startsWith('#')) {
        const ref = node.include.slice(1);
        assert.ok(repoKeys.has(ref), `Broken include #${ref} at ${ctx}`);
    }
    for (const field of ['match', 'begin', 'end', 'while']) {
        if (typeof node[field] === 'string') {
            assert.doesNotThrow(
                () => new RegExp(node[field]),
                `Invalid regex in ${ctx}.${field}: ${node[field]}`
            );
            const badLookbehind = findVariableLengthLookbehind(node[field]);
            assert.equal(
                badLookbehind,
                null,
                `Oniguruma-incompatible variable-length lookbehind in ${ctx}.${field}: ${badLookbehind}`
            );
        }
    }
    for (const [k, v] of Object.entries(node)) {
        walkGrammar(v, `${ctx}.${k}`);
    }
}

walkGrammar(grammar);

// Verify css-declarations allows quoted strings in <style> blocks
for (const rule of grammar.repository['css-declarations'].patterns) {
    if (rule.end) {
        assert.ok(!rule.end.includes('"') && !rule.end.includes("'"), 'css-declarations in <style> must not terminate on quotes');
    }
}

// Verify string.interpolated.cs includes #csharp-nested-braces
const interpolatedRule = grammar.repository['csharp-strings-and-comments'].patterns.find(
    (p) => p.name === 'string.interpolated.cs'
);
assert.ok(interpolatedRule, 'Missing string.interpolated.cs rule');
const interpMeta = interpolatedRule.patterns.find((p) => p.name === 'meta.interpolation.cs');
assert.ok(
    interpMeta?.patterns?.some((p) => p.include === '#csharp-nested-braces'),
    'string.interpolated.cs must include #csharp-nested-braces'
);

// 4. Validate tsconfig.json
const tsconfig = readJson('tsconfig.json');
assert.ok(tsconfig.compilerOptions?.outDir);

// 5. Verify grammar rules & absence of rejected directives / `<style scoped>`
assert.ok(repoKeys.has('line-text'), 'Missing #line-text rule for @:');
assert.ok(repoKeys.has('csharp-strings-and-comments'), 'Missing #csharp-strings-and-comments');
assert.ok(!grammar.repository['style-block'].begin.includes('scoped'), 'Grammar must not advertise rejected <style scoped>');
assert.match('@inject MainViewModel VM', new RegExp(grammar.repository.directives.patterns[0].begin));
assert.ok(!grammar.repository.directives.patterns[0].begin.includes('page'));
assert.ok(!grammar.repository['code-block'].begin.includes('functions'));
assert.ok(!grammar.repository['control-flow'].patterns[0].begin.includes('catch'));
assert.ok(!grammar.repository['control-flow'].patterns[1].match.includes('@'));

const tsFiles = [
    'src/comments.ts',
    'src/lspClient.ts',
    'src/previewPanel.ts',
    'src/debugHotReload.ts',
    'src/extension.ts',
];
for (const rel of tsFiles) {
    const full = path.join(root, rel);
    assert.ok(fs.existsSync(full), `${rel} must exist`);
    const content = fs.readFileSync(full, 'utf8');
    for (const unsupported of ['@page', '@try', '@else', '@ondblclick']) {
        assert.ok(!content.includes(unsupported), `${rel} must not advertise unsupported ${unsupported}`);
    }
}

// 6. Check TypeScript syntax (via tsc if available, otherwise Node type-stripping check on all modules)
try {
    execFileSync('tsc', ['--version'], { stdio: 'ignore' });
    execFileSync('tsc', ['--noEmit', '-p', root], { stdio: 'inherit' });
    console.log('Validated TypeScript with tsc --noEmit.');
} catch {
    // 不直接对 .ts 用 `node --check`：较新的 Node 24 在 --check 模式下按 CommonJS 解析没有 "type": "module" 的 .ts，
    // 源码里的 export 会被当成语法错误。改为先去掉类型，写成 .mjs（扩展名强制按 ES 模块解析）再检查。
    const { stripTypeScriptTypes } = await import('node:module');
    if (typeof stripTypeScriptTypes === 'function') {
        const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'vscode-awaui-check-'));
        try {
            for (const rel of tsFiles) {
                const js = stripTypeScriptTypes(fs.readFileSync(path.join(root, rel), 'utf8'), { mode: 'strip' });
                const out = path.join(tmp, rel.replace(/[\\/]/g, '_').replace(/\.ts$/, '.mjs'));
                fs.writeFileSync(out, js);
                execFileSync(process.execPath, ['--check', out], { stdio: 'inherit' });
            }
        } finally {
            fs.rmSync(tmp, { recursive: true, force: true });
        }
        console.log(`Validated ${tsFiles.length} TypeScript modules with node:module stripTypeScriptTypes + node --check.`);
    } else {
        for (const rel of tsFiles) {
            execFileSync(process.execPath, ['--experimental-strip-types', '--check', path.join(root, rel)], {
                stdio: 'inherit',
            });
        }
        console.log(`Validated ${tsFiles.length} TypeScript modules with Node --experimental-strip-types --check.`);
    }
}

// 7. Verify Issue #280 comment configuration & context-aware comment toggling
const commentLangConfig = readJson('language-configuration.json');
assert.equal(commentLangConfig.comments?.lineComment, undefined, 'Markup language-configuration must not use // lineComment');
assert.deepEqual(commentLangConfig.comments?.blockComment, ['@*', '*@'], 'Block comment must be @* ... *@');

const commentPkgJson = readJson('package.json');
assert.ok(commentPkgJson.contributes?.commands?.some((c) => c.command === 'awaui.toggleComment'), 'Missing awaui.toggleComment command');
assert.ok(commentPkgJson.contributes?.keybindings?.some((k) => k.command === 'awaui.toggleComment'), 'Missing awaui.toggleComment keybinding');

const { stripTypeScriptTypes: stripTs } = await import('node:module');
if (typeof stripTs === 'function') {
    const tmpComments = fs.mkdtempSync(path.join(os.tmpdir(), 'vscode-awaui-comments-'));
    try {
        const js = stripTs(fs.readFileSync(path.join(root, 'src/comments.ts'), 'utf8'), { mode: 'strip' });
        const modPath = path.join(tmpComments, 'comments.mjs');
        fs.writeFileSync(modPath, js);
        const { detectAwAuiCommentContext, computeToggleCommentEdit } = await import(modPath);
        const sample = [
            '<div class="card">',
            '    <text>Hello</text>',
            '</div>',
            '@code {',
            '    int count = 0;',
            '}',
            '<style>',
            '    .card { color: red; }',
            '</style>',
        ].join('\n');

        assert.equal(detectAwAuiCommentContext(sample, 1), 'markup');
        assert.equal(detectAwAuiCommentContext(sample, 4), 'code');
        assert.equal(detectAwAuiCommentContext(sample, 7), 'style');

        const markupComment = computeToggleCommentEdit(sample, 1, 1);
        assert.equal(markupComment.replacement, '    @* <text>Hello</text> *@');
        const markupUncomment = computeToggleCommentEdit(
            sample.replace('    <text>Hello</text>', markupComment.replacement),
            1,
            1
        );
        assert.equal(markupUncomment.replacement, '    <text>Hello</text>');

        const codeComment = computeToggleCommentEdit(sample, 4, 4);
        assert.equal(codeComment.replacement, '    // int count = 0;');
        const codeUncomment = computeToggleCommentEdit(
            sample.replace('    int count = 0;', codeComment.replacement),
            4,
            4
        );
        assert.equal(codeUncomment.replacement, '    int count = 0;');

        const styleComment = computeToggleCommentEdit(sample, 7, 7);
        assert.equal(styleComment.replacement, '    /* .card { color: red; } */');
        const styleUncomment = computeToggleCommentEdit(
            sample.replace('    .card { color: red; }', styleComment.replacement),
            7,
            7
        );
        assert.equal(styleUncomment.replacement, '    .card { color: red; }');
    } finally {
        fs.rmSync(tmpComments, { recursive: true, force: true });
    }
}

console.log('All vscode-awaui validation checks passed.');
