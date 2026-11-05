using FrataToolsMcpBridge.Naming;
using Xunit;

namespace NamingTests;

public class DependentFieldTests
{
    private static CatalogItem Item(string code, string[] appliesWhen, params string[] categories) => new()
    {
        Code = code,
        Description = code,
        AppliesWhen = [.. appliesWhen],
        RevitCategories = [.. categories],
    };

    /// <summary>Discipline-Element: the codes of Element depend on the discipline and are linked to Revit categories.</summary>
    private static NamingRuleSet Rules()
    {
        var profile = new NamingProfile
        {
            Name = "Dep",
            Separator = "-",
            GeneralRule =
            [
                new NamingField { Label = "Discipline", FieldType = "Catalog", IsRequired = true, CatalogGroup = "Discipline" },
                new NamingField { Label = "Element", FieldType = "Catalog", IsRequired = true, CatalogGroup = "Element", DependsOn = "Discipline", IsRevitCategory = true },
            ],
            CatalogGroups =
            [
                new CatalogGroup { Name = "Discipline", Items = [new() { Code = "ARQ" }, new() { Code = "EST" }, new() { Code = "GEN" }] },
                new CatalogGroup
                {
                    Name = "Element",
                    Items =
                    [
                        Item("MUR", ["ARQ"], "OST_Walls"),
                        Item("MUR", ["EST"], "OST_Walls", "OST_StructuralFraming"),
                        Item("TAG", ["GEN"], "OST_GenericAnnotation"),
                        Item("ANY", [], "OST_Doors"),
                    ],
                },
            ],
        };

        return new NamingRuleSet(profile, profile.GeneralRule, profile.CatalogGroups);
    }

    private static ConfigEditResult Validate(NamingProfile profile)
        => NamingConfigEditor.Apply(profile, [], _ => new NamingDefaults());

    private static List<NamingIssue> Check(string name) => NamingValidator.CheckName(Rules(), name);

    [Fact]
    public void A_code_that_applies_to_the_discipline_is_valid()
        => Assert.Empty(Check("ARQ-MUR"));

    [Fact]
    public void The_same_code_is_valid_in_each_discipline_that_lists_it()
    {
        Assert.Empty(Check("EST-MUR"));
        Assert.Empty(Check("GEN-TAG"));
    }

    [Fact]
    public void A_code_of_another_discipline_is_reported_with_where_it_applies()
    {
        var issue = Assert.Single(Check("ARQ-TAG"));

        Assert.Equal("catalogCodeNotForParent", issue.Code);
        Assert.Equal("Element", issue.Field);
        Assert.Contains("GEN", issue.Detail);
    }

    [Fact]
    public void A_code_without_conditions_applies_to_every_discipline()
        => Assert.Empty(Check("EST-ANY"));

    [Fact]
    public void Proposed_fields_are_checked_against_the_value_of_the_parent_field()
    {
        var rules = Rules();

        var valid = NamingValidator.CheckFieldValues(rules, new Dictionary<string, string> { ["Discipline"] = "EST", ["Element"] = "MUR" });
        var invalid = NamingValidator.CheckFieldValues(rules, new Dictionary<string, string> { ["Discipline"] = "ARQ", ["Element"] = "TAG" });

        Assert.Empty(valid);
        Assert.Contains(invalid, issue => issue.Code == "catalogCodeNotForParent");
    }

    [Fact]
    public void A_field_that_depends_on_a_missing_field_is_treated_as_independent()
    {
        var rules = Rules();
        rules.Fields[1].DependsOn = "Nothing";

        Assert.Empty(NamingValidator.CheckName(rules, "ARQ-TAG"));
    }

    [Fact]
    public void The_revit_category_of_the_element_must_be_one_of_the_codes()
    {
        var rules = Rules();

        Assert.Empty(NamingValidator.CheckRevitCategory(rules, null, "ARQ-MUR", "OST_Walls"));

        var issue = Assert.Single(NamingValidator.CheckRevitCategory(rules, null, "ARQ-MUR", "OST_Floors"));
        Assert.Equal("catalogCodeWrongCategory", issue.Code);
    }

    [Fact]
    public void The_category_check_looks_only_at_the_entries_of_the_discipline()
    {
        var rules = Rules();

        Assert.Empty(NamingValidator.CheckRevitCategory(rules, null, "EST-MUR", "OST_StructuralFraming"));
        Assert.NotEmpty(NamingValidator.CheckRevitCategory(rules, null, "ARQ-MUR", "OST_StructuralFraming"));
    }

    [Fact]
    public void The_category_check_reads_proposed_fields_too()
    {
        var rules = Rules();
        var values = new Dictionary<string, string> { ["Discipline"] = "GEN", ["Element"] = "TAG" };

        Assert.Empty(NamingValidator.CheckRevitCategory(rules, values, "GEN-TAG", "OST_GenericAnnotation"));
        Assert.NotEmpty(NamingValidator.CheckRevitCategory(rules, values, "GEN-TAG", "OST_Walls"));
    }

    [Fact]
    public void An_unknown_category_is_not_judged()
        => Assert.Empty(NamingValidator.CheckRevitCategory(Rules(), null, "ARQ-MUR", null));

    [Fact]
    public void Condition_properties_survive_the_profile_json()
    {
        var json = Newtonsoft.Json.JsonConvert.SerializeObject(Rules().Profile);

        var restored = Newtonsoft.Json.JsonConvert.DeserializeObject<NamingProfile>(json)!;

        Assert.Equal("Discipline", restored.GeneralRule[1].DependsOn);
        Assert.Equal(["ARQ"], restored.CatalogGroups[1].Items[0].AppliesWhen);
    }

    [Fact]
    public void A_code_repeated_with_separate_conditions_is_accepted_by_the_config_check()
    {
        var profile = Rules().Profile;

        var result = Validate(profile);

        Assert.DoesNotContain(result.Errors, error => error.Code == "duplicateCode");
    }

    [Fact]
    public void A_code_repeated_for_the_same_discipline_is_a_config_error()
    {
        var profile = Rules().Profile;
        profile.CatalogGroups[1].Items.Add(Item("MUR", ["ARQ"], "OST_Walls"));

        var result = Validate(profile);

        Assert.Contains(result.Errors, error => error.Code == "duplicateCode");
    }

    [Fact]
    public void A_dependency_on_a_field_that_does_not_exist_is_a_config_error()
    {
        var profile = Rules().Profile;
        profile.GeneralRule[1].DependsOn = "Nothing";

        var result = Validate(profile);

        Assert.Contains(result.Errors, error => error.Code == "dependsOnMissing");
    }
}
