package com.awaui.rider.lang

import com.intellij.extapi.psi.ASTWrapperPsiElement
import com.intellij.extapi.psi.PsiFileBase
import com.intellij.lang.ASTNode
import com.intellij.lang.ParserDefinition
import com.intellij.lang.PsiBuilder
import com.intellij.lang.PsiParser
import com.intellij.lang.folding.FoldingBuilderEx
import com.intellij.lang.folding.FoldingDescriptor
import com.intellij.lexer.Lexer
import com.intellij.openapi.editor.Document
import com.intellij.openapi.fileTypes.FileType
import com.intellij.openapi.project.DumbAware
import com.intellij.openapi.project.Project
import com.intellij.openapi.util.TextRange
import com.intellij.psi.FileViewProvider
import com.intellij.psi.PsiElement
import com.intellij.psi.PsiFile
import com.intellij.psi.tree.IElementType
import com.intellij.psi.tree.IFileElementType
import com.intellij.psi.tree.TokenSet

class AwAuiPsiFile(viewProvider: FileViewProvider) : PsiFileBase(viewProvider, AwAuiLanguage) {
    override fun getFileType(): FileType = AwAuiFileType.INSTANCE
    override fun toString(): String = "AwAUI File"
}

/**
 * Lightweight parser definition so IntelliJ / Rider binds `.awaui` files to [AwAuiLanguage]
 * (enabling [AwAuiFoldingBuilder], [AwAuiBraceMatcher], [AwAuiCommenter], and LSP integrations).
 */
class AwAuiParserDefinition : ParserDefinition {
    companion object {
        val FILE = IFileElementType(AwAuiLanguage)
        val WHITE_SPACES = TokenSet.create(AwAuiTokenTypes.WHITESPACE)
        val COMMENTS = TokenSet.create(AwAuiTokenTypes.COMMENT, AwAuiTokenTypes.LINE_COMMENT)
        val STRINGS = TokenSet.create(AwAuiTokenTypes.STRING)
    }

    override fun createLexer(project: Project?): Lexer = AwAuiLexer()

    override fun createParser(project: Project?): PsiParser = PsiParser { root: IElementType, builder: PsiBuilder ->
        val rootMarker = builder.mark()
        while (!builder.eof()) {
            builder.advanceLexer()
        }
        rootMarker.done(root)
        builder.treeBuilt
    }

    override fun getFileNodeType(): IFileElementType = FILE

    override fun getWhitespaceTokens(): TokenSet = WHITE_SPACES

    override fun getCommentTokens(): TokenSet = COMMENTS

    override fun getStringLiteralElements(): TokenSet = STRINGS

    override fun createElement(node: ASTNode): PsiElement = ASTWrapperPsiElement(node)

    override fun createFile(viewProvider: FileViewProvider): PsiFile = AwAuiPsiFile(viewProvider)
}

/**
 * Native code folding for `.awaui` files across all Rider versions (2025.1+),
 * covering multi-line markup tags, `@code`/`<style>`/control-flow `{ ... }` blocks,
 * nested C#/CSS brace blocks, and HTML/block comments.
 */
class AwAuiFoldingBuilder : FoldingBuilderEx(), DumbAware {
    override fun buildFoldRegions(root: PsiElement, document: Document, quick: Boolean): Array<FoldingDescriptor> {
        val text = document.charsSequence
        if (text.isEmpty()) return FoldingDescriptor.EMPTY_ARRAY

        val descriptors = ArrayList<FoldingDescriptor>()
        val seen = HashSet<Long>()

        fun addRegion(startOffset: Int, endOffset: Int, placeholder: String) {
            if (startOffset < 0 || endOffset > text.length || endOffset <= startOffset + 1) return
            val startLine = document.getLineNumber(startOffset)
            val endLine = document.getLineNumber(endOffset - 1)
            if (endLine <= startLine) return
            val key = (startOffset.toLong() shl 32) or (endOffset.toLong() and 0xFFFFFFFFL)
            if (seen.add(key)) {
                descriptors.add(FoldingDescriptor(root.node, TextRange(startOffset, endOffset), null, placeholder))
            }
        }

        val lexer = AwAuiLexer()
        lexer.start(text)

        val braceStack = ArrayDeque<Int>()
        data class OpenTag(val name: String, val startOffset: Int, val openEndOffset: Int)
        val tagStack = ArrayDeque<OpenTag>()

        var expectingOpenTagName = false
        var expectingCloseTagName = false
        var pendingOpenTagStart = -1
        var pendingOpenTagName: String? = null
        var pendingCloseTagName: String? = null

        while (lexer.tokenType != null) {
            val type = lexer.tokenType!!
            val start = lexer.tokenStart
            val end = lexer.tokenEnd

            when (type) {
                AwAuiTokenTypes.COMMENT -> {
                    val raw = text.subSequence(start, end)
                    val placeholder = if (raw.startsWith("<!--")) "<!-- ... -->" else "/* ... */"
                    addRegion(start, end, placeholder)
                }

                AwAuiTokenTypes.LBRACE -> {
                    braceStack.addLast(start)
                }

                AwAuiTokenTypes.RBRACE -> {
                    if (braceStack.isNotEmpty()) {
                        val openPos = braceStack.removeLast()
                        addRegion(openPos, end, "{...}")
                    }
                }

                AwAuiTokenTypes.TAG_BRACKET -> {
                    val tok = text.subSequence(start, end).toString()
                    when (tok) {
                        "<" -> {
                            expectingOpenTagName = true
                            expectingCloseTagName = false
                            pendingOpenTagStart = start
                            pendingOpenTagName = null
                        }
                        "</" -> {
                            expectingCloseTagName = true
                            expectingOpenTagName = false
                            pendingCloseTagName = null
                        }
                        "/>" -> {
                            // Self-closing tag: fold multi-line attribute list if it spans lines
                            if (pendingOpenTagStart >= 0 && pendingOpenTagName != null) {
                                addRegion(pendingOpenTagStart, end, "<$pendingOpenTagName .../>")
                            }
                            expectingOpenTagName = false
                            pendingOpenTagStart = -1
                            pendingOpenTagName = null
                        }
                        ">" -> {
                            if (pendingOpenTagStart >= 0 && pendingOpenTagName != null) {
                                tagStack.addLast(OpenTag(pendingOpenTagName!!, pendingOpenTagStart, end))
                            } else if (pendingCloseTagName != null) {
                                val closeName = pendingCloseTagName!!
                                val idx = tagStack.indexOfLast { it.name == closeName }
                                if (idx >= 0) {
                                    while (tagStack.size > idx + 1) tagStack.removeLast()
                                    val open = tagStack.removeLast()
                                    addRegion(open.startOffset, end, "<${open.name}>...</${open.name}>")
                                }
                            }
                            expectingOpenTagName = false
                            expectingCloseTagName = false
                            pendingOpenTagStart = -1
                            pendingOpenTagName = null
                            pendingCloseTagName = null
                        }
                    }
                }

                AwAuiTokenTypes.INTRINSIC_TAG, AwAuiTokenTypes.COMPONENT_TAG -> {
                    val name = text.subSequence(start, end).toString()
                    if (expectingOpenTagName) {
                        pendingOpenTagName = name
                        expectingOpenTagName = false
                    } else if (expectingCloseTagName) {
                        pendingCloseTagName = name
                        expectingCloseTagName = false
                    }
                }
            }

            lexer.advance()
        }

        return descriptors.toTypedArray()
    }

    override fun getPlaceholderText(node: ASTNode): String = "..."

    override fun isCollapsedByDefault(node: ASTNode): Boolean = false
}
