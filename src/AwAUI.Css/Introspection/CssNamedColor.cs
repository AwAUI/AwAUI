using System.Globalization;

namespace AwAUI.Css.Introspection;

/// <summary>CSS 命名色及其 sRGB 分量（IDE 的色块预览与补全使用）。</summary>
public readonly struct CssNamedColor
{
    internal CssNamedColor(string name, uint rgb)
    {
        Name = name;
        Rgb = rgb;
    }

    /// <summary>ASCII 小写的颜色名（如 <c>rebeccapurple</c>）。</summary>
    public string Name { get; }

    /// <summary>打包的 sRGB 值 <c>0xRRGGBB</c>（不含 alpha，均为不透明）。</summary>
    public uint Rgb { get; }

    /// <summary>红色分量 0–255。</summary>
    public byte R => (byte)(Rgb >> 16);

    /// <summary>绿色分量 0–255。</summary>
    public byte G => (byte)(Rgb >> 8);

    /// <summary>蓝色分量 0–255。</summary>
    public byte B => (byte)Rgb;

    /// <summary>形如 <c>#ff0000</c> 的十六进制文本。</summary>
    public string ToHexString() => "#" + Rgb.ToString("X6", CultureInfo.InvariantCulture);

    public override string ToString() => Name;
}
