package com.awaui.rider.lang

import com.intellij.lang.BracePair
import com.intellij.lang.Commenter
import com.intellij.lang.PairedBraceMatcher
import com.intellij.lexer.Lexer
import com.intellij.openapi.editor.DefaultLanguageHighlighterColors
import com.intellij.openapi.editor.colors.TextAttributesKey
import com.intellij.openapi.editor.colors.TextAttributesKey.createTextAttributesKey
import com.intellij.openapi.fileTypes.SyntaxHighlighter
import com.intellij.openapi.fileTypes.SyntaxHighlighterBase
import com.intellij.openapi.fileTypes.SyntaxHighlighterFactory
import com.intellij.openapi.options.colors.AttributesDescriptor
import com.intellij.openapi.options.colors.ColorDescriptor
import com.intellij.openapi.options.colors.ColorSettingsPage
import com.intellij.openapi.project.Project
import com.intellij.openapi.vfs.VirtualFile
import com.intellij.psi.PsiFile
import com.intellij.psi.tree.IElementType
import javax.swing.Icon

object AwAuiHighlighterKeys {
    val DIRECTIVE = createTextAttributesKey("AWAUI_DIRECTIVE", DefaultLanguageHighlighterColors.METADATA)
    val CONTROL_KEYWORD = createTextAttributesKey("AWAUI_CONTROL_KEYWORD", DefaultLanguageHighlighterColors.KEYWORD)
    val TRANSITION_AT = createTextAttributesKey("AWAUI_TRANSITION_AT", DefaultLanguageHighlighterColors.METADATA)
    val TAG_BRACKET = createTextAttributesKey("AWAUI_TAG_BRACKET", DefaultLanguageHighlighterColors.MARKUP_TAG)
    val INTRINSIC_TAG = createTextAttributesKey("AWAUI_INTRINSIC_TAG", DefaultLanguageHighlighterColors.KEYWORD)
    val COMPONENT_TAG = createTextAttributesKey("AWAUI_COMPONENT_TAG", DefaultLanguageHighlighterColors.CLASS_NAME)
    val ATTRIBUTE_NAME = createTextAttributesKey("AWAUI_ATTRIBUTE_NAME", DefaultLanguageHighlighterColors.MARKUP_ATTRIBUTE)
    val DIRECTIVE_ATTRIBUTE = createTextAttributesKey("AWAUI_DIRECTIVE_ATTRIBUTE", DefaultLanguageHighlighterColors.METADATA)
    val STRING = createTextAttributesKey("AWAUI_STRING", DefaultLanguageHighlighterColors.STRING)
    val NUMBER = createTextAttributesKey("AWAUI_NUMBER", DefaultLanguageHighlighterColors.NUMBER)
    val CSHARP_KEYWORD = createTextAttributesKey("AWAUI_CSHARP_KEYWORD", DefaultLanguageHighlighterColors.KEYWORD)
    val CSS_PROPERTY = createTextAttributesKey("AWAUI_CSS_PROPERTY", DefaultLanguageHighlighterColors.INSTANCE_FIELD)
    val COMMENT = createTextAttributesKey("AWAUI_COMMENT", DefaultLanguageHighlighterColors.BLOCK_COMMENT)
    val ENTITY = createTextAttributesKey("AWAUI_ENTITY", DefaultLanguageHighlighterColors.MARKUP_ENTITY)
    val BRACES = createTextAttributesKey("AWAUI_BRACES", DefaultLanguageHighlighterColors.BRACES)
}

class AwAuiSyntaxHighlighter : SyntaxHighlighterBase() {
    override fun getHighlightingLexer(): Lexer = AwAuiLexer()

    override fun getTokenHighlights(tokenType: IElementType): Array<TextAttributesKey> = when (tokenType) {
        AwAuiTokenTypes.DIRECTIVE -> pack(AwAuiHighlighterKeys.DIRECTIVE)
        AwAuiTokenTypes.CONTROL_KEYWORD -> pack(AwAuiHighlighterKeys.CONTROL_KEYWORD)
        AwAuiTokenTypes.TRANSITION_AT -> pack(AwAuiHighlighterKeys.TRANSITION_AT)
        AwAuiTokenTypes.TAG_BRACKET -> pack(AwAuiHighlighterKeys.TAG_BRACKET)
        AwAuiTokenTypes.INTRINSIC_TAG -> pack(AwAuiHighlighterKeys.INTRINSIC_TAG)
        AwAuiTokenTypes.COMPONENT_TAG -> pack(AwAuiHighlighterKeys.COMPONENT_TAG)
        AwAuiTokenTypes.ATTRIBUTE_NAME -> pack(AwAuiHighlighterKeys.ATTRIBUTE_NAME)
        AwAuiTokenTypes.DIRECTIVE_ATTRIBUTE -> pack(AwAuiHighlighterKeys.DIRECTIVE_ATTRIBUTE)
        AwAuiTokenTypes.STRING -> pack(AwAuiHighlighterKeys.STRING)
        AwAuiTokenTypes.NUMBER -> pack(AwAuiHighlighterKeys.NUMBER)
        AwAuiTokenTypes.CSHARP_KEYWORD -> pack(AwAuiHighlighterKeys.CSHARP_KEYWORD)
        AwAuiTokenTypes.CSS_PROPERTY -> pack(AwAuiHighlighterKeys.CSS_PROPERTY)
        AwAuiTokenTypes.COMMENT -> pack(AwAuiHighlighterKeys.COMMENT)
        AwAuiTokenTypes.ENTITY -> pack(AwAuiHighlighterKeys.ENTITY)
        AwAuiTokenTypes.LBRACE, AwAuiTokenTypes.RBRACE -> pack(AwAuiHighlighterKeys.BRACES)
        else -> TextAttributesKey.EMPTY_ARRAY
    }
}

class AwAuiSyntaxHighlighterFactory : SyntaxHighlighterFactory() {
    override fun getSyntaxHighlighter(project: Project?, virtualFile: VirtualFile?): SyntaxHighlighter =
        AwAuiSyntaxHighlighter()
}

class AwAuiBraceMatcher : PairedBraceMatcher {
    private val pairs = arrayOf(
        BracePair(AwAuiTokenTypes.LBRACE, AwAuiTokenTypes.RBRACE, true),
        BracePair(AwAuiTokenTypes.LPAREN, AwAuiTokenTypes.RPAREN, false),
        BracePair(AwAuiTokenTypes.LBRACKET, AwAuiTokenTypes.RBRACKET, false)
    )
    override fun getPairs(): Array<BracePair> = pairs
    override fun isPairedBracesAllowedBeforeType(lbraceType: IElementType, contextType: IElementType?): Boolean = true
    override fun getCodeConstructStart(file: PsiFile, openingBraceOffset: Int): Int = openingBraceOffset
}

class AwAuiCommenter : Commenter {
    override fun getLineCommentPrefix(): String? = null
    override fun getBlockCommentPrefix(): String = "@*"
    override fun getBlockCommentSuffix(): String = "*@"
    override fun getCommentedBlockCommentPrefix(): String? = null
    override fun getCommentedBlockCommentSuffix(): String? = null
}

class AwAuiColorSettingsPage : ColorSettingsPage {
    private val descriptors = arrayOf(
        AttributesDescriptor("Directive (@using, @code)", AwAuiHighlighterKeys.DIRECTIVE),
        AttributesDescriptor("Control flow (@if, @foreach)", AwAuiHighlighterKeys.CONTROL_KEYWORD),
        AttributesDescriptor("Component tag (<Button>)", AwAuiHighlighterKeys.COMPONENT_TAG),
        AttributesDescriptor("Intrinsic tag (<div>)", AwAuiHighlighterKeys.INTRINSIC_TAG),
        AttributesDescriptor("Directive attribute (@onclick, @bind)", AwAuiHighlighterKeys.DIRECTIVE_ATTRIBUTE),
        AttributesDescriptor("Attribute name", AwAuiHighlighterKeys.ATTRIBUTE_NAME),
        AttributesDescriptor("CSS property", AwAuiHighlighterKeys.CSS_PROPERTY),
        AttributesDescriptor("C# keyword", AwAuiHighlighterKeys.CSHARP_KEYWORD),
        AttributesDescriptor("String literal", AwAuiHighlighterKeys.STRING),
        AttributesDescriptor("Comment", AwAuiHighlighterKeys.COMMENT)
    )

    override fun getIcon(): Icon = AwAuiFileType.INSTANCE.icon
    override fun getHighlighter(): SyntaxHighlighter = AwAuiSyntaxHighlighter()
    override fun getDemoText(): String = """
        @using System
        @* AwAUI Counter Component *@
        <div class="flex gap-4 p-4">
            <ActionPill Label="Clicks: @count.Value" @onclick="Increment" />
            @if (count.Value > 0) {
                <text>Active!</text>
            }
        </div>
        @code {
            private readonly State<int> count = new(0);
            private void Increment() => count.Value++;
        }
        <style>
            .card { display: flex; padding: 12px; }
        </style>
    """.trimIndent()

    override fun getAdditionalHighlightingTagToDescriptorMap(): Map<String, TextAttributesKey>? = null
    override fun getAttributeDescriptors(): Array<AttributesDescriptor> = descriptors
    override fun getColorDescriptors(): Array<ColorDescriptor> = ColorDescriptor.EMPTY_ARRAY
    override fun getDisplayName(): String = "AwAUI"
}
