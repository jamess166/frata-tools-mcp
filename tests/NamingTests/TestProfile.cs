using FrataToolsMcpBridge.Naming;

namespace NamingTests;

/// <summary>A small profile shaped like the user's BimSyntax "Default": Discipline-Use-Subtype-Element-Description, separator "-".</summary>
internal static class TestProfile
{
    public static NamingProfile Create(bool withOwnCatalogs = true) => new()
    {
        Name      = "Test",
        Separator = "-",
        GeneralRule =
        [
            Catalog("Discipline", "Discipline", "ARQ"),
            Catalog("Use", "Use", "DOC"),
            new NamingField { Label = "Description", FieldType = "Free", IsRequired = false, AllowedCharacters = " _'()", MaxLength = 30 },
        ],
        CatalogGroups = withOwnCatalogs ? Catalogs() : [],
    };

    public static List<CatalogGroup> Catalogs() =>
    [
        Group("Discipline", ("ARQ", "Arquitectura", true), ("EST", "Estructura", true), ("OLD", "Obsoleto", false)),
        Group("Use", ("DOC", "Documentacion", true), ("DES", "Diseno", true)),
    ];

    public static NamingDefaults Defaults() => new() { CatalogGroups = Catalogs() };

    public static NamingRuleSet Rules(NamingProfile profile = null)
    {
        profile ??= Create();
        return new NamingRuleSet(profile, profile.GeneralRule, profile.CatalogGroups);
    }

    private static NamingField Catalog(string label, string group, string defaultValue) =>
        new() { Label = label, FieldType = "Catalog", IsRequired = true, CatalogGroup = group, DefaultValue = defaultValue };

    private static CatalogGroup Group(string name, params (string Code, string Description, bool Active)[] items) => new()
    {
        Name  = name,
        Items = items.Select(i => new CatalogItem { Code = i.Code, Description = i.Description, IsActive = i.Active }).ToList(),
    };
}
