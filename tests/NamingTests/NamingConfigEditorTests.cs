using FrataToolsMcpBridge.Naming;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace NamingTests;

public class NamingConfigEditorTests
{
    private static ConfigEditResult Apply(NamingProfile profile, string changesJson) =>
        NamingConfigEditor.Apply(profile, JArray.Parse(changesJson).OfType<JObject>().ToList(), _ => TestProfile.Defaults());

    [Fact]
    public void Adding_a_catalog_code_adds_it_and_keeps_the_original_profile_untouched()
    {
        var profile = TestProfile.Create();

        var result = Apply(profile, """[{"op":"addCatalogItem","group":"Discipline","code":"SAN","description":"Saneamiento"}]""");

        Assert.Empty(result.Errors);
        Assert.Contains(result.Profile.CatalogGroups.Single(g => g.Name == "Discipline").Items, i => i.Code == "SAN" && i.Description == "Saneamiento" && i.IsActive);
        Assert.DoesNotContain(profile.CatalogGroups.Single(g => g.Name == "Discipline").Items, i => i.Code == "SAN");
    }

    [Fact]
    public void First_catalog_edit_on_a_profile_without_catalogs_copies_the_defaults_so_no_catalog_is_lost()
    {
        var profile = TestProfile.Create(withOwnCatalogs: false);

        var result = Apply(profile, """[{"op":"addCatalogItem","group":"Use","code":"PRE","description":"Presentacion"}]""");

        Assert.Empty(result.Errors);
        Assert.Equal(2, result.Profile.CatalogGroups.Count);                  // Discipline and Use both survive
        Assert.Contains(result.Changes, c => c.Contains("copied the 2 default catalogs"));
    }

    [Theory]
    [InlineData("SA-N", "codeContainsSeparator")]
    [InlineData("SA:N", "codeIllegalCharacter")]
    public void Codes_that_would_break_names_are_refused(string code, string expectedError)
    {
        var result = Apply(TestProfile.Create(), $$"""[{"op":"addCatalogItem","group":"Discipline","code":"{{code}}"}]""");

        Assert.Contains(result.Errors, e => e.Code == expectedError);
    }

    [Fact]
    public void Duplicate_codes_are_refused_ignoring_case()
    {
        var result = Apply(TestProfile.Create(), """[{"op":"addCatalogItem","group":"Discipline","code":"arq"}]""");

        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void Deactivating_a_code_keeps_it_in_the_catalog()
    {
        var result = Apply(TestProfile.Create(), """[{"op":"updateCatalogItem","group":"Discipline","code":"EST","isActive":false}]""");

        Assert.Empty(result.Errors);
        Assert.False(result.Profile.CatalogGroups.Single(g => g.Name == "Discipline").Items.Single(i => i.Code == "EST").IsActive);
    }

    [Fact]
    public void A_field_pointing_to_a_missing_catalog_is_an_error()
    {
        var result = Apply(TestProfile.Create(),
            """[{"op":"addField","field":{"label":"Phase","fieldType":"Catalog","catalogGroup":"Phases"}}]""");

        Assert.Contains(result.Errors, e => e.Code == "catalogMissing");
    }

    [Fact]
    public void Invalid_regex_and_empty_separator_are_errors()
    {
        Assert.Contains(Apply(TestProfile.Create(), """[{"op":"setGlobalNamePattern","value":"([a-z"}]""").Errors, e => e.Code == "patternInvalid");
        Assert.NotEmpty(Apply(TestProfile.Create(), """[{"op":"setSeparator","value":""}]""").Errors);
    }

    [Fact]
    public void A_scope_can_get_its_own_rule_starting_from_a_copy_of_the_general_one()
    {
        var result = Apply(TestProfile.Create(), """
            [{"op":"createScopeOverride","scope":"views"},
             {"op":"addField","scope":"views","afterLabel":"Use","field":{"label":"Level","fieldType":"free","isRequired":true,"maxLength":4}}]
            """);

        Assert.Empty(result.Errors);
        var views = result.Profile.ScopeOverrides["views"];
        Assert.Equal(new[] { "Discipline", "Use", "Level", "Description" }, views.Select(f => f.Label));
        Assert.Equal(3, result.Profile.GeneralRule.Count); // general rule unchanged
    }

    [Fact]
    public void Editing_a_scope_that_has_no_rule_of_its_own_explains_what_to_do_first()
    {
        var result = Apply(TestProfile.Create(), """[{"op":"removeField","scope":"views","label":"Use"}]""");

        Assert.Contains(result.Errors, e => e.Detail.Contains("createScopeOverride"));
    }

    [Fact]
    public void Unknown_scope_keys_only_warn()
    {
        var result = Apply(TestProfile.Create(), """[{"op":"createScopeOverride","scope":"doors"}]""");

        Assert.Empty(result.Errors);
        Assert.Contains(result.Warnings, w => w.Code == "unknownScope");
    }

    [Fact]
    public void Unknown_operations_are_reported_not_ignored()
    {
        var result = Apply(TestProfile.Create(), """[{"op":"explode"}]""");

        Assert.Contains(result.Errors, e => e.Code == "invalidOperation");
    }

    [Fact]
    public void The_saved_file_uses_the_property_names_BimSyntax_expects_and_keeps_unknown_keys()
    {
        var json = JObject.Parse("""
            { "name":"Test","separator":"-","globalNamePattern":"","generalRule":[{"Label":"A","FieldType":"Free","IsRequired":true}],
              "scopeOverrides":{}, "futureSetting": 42 }
            """);
        var profile = json.ToObject<NamingProfile>();

        var written = JObject.Parse(JsonConvert.SerializeObject(profile, Formatting.Indented));

        Assert.Equal(new[] { "name", "separator", "globalNamePattern", "generalRule", "scopeOverrides", "catalogGroups", "futureSetting" },
            written.Properties().Select(p => p.Name));
        Assert.Equal(42, (int)written["futureSetting"]);
    }
}
