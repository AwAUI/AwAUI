package com.awaui.rider.lang

import com.intellij.psi.tree.IElementType

class AwAuiTokenType(debugName: String) : IElementType(debugName, AwAuiLanguage) {
    override fun toString(): String = "AwAuiTokenType.${super.toString()}"
}

object AwAuiTokenTypes {
    val DIRECTIVE = AwAuiTokenType("DIRECTIVE")
    val CONTROL_KEYWORD = AwAuiTokenType("CONTROL_KEYWORD")
    val TRANSITION_AT = AwAuiTokenType("TRANSITION_AT")
    val TAG_BRACKET = AwAuiTokenType("TAG_BRACKET")
    val INTRINSIC_TAG = AwAuiTokenType("INTRINSIC_TAG")
    val COMPONENT_TAG = AwAuiTokenType("COMPONENT_TAG")
    val ATTRIBUTE_NAME = AwAuiTokenType("ATTRIBUTE_NAME")
    val DIRECTIVE_ATTRIBUTE = AwAuiTokenType("DIRECTIVE_ATTRIBUTE")
    val STRING = AwAuiTokenType("STRING")
    val NUMBER = AwAuiTokenType("NUMBER")
    val CSHARP_KEYWORD = AwAuiTokenType("CSHARP_KEYWORD")
    val CSS_PROPERTY = AwAuiTokenType("CSS_PROPERTY")
    val IDENTIFIER = AwAuiTokenType("IDENTIFIER")
    val COMMENT = AwAuiTokenType("COMMENT")
    val ENTITY = AwAuiTokenType("ENTITY")
    val LBRACE = AwAuiTokenType("LBRACE")
    val RBRACE = AwAuiTokenType("RBRACE")
    val LPAREN = AwAuiTokenType("LPAREN")
    val RPAREN = AwAuiTokenType("RPAREN")
    val LBRACKET = AwAuiTokenType("LBRACKET")
    val RBRACKET = AwAuiTokenType("RBRACKET")
    val OPERATOR = AwAuiTokenType("OPERATOR")
    val TEXT = AwAuiTokenType("TEXT")
    val WHITESPACE = AwAuiTokenType("WHITESPACE")
}
