using Manage.Addins.ParameterCatalog.Object;
using FrataToolsMcpBridge.Catalog;
using Newtonsoft.Json.Linq;
using Xunit;

namespace NamingTests;

public class CatalogMatcherTests
{
    private static readonly string[] Blocks = ["Tribuna Occidente", "Tribuna Oriente", "Bloque Norte"];

    [Theory]
    [InlineData("tribuna occidente", "Tribuna Occidente")]
    [InlineData("  Tribuna   Occidente ", "Tribuna Occidente")]
    [InlineData("TRIBUNA OCCIDENTE", "Tribuna Occidente")]
    public void Differences_in_case_and_spacing_suggest_the_exact_allowed_value(string wrong, string expected)
    {
        var suggestion = CatalogMatcher.Suggest(wrong, Blocks);

        Assert.Equal(expected, suggestion.Value);
        Assert.Equal("sameIgnoringCaseSpacesAccents", suggestion.Reason);
    }

    [Fact]
    public void Accents_are_ignored()
    {
        Assert.Equal("Diseño", CatalogMatcher.Suggest("Diseno", ["Diseño", "Uso"]).Value);
    }

    [Fact]
    public void A_small_typo_gives_a_close_match()
    {
        var suggestion = CatalogMatcher.Suggest("Tribuna Ocidente", Blocks);

        Assert.Equal("Tribuna Occidente", suggestion.Value);
        Assert.Equal("closeMatch", suggestion.Reason);
    }

    [Fact]
    public void Nothing_close_gives_no_suggestion()
    {
        Assert.Null(CatalogMatcher.Suggest("Sotano 3", Blocks));
    }

    [Fact]
    public void Two_equally_close_options_give_no_suggestion_instead_of_a_guess()
    {
        Assert.Null(CatalogMatcher.Suggest("Tribuna O", ["Tribuna A", "Tribuna B"]));
    }
}

public class CatalogEditorTests
{
    private static ParameterCatalogData Catalog() => new()
    {
        Entries =
        [
            new CatalogEntry { Name = "PR-Bloque", ParameterId = 11666711, SharedParameterGuid = Guid.Parse("7c71833a-066e-46dd-a011-7ebdafaae28c"), AllowedValues = ["Tribuna Occidente"] },
        ],
    };

    private static ParameterRef Resolve(string name) => name == "PR-Fase" ? new ParameterRef("PR-Fase", 123, null, IsInstance: true) : null;

    private static CatalogEditResult Apply(string changesJson) =>
        CatalogEditor.Apply(Catalog(), JArray.Parse(changesJson).OfType<JObject>().ToList(), Resolve);

    [Fact]
    public void Adding_an_allowed_value_keeps_the_original_catalog_untouched()
    {
        var source = Catalog();

        var result = CatalogEditor.Apply(source, JArray.Parse("""[{"op":"addAllowedValues","parameter":"pr-bloque","values":["Tribuna Oriente"]}]""").OfType<JObject>().ToList(), Resolve);

        Assert.Empty(result.Errors);
        Assert.Equal(["Tribuna Occidente", "Tribuna Oriente"], result.Catalog.Entries[0].AllowedValues);
        Assert.Single(source.Entries[0].AllowedValues);
    }

    [Fact]
    public void Values_differing_only_by_case_or_spacing_are_refused_so_validation_stays_unambiguous()
    {
        var result = Apply("""[{"op":"addAllowedValues","parameter":"PR-Bloque","values":["tribuna  occidente"]}]""");

        Assert.Contains(result.Errors, e => e.Code == "duplicateValue");
    }

    [Fact]
    public void An_existing_value_is_only_a_warning()
    {
        var result = Apply("""[{"op":"addAllowedValues","parameter":"PR-Bloque","values":["Tribuna Occidente"]}]""");

        Assert.Empty(result.Errors);
        Assert.Contains(result.Warnings, w => w.Code == "alreadyAllowed");
    }

    [Fact]
    public void Adding_a_parameter_resolves_its_ids_from_the_project()
    {
        var result = Apply("""[{"op":"addEntry","parameter":"PR-Fase","values":["Diseno","Obra"]}]""");

        Assert.Empty(result.Errors);
        var entry = result.Catalog.Entries.Single(e => e.Name == "PR-Fase");
        Assert.Equal(123, entry.ParameterId);
        Assert.Equal(["Diseno", "Obra"], entry.AllowedValues);
    }

    [Fact]
    public void Adding_a_parameter_that_is_not_in_the_project_is_an_error()
    {
        Assert.NotEmpty(Apply("""[{"op":"addEntry","parameter":"PR-Nope"}]""").Errors);
    }

    [Fact]
    public void Removing_a_value_warns_that_elements_holding_it_stop_conforming()
    {
        var result = Apply("""[{"op":"removeAllowedValues","parameter":"PR-Bloque","values":["Tribuna Occidente"]}]""");

        Assert.Contains(result.Changes, c => c.Contains("become non-conforming"));
        Assert.Empty(result.Catalog.Entries[0].AllowedValues);
    }

    [Fact]
    public void Editing_an_entry_that_is_not_in_the_catalog_lists_the_existing_ones()
    {
        var result = Apply("""[{"op":"setAllowedValues","parameter":"Nope","values":["x"]}]""");

        Assert.Contains(result.Errors, e => e.Detail.Contains("PR-Bloque"));
    }

    [Fact]
    public void Empty_values_are_errors()
    {
        Assert.Contains(Apply("""[{"op":"setAllowedValues","parameter":"PR-Bloque","values":["A",""]}]""").Errors, e => e.Code == "emptyValue");
    }
}
