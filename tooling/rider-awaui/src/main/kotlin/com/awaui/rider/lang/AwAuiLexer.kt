package com.awaui.rider.lang

import com.intellij.lexer.LexerBase
import com.intellij.psi.tree.IElementType

/**
 * Rich, stateful, zero-codegen-dependency lexer for `.awaui` files in JetBrains Rider.
 * Provides complete multi-language highlighting for:
 * - AwAUI markup tags (Component vs Intrinsic), directive attributes (`@onclick`, `@bind`, `@key`),
 *   and Tailwind v4 variants/classes inside `class="..."`
 * - Embedded C# in `@code { ... }`, `@{ ... }`, `@(...)`, `@if`/`@foreach`/`@for`/`@while`/`@switch` headers,
 *   `@using`/`@inherits`, `@onclick="..."`/`@bind="..."`, and implicit `@expr.Prop`
 * - Embedded CSS4 in `<style>` / `<style global>` blocks AND inline `style="..."` attributes
 *   (selectors, `::deep`, pseudo-classes, `@media`/`@layer`/`@keyframes`, custom properties `--var`,
 *   properties, functions `oklch()`/`var()`/`calc()`, hex colors, and numbers + units).
 */
class AwAuiLexer : LexerBase() {
    companion object {
        private const val STATE_MARKUP = 0
        private const val STATE_OPEN_TAG = 1
        private const val STATE_STYLE = 2
        private const val STATE_CODE = 3
        private const val STATE_ATTR_CLASS_DQ = 4
        private const val STATE_ATTR_CLASS_SQ = 5
        private const val STATE_ATTR_STYLE_DQ = 6
        private const val STATE_ATTR_STYLE_SQ = 7
        private const val STATE_ATTR_CSHARP_DQ = 8
        private const val STATE_ATTR_CSHARP_SQ = 9
        private const val STATE_CSHARP_PAREN = 10

        private const val ATTR_NONE = 0
        private const val ATTR_CLASS = 1
        private const val ATTR_STYLE = 2
        private const val ATTR_CSHARP = 3

        private val DIRECTIVES = setOf(
            "using", "inject", "namespace", "inherits", "implements", "typeparam", "attribute", "code"
        )
        private val CONTROL_KEYWORDS = setOf(
            "if", "foreach", "for", "while", "switch"
        )
        private val CSHARP_CONTROL_KEYWORDS = setOf(
            "if", "else", "for", "foreach", "while", "do", "switch", "case", "default",
            "break", "continue", "return", "yield", "throw", "try", "catch", "finally", "await", "when", "goto"
        )
        private val CSHARP_KEYWORDS = setOf(
            "public", "private", "protected", "internal", "static", "readonly", "const", "volatile",
            "sealed", "abstract", "virtual", "override", "partial", "async", "extern", "unsafe",
            "class", "struct", "record", "interface", "enum", "delegate", "namespace", "using",
            "void", "var", "new", "typeof", "nameof", "sizeof", "is", "as", "with", "get", "set", "init",
            "where", "required", "scoped", "file", "true", "false", "null", "this", "base",
            "bool", "byte", "sbyte", "short", "ushort", "int", "uint", "long", "ulong", "nint", "nuint",
            "float", "double", "decimal", "char", "string", "object", "dynamic",
            "in", "out", "ref", "params", "and", "or", "not"
        )
        private val CSS_UNITS = setOf(
            "px", "rem", "em", "vh", "vw", "vmin", "vmax", "dvh", "dvw", "ch", "ex",
            "cm", "mm", "in", "pt", "pc", "fr", "deg", "rad", "grad", "turn", "ms", "s", "%"
        )
    }

    private var buffer: CharSequence = ""
    private var endOffset: Int = 0
    private var tokenStart: Int = 0
    private var tokenEnd: Int = 0
    private var tokenType: IElementType? = null

    // Packed deterministically into getState() (24 bits):
    // bits 0..4   : state (0..31)
    // bit  5      : pendingStyleTag
    // bits 6..7   : pendingAttrKind (0..3)
    // bits 8..15  : depth (brace depth in STATE_CODE / STATE_STYLE, or paren depth in STATE_CSHARP_PAREN)
    private var state: Int = STATE_MARKUP
    private var pendingStyleTag: Boolean = false
    private var pendingAttrKind: Int = ATTR_NONE
    private var depth: Int = 0

    override fun start(buffer: CharSequence, startOffset: Int, endOffset: Int, initialState: Int) {
        this.buffer = buffer
        this.endOffset = endOffset
        this.tokenStart = startOffset
        this.tokenEnd = startOffset
        this.state = initialState and 0x1F
        this.pendingStyleTag = (initialState and 0x20) != 0
        this.pendingAttrKind = (initialState ushr 6) and 0x03
        this.depth = (initialState ushr 8) and 0xFF
        advance()
    }

    override fun getState(): Int =
        ((depth and 0xFF) shl 8) or
            ((pendingAttrKind and 0x03) shl 6) or
            (if (pendingStyleTag) 0x20 else 0) or
            (state and 0x1F)

    override fun getTokenType(): IElementType? = tokenType
    override fun getTokenStart(): Int = tokenStart
    override fun getTokenEnd(): Int = tokenEnd
    override fun getBufferSequence(): CharSequence = buffer
    override fun getBufferEnd(): Int = endOffset

    override fun advance() {
        tokenStart = tokenEnd
        if (tokenStart >= endOffset) {
            tokenType = null
            return
        }

        val c = buffer[tokenStart]
        if (c.isWhitespace()) {
            var p = tokenStart + 1
            while (p < endOffset && buffer[p].isWhitespace()) p++
            tokenEnd = p
            tokenType = AwAuiTokenTypes.WHITESPACE
            return
        }

        when (state) {
            STATE_STYLE -> lexStyle(inlineQuote = null)
            STATE_CODE -> lexCode(stopQuote = null, stopOnParen = false)
            STATE_CSHARP_PAREN -> lexCode(stopQuote = null, stopOnParen = true)
            STATE_OPEN_TAG -> lexOpenTag()
            STATE_ATTR_CLASS_DQ -> lexClassAttribute('"')
            STATE_ATTR_CLASS_SQ -> lexClassAttribute('\'')
            STATE_ATTR_STYLE_DQ -> lexStyle(inlineQuote = '"')
            STATE_ATTR_STYLE_SQ -> lexStyle(inlineQuote = '\'')
            STATE_ATTR_CSHARP_DQ -> lexCode(stopQuote = '"', stopOnParen = false)
            STATE_ATTR_CSHARP_SQ -> lexCode(stopQuote = '\'', stopOnParen = false)
            else -> lexMarkup()
        }
    }

    private fun lexMarkup() {
        val c = buffer[tokenStart]

        if (c == '@' && startsWith("@*")) {
            val close = indexOf("*@", tokenStart + 2)
            tokenEnd = if (close >= 0) close + 2 else endOffset
            tokenType = AwAuiTokenTypes.COMMENT
            return
        }

        if (c == '<' && startsWith("<!--")) {
            val close = indexOf("-->", tokenStart + 4)
            tokenEnd = if (close >= 0) close + 3 else endOffset
            tokenType = AwAuiTokenTypes.COMMENT
            return
        }

        if (c == '@' && startsWith("@@")) {
            tokenEnd = tokenStart + 2
            tokenType = AwAuiTokenTypes.ENTITY
            return
        }

        if (c == '@' && startsWith("@:")) {
            tokenEnd = tokenStart + 2
            tokenType = AwAuiTokenTypes.TRANSITION_AT
            return
        }

        // @directives, @code, @controlFlow, @(, @{, @expr
        if (c == '@') {
            var p = tokenStart + 1
            if (p < endOffset && buffer[p] == '(') {
                tokenEnd = p
                tokenType = AwAuiTokenTypes.TRANSITION_AT
                state = STATE_CSHARP_PAREN
                depth = 0
                return
            }
            if (p < endOffset && buffer[p] == '{') {
                tokenEnd = p
                tokenType = AwAuiTokenTypes.TRANSITION_AT
                state = STATE_CODE
                depth = 0
                return
            }
            while (p < endOffset && (buffer[p].isLetterOrDigit() || buffer[p] == '_')) p++
            if (p > tokenStart + 1) {
                val word = buffer.subSequence(tokenStart + 1, p).toString()
                tokenEnd = p
                tokenType = when {
                    word == "code" -> {
                        state = STATE_CODE
                        depth = 0
                        AwAuiTokenTypes.DIRECTIVE
                    }
                    word in DIRECTIVES -> AwAuiTokenTypes.DIRECTIVE
                    word in CONTROL_KEYWORDS -> {
                        // Look ahead for `(` to enter C# paren expression lexing
                        var k = p
                        while (k < endOffset && (buffer[k] == ' ' || buffer[k] == '\t')) k++
                        if (k < endOffset && buffer[k] == '(') {
                            state = STATE_CSHARP_PAREN
                            depth = 0
                        }
                        AwAuiTokenTypes.CONTROL_KEYWORD
                    }
                    else -> AwAuiTokenTypes.CSHARP_PROPERTY
                }
                return
            }
            tokenEnd = tokenStart + 1
            tokenType = AwAuiTokenTypes.TRANSITION_AT
            return
        }

        // Standalone `else` after closing `}` in markup (followed by `{` or `if`)
        if (c == 'e' && isControlElseAtTokenStart()) {
            tokenEnd = tokenStart + 4
            tokenType = AwAuiTokenTypes.CONTROL_KEYWORD
            return
        }

        // Tags: <tag, </tag, <>, </>
        if (c == '<') {
            if (startsWith("</")) {
                tokenEnd = tokenStart + 2
                tokenType = AwAuiTokenTypes.TAG_BRACKET
                state = STATE_OPEN_TAG
                pendingAttrKind = ATTR_NONE
                return
            }
            if (tokenStart + 1 < endOffset && (buffer[tokenStart + 1].isLetter() || buffer[tokenStart + 1] == '>')) {
                tokenEnd = tokenStart + 1
                tokenType = AwAuiTokenTypes.TAG_BRACKET
                state = STATE_OPEN_TAG
                pendingAttrKind = ATTR_NONE
                return
            }
        }

        when (c) {
            '{' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.LBRACE; return }
            '}' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.RBRACE; return }
            '(' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.LPAREN; return }
            ')' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.RPAREN; return }
            '[' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.LBRACKET; return }
            ']' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.RBRACKET; return }
        }

        if (c == '&') {
            var p = tokenStart + 1
            while (p < endOffset && (buffer[p].isLetterOrDigit() || buffer[p] == '#')) p++
            if (p < endOffset && buffer[p] == ';') {
                tokenEnd = p + 1
                tokenType = AwAuiTokenTypes.ENTITY
                return
            }
        }

        var p = tokenStart + 1
        while (p < endOffset) {
            val ch = buffer[p]
            if (ch.isWhitespace() || ch == '@' || ch == '<' || ch == '{' || ch == '}' || ch == '&') break
            p++
        }
        tokenEnd = p
        tokenType = AwAuiTokenTypes.TEXT
    }

    private fun lexOpenTag() {
        val c = buffer[tokenStart]

        if (startsWith("/>")) {
            tokenEnd = tokenStart + 2
            tokenType = AwAuiTokenTypes.TAG_BRACKET
            pendingStyleTag = false
            pendingAttrKind = ATTR_NONE
            state = STATE_MARKUP
            return
        }
        if (c == '>') {
            tokenEnd = tokenStart + 1
            tokenType = AwAuiTokenTypes.TAG_BRACKET
            pendingAttrKind = ATTR_NONE
            if (pendingStyleTag) {
                state = STATE_STYLE
                depth = 0
            } else {
                state = STATE_MARKUP
            }
            pendingStyleTag = false
            return
        }
        if (c == '=') {
            tokenEnd = tokenStart + 1
            tokenType = AwAuiTokenTypes.OPERATOR
            return
        }
        if (c == '"' || c == '\'') {
            when (pendingAttrKind) {
                ATTR_CLASS -> {
                    tokenEnd = tokenStart + 1
                    tokenType = AwAuiTokenTypes.STRING
                    pendingAttrKind = ATTR_NONE
                    state = if (c == '"') STATE_ATTR_CLASS_DQ else STATE_ATTR_CLASS_SQ
                    return
                }
                ATTR_STYLE -> {
                    tokenEnd = tokenStart + 1
                    tokenType = AwAuiTokenTypes.STRING
                    pendingAttrKind = ATTR_NONE
                    state = if (c == '"') STATE_ATTR_STYLE_DQ else STATE_ATTR_STYLE_SQ
                    depth = 1 // Inside inline style declaration context
                    return
                }
                ATTR_CSHARP -> {
                    tokenEnd = tokenStart + 1
                    tokenType = AwAuiTokenTypes.STRING
                    pendingAttrKind = ATTR_NONE
                    state = if (c == '"') STATE_ATTR_CSHARP_DQ else STATE_ATTR_CSHARP_SQ
                    return
                }
                else -> {
                    // Highlight C# expression attribute values like Document="@Vbi.ArrowUpRight" or Visible="@(count > 0)"
                    if (tokenStart + 2 < endOffset && buffer[tokenStart + 1] == '@') {
                        val afterAt = buffer[tokenStart + 2]
                        if (afterAt.isLetter() || afterAt == '_' || afterAt == '(') {
                            tokenEnd = tokenStart + 1
                            tokenType = AwAuiTokenTypes.STRING
                            pendingAttrKind = ATTR_NONE
                            state = if (c == '"') STATE_ATTR_CSHARP_DQ else STATE_ATTR_CSHARP_SQ
                            return
                        }
                    }
                    var p = tokenStart + 1
                    while (p < endOffset && buffer[p] != c) p++
                    if (p < endOffset) p++
                    tokenEnd = p
                    tokenType = AwAuiTokenTypes.STRING
                    return
                }
            }
        }
        if (c == '@') {
            var p = tokenStart + 1
            while (p < endOffset && (buffer[p].isLetterOrDigit() || buffer[p] == '-' || buffer[p] == '_' || buffer[p] == ':')) p++
            tokenEnd = p
            pendingAttrKind = ATTR_CSHARP
            tokenType = AwAuiTokenTypes.DIRECTIVE_ATTRIBUTE
            return
        }
        if (c.isLetter() || c == '_') {
            var p = tokenStart + 1
            while (p < endOffset && (buffer[p].isLetterOrDigit() || buffer[p] == '-' || buffer[p] == '_' || buffer[p] == '.')) p++
            val word = buffer.subSequence(tokenStart, p).toString()
            tokenEnd = p
            val isOpenTagName = tokenStart >= 1 && buffer[tokenStart - 1] == '<'
            val isCloseTagName = tokenStart >= 2 && buffer[tokenStart - 2] == '<' && buffer[tokenStart - 1] == '/'
            if (isOpenTagName) {
                pendingStyleTag = word.equals("style", ignoreCase = true)
                pendingAttrKind = ATTR_NONE
            } else if (isCloseTagName) {
                pendingStyleTag = false
                pendingAttrKind = ATTR_NONE
            }
            if (isOpenTagName || isCloseTagName) {
                tokenType = if (c.isUpperCase()) AwAuiTokenTypes.COMPONENT_TAG else AwAuiTokenTypes.INTRINSIC_TAG
            } else {
                pendingAttrKind = when (word.lowercase()) {
                    "class" -> ATTR_CLASS
                    "style" -> ATTR_STYLE
                    else -> ATTR_NONE
                }
                tokenType = AwAuiTokenTypes.ATTRIBUTE_NAME
            }
            return
        }

        tokenEnd = tokenStart + 1
        tokenType = AwAuiTokenTypes.OPERATOR
    }

    private fun lexClassAttribute(quote: Char) {
        val c = buffer[tokenStart]
        if (c == quote) {
            tokenEnd = tokenStart + 1
            tokenType = AwAuiTokenTypes.STRING
            state = STATE_OPEN_TAG
            return
        }
        if (c == '@') {
            var p = tokenStart + 1
            while (p < endOffset && buffer[p] != quote && !buffer[p].isWhitespace() && buffer[p] != ')') {
                p++
            }
            tokenEnd = p
            tokenType = AwAuiTokenTypes.TRANSITION_AT
            return
        }
        // Read one non-whitespace Tailwind token (split variant prefix `dark:hover:` from utility class)
        var p = tokenStart
        var bracketDepth = 0
        var lastColon = -1
        while (p < endOffset && !buffer[p].isWhitespace() && buffer[p] != quote) {
            when (buffer[p]) {
                '[' -> bracketDepth++
                ']' -> bracketDepth = maxOf(0, bracketDepth - 1)
                ':' -> if (bracketDepth == 0) lastColon = p
            }
            p++
        }
        if (lastColon > tokenStart) {
            tokenEnd = lastColon + 1
            tokenType = AwAuiTokenTypes.TAILWIND_VARIANT
            return
        }
        tokenEnd = maxOf(tokenStart + 1, p)
        tokenType = AwAuiTokenTypes.TAILWIND_CLASS
    }

    private fun lexStyle(inlineQuote: Char?) {
        val c = buffer[tokenStart]
        if (inlineQuote != null && c == inlineQuote) {
            tokenEnd = tokenStart + 1
            tokenType = AwAuiTokenTypes.STRING
            state = STATE_OPEN_TAG
            depth = 0
            return
        }
        if (inlineQuote == null && isClosingStyleTag()) {
            tokenEnd = tokenStart + 2
            tokenType = AwAuiTokenTypes.TAG_BRACKET
            state = STATE_OPEN_TAG
            depth = 0
            return
        }
        if (c == '/' && startsWith("/*")) {
            val close = indexOf("*/", tokenStart + 2)
            tokenEnd = if (close >= 0) close + 2 else endOffset
            tokenType = AwAuiTokenTypes.COMMENT
            return
        }
        if (c == '"' || c == '\'') {
            var p = tokenStart + 1
            while (p < endOffset && buffer[p] != c) {
                if (buffer[p] == '\\' && p + 1 < endOffset) p += 2 else p++
            }
            if (p < endOffset) p++
            tokenEnd = p
            tokenType = AwAuiTokenTypes.STRING
            return
        }
        when (c) {
            '{' -> {
                depth = minOf(250, depth + 1)
                tokenEnd = tokenStart + 1
                tokenType = AwAuiTokenTypes.LBRACE
                return
            }
            '}' -> {
                depth = maxOf(0, depth - 1)
                tokenEnd = tokenStart + 1
                tokenType = AwAuiTokenTypes.RBRACE
                return
            }
            '(' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.LPAREN; return }
            ')' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.RPAREN; return }
            '[' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.LBRACKET; return }
            ']' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.RBRACKET; return }
            ';', ',', '&', '>', '+', '~' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.OPERATOR; return }
        }
        // CSS @media, @layer, @keyframes, @container, @property, @theme, @apply
        if (c == '@') {
            var p = tokenStart + 1
            while (p < endOffset && (buffer[p].isLetterOrDigit() || buffer[p] == '-')) p++
            tokenEnd = p
            tokenType = AwAuiTokenTypes.CSS_AT_RULE
            return
        }
        // !important
        if (c == '!' && startsWith("!important")) {
            tokenEnd = tokenStart + 10
            tokenType = AwAuiTokenTypes.CSS_AT_RULE
            return
        }
        // Pseudo-elements ::deep, ::before and pseudo-classes :hover, :focus-visible
        if (c == ':') {
            var p = tokenStart + 1
            if (p < endOffset && buffer[p] == ':') p++
            if (p < endOffset && (buffer[p].isLetter() || buffer[p] == '-')) {
                while (p < endOffset && (buffer[p].isLetterOrDigit() || buffer[p] == '-' || buffer[p] == '_')) p++
                tokenEnd = p
                tokenType = AwAuiTokenTypes.CSS_PSEUDO
                return
            }
            tokenEnd = tokenStart + 1
            tokenType = AwAuiTokenTypes.OPERATOR
            return
        }
        // Class selector `.panel`
        if (c == '.' && tokenStart + 1 < endOffset && (buffer[tokenStart + 1].isLetter() || buffer[tokenStart + 1] == '_' || buffer[tokenStart + 1] == '-')) {
            var p = tokenStart + 2
            while (p < endOffset && (buffer[p].isLetterOrDigit() || buffer[p] == '-' || buffer[p] == '_')) p++
            tokenEnd = p
            tokenType = AwAuiTokenTypes.CSS_SELECTOR
            return
        }
        // Hex color `#38bdf8` vs ID selector `#draft`
        if (c == '#') {
            var p = tokenStart + 1
            while (p < endOffset && (buffer[p].isLetterOrDigit() || buffer[p] == '-' || buffer[p] == '_')) p++
            val body = buffer.subSequence(tokenStart + 1, p)
            val isHex = (body.length == 3 || body.length == 4 || body.length == 6 || body.length == 8) &&
                body.all { it in '0'..'9' || it in 'a'..'f' || it in 'A'..'F' }
            tokenEnd = p
            tokenType = if (depth > 0 && isHex) AwAuiTokenTypes.CSS_COLOR else AwAuiTokenTypes.CSS_SELECTOR
            return
        }
        // CSS custom property `--accent-color`
        if (c == '-' && startsWith("--")) {
            var p = tokenStart + 2
            while (p < endOffset && (buffer[p].isLetterOrDigit() || buffer[p] == '-' || buffer[p] == '_')) p++
            tokenEnd = p
            tokenType = AwAuiTokenTypes.CSS_VARIABLE
            return
        }
        // Number + optional unit (`12px`, `1.5rem`, `100%`, `-4px`)
        if (c.isDigit() || (c == '-' && tokenStart + 1 < endOffset && buffer[tokenStart + 1].isDigit())) {
            var p = tokenStart + 1
            while (p < endOffset && (buffer[p].isDigit() || buffer[p] == '.')) p++
            tokenEnd = p
            tokenType = AwAuiTokenTypes.NUMBER
            return
        }
        // CSS unit directly following a number (e.g. `px`, `rem`, `%`)
        if (c == '%') {
            tokenEnd = tokenStart + 1
            tokenType = AwAuiTokenTypes.CSS_UNIT
            return
        }
        if (c.isLetter() || c == '-') {
            var p = tokenStart + 1
            while (p < endOffset && (buffer[p].isLetterOrDigit() || buffer[p] == '-' || buffer[p] == '_')) p++
            val word = buffer.subSequence(tokenStart, p).toString()
            tokenEnd = p
            if (tokenStart > 0 && buffer[tokenStart - 1].isDigit() && word.lowercase() in CSS_UNITS) {
                tokenType = AwAuiTokenTypes.CSS_UNIT
                return
            }
            if (p < endOffset && buffer[p] == '(') {
                tokenType = AwAuiTokenTypes.CSS_FUNCTION
                return
            }
            var k = p
            while (k < endOffset && buffer[k] == ' ') k++
            if (depth > 0 && k < endOffset && buffer[k] == ':' && (k + 1 >= endOffset || buffer[k + 1] != ':')) {
                tokenType = AwAuiTokenTypes.CSS_PROPERTY
                return
            }
            tokenType = if (depth > 0) AwAuiTokenTypes.CSS_VALUE else AwAuiTokenTypes.CSS_SELECTOR
            return
        }

        tokenEnd = tokenStart + 1
        tokenType = AwAuiTokenTypes.OPERATOR
    }

    private fun lexCode(stopQuote: Char?, stopOnParen: Boolean) {
        val c = buffer[tokenStart]

        if (stopQuote != null && c == stopQuote) {
            tokenEnd = tokenStart + 1
            tokenType = AwAuiTokenTypes.STRING
            state = STATE_OPEN_TAG
            return
        }

        if (stopQuote != null && c == '@' && tokenStart + 1 < endOffset) {
            val next = buffer[tokenStart + 1]
            if (next.isLetter() || next == '_' || next == '(') {
                tokenEnd = tokenStart + 1
                tokenType = AwAuiTokenTypes.TRANSITION_AT
                return
            }
        }

        if (c == '/' && startsWith("//")) {
            var p = tokenStart + 2
            while (p < endOffset && buffer[p] != '\n') p++
            tokenEnd = p
            tokenType = AwAuiTokenTypes.LINE_COMMENT
            return
        }
        if (c == '/' && startsWith("/*")) {
            val close = indexOf("*/", tokenStart + 2)
            tokenEnd = if (close >= 0) close + 2 else endOffset
            tokenType = AwAuiTokenTypes.COMMENT
            return
        }
        if (startsWith("\"\"\"")) {
            val close = indexOf("\"\"\"", tokenStart + 3)
            tokenEnd = if (close >= 0) close + 3 else endOffset
            tokenType = AwAuiTokenTypes.STRING
            return
        }
        val quoteChar = when {
            c == '"' || c == '\'' -> c
            (c == '@' || c == '$') && tokenStart + 1 < endOffset && buffer[tokenStart + 1] == '"' -> '"'
            ((c == '$' && tokenStart + 2 < endOffset && buffer[tokenStart + 1] == '@' && buffer[tokenStart + 2] == '"') ||
                (c == '@' && tokenStart + 2 < endOffset && buffer[tokenStart + 1] == '$' && buffer[tokenStart + 2] == '"')) -> '"'
            else -> null
        }
        if (quoteChar != null && (stopQuote == null || quoteChar != stopQuote)) {
            val isVerbatim = c == '@' || (c == '$' && tokenStart + 1 < endOffset && buffer[tokenStart + 1] == '@')
            val quotePos = when {
                c == '"' || c == '\'' -> tokenStart
                (c == '$' && tokenStart + 1 < endOffset && buffer[tokenStart + 1] == '@') ||
                    (c == '@' && tokenStart + 1 < endOffset && buffer[tokenStart + 1] == '$') -> tokenStart + 2
                else -> tokenStart + 1
            }
            val quote = buffer[quotePos]
            var p = quotePos + 1
            while (p < endOffset) {
                if (buffer[p] == quote) {
                    if (isVerbatim && p + 1 < endOffset && buffer[p + 1] == quote) { p += 2; continue }
                    p++
                    break
                }
                if (!isVerbatim && buffer[p] == '\\' && p + 1 < endOffset) p += 2 else p++
            }
            tokenEnd = p
            tokenType = AwAuiTokenTypes.STRING
            return
        }
        if (c == '{') {
            if (!stopOnParen && stopQuote == null) depth = minOf(250, depth + 1)
            tokenEnd = tokenStart + 1
            tokenType = AwAuiTokenTypes.LBRACE
            return
        }
        if (c == '}') {
            if (!stopOnParen && stopQuote == null) {
                depth = maxOf(0, depth - 1)
                if (depth == 0) state = STATE_MARKUP
            }
            tokenEnd = tokenStart + 1
            tokenType = AwAuiTokenTypes.RBRACE
            return
        }
        if (c == '(') {
            if (stopOnParen) depth = minOf(250, depth + 1)
            tokenEnd = tokenStart + 1
            tokenType = AwAuiTokenTypes.LPAREN
            return
        }
        if (c == ')') {
            if (stopOnParen) {
                depth = maxOf(0, depth - 1)
                if (depth == 0) state = STATE_MARKUP
            }
            tokenEnd = tokenStart + 1
            tokenType = AwAuiTokenTypes.RPAREN
            return
        }
        if (c == '[') { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.LBRACKET; return }
        if (c == ']') { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.RBRACKET; return }
        if (c == '.') { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.DOT; return }

        if (c == '=' && startsWith("=>")) {
            tokenEnd = tokenStart + 2
            tokenType = AwAuiTokenTypes.OPERATOR
            return
        }

        if (c.isDigit()) {
            var p = tokenStart + 1
            while (p < endOffset && (buffer[p].isLetterOrDigit() || buffer[p] == '.' || buffer[p] == '_')) p++
            tokenEnd = p
            tokenType = AwAuiTokenTypes.NUMBER
            return
        }

        if (c.isLetter() || c == '_') {
            var p = tokenStart + 1
            while (p < endOffset && (buffer[p].isLetterOrDigit() || buffer[p] == '_')) p++
            val word = buffer.subSequence(tokenStart, p).toString()
            tokenEnd = p
            val precededByDot = tokenStart > 0 && buffer[tokenStart - 1] == '.'
            var k = p
            while (k < endOffset && (buffer[k] == ' ' || buffer[k] == '\t')) k++
            val followedByParen = k < endOffset && buffer[k] == '('

            tokenType = when {
                word in CSHARP_CONTROL_KEYWORDS -> AwAuiTokenTypes.CSHARP_CONTROL_KEYWORD
                word in CSHARP_KEYWORDS -> AwAuiTokenTypes.CSHARP_KEYWORD
                followedByParen -> AwAuiTokenTypes.CSHARP_METHOD
                precededByDot -> AwAuiTokenTypes.CSHARP_PROPERTY
                word[0].isUpperCase() -> AwAuiTokenTypes.CSHARP_TYPE
                else -> AwAuiTokenTypes.IDENTIFIER
            }
            return
        }

        tokenEnd = tokenStart + 1
        tokenType = AwAuiTokenTypes.OPERATOR
    }

    private fun isControlElseAtTokenStart(): Boolean {
        if (!startsWith("else") || !isWordBoundary(tokenStart + 4)) return false
        var prev = tokenStart - 1
        while (prev >= 0 && buffer[prev].isWhitespace()) prev--
        if (prev < 0 || buffer[prev] != '}') return false

        var next = tokenStart + 4
        while (next < endOffset && buffer[next].isWhitespace()) next++
        if (next >= endOffset) return false
        if (buffer[next] == '{') return true
        return next + 2 <= endOffset &&
            buffer[next] == 'i' &&
            buffer[next + 1] == 'f' &&
            isWordBoundary(next + 2)
    }

    private fun isClosingStyleTag(): Boolean {
        if (tokenStart + 7 > endOffset) return false
        if (buffer[tokenStart] != '<' || buffer[tokenStart + 1] != '/') return false
        val tag = "style"
        for (i in tag.indices) {
            if (buffer[tokenStart + 2 + i].lowercaseChar() != tag[i]) return false
        }
        var p = tokenStart + 7
        while (p < endOffset && buffer[p].isWhitespace()) p++
        return p < endOffset && buffer[p] == '>'
    }

    private fun isWordBoundary(pos: Int): Boolean =
        pos >= endOffset || (!buffer[pos].isLetterOrDigit() && buffer[pos] != '_')

    private fun startsWith(prefix: String): Boolean {
        if (tokenStart + prefix.length > endOffset) return false
        for (i in prefix.indices) {
            if (buffer[tokenStart + i] != prefix[i]) return false
        }
        return true
    }

    private fun indexOf(needle: String, from: Int): Int {
        val max = endOffset - needle.length
        var i = from
        while (i <= max) {
            var matched = true
            for (j in needle.indices) {
                if (buffer[i + j] != needle[j]) { matched = false; break }
            }
            if (matched) return i
            i++
        }
        return -1
    }
}
