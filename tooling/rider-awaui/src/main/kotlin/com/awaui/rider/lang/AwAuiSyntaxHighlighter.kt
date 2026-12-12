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
    // Resolve IntelliJ / Rider's native HTML highlight keys by name so markup tags, brackets,
    // attributes, and CSS selectors match native HTML/CSS highlighting across every Rider theme
    // (Dark, Islands Dark, Darcula, Rider Dark, Light, and third-party themes) without extra module deps.
    private val NATIVE_HTML_TAG = TextAttributesKey.find("HTML_TAG")
    private val NATIVE_HTML_TAG_NAME = TextAttributesKey.find("HTML_TAG_NAME")
    private val NATIVE_HTML_ATTRIBUTE_NAME = TextAttributesKey.find("HTML_ATTRIBUTE_NAME")

    // AwAUI Directives & Markup
    val DIRECTIVE = createTextAttributesKey("AWAUI_DIRECTIVE", DefaultLanguageHighlighterColors.METADATA)
    val CONTROL_KEYWORD = createTextAttributesKey("AWAUI_CONTROL_KEYWORD", DefaultLanguageHighlighterColors.KEYWORD)
    val TRANSITION_AT = createTextAttributesKey("AWAUI_TRANSITION_AT", DefaultLanguageHighlighterColors.METADATA)
    val TAG_BRACKET = createTextAttributesKey("AWAUI_TAG_BRACKET", NATIVE_HTML_TAG)
    val INTRINSIC_TAG = createTextAttributesKey("AWAUI_INTRINSIC_TAG", NATIVE_HTML_TAG_NAME)
    val COMPONENT_TAG = createTextAttributesKey("AWAUI_COMPONENT_TAG", DefaultLanguageHighlighterColors.FUNCTION_DECLARATION)
    val ATTRIBUTE_NAME = createTextAttributesKey("AWAUI_ATTRIBUTE_NAME", NATIVE_HTML_ATTRIBUTE_NAME)
    val DIRECTIVE_ATTRIBUTE = createTextAttributesKey("AWAUI_DIRECTIVE_ATTRIBUTE", DefaultLanguageHighlighterColors.METADATA)
    val TAILWIND_VARIANT = createTextAttributesKey("AWAUI_TAILWIND_VARIANT", DefaultLanguageHighlighterColors.STATIC_FIELD)
    val TAILWIND_CLASS = createTextAttributesKey("AWAUI_TAILWIND_CLASS", DefaultLanguageHighlighterColors.STRING)
    val ENTITY = createTextAttributesKey("AWAUI_ENTITY", DefaultLanguageHighlighterColors.MARKUP_ENTITY)

    // Embedded C#
    val CSHARP_KEYWORD = createTextAttributesKey("AWAUI_CSHARP_KEYWORD", DefaultLanguageHighlighterColors.KEYWORD)
    val CSHARP_CONTROL_KEYWORD = createTextAttributesKey("AWAUI_CSHARP_CONTROL_KEYWORD", DefaultLanguageHighlighterColors.KEYWORD)
    val CSHARP_TYPE = createTextAttributesKey("AWAUI_CSHARP_TYPE", DefaultLanguageHighlighterColors.PREDEFINED_SYMBOL)
    val CSHARP_METHOD = createTextAttributesKey("AWAUI_CSHARP_METHOD", DefaultLanguageHighlighterColors.FUNCTION_DECLARATION)
    val CSHARP_PROPERTY = createTextAttributesKey("AWAUI_CSHARP_PROPERTY", DefaultLanguageHighlighterColors.INSTANCE_FIELD)

    // Embedded CSS4
    val CSS_SELECTOR = createTextAttributesKey("AWAUI_CSS_SELECTOR", NATIVE_HTML_TAG_NAME)
    val CSS_PSEUDO = createTextAttributesKey("AWAUI_CSS_PSEUDO", DefaultLanguageHighlighterColors.METADATA)
    val CSS_AT_RULE = createTextAttributesKey("AWAUI_CSS_AT_RULE", DefaultLanguageHighlighterColors.KEYWORD)
    val CSS_PROPERTY = createTextAttributesKey("AWAUI_CSS_PROPERTY", DefaultLanguageHighlighterColors.INSTANCE_FIELD)
    val CSS_VARIABLE = createTextAttributesKey("AWAUI_CSS_VARIABLE", DefaultLanguageHighlighterColors.STATIC_FIELD)
    val CSS_FUNCTION = createTextAttributesKey("AWAUI_CSS_FUNCTION", DefaultLanguageHighlighterColors.FUNCTION_DECLARATION)
    val CSS_COLOR = createTextAttributesKey("AWAUI_CSS_COLOR", DefaultLanguageHighlighterColors.CONSTANT)
    val CSS_UNIT = createTextAttributesKey("AWAUI_CSS_UNIT", DefaultLanguageHighlighterColors.KEYWORD)
    val CSS_VALUE = createTextAttributesKey("AWAUI_CSS_VALUE", DefaultLanguageHighlighterColors.PREDEFINED_SYMBOL)

    // Common
    val STRING = createTextAttributesKey("AWAUI_STRING", DefaultLanguageHighlighterColors.STRING)
    val NUMBER = createTextAttributesKey("AWAUI_NUMBER", DefaultLanguageHighlighterColors.NUMBER)
    val OPERATOR = createTextAttributesKey("AWAUI_OPERATOR", DefaultLanguageHighlighterColors.OPERATION_SIGN)
    val LINE_COMMENT = createTextAttributesKey("AWAUI_LINE_COMMENT", DefaultLanguageHighlighterColors.LINE_COMMENT)
    val COMMENT = createTextAttributesKey("AWAUI_COMMENT", DefaultLanguageHighlighterColors.BLOCK_COMMENT)
    val BRACES = createTextAttributesKey("AWAUI_BRACES", DefaultLanguageHighlighterColors.BRACES)
    val PARENTHESES = createTextAttributesKey("AWAUI_PARENTHESES", DefaultLanguageHighlighterColors.PARENTHESES)
    val BRACKETS = createTextAttributesKey("AWAUI_BRACKETS", DefaultLanguageHighlighterColors.BRACKETS)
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
        AwAuiTokenTypes.TAILWIND_VARIANT -> pack(AwAuiHighlighterKeys.TAILWIND_VARIANT)
        AwAuiTokenTypes.TAILWIND_CLASS -> pack(AwAuiHighlighterKeys.TAILWIND_CLASS)
        AwAuiTokenTypes.ENTITY -> pack(AwAuiHighlighterKeys.ENTITY)
        AwAuiTokenTypes.CSHARP_KEYWORD -> pack(AwAuiHighlighterKeys.CSHARP_KEYWORD)
        AwAuiTokenTypes.CSHARP_CONTROL_KEYWORD -> pack(AwAuiHighlighterKeys.CSHARP_CONTROL_KEYWORD)
        AwAuiTokenTypes.CSHARP_TYPE -> pack(AwAuiHighlighterKeys.CSHARP_TYPE)
        AwAuiTokenTypes.CSHARP_METHOD -> pack(AwAuiHighlighterKeys.CSHARP_METHOD)
        AwAuiTokenTypes.CSHARP_PROPERTY -> pack(AwAuiHighlighterKeys.CSHARP_PROPERTY)
        AwAuiTokenTypes.CSS_SELECTOR -> pack(AwAuiHighlighterKeys.CSS_SELECTOR)
        AwAuiTokenTypes.CSS_PSEUDO -> pack(AwAuiHighlighterKeys.CSS_PSEUDO)
        AwAuiTokenTypes.CSS_AT_RULE -> pack(AwAuiHighlighterKeys.CSS_AT_RULE)
        AwAuiTokenTypes.CSS_PROPERTY -> pack(AwAuiHighlighterKeys.CSS_PROPERTY)
        AwAuiTokenTypes.CSS_VARIABLE -> pack(AwAuiHighlighterKeys.CSS_VARIABLE)
        AwAuiTokenTypes.CSS_FUNCTION -> pack(AwAuiHighlighterKeys.CSS_FUNCTION)
        AwAuiTokenTypes.CSS_COLOR -> pack(AwAuiHighlighterKeys.CSS_COLOR)
        AwAuiTokenTypes.CSS_UNIT -> pack(AwAuiHighlighterKeys.CSS_UNIT)
        AwAuiTokenTypes.CSS_VALUE -> pack(AwAuiHighlighterKeys.CSS_VALUE)
        AwAuiTokenTypes.STRING -> pack(AwAuiHighlighterKeys.STRING)
        AwAuiTokenTypes.NUMBER -> pack(AwAuiHighlighterKeys.NUMBER)
        AwAuiTokenTypes.OPERATOR -> pack(AwAuiHighlighterKeys.OPERATOR)
        AwAuiTokenTypes.LINE_COMMENT -> pack(AwAuiHighlighterKeys.LINE_COMMENT)
        AwAuiTokenTypes.COMMENT -> pack(AwAuiHighlighterKeys.COMMENT)
        AwAuiTokenTypes.LBRACE, AwAuiTokenTypes.RBRACE -> pack(AwAuiHighlighterKeys.BRACES)
        AwAuiTokenTypes.LPAREN, AwAuiTokenTypes.RPAREN -> pack(AwAuiHighlighterKeys.PARENTHESES)
        AwAuiTokenTypes.LBRACKET, AwAuiTokenTypes.RBRACKET -> pack(AwAuiHighlighterKeys.BRACKETS)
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
        AttributesDescriptor("AwAUI//Directive (@using, @code)", AwAuiHighlighterKeys.DIRECTIVE),
        AttributesDescriptor("AwAUI//Control flow (@if, @foreach)", AwAuiHighlighterKeys.CONTROL_KEYWORD),
        AttributesDescriptor("AwAUI//Transition (@)", AwAuiHighlighterKeys.TRANSITION_AT),
        AttributesDescriptor("Markup//Component tag (<Button>)", AwAuiHighlighterKeys.COMPONENT_TAG),
        AttributesDescriptor("Markup//Intrinsic tag (<div>)", AwAuiHighlighterKeys.INTRINSIC_TAG),
        AttributesDescriptor("Markup//Tag brackets (< >)", AwAuiHighlighterKeys.TAG_BRACKET),
        AttributesDescriptor("Markup//Directive attribute (@onclick, @bind)", AwAuiHighlighterKeys.DIRECTIVE_ATTRIBUTE),
        AttributesDescriptor("Markup//Attribute name", AwAuiHighlighterKeys.ATTRIBUTE_NAME),
        AttributesDescriptor("Tailwind//Variant prefix (dark:, hover:)", AwAuiHighlighterKeys.TAILWIND_VARIANT),
        AttributesDescriptor("Tailwind//Utility class", AwAuiHighlighterKeys.TAILWIND_CLASS),
        AttributesDescriptor("C#//Keyword", AwAuiHighlighterKeys.CSHARP_KEYWORD),
        AttributesDescriptor("C#//Control keyword", AwAuiHighlighterKeys.CSHARP_CONTROL_KEYWORD),
        AttributesDescriptor("C#//Type reference", AwAuiHighlighterKeys.CSHARP_TYPE),
        AttributesDescriptor("C#//Method call", AwAuiHighlighterKeys.CSHARP_METHOD),
        AttributesDescriptor("C#//Property / member", AwAuiHighlighterKeys.CSHARP_PROPERTY),
        AttributesDescriptor("CSS//Selector (.card, #app)", AwAuiHighlighterKeys.CSS_SELECTOR),
        AttributesDescriptor("CSS//Pseudo-class / ::deep", AwAuiHighlighterKeys.CSS_PSEUDO),
        AttributesDescriptor("CSS//At-rule (@media, @layer)", AwAuiHighlighterKeys.CSS_AT_RULE),
        AttributesDescriptor("CSS//Property name", AwAuiHighlighterKeys.CSS_PROPERTY),
        AttributesDescriptor("CSS//Custom property (--var)", AwAuiHighlighterKeys.CSS_VARIABLE),
        AttributesDescriptor("CSS//Function (var, oklch, calc)", AwAuiHighlighterKeys.CSS_FUNCTION),
        AttributesDescriptor("CSS//Hex color", AwAuiHighlighterKeys.CSS_COLOR),
        AttributesDescriptor("CSS//Unit (px, rem, %)", AwAuiHighlighterKeys.CSS_UNIT),
        AttributesDescriptor("CSS//Value keyword", AwAuiHighlighterKeys.CSS_VALUE),
        AttributesDescriptor("Common//String literal", AwAuiHighlighterKeys.STRING),
        AttributesDescriptor("Common//Number", AwAuiHighlighterKeys.NUMBER),
        AttributesDescriptor("Common//Comment", AwAuiHighlighterKeys.COMMENT)
    )

    override fun getIcon(): Icon = AwAuiFileType.INSTANCE.icon
    override fun getHighlighter(): SyntaxHighlighter = AwAuiSyntaxHighlighter()
    override fun getDemoText(): String = """
        @using System
        @* AwAUI Counter Component *@
        <div class="flex gap-4 p-4 dark:bg-slate-900 hover:shadow-lg" style="color: #38bdf8; padding: 12px;">
            <Button IsAccent="true" @onclick="() => Increment(1)">Clicks: @count.Value</Button>
            @if (count.Value > 0) {
                <text>Active!</text>
            }
        </div>
        @code {
            // Reactive state
            private readonly State<int> count = new(0);
            private void Increment(int step) => count.Value += step;
        }
        <style>
            @media (min-width: 640px) {
                .card:hover {
                    --accent: #38bdf8;
                    display: flex;
                    padding: calc(12px + 0.5rem);
                    background: var(--accent);
                }
            }
        </style>
    """.trimIndent()

    override fun getAdditionalHighlightingTagToDescriptorMap(): Map<String, TextAttributesKey>? = null
    override fun getAttributeDescriptors(): Array<AttributesDescriptor> = descriptors
    override fun getColorDescriptors(): Array<ColorDescriptor> = ColorDescriptor.EMPTY_ARRAY
    override fun getDisplayName(): String = "AwAUI"
}
