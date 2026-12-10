using System;
using System.Globalization;
using AwAUI.Tailwind;
using AwAUI.UI;

namespace AwAUI.Shadcn;

internal static class VisualPart
{
    internal static string MergeClasses(string? defaults, string? restClass, string? classes)
    {
        if (string.IsNullOrEmpty(restClass) && string.IsNullOrEmpty(classes))
            return defaults ?? "";
        return TailwindMerge.Cn(defaults, restClass, classes);
    }

    internal static AttributeDictionary Attributes(string slot, string? defaults, string? classes, AttributeDictionary? rest)
    {
        var attributes = new AttributeDictionary(rest);
        string? restClass = rest is null ? null : Convert.ToString(attributes["class"], CultureInfo.InvariantCulture);
        var merged = MergeClasses(defaults, restClass, classes);
        attributes["class"] = merged.Length == 0 ? null : merged;
        attributes["data-slot"] = slot;
        return attributes;
    }
}
