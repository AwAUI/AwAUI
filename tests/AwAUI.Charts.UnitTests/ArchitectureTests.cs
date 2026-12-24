using System;
using System.Linq;
using System.Reflection;
using Xunit;

namespace AwAUI.Charts.UnitTests;

public sealed class ArchitectureTests
{
    static readonly string[] Allowed =
    {
        "AwAUI.Foundation",
        "AwAUI.Graphics",
        "AwAUI.UI",
        "AwAUI.Controls",
    };

    static Assembly Charts => typeof(ChartBase).Assembly;

    [Fact]
    public void Only_references_allowed_layers()
    {
        var refs = Charts.GetReferencedAssemblies()
            .Select(r => r.Name!)
            .Where(n => n.StartsWith("AwAUI", StringComparison.Ordinal))
            .ToArray();
        var illegal = refs.Except(Allowed).ToArray();
        Assert.True(illegal.Length == 0, "AwAUI.Charts must not reference: " + string.Join(", ", illegal));
    }

    [Fact]
    public void No_third_party_dependencies()
    {
        var thirdParty = Charts.GetReferencedAssemblies()
            .Select(r => r.Name!)
            .Where(n => !n.StartsWith("AwAUI", StringComparison.Ordinal)
                        && !n.StartsWith("System", StringComparison.Ordinal)
                        && n != "netstandard" && n != "mscorlib")
            .ToArray();
        Assert.True(thirdParty.Length == 0, "Third-party dependencies: " + string.Join(", ", thirdParty));
    }

    [Fact]
    public void No_public_interfaces()
    {
        var interfaces = Charts.GetExportedTypes()
            .Where(t => t.IsInterface)
            .Select(t => t.FullName)
            .ToArray();
        Assert.True(interfaces.Length == 0, "Public interfaces found: " + string.Join(", ", interfaces));
    }

    [Fact]
    public void Public_type_names_do_not_collide_with_Shadcn()
    {
        // 应用常在 _Imports.awaui 中同时 @using 两个包；根命名空间出现同名公开类型，引用处就会报 CS0104（#209）
        var shadcn = typeof(AwAUI.Shadcn.ChartDataSeries).Assembly.GetExportedTypes()
            .Where(t => t.Namespace == "AwAUI.Shadcn" && !t.IsNested)
            .Select(t => t.Name);
        var shared = Charts.GetExportedTypes()
            .Where(t => t.Namespace == "AwAUI.Charts" && !t.IsNested)
            .Select(t => t.Name)
            .Intersect(shadcn)
            .ToArray();
        Assert.True(shared.Length == 0, "Public in both AwAUI.Charts and AwAUI.Shadcn: " + string.Join(", ", shared));
    }
}
