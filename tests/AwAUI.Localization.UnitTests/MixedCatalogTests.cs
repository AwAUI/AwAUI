using System.Collections.Generic;
using System.Globalization;
using AwAUI.Localization.Json;
using AwAUI.Localization.Po;
using AwAUI.Localization.Xml;
using Xunit;

namespace AwAUI.Localization.UnitTests;

public class MixedCatalogTests
{
    [Fact]
    public void Custom_source_can_override_and_relinquish_a_key_without_losing_format_fallbacks()
    {
        using var json = JsonLocalizationSource.FromString("en", """{"menu":{"save":"Save"}}""");
        using var xml = XmlLocalizationSource.FromString("fr", """<resources><string name="open">Ouvrir</string></resources>""");
        using var po = PoLocalizationSource.FromString("fr-CA", "msgid \"close\"\nmsgstr \"Fermer\"\n");
        using var custom = new OverrideSource();
        using var manager = new LocalizationManager(new CultureInfo("fr-CA"), new CultureInfo("en"));
        manager.AddSource(json).AddSource(xml).AddSource(po).AddSource(custom);

        Assert.Equal("Save", manager.T("menu.save"));
        Assert.Equal("Ouvrir", manager.T("open"));
        Assert.Equal("Fermer", manager.T("close"));
        custom.Update("Quitter");
        Assert.Equal("Quitter", manager.T("close"));
        custom.Update(null);
        Assert.Equal("Fermer", manager.T("close"));
    }

    sealed class OverrideSource : LocalizationSource
    {
        string? _value;

        public override IReadOnlyList<string> GetAvailableCultures() => ["fr-CA"];

        public override LocalizationCatalog? Load(CultureInfo culture)
        {
            if (culture.Name != "fr-CA" || _value is null) return null;
            var catalog = new LocalizationCatalog(culture);
            catalog.Set("close", _value);
            return catalog;
        }

        public void Update(string? value)
        {
            _value = value;
            RaiseChanged();
        }
    }
}
