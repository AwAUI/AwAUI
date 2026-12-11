package com.awaui.rider.lang

import com.intellij.lexer.LexerBase
import com.intellij.psi.tree.IElementType

/**
 * Stateful, zero-codegen-dependency lexer for `.awaui` files.
 * Handles Markup tags (Component vs Intrinsic), directive attributes (`@onclick`, `@bind`, `@key`),
 * `@code { ... }`, `<style>` / `<style global>`, control flow (`@if`/`@foreach`/`@for`/`@while`/`@switch`),
 * `@:` line text, C# raw/verbatim/interpolated strings, and `@* ... *@` / `<!-- ... -->` comments.
 */
class AwAuiLexer : LexerBase() {
    companion object {
        private const val STATE_MARKUP = 0
        private const val STATE_OPEN_TAG = 1
        private const val STATE_STYLE = 2
        private const val STATE_CODE = 3

        private val DIRECTIVES = setOf(
            "using", "namespace", "inherits", "implements", "typeparam", "attribute", "code"
        )
        private val CONTROL_KEYWORDS = setOf(
            "if", "foreach", "for", "while", "switch"
        )
        private val CSHARP_KEYWORDS = setOf(
            "public", "private", "protected", "internal", "static", "readonly", "const",
            "class", "struct", "record", "interface", "enum", "void", "var", "new",
            "return", "if", "else", "for", "foreach", "while", "switch", "case", "default", "break",
            "async", "await", "true", "false", "null", "this", "base", "get", "set", "init",
            "int", "string", "bool", "double", "float", "decimal", "object", "long", "in", "out", "ref"
        )
    }

    private var buffer: CharSequence = ""
    private var endOffset: Int = 0
    private var tokenStart: Int = 0
    private var tokenEnd: Int = 0
    private var tokenType: IElementType? = null
    private var state: Int = STATE_MARKUP
    private var codeBraceDepth: Int = 0
    private var pendingStyleTag: Boolean = false

    override fun start(buffer: CharSequence, startOffset: Int, endOffset: Int, initialState: Int) {
        this.buffer = buffer
        this.endOffset = endOffset
        this.tokenStart = startOffset
        this.tokenEnd = startOffset
        this.state = initialState and 0x7F
        this.pendingStyleTag = (initialState and 0x80) != 0
        this.codeBraceDepth = (initialState ushr 8)
        advance()
    }

    override fun getState(): Int = (codeBraceDepth shl 8) or (if (pendingStyleTag) 0x80 else 0) or (state and 0x7F)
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
            STATE_STYLE -> lexStyle()
            STATE_CODE -> lexCode()
            STATE_OPEN_TAG -> lexOpenTag()
            else -> lexMarkup()
        }
    }

    private fun lexMarkup() {
        val c = buffer[tokenStart]

        // Razor block comment @* ... *@
        if (c == '@' && startsWith("@*")) {
            val close = indexOf("*@", tokenStart + 2)
            tokenEnd = if (close >= 0) close + 2 else endOffset
            tokenType = AwAuiTokenTypes.COMMENT
            return
        }

        // HTML comment <!-- ... -->
        if (c == '<' && startsWith("<!--")) {
            val close = indexOf("-->", tokenStart + 4)
            tokenEnd = if (close >= 0) close + 3 else endOffset
            tokenType = AwAuiTokenTypes.COMMENT
            return
        }

        // Escaped @@
        if (c == '@' && startsWith("@@")) {
            tokenEnd = tokenStart + 2
            tokenType = AwAuiTokenTypes.ENTITY
            return
        }

        // Line text @:
        if (c == '@' && startsWith("@:")) {
            tokenEnd = tokenStart + 2
            tokenType = AwAuiTokenTypes.TRANSITION_AT
            return
        }

        // @directives, @code, @controlFlow, @(, @{, @expr
        if (c == '@') {
            var p = tokenStart + 1
            if (p < endOffset && (buffer[p] == '(' || buffer[p] == '{')) {
                tokenEnd = p
                tokenType = AwAuiTokenTypes.TRANSITION_AT
                return
            }
            while (p < endOffset && (buffer[p].isLetterOrDigit() || buffer[p] == '_')) p++
            if (p > tokenStart + 1) {
                val word = buffer.subSequence(tokenStart + 1, p).toString()
                tokenEnd = p
                tokenType = when {
                    word == "code" -> {
                        state = STATE_CODE
                        codeBraceDepth = 0
                        AwAuiTokenTypes.DIRECTIVE
                    }
                    word in DIRECTIVES -> AwAuiTokenTypes.DIRECTIVE
                    word in CONTROL_KEYWORDS -> AwAuiTokenTypes.CONTROL_KEYWORD
                    else -> AwAuiTokenTypes.IDENTIFIER
                }
                return
            }
            tokenEnd = tokenStart + 1
            tokenType = AwAuiTokenTypes.TRANSITION_AT
            return
        }

        // Tags: <tag, </tag, <>, </>
        if (c == '<') {
            if (startsWith("</")) {
                tokenEnd = tokenStart + 2
                tokenType = AwAuiTokenTypes.TAG_BRACKET
                state = STATE_OPEN_TAG
                return
            }
            if (tokenStart + 1 < endOffset && (buffer[tokenStart + 1].isLetter() || buffer[tokenStart + 1] == '>')) {
                tokenEnd = tokenStart + 1
                tokenType = AwAuiTokenTypes.TAG_BRACKET
                state = STATE_OPEN_TAG
                return
            }
        }

        // Braces / Parens
        when (c) {
            '{' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.LBRACE; return }
            '}' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.RBRACE; return }
            '(' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.LPAREN; return }
            ')' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.RPAREN; return }
            '[' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.LBRACKET; return }
            ']' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.RBRACKET; return }
        }

        // HTML entities &amp; &#123;
        if (c == '&') {
            var p = tokenStart + 1
            while (p < endOffset && (buffer[p].isLetterOrDigit() || buffer[p] == '#')) p++
            if (p < endOffset && buffer[p] == ';') {
                tokenEnd = p + 1
                tokenType = AwAuiTokenTypes.ENTITY
                return
            }
        }

        // Plain markup text up to next special delimiter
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
            state = STATE_MARKUP
            return
        }
        if (c == '>') {
            tokenEnd = tokenStart + 1
            tokenType = AwAuiTokenTypes.TAG_BRACKET
            state = if (pendingStyleTag) STATE_STYLE else STATE_MARKUP
            pendingStyleTag = false
            return
        }
        if (c == '=') {
            tokenEnd = tokenStart + 1
            tokenType = AwAuiTokenTypes.OPERATOR
            return
        }
        if (c == '"' || c == '\'') {
            var p = tokenStart + 1
            while (p < endOffset && buffer[p] != c) p++
            if (p < endOffset) p++
            tokenEnd = p
            tokenType = AwAuiTokenTypes.STRING
            return
        }
        if (c == '@') {
            var p = tokenStart + 1
            while (p < endOffset && (buffer[p].isLetterOrDigit() || buffer[p] == '-' || buffer[p] == '_' || buffer[p] == ':')) p++
            tokenEnd = p
            tokenType = AwAuiTokenTypes.DIRECTIVE_ATTRIBUTE
            return
        }
        if (c.isLetter() || c == '_') {
            var p = tokenStart + 1
            while (p < endOffset && (buffer[p].isLetterOrDigit() || buffer[p] == '-' || buffer[p] == '_' || buffer[p] == '.')) p++
            tokenEnd = p
            // Right after `<` or `</` -> tag name
            val isOpenTagName = tokenStart >= 1 && buffer[tokenStart - 1] == '<'
            val isCloseTagName = tokenStart >= 2 && buffer[tokenStart - 2] == '<' && buffer[tokenStart - 1] == '/'
            if (isOpenTagName) {
                val word = buffer.subSequence(tokenStart, p).toString()
                pendingStyleTag = word == "style"
            } else if (isCloseTagName) {
                pendingStyleTag = false
            }
            tokenType = if (isOpenTagName || isCloseTagName) {
                if (c.isUpperCase()) AwAuiTokenTypes.COMPONENT_TAG else AwAuiTokenTypes.INTRINSIC_TAG
            } else {
                AwAuiTokenTypes.ATTRIBUTE_NAME
            }
            return
        }

        tokenEnd = tokenStart + 1
        tokenType = AwAuiTokenTypes.OPERATOR
    }

    private fun lexStyle() {
        if (startsWith("</style>")) {
            tokenEnd = tokenStart + 2
            tokenType = AwAuiTokenTypes.TAG_BRACKET
            state = STATE_OPEN_TAG
            return
        }
        val c = buffer[tokenStart]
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
            '{' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.LBRACE; return }
            '}' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.RBRACE; return }
            '(' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.LPAREN; return }
            ')' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.RPAREN; return }
            ':', ';', ',', '.' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.OPERATOR; return }
        }
        if (c == '@') {
            var p = tokenStart + 1
            while (p < endOffset && (buffer[p].isLetterOrDigit() || buffer[p] == '-')) p++
            tokenEnd = p
            tokenType = AwAuiTokenTypes.DIRECTIVE
            return
        }
        if (c.isLetter() || c == '-') {
            var p = tokenStart + 1
            while (p < endOffset && (buffer[p].isLetterOrDigit() || buffer[p] == '-' || buffer[p] == '_')) p++
            tokenEnd = p
            // Property if followed by ':'
            var k = p
            while (k < endOffset && buffer[k] == ' ') k++
            tokenType = if (k < endOffset && buffer[k] == ':') AwAuiTokenTypes.CSS_PROPERTY else AwAuiTokenTypes.IDENTIFIER
            return
        }
        if (c.isDigit() || c == '#') {
            var p = tokenStart + 1
            while (p < endOffset && (buffer[p].isLetterOrDigit() || buffer[p] == '.' || buffer[p] == '%')) p++
            tokenEnd = p
            tokenType = AwAuiTokenTypes.NUMBER
            return
        }
        tokenEnd = tokenStart + 1
        tokenType = AwAuiTokenTypes.TEXT
    }

    private fun lexCode() {
        val c = buffer[tokenStart]

        if (c == '/' && startsWith("//")) {
            var p = tokenStart + 2
            while (p < endOffset && buffer[p] != '\n') p++
            tokenEnd = p
            tokenType = AwAuiTokenTypes.COMMENT
            return
        }
        if (c == '/' && startsWith("/*")) {
            val close = indexOf("*/", tokenStart + 2)
            tokenEnd = if (close >= 0) close + 2 else endOffset
            tokenType = AwAuiTokenTypes.COMMENT
            return
        }
        // Raw string literal """..."""
        if (startsWith("\"\"\"")) {
            val close = indexOf("\"\"\"", tokenStart + 3)
            tokenEnd = if (close >= 0) close + 3 else endOffset
            tokenType = AwAuiTokenTypes.STRING
            return
        }
        // Verbatim / interpolated / standard strings
        if (c == '"' || c == '\'' || ((c == '@' || c == '$') && tokenStart + 1 < endOffset && buffer[tokenStart + 1] == '"')) {
            val isVerbatim = c == '@'
            val quotePos = if (c == '@' || c == '$') tokenStart + 1 else tokenStart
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
            codeBraceDepth++
            tokenEnd = tokenStart + 1
            tokenType = AwAuiTokenTypes.LBRACE
            return
        }
        if (c == '}') {
            codeBraceDepth = maxOf(0, codeBraceDepth - 1)
            if (codeBraceDepth == 0) state = STATE_MARKUP
            tokenEnd = tokenStart + 1
            tokenType = AwAuiTokenTypes.RBRACE
            return
        }
        when (c) {
            '(' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.LPAREN; return }
            ')' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.RPAREN; return }
            '[' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.LBRACKET; return }
            ']' -> { tokenEnd = tokenStart + 1; tokenType = AwAuiTokenTypes.RBRACKET; return }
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
            tokenType = if (word in CSHARP_KEYWORDS) AwAuiTokenTypes.CSHARP_KEYWORD else AwAuiTokenTypes.IDENTIFIER
            return
        }

        tokenEnd = tokenStart + 1
        tokenType = AwAuiTokenTypes.OPERATOR
    }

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
