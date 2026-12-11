package com.awaui.rider.lang

import com.intellij.psi.tree.IElementType

class AwAuiTokenType(debugName: String) : IElementType(debugName, AwAuiLanguage) {
    override fun toString(): String = "AwAuiTokenType.${super.toString()}"
}

object AwAuiTokenTypes {
    // AwAUI Directives & Control Flow
    val DIRECTIVE = AwAuiTokenType("DIRECTIVE")
    val CONTROL_KEYWORD = AwAuiTokenType("CONTROL_KEYWORD")
    val TRANSITION_AT = AwAuiTokenType("TRANSITION_AT")

    // Markup Tags & Attributes
    val TAG_BRACKET = AwAuiTokenType("TAG_BRACKET")
    val INTRINSIC_TAG = AwAuiTokenType("INTRINSIC_TAG")
    val COMPONENT_TAG = AwAuiTokenType("COMPONENT_TAG")
    val ATTRIBUTE_NAME = AwAuiTokenType("ATTRIBUTE_NAME")
    val DIRECTIVE_ATTRIBUTE = AwAuiTokenType("DIRECTIVE_ATTRIBUTE")
    val TAILWIND_VARIANT = AwAuiTokenType("TAILWIND_VARIANT")
    val TAILWIND_CLASS = AwAuiTokenType("TAILWIND_CLASS")
    val ENTITY = AwAuiTokenType("ENTITY")

    // Embedded C#
    val CSHARP_KEYWORD = AwAuiTokenType("CSHARP_KEYWORD")
    val CSHARP_CONTROL_KEYWORD = AwAuiTokenType("CSHARP_CONTROL_KEYWORD")
    val CSHARP_TYPE = AwAuiTokenType("CSHARP_TYPE")
    val CSHARP_METHOD = AwAuiTokenType("CSHARP_METHOD")
    val CSHARP_PROPERTY = AwAuiTokenType("CSHARP_PROPERTY")

    // Embedded CSS4
    val CSS_SELECTOR = AwAuiTokenType("CSS_SELECTOR")
    val CSS_PSEUDO = AwAuiTokenType("CSS_PSEUDO")
    val CSS_AT_RULE = AwAuiTokenType("CSS_AT_RULE")
    val CSS_PROPERTY = AwAuiTokenType("CSS_PROPERTY")
    val CSS_VARIABLE = AwAuiTokenType("CSS_VARIABLE")
    val CSS_FUNCTION = AwAuiTokenType("CSS_FUNCTION")
    val CSS_COLOR = AwAuiTokenType("CSS_COLOR")
    val CSS_UNIT = AwAuiTokenType("CSS_UNIT")
    val CSS_VALUE = AwAuiTokenType("CSS_VALUE")

    // Common
    val STRING = AwAuiTokenType("STRING")
    val NUMBER = AwAuiTokenType("NUMBER")
    val IDENTIFIER = AwAuiTokenType("IDENTIFIER")
    val LINE_COMMENT = AwAuiTokenType("LINE_COMMENT")
    val COMMENT = AwAuiTokenType("COMMENT")
    val LBRACE = AwAuiTokenType("LBRACE")
    val RBRACE = AwAuiTokenType("RBRACE")
    val LPAREN = AwAuiTokenType("LPAREN")
    val RPAREN = AwAuiTokenType("RPAREN")
    val LBRACKET = AwAuiTokenType("LBRACKET")
    val RBRACKET = AwAuiTokenType("RBRACKET")
    val OPERATOR = AwAuiTokenType("OPERATOR")
    val DOT = AwAuiTokenType("DOT")
    val TEXT = AwAuiTokenType("TEXT")
    val WHITESPACE = AwAuiTokenType("WHITESPACE")
}
