using FrataToolsMcpBridge.Naming;
using Xunit;

namespace NamingTests;

public class NamingValidatorTests
{
    private static readonly NamingRuleSet Rules = TestProfile.Rules();

    private static List<NamingIssue> Check(string name) => NamingValidator.CheckName(Rules, name);

    [Fact]
    public void Compliant_name_has_no_issues_and_is_Ok()
    {
        var issues = Check("ARQ-DOC-Puerta madera");

        Assert.Empty(issues);
        Assert.Equal("Ok", NamingValidator.StatusOf(Rules, "ARQ-DOC-Puerta madera", issues));
    }

    [Fact]
    public void Unknown_catalog_code_is_reported_on_its_field()
    {
        var issue = Assert.Single(Check("XXX-DOC-Puerta"));

        Assert.Equal("catalogCodeInvalid", issue.Code);
        Assert.Equal("Discipline", issue.Field);
    }

    [Fact]
    public void Inactive_catalog_code_is_rejected()
    {
        Assert.Contains(Check("OLD-DOC-Puerta"), i => i.Code == "catalogCodeInactive");
    }

    [Fact]
    public void Catalog_codes_must_use_the_catalog_casing()
    {
        Assert.Contains(Check("arq-DOC-Puerta"), i => i.Code == "catalogCodeCase");
    }

    [Fact]
    public void Missing_required_fields_are_reported()
    {
        var issues = Check("ARQ");

        Assert.Contains(issues, i => i.Code == "requiredFieldEmpty" && i.Field == "Use");
    }

    [Fact]
    public void Free_field_rejects_characters_outside_the_allowed_set()
    {
        Assert.Contains(Check("ARQ-DOC-Puerta*madera"), i => i.Code == "characterNotAllowed" && i.Field == "Description");
    }

    [Fact]
    public void Free_field_respects_max_length()
    {
        Assert.Contains(Check("ARQ-DOC-" + new string('a', 31)), i => i.Code == "tooLong");
    }

    [Fact]
    public void Revit_illegal_characters_are_reported_for_the_whole_name()
    {
        Assert.Contains(Check("ARQ-DOC-Puerta:madera"), i => i.Code == "illegalCharacter");
    }

    [Fact]
    public void Global_pattern_is_enforced_and_a_broken_pattern_is_reported()
    {
        var profile = TestProfile.Create();
        profile.GlobalNamePattern = "^ARQ";
        var rules = TestProfile.Rules(profile);

        Assert.Empty(NamingValidator.CheckName(rules, "ARQ-DOC-x"));
        Assert.Contains(NamingValidator.CheckName(rules, "EST-DOC-x"), i => i.Code == "globalPatternMismatch");

        profile.GlobalNamePattern = "([a-z";
        Assert.Contains(NamingValidator.CheckName(TestProfile.Rules(profile), "ARQ-DOC-x"), i => i.Code == "globalPatternInvalid");
    }

    [Fact]
    public void Proposal_values_that_contain_the_separator_are_caught_before_they_split_the_name()
    {
        var values = new Dictionary<string, string> { ["Description"] = "Puerta-madera" };

        Assert.Contains(NamingValidator.CheckFieldValues(Rules, values), i => i.Code == "valueContainsSeparator" && i.Field == "Description");
    }

    [Fact]
    public void Compose_joins_fields_with_the_separator_and_uses_defaults_for_missing_ones()
    {
        var name = NamingValidator.Compose(Rules, new Dictionary<string, string> { ["description"] = "Puerta 900x2100" });

        Assert.Equal("ARQ-DOC-Puerta 900x2100", name);
    }

    [Fact]
    public void Compose_skips_blank_values_instead_of_leaving_double_separators()
    {
        var name = NamingValidator.Compose(Rules, new Dictionary<string, string> { ["Use"] = "" });

        Assert.Equal("ARQ", name);
    }

    [Fact]
    public void A_per_field_separator_overrides_the_profile_separator()
    {
        var profile = TestProfile.Create();
        profile.GeneralRule[2].SeparatorBefore = "_";
        var rules = TestProfile.Rules(profile);

        Assert.Equal("ARQ-DOC_Puerta", NamingValidator.Compose(rules, new Dictionary<string, string> { ["Description"] = "Puerta" }));
        Assert.Empty(NamingValidator.CheckName(rules, "ARQ-DOC_Puerta"));
    }

    [Fact]
    public void Status_is_Warning_when_a_catalog_value_is_still_recognisable_otherwise_Error()
    {
        var bad = "XXX-DOC-Puerta";
        Assert.Equal("Warning", NamingValidator.StatusOf(Rules, bad, Check(bad)));

        Assert.Equal("Error", NamingValidator.StatusOf(Rules, "", Check("")));
    }
}
