package com.awaui.rider.lang

import com.intellij.lang.Language
import com.intellij.openapi.fileTypes.LanguageFileType
import com.intellij.icons.AllIcons
import javax.swing.Icon

object AwAuiLanguage : Language("AwAUI") {
    override fun getDisplayName(): String = "AwAUI"
}

class AwAuiFileType private constructor() : LanguageFileType(AwAuiLanguage) {
    override fun getName(): String = "AwAUI"
    override fun getDescription(): String = "AwAUI single-file UI component"
    override fun getDefaultExtension(): String = "awaui"
    override fun getIcon(): Icon = AllIcons.FileTypes.Xml

    companion object {
        @JvmField
        val INSTANCE = AwAuiFileType()
    }
}
