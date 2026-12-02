import assert from 'node:assert/strict';
import fs from 'node:fs';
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

// 1. Validate package.json
const pkg = readJson('package.json');
assert.equal(pkg.name, 'vscode-awaui');
assert.ok(pkg.contributes?.languages?.some((l) => l.id === 'awaui' && l.extensions?.includes('.awaui')));
assert.ok(pkg.contributes?.grammars?.some((g) => g.language === 'awaui' && g.scopeName === 'source.awaui'));
assert.ok(pkg.contributes?.configuration?.properties?.['awaui.lsp.path']);

// 2. Validate language-configuration.json
const langConfig = readJson('language-configuration.json');
assert.equal(langConfig.comments?.lineComment, '//');
assert.deepEqual(langConfig.comments?.blockComment, ['@*', '*@']);
assert.ok(Array.isArray(langConfig.brackets) && langConfig.brackets.length >= 4);
assert.ok(Array.isArray(langConfig.autoClosingPairs) && langConfig.autoClosingPairs.length >= 6);
assert.ok(Array.isArray(langConfig.surroundingPairs) && langConfig.surroundingPairs.length >= 4);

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
        }
    }
    for (const [k, v] of Object.entries(node)) {
        walkGrammar(v, `${ctx}.${k}`);
    }
}

walkGrammar(grammar);

// 4. Validate tsconfig.json
const tsconfig = readJson('tsconfig.json');
assert.ok(tsconfig.compilerOptions?.outDir);

// 5. Editor completions and grammar must not advertise directives the compiler rejects.
const extPath = path.join(root, 'src/extension.ts');
assert.ok(fs.existsSync(extPath), 'src/extension.ts must exist');
const extSource = fs.readFileSync(extPath, 'utf8');
for (const unsupported of ['@inject', '@page', '@try', '@else', '@ondblclick']) {
    assert.ok(!extSource.includes(unsupported), `extension must not complete unsupported ${unsupported}`);
}
assert.ok(!grammar.repository.directives.patterns[0].begin.includes('inject'));
assert.ok(!grammar.repository.directives.patterns[0].begin.includes('page'));
assert.ok(!grammar.repository['code-block'].begin.includes('functions'));
assert.ok(!grammar.repository['control-flow'].patterns[0].begin.includes('catch'));
assert.ok(!grammar.repository['control-flow'].patterns[1].match.includes('@'));

// 6. Check TypeScript syntax (via tsc if available, otherwise Node type-stripping check)
try {
    execFileSync('tsc', ['--version'], { stdio: 'ignore' });
    execFileSync('tsc', ['--noEmit', '-p', root], { stdio: 'inherit' });
    console.log('Validated TypeScript with tsc --noEmit.');
} catch {
    // tsc or @types/vscode not installed locally; verify syntax with Node's --check on stripped TS
    execFileSync(process.execPath, ['--experimental-strip-types', '--check', extPath], {
        stdio: 'inherit',
    });
    console.log('Validated src/extension.ts syntax with Node --experimental-strip-types --check.');
}

console.log('All vscode-awaui validation checks passed.');
