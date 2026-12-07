using MinShell.Rules;

namespace MinShell.Tests;

public class RulesSerializerTests
{
    private const string Sample = """
        {"rules":[{"name":"Slack on 3, right screen","match":{"process":"slack","class":null,"title":null},
        "workspace":3,"monitor":2,"sticky":false,"ignore":false,"snap":"right","maximize":false}]}
        """;

    private static string Wrap(string rule) => "{\"rules\":[" + rule + "]}";

    [Fact]
    public void SpecSample_Parses()
    {
        var r = RulesSerializer.Parse(Sample);

        Assert.Empty(r.Errors);
        var rule = Assert.Single(r.Document!.Rules);
        Assert.Equal("Slack on 3, right screen", rule.Name);
        Assert.Equal("slack", rule.Match.Process);
        Assert.Null(rule.Match.Class);
        Assert.Null(rule.Match.Title);
        Assert.Equal(3, rule.Workspace);
        Assert.Equal(MonitorSelector.At(2), rule.Monitor);
        Assert.False(rule.Sticky);
        Assert.False(rule.Ignore);
        Assert.Equal("right", rule.Snap);
        Assert.False(rule.Maximize);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \r\n ")]
    [InlineData("{}")]
    public void EmptyOrMissingRules_YieldEmptyDocument(string json)
    {
        var r = RulesSerializer.Parse(json);

        Assert.Empty(r.Errors);
        Assert.Empty(r.Document!.Rules);
    }

    [Fact]
    public void CommentsTrailingCommasAndCaseInsensitiveNames_Allowed()
    {
        var r = RulesSerializer.Parse("""
            { // hand edited
              "Rules": [ { "MATCH": { "Process": "x", }, "Workspace": 2, }, ],
            }
            """);

        Assert.Empty(r.Errors);
        Assert.Equal(2, r.Document!.Rules[0].Workspace);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{"rules": 5}""")]
    [InlineData("""{"rules":[{"match":{"process":"x"},"workspace":"three"}]}""")]
    public void MalformedJson_ReturnsNullDocumentAndErrors(string json)
    {
        var r = RulesSerializer.Parse(json);

        Assert.Null(r.Document);
        Assert.NotEmpty(r.Errors);
    }

    [Theory]
    [InlineData("2", 2, false)]
    [InlineData("\"primary\"", null, true)]
    [InlineData("\"PRIMARY\"", null, true)]
    public void Monitor_NumberOrPrimary(string monitorJson, int? index, bool primary)
    {
        var r = RulesSerializer.Parse(Wrap("{\"match\":{\"process\":\"x\"},\"monitor\":" + monitorJson + "}"));

        Assert.Empty(r.Errors);
        Assert.Equal(new MonitorSelector(index, primary), r.Document!.Rules[0].Monitor);
    }

    [Theory]
    [InlineData("\"left\"")]
    [InlineData("2.5")]
    [InlineData("true")]
    [InlineData("[1]")]
    public void Monitor_OtherValues_AreParseErrors(string monitorJson)
    {
        var r = RulesSerializer.Parse(Wrap("{\"match\":{\"process\":\"x\"},\"monitor\":" + monitorJson + "}"));

        Assert.Null(r.Document);
        Assert.NotEmpty(r.Errors);
    }

    [Fact]
    public void ValidationErrors_MentionRulePositionAndName()
    {
        var r = RulesSerializer.Parse("""
            {"rules":[
              {"match":{"process":"ok"}},
              {"name":"Broken one","match":{}}
            ]}
            """);

        Assert.Null(r.Document);
        var error = Assert.Single(r.Errors);
        Assert.Contains("rule 2", error, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Broken one", error);
    }

    [Fact]
    public void Validate_RuleWithoutMatchField_IsRejected()
    {
        var doc = new RulesDocument { Rules = { new WindowRule { Match = new RuleMatch { Process = "", Class = " " } } } };

        Assert.NotEmpty(RulesSerializer.Validate(doc));
    }

    [Theory]
    [InlineData("([unclosed")]
    [InlineData("*bad")]
    public void Validate_InvalidTitleRegex_IsRejected(string title)
    {
        var doc = new RulesDocument { Rules = { new WindowRule { Match = new RuleMatch { Title = title } } } };

        Assert.NotEmpty(RulesSerializer.Validate(doc));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(1, true)]
    [InlineData(20, true)]
    [InlineData(21, false)]
    public void Validate_WorkspaceRange(int workspace, bool ok)
    {
        var doc = new RulesDocument { Rules = { new WindowRule { Match = new RuleMatch { Process = "x" }, Workspace = workspace } } };

        Assert.Equal(ok, RulesSerializer.Validate(doc).Count == 0);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(-3, false)]
    [InlineData(1, true)]
    [InlineData(8, true)]
    public void Validate_MonitorIndexAtLeastOne(int index, bool ok)
    {
        var doc = new RulesDocument { Rules = { new WindowRule { Match = new RuleMatch { Process = "x" }, Monitor = new MonitorSelector(index, false) } } };

        Assert.Equal(ok, RulesSerializer.Validate(doc).Count == 0);
    }

    [Theory]
    [InlineData("left", true)]
    [InlineData("RIGHT", true)]
    [InlineData("top", true)]
    [InlineData("bottom", true)]
    [InlineData("top-left", true)]
    [InlineData("top-right", true)]
    [InlineData("bottom-left", true)]
    [InlineData("bottom-right", true)]
    [InlineData(null, true)]
    [InlineData("middle", false)]
    [InlineData("", false)]
    public void Validate_SnapValues(string? snap, bool ok)
    {
        var doc = new RulesDocument { Rules = { new WindowRule { Match = new RuleMatch { Process = "x" }, Snap = snap } } };

        Assert.Equal(ok, RulesSerializer.Validate(doc).Count == 0);
    }

    [Fact]
    public void Parse_ValidationFailure_ErrorsPerBadRule()
    {
        var r = RulesSerializer.Parse("""
            {"rules":[
              {"match":{"process":"a"},"workspace":99},
              {"match":{"process":"b"},"snap":"nope"}
            ]}
            """);

        Assert.Null(r.Document);
        Assert.Equal(2, r.Errors.Count);
        Assert.Contains("rule 1", r.Errors[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("rule 2", r.Errors[1], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Serialize_RoundTripsEveryField()
    {
        var doc = new RulesDocument
        {
            Rules =
            {
                new WindowRule
                {
                    Name = "A", Match = new RuleMatch { Process = "slack", Class = "C", Title = "t.*" },
                    Workspace = 3, Monitor = MonitorSelector.At(2), Sticky = true, Ignore = false, Snap = "top-left", Maximize = true,
                },
                new WindowRule { Match = new RuleMatch { Process = "x" }, Monitor = MonitorSelector.Primary, Ignore = true },
            },
        };

        var text = RulesSerializer.Serialize(doc);
        var back = RulesSerializer.Parse(text);

        Assert.Empty(back.Errors);
        Assert.Equal(2, back.Document!.Rules.Count);
        var a = back.Document.Rules[0];
        Assert.Equal("A", a.Name);
        Assert.Equal(("slack", "C", "t.*"), (a.Match.Process, a.Match.Class, a.Match.Title));
        Assert.Equal(3, a.Workspace);
        Assert.Equal(MonitorSelector.At(2), a.Monitor);
        Assert.True(a.Sticky);
        Assert.False(a.Ignore);
        Assert.Equal("top-left", a.Snap);
        Assert.True(a.Maximize);
        var b = back.Document.Rules[1];
        Assert.Equal(MonitorSelector.Primary, b.Monitor);
        Assert.True(b.Ignore);
        Assert.Null(b.Workspace);
    }

    [Fact]
    public void Serialize_IsIndentedCamelCase_WithMonitorAsNumberOrPrimaryString()
    {
        var doc = new RulesDocument
        {
            Rules =
            {
                new WindowRule { Match = new RuleMatch { Process = "x" }, Monitor = MonitorSelector.At(2) },
                new WindowRule { Match = new RuleMatch { Process = "y" }, Monitor = MonitorSelector.Primary },
            },
        };

        var text = RulesSerializer.Serialize(doc);

        Assert.Contains("\"rules\"", text);
        Assert.Contains("\"match\"", text);
        Assert.Contains("\"monitor\": 2", text);
        Assert.Contains("\"monitor\": \"primary\"", text);
        Assert.Contains(Environment.NewLine, text);
    }
}
