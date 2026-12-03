using Microsoft.CodeAnalysis;

namespace AwAUI.Markup.Generator;

/// <summary>检测被编译项目引用的 AwAUI.UI 是否已有生成样式热重载所需的运行时装配。</summary>
internal static class HotReloadFeatureDetection
{
    public static bool SupportsGeneratedStyleUpdates(Compilation compilation)
    {
        var attribute = compilation.GetTypeByMetadataName("AwAUI.UI.HotReload.AwAuiHotReloadStylesAttribute");
        if (attribute is null || !compilation.IsSymbolAccessibleWithin(attribute, compilation.Assembly)) return false;
        var sheets = compilation.GetTypeByMetadataName("AwAUI.UI.AppStyleSheets");
        if (sheets is null || !compilation.IsSymbolAccessibleWithin(sheets, compilation.Assembly)) return false;

        foreach (var member in sheets.GetMembers("RegisterOrUpdate"))
        {
            if (member is IMethodSymbol { IsStatic: true, Parameters.Length: 2 } method
                && method.Parameters[0].Type.SpecialType == SpecialType.System_String
                && method.Parameters[1].Type.SpecialType == SpecialType.System_String
                && compilation.IsSymbolAccessibleWithin(method, compilation.Assembly))
                return true;
        }
        return false;
    }
}
