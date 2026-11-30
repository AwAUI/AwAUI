# AwAUI for Visual Studio Code

Language support for `.awaui` single-file components in [AwAUI](https://github.com/AwAUI/AwAUI).

## Features

- **Syntax Highlighting** (`syntaxes/awaui.tmLanguage.json`):
  - `.awaui` directives (`@using`, `@namespace`, `@inherits`, `@implements`, `@attribute`, `@typeparam`, `@inject`, `@page`, `@code`, `@functions`)
  - Control-flow directives (`@if`, `else`, `@foreach`, `@for`, `@while`, `@switch`, `@case`, `@default`, `@try`, `@catch`, `@finally`)
  - Razor-style comments (`@* ... *@`) and HTML comments (`<!-- ... -->`)
  - Embedded C# expressions (`@(...)`, `@identifier`) and `@code { ... }` / `@{ ... }` blocks delegated to `source.cs`
  - `<style>`, `<style global>`, and `<style scoped>` blocks delegated to `source.css`
  - Distinction between lowercase intrinsic tags (`<div>`, `<span>`, `<text>`, `<input>`, etc.) and PascalCase component tags (`<Button>`, `<TodoRow>`, etc.)
  - Directive attributes (`@bind`, `@bind-*`, `@on*`, `@ref`, `@key`, `@attributes`) and Tailwind `class` / `Class` attributes with embedded C# expressions
- **Completions** (`src/extension.ts`):
  - Directives (`@code`, `@using`, `@if`, `@foreach`, `@bind-`, `@ref`, `@key`, etc.)
  - Built-in elements (`div`, `span`, `text`, `img`, `input`, `textarea`, `canvas`, `svg`, `path`, and PascalCase `Div`, `Span`, `Text`, `Image`, `Button`, `Input`, `TextArea`, `Canvas`, `Svg`)
  - Common CSS, Tailwind `class`/`Class`, and ARIA attributes (`aria-*`, `role`, `data-*`)
- **Language Server Hook**:
  - Configurable `awaui.lsp.path` setting to wire up an external AwAUI Language Server when available.

## Configuration

| Setting | Default | Description |
|---|---|---|
| `awaui.lsp.path` | `""` | Path to an external AwAUI Language Server executable. |
| `awaui.completion.enabled` | `true` | Enable built-in `.awaui` completion items. |

## Development & Packaging

```bash
cd tooling/vscode-awaui

# Install dev dependencies (TypeScript & VS Code types)
npm install

# Compile TypeScript -> out/extension.js
npm run compile

# Run grammar and configuration validation tests
npm test
```

### Installing Locally

Press `F5` in VS Code with `tooling/vscode-awaui` open to launch an Extension Development Host, or package a `.vsix` file with `vsce`:

```bash
npm install -g @vscode/vsce
npm run compile
vsce package
code --install-extension vscode-awaui-0.1.0.vsix
```
