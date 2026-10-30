using FrataToolsMcpBridge.Cover;
using Newtonsoft.Json.Linq;
using Xunit;

namespace NamingTests;

/// <summary>Just the two fields of a warning the cover tests care about.</summary>
public sealed record Issue(string Code, string Where);

public class CoverMapEditorTests
{
    private static CoverMap Map() => new()
    {
        Rules =
        [
            new CoverRule { Category = "OST_StructuralColumns", Faces = new() { ["All"] = new CoverFace { Name = "CC-40" } } },
        ],
    };

    private static CoverEditResult Apply(string changesJson, Func<string, bool> exists = null, CoverMap map = null) =>
        CoverMapEditor.Apply(map ?? Map(), JArray.Parse(changesJson).OfType<JObject>().ToList(), exists);

    [Fact]
    public void A_rule_can_give_every_face_one_cover_with_specific_faces_overriding_it()
    {
        var result = Apply("""
            [{"op":"setRule","category":"OST_Floors","faces":{"all":{"name":"CC-25"},"TOP":{"name":"CC-40","distanceMm":40}}}]
            """);

        Assert.Empty(result.Errors);
        var floors = result.Map.Rules.Single(r => r.Category == "OST_Floors");
        Assert.Equal("CC-25", floors.Faces["All"].Name);
        Assert.Equal(40, floors.Faces["Top"].DistanceMm);
    }

    [Fact]
    public void Editing_works_on_a_copy_and_leaves_the_original_untouched()
    {
        var original = Map();

        CoverMapEditor.Apply(original, JArray.Parse("""[{"op":"removeRule","category":"OST_StructuralColumns"}]""").OfType<JObject>().ToList());

        Assert.Single(original.Rules);
    }

    [Fact]
    public void setFace_changes_one_face_and_keeps_the_others()
    {
        var result = Apply("""[{"op":"setFace","category":"OST_StructuralColumns","face":"bottom","name":"CC-75"}]""");

        var faces = result.Map.Rules.Single().Faces;
        Assert.Equal("CC-40", faces["All"].Name);
        Assert.Equal("CC-75", faces["Bottom"].Name);
    }

    [Fact]
    public void Removing_the_last_face_removes_the_rule()
    {
        var result = Apply("""[{"op":"removeFace","category":"OST_StructuralColumns","face":"all"}]""");

        Assert.Empty(result.Map.Rules);
    }

    [Theory]
    [InlineData("""[{"op":"setRule","category":"Walls","faces":{"all":{"name":"CC"}}}]""", "categoryInvalid")]
    [InlineData("""[{"op":"setRule","category":"OST_Walls","faces":{"all":{"name":""}}}]""", "coverNameEmpty")]
    [InlineData("""[{"op":"setRule","category":"OST_Walls","faces":{"all":{"name":"CC","distanceMm":0}}}]""", "distanceInvalid")]
    public void Invalid_rules_are_errors(string changes, string expectedCode)
    {
        Assert.Contains(Apply(changes).Errors, e => e.Code == expectedCode);
    }

    [Fact]
    public void An_unknown_face_name_is_refused()
    {
        Assert.NotEmpty(Apply("""[{"op":"setRule","category":"OST_Walls","faces":{"middle":{"name":"CC"}}}]""").Errors);
    }

    [Fact]
    public void A_face_the_category_does_not_have_only_warns()
    {
        var result = Apply("""[{"op":"setRule","category":"OST_Walls","faces":{"top":{"name":"CC"}}}]""");

        Assert.Empty(result.Errors);
        Assert.Contains(result.Warnings, w => w.Code == "faceNotOnCategory");
    }

    [Fact]
    public void A_cover_type_missing_from_the_project_warns_unless_a_distance_lets_the_tool_create_it()
    {
        Func<string, bool> projectHasNothing = _ => false;

        static bool ForFloors(NamingTests.Issue w) => w.Code == "coverTypeMissing" && w.Where.StartsWith("OST_Floors");
        static IEnumerable<NamingTests.Issue> FloorWarnings(CoverEditResult r) => r.Warnings.Select(w => new NamingTests.Issue(w.Code, w.Field));

        Assert.Contains(FloorWarnings(Apply("""[{"op":"setFace","category":"OST_Floors","face":"all","name":"CC-25"}]""", projectHasNothing)), ForFloors);
        Assert.DoesNotContain(FloorWarnings(Apply("""[{"op":"setFace","category":"OST_Floors","face":"all","name":"CC-25","distanceMm":25}]""", projectHasNothing)), ForFloors);
    }

    [Fact]
    public void An_unusual_host_category_only_warns()
    {
        var result = Apply("""[{"op":"setRule","category":"OST_Roofs","faces":{"all":{"name":"CC"}}}]""");

        Assert.Empty(result.Errors);
        Assert.Contains(result.Warnings, w => w.Code == "notAKnownHost");
    }

    [Fact]
    public void Removing_a_rule_that_does_not_exist_lists_the_existing_ones()
    {
        Assert.Contains(Apply("""[{"op":"removeRule","category":"OST_Floors"}]""").Errors, e => e.Detail.Contains("OST_StructuralColumns"));
    }

    [Fact]
    public void Face_names_are_normalised_regardless_of_case()
    {
        Assert.Equal("Exterior", CoverFaces.Normalize("EXTERIOR"));
        Assert.Equal("All", CoverFaces.Normalize("all"));
        Assert.Null(CoverFaces.Normalize("side"));
    }
}
