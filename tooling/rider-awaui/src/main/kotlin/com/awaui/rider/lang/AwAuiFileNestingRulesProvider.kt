package com.awaui.rider.lang

import com.intellij.ide.projectView.ProjectViewNestingRulesProvider

/**
 * Automatically nests `.awaui.cs`, `.awaui.css`, and `.awaui.global.css` sidecar files
 * underneath their matching `.awaui` component in Rider's Project & Solution Explorer.
 */
class AwAuiFileNestingRulesProvider : ProjectViewNestingRulesProvider {
    override fun addFileNestingRules(consumer: ProjectViewNestingRulesProvider.Consumer) {
        consumer.addNestingRule(".awaui", ".awaui.cs")
        consumer.addNestingRule(".awaui", ".awaui.css")
        consumer.addNestingRule(".awaui", ".awaui.global.css")
    }
}
