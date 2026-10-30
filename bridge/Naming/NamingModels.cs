using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge.Naming;

// Mirrors the BimSyntax add-in's profile file (%APPDATA%\FrataTools\BimSyntax\profiles\*.bimsyntax)
// and its embedded Defaults.<lang>.json. Property names match case-insensitively on deserialization.

public sealed class NamingField
{
    public string Label               { get; set; } = string.Empty;
    public string FieldType           { get; set; } = string.Empty; // "Catalog" | "Free" (legacy: Catalogo | Libre)
    public bool   IsRequired          { get; set; } = true;
    public string DefaultValue        { get; set; } = string.Empty;
    public string CatalogGroup        { get; set; } = string.Empty;
    public string AllowedCharacters   { get; set; } = string.Empty;
    public string ForbiddenCharacters { get; set; } = string.Empty;
    public int?   MaxLength           { get; set; }
    public string SeparatorBefore     { get; set; } = string.Empty;

    public bool IsFree => FieldType is "Free" or "Libre";
}

public sealed class CatalogItem
{
    public string Code        { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool   IsActive    { get; set; } = true;
}

public sealed class CatalogGroup
{
    public string            Name  { get; set; } = string.Empty;
    public List<CatalogItem> Items { get; set; } = [];
}

/// <summary>Property names are the ones BimSyntax writes, so a file saved here opens unchanged in the add-in.</summary>
public sealed class NamingProfile
{
    [JsonProperty("name")]              public string                                 Name              { get; set; } = "Default";
    [JsonProperty("separator")]         public string                                 Separator         { get; set; } = "-";
    [JsonProperty("globalNamePattern")] public string                                 GlobalNamePattern { get; set; } = string.Empty;
    [JsonProperty("generalRule")]       public List<NamingField>                      GeneralRule       { get; set; } = [];
    [JsonProperty("scopeOverrides")]    public Dictionary<string, List<NamingField>>  ScopeOverrides    { get; set; } = [];
    [JsonProperty("catalogGroups")]     public List<CatalogGroup>                     CatalogGroups     { get; set; } = [];

    /// <summary>Keys this tool does not know (from a newer BimSyntax); kept so saving never drops them.</summary>
    [JsonExtensionData] public IDictionary<string, JToken> Unknown { get; set; }
}

public sealed class NamingDefaults
{
    public List<CatalogGroup> CatalogGroups     { get; set; } = [];
    public List<NamingField>  GeneralRule       { get; set; } = [];
    public string             GlobalNamePattern { get; set; } = string.Empty;
}

/// <summary>A profile resolved for one scope: the effective fields, the separator and a catalog lookup.</summary>
public sealed class NamingRuleSet
{
    public NamingRuleSet(NamingProfile profile, IReadOnlyList<NamingField> fields, IReadOnlyList<CatalogGroup> catalogs)
    {
        Profile  = profile;
        Fields   = fields;
        Catalogs = catalogs;
    }

    public NamingProfile             Profile  { get; }
    public IReadOnlyList<NamingField> Fields  { get; }
    public IReadOnlyList<CatalogGroup> Catalogs { get; }

    public string SeparatorBefore(NamingField field) =>
        string.IsNullOrEmpty(field.SeparatorBefore) ? Profile.Separator : field.SeparatorBefore;

    public CatalogGroup FindCatalog(string name) =>
        Catalogs.FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));
}

public sealed record NamingIssue(string Code, string Field, string Detail);
