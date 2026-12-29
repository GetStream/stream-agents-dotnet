using System.Text.Json;
using System.Text.Json.Nodes;

namespace GetStream.Agents.Tests;

public sealed class FolderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "va-folder-" + Guid.NewGuid().ToString("N"), "jean");

    public void Dispose()
    {
        if (Directory.Exists(Path.GetDirectoryName(_root)))
        {
            Directory.Delete(Path.GetDirectoryName(_root)!, recursive: true);
        }
    }

    [Fact]
    public void ADirectoryIsReadAsInstructionsSkillsAndKnowledge()
    {
        Write("agent.yaml", "name: jean\n");
        Write("instructions.md", "You are Jean.\n");
        Write("skills/think.md", "---\ndescription: Work something out before answering\ndeadline: 30s\n---\nTake your time and reason it through.\n");
        Write("knowledge/pricing.md", "# Pricing\n\nA call costs a penny.\n");

        var folder = Folder.Load(_root);

        Assert.Equal("jean", folder.Name);
        Assert.Equal("You are Jean.", folder.Instructions);
        var skill = Assert.Single(folder.Skills);
        Assert.Equal("think", skill.Name);
        Assert.Equal("Work something out before answering", skill.Description);
        Assert.Equal(TimeSpan.FromSeconds(30), skill.Deadline);
        Assert.Equal("Take your time and reason it through.", skill.Instructions);
        Assert.Equal("pricing.md", Assert.Single(folder.Knowledge).Source);
        Assert.Equal("jean", folder.KnowledgeNamespace);
    }

    [Fact]
    public void ADirectoryWithOnlyInstructionsIsAnAgent()
    {
        Write("agent.yaml", "");
        Write("instructions.md", "Say little.\n");

        var folder = Folder.Load(_root);

        Assert.Empty(folder.Skills);
        Assert.Empty(folder.Knowledge);
        Assert.Equal("", folder.KnowledgeNamespace);
    }

    [Fact]
    public void NestedKnowledgeKeepsThePathItWasFoundAt()
    {
        Write("agent.yaml", "name: jean\n");
        Write("knowledge/reference/api.md", "# API\n\nthe endpoints\n");
        Write("knowledge/logo.png", "not a document");
        Write("knowledge/empty.md", "   \n");

        Assert.Equal("reference/api.md", Assert.Single(Folder.Load(_root).Knowledge).Source);
    }

    [Fact]
    public void DeclaredPagesAreReadWithoutBeingIngested()
    {
        Write("agent.yaml", "name: jean\n");
        Write("knowledge/pricing.md", "# Pricing\n\nA call costs a penny.\n");
        Write("knowledge/urls.yaml", "- https://example.com/pricing\n- url: https://example.com/plans\n  title: Plans\n  description: What each plan includes.\n");
        Write("knowledge/reference/urls.yaml", "the urls we used to have\n");

        var folder = Folder.Load(_root);

        Assert.Equal(["pricing.md", "reference/urls.yaml"], folder.Knowledge.Select(document => document.Source));
        Assert.Equal(
            [new KnowledgePage("https://example.com/pricing"), new KnowledgePage("https://example.com/plans", "Plans", "What each plan includes.")],
            folder.KnowledgeUrls);
    }

    [Fact]
    public void ADirectoryWithOnlyPagesHasSomewhereToLookThingsUpIn()
    {
        Write("agent.yaml", "name: jean\n");
        Write("knowledge/urls.yaml", "- https://example.com/pricing\n");

        var folder = Folder.Load(_root);

        Assert.Empty(folder.Knowledge);
        Assert.Equal("jean", folder.KnowledgeNamespace);
    }

    [Theory]
    [InlineData("- example.com/pricing\n")]
    [InlineData("- url: https://example.com/plans\n  heading: Plans\n")]
    [InlineData("- [https://example.com/plans]\n")]
    public void APageThatCannotBeFetchedOrDescribedIsRefused(string declaration)
    {
        Write("agent.yaml", "name: jean\n");
        Write("knowledge/urls.yaml", declaration);

        Assert.Throws<ConfigurationException>(() => Folder.Load(_root));
    }

    [Fact]
    public void ASkillWithoutADescriptionIsRefused()
    {
        Write("agent.yaml", "name: jean\n");
        Write("skills/think.md", "Just a body, with nothing saying when to use it.\n");

        Assert.Throws<ConfigurationException>(() => Folder.Load(_root));
    }

    [Fact]
    public void ASkillFolderBringsItsNestedFiles()
    {
        Write("agent.yaml", "name: jean\n");
        Write("skills/pdf/SKILL.md", "---\ndescription: Fill PDF forms\n---\nFill the form.\n");
        Write("skills/pdf/reference/forms.md", "# Forms\n");
        Write("skills/pdf/scripts/lib/fill.py", "print('filled')\n");

        var skill = Assert.Single(Folder.Load(_root).Skills);

        Assert.Equal(("pdf", "Fill PDF forms", "Fill the form."), (skill.Name, skill.Description, skill.Instructions));
        Assert.Equal(new Dictionary<string, string> { ["reference/forms.md"] = "# Forms\n", ["scripts/lib/fill.py"] = "print('filled')\n" }, skill.Files);
    }

    [Fact]
    public void HiddenFilesAndPycacheAreLeftBehind()
    {
        Write("agent.yaml", "name: jean\n");
        Write("skills/pdf/SKILL.md", "---\ndescription: Fill PDF forms\n---\nFill the form.\n");
        Write("skills/pdf/fill.py", "print('filled')\n");
        WriteBytes("skills/pdf/.DS_Store", [0x00, 0xff]);
        Write("skills/pdf/.hidden/notes.md", "secret\n");
        WriteBytes("skills/pdf/__pycache__/fill.cpython-313.pyc", [0xcb, 0x0d, 0xff]);

        Assert.Equal(["fill.py"], Assert.Single(Folder.Load(_root).Skills).Files.Keys);
    }

    [Fact]
    public void AFolderWithoutASkillFileIsRefused()
    {
        Write("agent.yaml", "name: jean\n");
        Write("skills/pdf/reference/forms.md", "# Forms\n");

        var refused = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));
        Assert.Equal($"{Path.Combine(_root, "skills", "pdf")} has no SKILL.md, so it is not a skill", refused.Message);
    }

    [Fact]
    public void ASkillWrittenBothAsAFileAndAFolderIsRefused()
    {
        Write("agent.yaml", "name: jean\n");
        Write("skills/pdf.md", "---\ndescription: Fill PDF forms\n---\nFill the form.\n");
        Write("skills/pdf/SKILL.md", "---\ndescription: Fill PDF forms\n---\nFill the form.\n");

        Assert.Equal("skill \"pdf\" is both pdf and pdf.md", Assert.Throws<ConfigurationException>(() => Folder.Load(_root)).Message);
    }

    [Fact]
    public void ASkillFileThatIsNotTextIsRefused()
    {
        Write("agent.yaml", "name: jean\n");
        Write("skills/pdf/SKILL.md", "---\ndescription: Fill PDF forms\n---\nFill the form.\n");
        WriteBytes("skills/pdf/form.pdf", [0x25, 0x50, 0xff, 0xfe]);

        var refused = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));
        Assert.Equal($"{Path.Combine(_root, "skills", "pdf", "form.pdf")} is not text, and a skill brings only text files", refused.Message);
    }

    [Fact]
    public void ASkillCanBeNamedSomethingOtherThanItsFile()
    {
        Write("agent.yaml", "name: jean\n");
        Write("skills/01-think.md", "---\nname: think\ndescription: Work something out\ncapture_video: true\n---\nReason it through.\n");

        var skill = Assert.Single(Folder.Load(_root).Skills);

        Assert.Equal("think", skill.Name);
        Assert.True(skill.CaptureVideo);
        Assert.Null(skill.Deadline);
    }

    [Theory]
    [InlineData("30s", 30_000)]
    [InlineData("1m30s", 90_000)]
    [InlineData("250ms", 250)]
    [InlineData("2.5", 2_500)]
    public void ADeadlineIsAGoDurationOrSeconds(string written, int milliseconds)
    {
        Assert.Equal(TimeSpan.FromMilliseconds(milliseconds), Folder.ParseDeadline(written));
    }

    [Fact]
    public void ADirectoryWithoutADeclarationIsNotAnAgent()
    {
        Write("instructions.md", "You are Jean.\n");

        Assert.Throws<ConfigurationException>(() => Folder.Load(_root));
    }

    [Fact]
    public void TheDeclarationSaysWhatTheAgentIsCalledAndRunsOn()
    {
        Write("agent.yaml", "name: receptionist\nllm: openai/gpt-5.6\nsts: \"\"\ngreeting:\n  text: Hello.\n  mode: variation\nharness: default\nkeyterms: [Stream Agents]\nvideo:\n  source: camera\ndispatch:\n  incoming_call: disabled\n  text: enabled\n");

        var folder = Folder.Load(_root);

        Assert.Equal("receptionist", folder.Name);
        Assert.Equal("openai/gpt-5.6", folder.Declaration.Llm);
        Assert.Equal((new GreetingDeclaration("Hello.", "variation"), "default"), (folder.Declaration.Greeting, folder.Declaration.Harness));
        Assert.Equal(["Stream Agents"], folder.Declaration.Keyterms);
        Assert.Equal("", folder.Declaration.Sts);
        Assert.Equal(new VideoDeclaration("camera", 1), folder.Declaration.Video);
        Assert.Equal(new DispatchDeclaration("disabled", "enabled"), folder.Declaration.Dispatch);
    }

    [Fact]
    public void SayingNothingAboutSpeechToSpeechIsNotTurningItOff()
    {
        Write("agent.yaml", "name: jean\n");

        Assert.Null(Folder.Load(_root).Declaration.Sts);
        Assert.Null(Folder.Load(_root).Declaration.Dispatch);
    }

    [Theory]
    [InlineData("name: jean\nlmm: openai/gpt-5.6\n")]
    [InlineData("video:\n  max_frames: 9\n")]
    [InlineData("dispatch:\n  sms: enabled\n")]
    [InlineData("keyterms: Stream Agents\n")]
    [InlineData("sandbox_options:\n  memory: 4\n")]
    [InlineData("sandbox_options:\n  timeout: 2h\n")]
    [InlineData("sandbox_options:\n  cpu: two\n")]
    [InlineData("sandbox_options:\n  network: maybe\n")]
    [InlineData("end_of_turn:\n  max_wait_ms: 900\n")]
    [InlineData("end_of_turn: {}\n")]
    public void ADeclarationKeyNobodyKnowsIsRefused(string declaration)
    {
        Write("agent.yaml", declaration);

        Assert.Throws<ConfigurationException>(() => Folder.Load(_root));
    }

    /// <summary>end_of_turn is gone: its one knob is floor_control's max_wait_ms.</summary>
    [Fact]
    public void AnEndOfTurnIsRefusedByName()
    {
        Write("agent.yaml", "end_of_turn:\n  max_wait_ms: 900\n");

        var refused = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));

        Assert.Contains("end_of_turn", refused.Message);
    }

    /// <summary>
    /// floor_control is read as written, an empty one included; which models there are, and
    /// whether a wait names one, is the router's to say.
    /// </summary>
    [Theory]
    [InlineData("floor_control:\n  model: stream/chorus-asr\n  max_wait_ms: 800\n", "stream/chorus-asr", 800L)]
    [InlineData("floor_control: {model: stream/chorus-asr}\n", "stream/chorus-asr", null)]
    [InlineData("floor_control:\n  model: \"stream/chorus-asr\"\n  max_wait_ms: ~\n", "stream/chorus-asr", null)]
    [InlineData("floor_control: {max_wait_ms: 800}\n", null, 800L)]
    [InlineData("floor_control: {}\n", null, null)]
    public void AFloorControlIsReadAsWritten(string declaration, string? model, long? maxWaitMs)
    {
        Write("agent.yaml", declaration);

        var chosen = Folder.Load(_root).Declaration.FloorControl!;

        Assert.Equal((model, maxWaitMs), (chosen.Model, chosen.MaxWaitMs));
    }

    [Theory]
    [InlineData("floor_control:\n")]
    [InlineData("floor_control: ~\n")]
    [InlineData("llm: openai/gpt-5.6\n")]
    public void AFileNamingNoFloorControlHasNone(string declaration)
    {
        Write("agent.yaml", declaration);

        Assert.Null(Folder.Load(_root).Declaration.FloorControl);
    }

    [Theory]
    [InlineData("floor_control: stream/chorus-asr\n", "floor_control is a mapping of model and, optionally, max_wait_ms")]
    [InlineData("floor_control: \"stream/chorus-asr\"\n", "floor_control is a mapping of model and, optionally, max_wait_ms")]
    [InlineData("floor_control: [stream/chorus-asr]\n", "floor_control is a mapping of model and, optionally, max_wait_ms")]
    [InlineData("floor_control: true\n", "floor_control is a mapping of model and, optionally, max_wait_ms")]
    [InlineData("floor_control:\n  model: stream/chorus-asr\n  mode: act\n", "\"mode\" is not a floor_control setting; model and max_wait_ms are")]
    [InlineData("floor_control:\n  model: {name: stream/chorus-asr}\n", "floor_control.model must be a string")]
    [InlineData("floor_control:\n  model: 1\n", "floor_control.model must be a string")]
    [InlineData("floor_control:\n  model: stream/chorus-asr\n  max_wait_ms: soon\n", "floor_control.max_wait_ms must be an integer")]
    [InlineData("floor_control:\n  model: stream/chorus-asr\n  max_wait_ms: 800.5\n", "floor_control.max_wait_ms must be an integer")]
    [InlineData("floor_control:\n  model: stream/chorus-asr\n  max_wait_ms: \"800\"\n", "floor_control.max_wait_ms must be an integer")]
    public void AFloorControlThatCannotBeReadIsRefusedNamingWhy(string declaration, string reason)
    {
        Write("agent.yaml", declaration);

        var refused = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));

        Assert.Equal(Path.Combine(_root, "agent.yaml") + ": " + reason, refused.Message);
    }

    [Fact]
    public void ConnectorsAreReadAsAliasesAndAsObjects()
    {
        Write("agent.yaml", "name: jean\nconnectors:\n  - linear\n  - name: issues\n    connector: linear\n    tools: [list_*]\n    connection: work\n    required: true\n  - name: slack\n    tools: null\n");

        var connectors = Folder.Load(_root).Declaration.Connectors!;

        Assert.Equal(
            [
                new ConnectorDeclaration("linear"),
                new ConnectorDeclaration("issues", "linear", ["list_*"], "work", true),
                new ConnectorDeclaration("slack"),
            ],
            connectors,
            new ConnectorComparer());
    }

    [Fact]
    public void ConnectorsLeftOutAreNullAndAnEmptyListIsEmpty()
    {
        Write("agent.yaml", "name: jean\n");
        Assert.Null(Folder.Load(_root).Declaration.Connectors);

        Write("agent.yaml", "name: jean\nconnectors:\n");
        Assert.Null(Folder.Load(_root).Declaration.Connectors);

        Write("agent.yaml", "name: jean\nconnectors: []\n");
        Assert.Empty(Folder.Load(_root).Declaration.Connectors!);
    }

    private const string GroupNameForm = "name is a lowercase letter, then up to 62 lowercase letters, digits, - or _";
    private const string RetentionForm = "output_retention is none, a number of hours such as 12h, or a number of days such as 30d";

    /// <summary>Every SDK refuses these rows with the same reasons.</summary>
    [Theory]
    [InlineData("tools:\n  progressive: true\n", "tools is a list of groups, each with a name and its tools, such as - {name: booking, loading: full, tools: [lookup_booking]}; progressive: true is now loading: summary, and output_retention moves onto each group")]
    [InlineData("tools: {}\n", "tools is a list of groups, each with a name and its tools, such as - {name: booking, loading: full, tools: [lookup_booking]}; progressive: true is now loading: summary, and output_retention moves onto each group")]
    [InlineData("tools: lookup_order\n", "tools must be a list of groups")]
    [InlineData("tools:\n  - lookup_order\n", "a tool group is a mapping with a name and its tools")]
    [InlineData("tools:\n  - ~\n", "a tool group is a mapping with a name and its tools")]
    [InlineData("tools:\n  - name: orders\n    tools: [a]\n    foo: 1\n", "unknown tool group setting: foo")]
    [InlineData("tools:\n  - tools: [a]\n", "a tool group needs a name")]
    [InlineData("tools:\n  - name: Orders\n    tools: [a]\n", "tool group \"Orders\": " + GroupNameForm)]
    [InlineData("tools:\n  - name: 7\n    tools: [a]\n", "tool group \"7\": " + GroupNameForm)]
    [InlineData("tools:\n  - name: {a: b}\n    tools: [a]\n", "a tool group " + GroupNameForm)]
    [InlineData("tools:\n  - name: orders\n", "tool group \"orders\" names no tools")]
    [InlineData("tools:\n  - name: orders\n    tools: []\n", "tool group \"orders\" names no tools")]
    [InlineData("tools:\n  - name: orders\n    tools: a\n", "tool group \"orders\" names no tools")]
    [InlineData("tools:\n  - name: orders\n    tools: [{a: b}]\n", "tool group \"orders\" should name its tools as text")]
    [InlineData("tools:\n  - name: orders\n    tools: [1]\n", "tool group \"orders\" should name its tools as text")]
    [InlineData("tools:\n  - name: orders\n    tools: [~]\n", "tool group \"orders\" should name its tools as text")]
    [InlineData("tools:\n  - name: orders\n    loading: eager\n    tools: [a]\n", "tool group \"orders\": loading is full, summary, deferred, not \"eager\"")]
    [InlineData("tools:\n  - name: orders\n    loading: !!str null\n    tools: [a]\n", "tool group \"orders\": loading is full, summary, deferred, not \"null\"")]
    [InlineData("tools:\n  - name: orders\n    loading: [a]\n    tools: [a]\n", "tool group \"orders\": loading is full, summary, deferred")]
    [InlineData("tools:\n  - name: orders\n    loading: {a: b}\n    tools: [a]\n", "tool group \"orders\": loading is full, summary, deferred")]
    [InlineData("tools:\n  - name: orders\n    output_retention: 30\n    tools: [a]\n", "tool group \"orders\": " + RetentionForm + ", not \"30\"")]
    [InlineData("tools:\n  - name: orders\n    output_retention: 30m\n    tools: [a]\n", "tool group \"orders\": " + RetentionForm + ", not \"30m\"")]
    [InlineData("tools:\n  - name: orders\n    output_retention: 0h\n    tools: [a]\n", "tool group \"orders\": " + RetentionForm + ", not \"0h\"")]
    [InlineData("tools:\n  - name: orders\n    output_retention: [a]\n    tools: [a]\n", "tool group \"orders\": " + RetentionForm)]
    [InlineData("tools:\n  - name: orders\n    output_retention: !!str null\n    tools: [a]\n", "tool group \"orders\": " + RetentionForm + ", not \"null\"")]
    public void AToolGroupThatCannotBeReadIsRefusedWithItsReason(string declaration, string reason)
    {
        Write("agent.yaml", "name: jean\n" + declaration);

        var refused = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));

        Assert.Equal(Path.Combine(_root, "agent.yaml") + ": " + reason, refused.Message);
    }

    private const string DefinitionsOf = "name: jean\ntools:\n  - name: device\n    tools: [get_location]\n    definitions:";
    private const string Item = "\n      - ";

    /// <summary>Every SDK refuses these rows with the same reasons.</summary>
    [Theory]
    [InlineData(" get_location", "tool group \"device\": definitions must be a list, one mapping for each function")]
    [InlineData(" {name: get_location}", "tool group \"device\": definitions must be a list, one mapping for each function")]
    [InlineData(Item + "get_location", "tool group \"device\": a tool definition is a mapping with a name and a description")]
    [InlineData(Item + "~", "tool group \"device\": a tool definition is a mapping with a name and a description")]
    [InlineData(Item + "{name: get_location, summary: Where.}", "unknown tool definition setting: summary")]
    [InlineData(Item + "{name: get_location, zeta: 1, beta: 2}", "unknown tool definition setting: beta")]
    [InlineData(Item + "{description: Where.}", "tool group \"device\": a tool definition needs a name")]
    [InlineData(Item + "{name: \"\", description: Where.}", "tool group \"device\": a tool definition needs a name")]
    [InlineData(Item + "{name: ~, description: Where.}", "tool group \"device\": a tool definition needs a name")]
    [InlineData(Item + "{name: [a], description: Where.}", "tool group \"device\": a tool definition needs a name")]
    [InlineData(Item + "{name: get_location, description: [a]}", "tool definition \"get_location\": description must be text")]
    [InlineData(Item + "{name: get_location, display_title: {a: b}}", "tool definition \"get_location\": display_title must be text")]
    [InlineData(Item + "{name: get_location, parameters: object}", "tool definition \"get_location\": parameters must be a JSON Schema object, such as {type: object}")]
    [InlineData(Item + "{name: get_location, parameters: [a]}", "tool definition \"get_location\": parameters must be a JSON Schema object, such as {type: object}")]
    [InlineData(Item + "{name: get_location, approval: Share it}", "tool definition \"get_location\": approval must be a mapping with a title")]
    [InlineData(Item + "{name: get_location, approval: {title: Share it, button: Yes}}", "unknown approval setting: button")]
    [InlineData(Item + "{name: get_location, approval: {title: [a]}}", "tool definition \"get_location\": approval title must be text")]
    public void AToolDefinitionThatCannotBeReadIsRefusedWithItsReason(string definitions, string reason)
    {
        Write("agent.yaml", DefinitionsOf + definitions + "\n");

        var refused = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));

        Assert.Equal(Path.Combine(_root, "agent.yaml") + ": " + reason, refused.Message);
    }

    [Theory]
    [InlineData(" []")]
    [InlineData(" ~")]
    [InlineData("")]
    public void AnEmptyDefinitionsListIsLeftOut(string definitions)
    {
        Write("agent.yaml", DefinitionsOf + definitions + "\n");

        Assert.Null(Assert.Single(Folder.Load(_root).Declaration.Tools!).Definitions);
    }

    [Fact]
    public void ToolDefinitionTextsAreReadAsWritten()
    {
        Write("agent.yaml", DefinitionsOf + Item + "name: get_location\n        description: Where the person is.\n        display_title: Checking your location\n"
            + "        approval: {title: Share your location?, message: Only your city., reason_argument: purpose, allow_title: Share, decline_title: Not now}"
            + Item + "{name: 7, description: 42}\n");

        var definitions = Assert.Single(Folder.Load(_root).Declaration.Tools!).Definitions!;

        Assert.Equal(
            [("get_location", "Where the person is.", (string?)"Checking your location"), ("7", "42", null)],
            definitions.Select(definition => (definition.Name, definition.Description, definition.DisplayTitle)));
        var approval = definitions[0].Approval!;
        Assert.Equal(
            ("Share your location?", "Only your city.", "purpose", "Share", "Not now"),
            (approval.Title, approval.Message, approval.ReasonArgument, approval.AllowTitle, approval.DeclineTitle));
        Assert.Null(definitions[1].Approval);
    }

    [Fact]
    public void AToolDefinitionSettingWithNoValueIsLeftOut()
    {
        Write("agent.yaml", DefinitionsOf + Item + "name: get_location\n        description: \"\"\n        display_title: ~\n        parameters:\n        approval:\n"
            + Item + "{name: list_events, approval: {}}\n");

        var definitions = Assert.Single(Folder.Load(_root).Declaration.Tools!).Definitions!;

        Assert.Equal(((string?)null, (string?)null, (Dictionary<string, object>?)null, (Models.SessionToolApproval?)null),
            (definitions[0].Description, definitions[0].DisplayTitle, definitions[0].Parameters, definitions[0].Approval));
        var empty = definitions[1].Approval!;
        Assert.Equal(((string?)null, (string?)null, (string?)null, (string?)null, (string?)null),
            (empty.Title, empty.Message, empty.ReasonArgument, empty.AllowTitle, empty.DeclineTitle));
    }

    [Fact]
    public void ParametersHaveTheirYamlTypes()
    {
        Write("agent.yaml", DefinitionsOf + Item + "name: get_location\n        parameters:\n"
            + "          n: ~\n          e:\n          b1: true\n          b2: FALSE\n          i: 42\n          neg: -3\n          o: 0o17\n          h: 0x1F\n"
            + "          f: 1.5\n          x: 1e3\n          d: .5\n          s1: \"7\"\n          s2: !!str true\n          s3: yes\n          s4: on\n          s5: 0xwallet\n"
            + "          list: [1, a, true]\n          nested: {k: v}\n          7: seven\n");

        var definition = Assert.Single(Assert.Single(Folder.Load(_root).Declaration.Tools!).Definitions!);

        var written = JsonSerializer.SerializeToNode(definition.Parameters, Json.Options);
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""{"n":null,"e":null,"b1":true,"b2":false,"i":42,"neg":-3,"o":15,"h":31,"f":1.5,"x":1000,"d":0.5,"s1":"7","s2":"true","s3":"yes","s4":"on","s5":"0xwallet","list":[1,"a",true],"nested":{"k":"v"},"7":"seven"}"""),
            written), written?.ToJsonString());
    }

    [Fact]
    public void ToolDefinitionsThatUseAnAliasLoad()
    {
        Write("agent.yaml", DefinitionsOf
            + Item + "name: get_location\n        description: &d Where.\n        parameters: &p {type: object, required: [purpose]}\n        approval: &a {title: Share?}"
            + Item + "name: list_events\n        description: *d\n        parameters: *p\n        approval: *a\n");

        var definitions = Assert.Single(Folder.Load(_root).Declaration.Tools!).Definitions!;

        var written = JsonSerializer.SerializeToNode(definitions[1], Json.Options);
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""{"name":"list_events","description":"Where.","parameters":{"type":"object","required":["purpose"]},"approval":{"title":"Share?"}}"""),
            written), written?.ToJsonString());
    }

    [Fact]
    public void ToolGroupsAreReadAndAnEmptySettingIsLeftOut()
    {
        Write("agent.yaml", "name: jean\ntools:\n  - name: orders\n    tools: [lookup_order]\n  - name: billing\n    loading: summary\n    output_retention: 30d\n    tools: [refund, invoice]\n  - name: notes\n    loading: ~\n    output_retention: ~\n    tools: [a]\n");

        var groups = Folder.Load(_root).Declaration.Tools!;

        Assert.Equal(
            [("orders", "lookup_order", null, null), ("billing", "refund,invoice", "summary", "30d"), ("notes", "a", null, null)],
            groups.Select(group => (group.Name, string.Join(",", group.Tools), group.Loading, group.OutputRetention)));
    }

    /// <summary>The router checks the range of output_retention. The SDK checks only its form.</summary>
    [Theory]
    [InlineData("none")]
    [InlineData("3651d")]
    public void AnOutputRetentionOfTheRightFormLoads(string retention)
    {
        Write("agent.yaml", $"name: jean\ntools:\n  - name: orders\n    output_retention: {retention}\n    tools: [a]\n");

        Assert.Equal(retention, Assert.Single(Folder.Load(_root).Declaration.Tools!).OutputRetention);
    }

    [Fact]
    public void AToolGroupWithADuplicateSettingIsRefused()
    {
        Write("agent.yaml", "name: jean\ntools:\n  - name: orders\n    tools: [a]\n    tools: [b]\n");

        var refused = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));

        Assert.Equal(Path.Combine(_root, "agent.yaml") + ": Encountered duplicate key tools", refused.Message);
    }

    [Fact]
    public void ToolGroupsThatUseAnAliasLoad()
    {
        Write("agent.yaml", "name: jean\nconnectors:\n  - name: &g github\ntools:\n"
            + "  - name: &n orders\n    loading: &l summary\n    output_retention: &r 30d\n    tools: &t [&x billing]\n"
            + "  - name: *x\n    loading: *l\n    output_retention: *r\n    tools: [*n, *g]\n"
            + "  - name: refunds\n    tools: *t\n");

        var groups = Folder.Load(_root).Declaration.Tools!;

        Assert.Equal(
            [("orders", "billing", "summary", "30d"), ("billing", "orders,github", "summary", "30d"), ("refunds", "billing", null, null)],
            groups.Select(group => (group.Name, string.Join(",", group.Tools), group.Loading, group.OutputRetention)));
    }

    [Fact]
    public void AToolsAliasIsCheckedAsTheListItNames()
    {
        Write("agent.yaml", "name: jean\nconnectors:\n  - name: github\n    tools: &x [a]\ntools: *x\n");

        var refused = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));

        Assert.Equal(Path.Combine(_root, "agent.yaml") + ": a tool group is a mapping with a name and its tools", refused.Message);
    }

    [Fact]
    public void AFileThatTheToolGroupParseRefusesIsAConfigurationError()
    {
        Write("agent.yaml", "name: jean\nfloor_control: {model: a, model: b}\ntools:\n  - name: orders\n    tools: [a]\n");

        var refused = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));

        Assert.StartsWith(Path.Combine(_root, "agent.yaml") + ": ", refused.Message);
    }

    [Theory]
    [InlineData("name: \"orders\\n\"\n    tools: [a]\n", "tool group \"orders\n\": " + GroupNameForm)]
    [InlineData("name: orders\n    output_retention: \"30d\\n\"\n    tools: [a]\n", "tool group \"orders\": " + RetentionForm + ", not \"30d\n\"")]
    public void AValueThatEndsInANewLineIsRefused(string group, string reason)
    {
        Write("agent.yaml", "name: jean\ntools:\n  - " + group);

        var refused = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));

        Assert.Equal(Path.Combine(_root, "agent.yaml") + ": " + reason, refused.Message);
    }

    [Fact]
    public void AScalarTaggedAsAStringIsText()
    {
        Write("agent.yaml", "name: jean\ntools:\n  - name: !!str null\n    tools: [!!str 123, !!str true]\n");

        var group = Assert.Single(Folder.Load(_root).Declaration.Tools!);

        Assert.Equal(("null", "123,true"), (group.Name, string.Join(",", group.Tools)));
    }

    [Fact]
    public void AQuotedScalarIsText()
    {
        Write("agent.yaml", "name: jean\ntools:\n  - name: \"null\"\n    loading: \"full\"\n    output_retention: '30d'\n    tools: [\"7\", 'true', \"~\"]\n");

        var group = Assert.Single(Folder.Load(_root).Declaration.Tools!);

        Assert.Equal(("null", "7,true,~", "full", "30d"), (group.Name, string.Join(",", group.Tools), group.Loading, group.OutputRetention));
    }

    [Theory]
    [InlineData("connectors:\n  - ~\n", "a connector needs a name")]
    [InlineData("connectors:\n  - # linear\n", "a connector needs a name")]
    [InlineData("connectors:\n  - \"\"\n", "a connector needs a name")]
    [InlineData("connectors:\n  - connector: linear\n", "a connector needs a name")]
    [InlineData("connectors:\n  - name: github\n    tools: []\n", "connector \"github\": tools: [] grants nothing; leave tools out for every tool")]
    [InlineData("connectors:\n  - name: github\n    connection: \"\"\n", "connector \"github\": connection must be user, or an app connection's id or label")]
    public void AConnectorEntryThatCannotBeUsedIsRefusedWithItsReason(string declaration, string reason)
    {
        Write("agent.yaml", "name: jean\n" + declaration);

        var refused = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));

        Assert.Equal(Path.Combine(_root, "agent.yaml") + ": " + reason, refused.Message);
    }

    [Theory]
    [InlineData("plugins: [linear]\n")]
    [InlineData("plugins:\n  - sentry\n  - linear\n")]
    [InlineData("plugins: sentry\n")]
    [InlineData("plugins: [linear]\nconnectors:\n  - linear\n")]
    public void PluginsAreRefusedWithAPointerToConnectors(string declaration)
    {
        Write("agent.yaml", "name: jean\n" + declaration);

        var refused = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));

        Assert.Equal(Path.Combine(_root, "agent.yaml") + ": plugins is no longer read: plugins were replaced by connectors, so name the provider under connectors", refused.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("plugins: []\n")]
    [InlineData("plugins:\n")]
    [InlineData("plugins: ~\n")]
    public void NoPluginsOrAnEmptyListLoadsWithItsConnectors(string declaration)
    {
        Write("agent.yaml", "name: jean\n" + declaration + "connectors:\n  - linear\n");

        Assert.Equal("linear", Assert.Single(Folder.Load(_root).Declaration.Connectors!).Name);
    }

    [Fact]
    public void AConnectorKeyNobodyKnowsIsRefusedByName()
    {
        Write("agent.yaml", "name: jean\nconnectors:\n  - name: github\n    plugin: github\n");

        var refused = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));

        Assert.Contains("'plugin'", refused.Message);
    }

    [Theory]
    [InlineData("connectors:\n  - name: github\n    connection:\n      id: c-1\n")]
    [InlineData("connectors:\n  - name: github\n    tools: github\n")]
    [InlineData("connectors:\n  - [github]\n")]
    [InlineData("connectors: linear\n")]
    public void AConnectorsShapeYamlCannotReadIsRefused(string declaration)
    {
        Write("agent.yaml", "name: jean\n" + declaration);

        Assert.Throws<ConfigurationException>(() => Folder.Load(_root));
    }

    [Fact]
    public void AnAgentWithConnectorsStillHashesTheFileAsWritten()
    {
        Write("agent.yaml", "name: jean\nllm: openai/gpt-5.6\n");
        Write("instructions.md", "You are Jean.\n");
        Write("skills/think.md", "---\ndescription: Work it out\ndeadline: 30s\n---\nReason it through.\n");
        Write("knowledge/pricing.md", "# Pricing\n\nA penny.\n");
        var without = Folder.Load(_root).Hash();
        Assert.Equal("02a7b2c8428f31e3a2b93ca2f5a6ec70", without);

        Write("agent.yaml", "name: jean\nllm: openai/gpt-5.6\nconnectors:\n  - linear\n");

        Assert.NotEqual(without, Folder.Load(_root).Hash());
    }

    [Fact]
    public void ADirectoryHashesTheWayTheGoAndPythonSdksHashIt()
    {
        Write("agent.yaml", "name: jean\nllm: openai/gpt-5.6\n");
        Write("instructions.md", "You are Jean.\n");
        Write("skills/think.md", "---\ndescription: Work it out\ndeadline: 30s\n---\nReason it through.\n");
        Write("knowledge/pricing.md", "# Pricing\n\nA penny.\n");

        var folder = Folder.Load(_root);
        Assert.Equal("02a7b2c8428f31e3a2b93ca2f5a6ec70", folder.Hash());

        Write("knowledge/urls.yaml", "- https://example.com/plans\n");
        Assert.NotEqual(folder.Hash(), Folder.Load(_root).Hash());
    }

    [Fact]
    public void ASkillFolderHashesTheWayTheGoAndPythonSdksHashIt()
    {
        Write("agent.yaml", "name: jean\nllm: openai/gpt-5.6\nsandbox: daytona\n");
        Write("instructions.md", "You are Jean.\n");
        Write("skills/think.md", "---\ndescription: Work it out\ndeadline: 30s\n---\nReason it through.\n");
        Write("skills/pdf/SKILL.md", "---\ndescription: Fill PDF forms\ndeadline: 2m\n---\nFill the form.\n");
        Write("skills/pdf/reference/forms.md", "# Forms\n");
        Write("skills/pdf/scripts/fill.py", "print('filled')\n");
        Write("skills/pdf/scripts/lib/fill_lib.py", "def fill():\n    return 1\n");
        WriteBytes("skills/pdf/scripts/__pycache__/fill.cpython-313.pyc", [0xcb, 0x0d, 0xff]);
        WriteBytes("skills/pdf/.DS_Store", [0x00, 0xff]);
        Write("knowledge/pricing.md", "# Pricing\n\nA penny.\n");

        Assert.Equal("e47f7807b97bbcbdee683c6c481d1d36", Folder.Load(_root).Hash());
    }

    [Fact]
    public void MovingASkillIntoAFolderKeepsTheHashAndAddingAFileChangesIt()
    {
        Write("agent.yaml", "name: jean\n");
        Write("skills/think.md", "---\ndescription: Work it out\n---\nReason it through.\n");
        var asFile = Folder.Load(_root).Hash();

        File.Move(Path.Combine(_root, "skills", "think.md"), Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "skills", "think")).FullName, "SKILL.md"));
        Assert.Equal(asFile, Folder.Load(_root).Hash());

        Write("skills/think/notes.md", "Check twice.\n");
        Assert.NotEqual(asFile, Folder.Load(_root).Hash());
    }

    [Fact]
    public void RefreshHoursAndSimulationsHashTheWayGoHashesThem()
    {
        Write("agent.yaml", "name: jean\nllm: openai/gpt-5.6\n");
        Write("instructions.md", "You are Jean.\n");
        Write("skills/think.md", "---\ndescription: Work it out\ndeadline: 30s\n---\nReason it through.\n");
        Write("knowledge/pricing.md", "# Pricing\n\nA penny.\n");
        Write("knowledge/urls.yaml", "- https://example.com/pricing\n- url: https://example.com/plans\n  title: Plans\n  refresh_hours: 24\n");
        Write("simulations/b.yaml",
            "- name: lunch\n  scenario: \"Order a <club> & say \\\"hi\\\"\\n\\tthen café\"\n  assertion: One wrap.\n  variations: 3\n  tags:\n    z: \"1\"\n    a: \"2\"\n" +
            "- name: quiet\n  scenario: Say nothing.\n  assertion: Nothing said.\n  mode: audio\n");
        Write("simulations/a.yaml", "- name: first\n  scenario: Hi.\n  assertion: Hello.\n  tags: {}\n");

        var folder = Folder.Load(_root);
        Assert.Equal("d242f7b676d98e6335567dd98c2e44af", folder.Hash());
        Assert.Equal(["first", "lunch", "quiet"], folder.Simulations!.Select(simulation => simulation.Name));
        Assert.Equal(24, folder.KnowledgeUrls[1].RefreshHours);

        Directory.Delete(Path.Combine(_root, "simulations"), recursive: true);
        Assert.Equal("3ddc02964f8d54f4b6e3fb5ce58b37ef", Folder.Load(_root).Hash());

        Write("knowledge/urls.yaml", "- https://example.com/pricing\n");
        Directory.CreateDirectory(Path.Combine(_root, "simulations"));
        var empty = Folder.Load(_root);
        Assert.Empty(empty.Simulations!);
        Assert.Equal("922c062197206e70c42ae6d98b484fc0", empty.Hash());
    }

    [Fact]
    public void ADirectoryWithoutSimulationsLeavesTheStoredOnesAlone()
    {
        Write("agent.yaml", "name: jean\n");

        Assert.Null(Folder.Load(_root).Simulations);
    }

    [Theory]
    [InlineData("- name: lunch\n  scenario: Order.\n")]
    [InlineData("- name: lunch\n  scenario: Order.\n  assertion: Done.\n  mode: video\n")]
    [InlineData("- name: lunch\n  scenario: Order.\n  assertion: Done.\n  turns: 3\n")]
    [InlineData("- name: lunch\n  scenario: Order.\n  assertion: Done.\n- name: lunch\n  scenario: Again.\n  assertion: Done.\n")]
    public void ASimulationThatCannotRunOrIsNamedTwiceIsRefused(string declaration)
    {
        Write("agent.yaml", "name: jean\n");
        Write("simulations/lunch.yaml", declaration);

        Assert.Throws<ConfigurationException>(() => Folder.Load(_root));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1.5")]
    [InlineData("daily")]
    public void ARefreshThatIsNotAWholeNumberOfHoursIsRefused(string hours)
    {
        Write("agent.yaml", "name: jean\n");
        Write("knowledge/urls.yaml", $"- url: https://example.com/plans\n  refresh_hours: {hours}\n");

        Assert.Throws<ConfigurationException>(() => Folder.Load(_root));
    }

    [Theory]
    [InlineData("speed: 0.9\n")]
    [InlineData("thinking_llm: openai/gpt-5.6-sol\n")]
    [InlineData("agent_plugins: [sentry]\n")]
    [InlineData("user_plugins: [linear]\n")]
    [InlineData("progressive_tools: true\n")]
    public void TheOldConfigKeysAreRefused(string declaration)
    {
        Write("agent.yaml", "name: jean\n" + declaration);

        Assert.Throws<ConfigurationException>(() => Folder.Load(_root));
    }

    [Theory]
    [InlineData("greeting: Hello.\n", "Hello.")]
    [InlineData("greeting: |\n  Hello.\n", "Hello.\n")]
    public void AGreetingAsTextHasModeVariation(string declaration, string text)
    {
        Write("agent.yaml", "name: jean\n" + declaration);

        Assert.Equal(new GreetingDeclaration(text, "variation"), Folder.Load(_root).Declaration.Greeting);
    }

    [Fact]
    public void AnEmptyGreetingHasEmptyText()
    {
        Write("agent.yaml", "name: jean\ngreeting: \"\"\n");

        Assert.Equal(new GreetingDeclaration("", "variation"), Folder.Load(_root).Declaration.Greeting);
    }

    [Theory]
    [InlineData("greeting:\n  text: Hello.\n")]
    [InlineData("greeting:\n  text: Hello.\n  mode: \"\"\n")]
    public void AGreetingWithoutModeHasModeVariation(string declaration)
    {
        Write("agent.yaml", "name: jean\n" + declaration);

        Assert.Equal(new GreetingDeclaration("Hello.", "variation"), Folder.Load(_root).Declaration.Greeting);
    }

    [Fact]
    public void AGreetingWithModeExactHasModeExact()
    {
        Write("agent.yaml", "name: jean\ngreeting:\n  text: Hello.\n  mode: exact\n");

        Assert.Equal(new GreetingDeclaration("Hello.", "exact"), Folder.Load(_root).Declaration.Greeting);
    }

    [Fact]
    public void AGreetingWithNoValueIsNull()
    {
        Write("agent.yaml", "name: jean\ngreeting:\n");

        Assert.Null(Folder.Load(_root).Declaration.Greeting);
    }

    [Fact]
    public void AGreetingThatIsNotTextOrAMappingIsRefused()
    {
        Write("agent.yaml", "name: jean\ngreeting: [Hello.]\n");

        var refusal = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));
        Assert.Contains("greeting must be a string, or a mapping with the keys \"text\" and \"mode\"", refusal.Message);
    }

    [Fact]
    public void AnUnknownGreetingKeyIsRefused()
    {
        Write("agent.yaml", "name: jean\ngreeting:\n  text: Hello.\n  tone: warm\n");

        Assert.Throws<ConfigurationException>(() => Folder.Load(_root));
    }

    [Fact]
    public void AStampRecordsTheHashAndWhenItWasSynced()
    {
        Write("agent.yaml", "name: jean\n");
        var folder = Folder.Load(_root);
        Assert.Equal("", folder.ReadStamp());

        folder.WriteStamp("abc");

        Assert.Equal("abc", folder.ReadStamp());
        Assert.Matches("""^\{"hash":"abc","synced_at":"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\+00:00"\}\n$""",
            File.ReadAllText(Path.Combine(_root, Folder.StampFile)));
    }

    [Fact]
    public void SomethingThatIsNotADirectoryIsNotAnAgent()
    {
        Write("jean.md", "You are Jean.");

        Assert.Throws<ConfigurationException>(() => Folder.Load(Path.Combine(_root, "jean.md")));
    }

    [Fact]
    public void AnAgentIsFoundByNameUnderAgentsOrExamples()
    {
        var workspace = Path.GetDirectoryName(_root)!;
        Directory.CreateDirectory(Path.Combine(workspace, "agents", "support"));
        File.WriteAllText(Path.Combine(workspace, "agents", "support", "agent.yaml"), "");
        Directory.CreateDirectory(Path.Combine(workspace, "examples", "voice", "docs"));
        File.WriteAllText(Path.Combine(workspace, "examples", "voice", "docs", "agent.yaml"), "");
        var deeper = Directory.CreateDirectory(Path.Combine(workspace, "src", "app")).FullName;

        Assert.Equal(Path.Combine(workspace, "agents", "support"), Folder.Find("support", deeper));
        Assert.Equal(Path.Combine(workspace, "examples", "voice", "docs"), Folder.Find("docs", deeper));
        Assert.Null(Folder.Find("stored-only", deeper));
    }

    private sealed class ConnectorComparer : IEqualityComparer<ConnectorDeclaration>
    {
        public bool Equals(ConnectorDeclaration? x, ConnectorDeclaration? y) =>
            x is not null && y is not null
            && (x.Name, x.Connector, x.Connection, x.Required) == (y.Name, y.Connector, y.Connection, y.Required)
            && (x.Tools is null ? y.Tools is null : y.Tools is not null && x.Tools.SequenceEqual(y.Tools));

        public int GetHashCode(ConnectorDeclaration obj) => obj.Name.GetHashCode(StringComparison.Ordinal);
    }

    private const string Skill = "---\ndescription: Work it out\n---\nReason it through.\n";

    /// <summary>What links out of the agent directory, what it leads to, what else is there and what the refusal names.</summary>
    public static TheoryData<string, string, Dictionary<string, string>, Dictionary<string, string>, string> LinkedOut => new()
    {
        { "agent.yaml", "agent.yaml", new() { ["agent.yaml"] = "name: jean\n" }, [], "agent.yaml" },
        { "instructions.md", "notes.md", new() { ["notes.md"] = "Elsewhere.\n" }, [], "instructions.md" },
        { "guardrail.md", "notes.md", new() { ["notes.md"] = "Elsewhere.\n" }, [], "guardrail.md" },
        { "skills", "skills", new() { ["skills/think.md"] = Skill }, [], "skills" },
        { "skills/think.md", "think.md", new() { ["think.md"] = Skill }, [], "skills/think.md" },
        { "skills/think", "think", new() { ["think/SKILL.md"] = Skill }, [], "skills/think" },
        { "skills/think/SKILL.md", "SKILL.md", new() { ["SKILL.md"] = Skill }, [], "skills/think/SKILL.md" },
        { "skills/think/notes.txt", "notes.txt", new() { ["notes.txt"] = "Elsewhere.\n" }, new() { ["skills/think/SKILL.md"] = Skill }, "skills/think/notes.txt" },
        { "skills/think/reference", "reference", new() { ["reference/notes.txt"] = "Elsewhere.\n" }, new() { ["skills/think/SKILL.md"] = Skill }, "skills/think/reference" },
        { "knowledge", "knowledge", new() { ["knowledge/doc.md"] = "Elsewhere.\n" }, [], "knowledge" },
        { "knowledge/doc.md", "doc.md", new() { ["doc.md"] = "Elsewhere.\n" }, [], "knowledge/doc.md" },
        // A walk of knowledge/ checks a linked folder before it lists it, so the folder is refused
        // whether or not it holds a file that would be read.
        { "knowledge/loose", "loose", new() { ["loose/doc.md"] = "Elsewhere.\n" }, [], "knowledge/loose" },
        { "knowledge/loose", "loose", new() { ["loose/doc.bin"] = "Elsewhere.\n" }, [], "knowledge/loose" },
        { "knowledge/urls.yaml", "urls.yaml", new() { ["urls.yaml"] = "- https://example.com/elsewhere\n" }, [], "knowledge/urls.yaml" },
        { "simulations", "simulations", new() { ["simulations/calls.yaml"] = "[]\n" }, [], "simulations" },
        { "simulations/calls.yaml", "calls.yaml", new() { ["calls.yaml"] = "[]\n" }, [], "simulations/calls.yaml" },
    };

    [Theory]
    [MemberData(nameof(LinkedOut))]
    public void AFileLinkedFromOutsideTheAgentDirectoryIsRefused(string linked, string to, Dictionary<string, string> outside, Dictionary<string, string> inside, string refused)
    {
        var elsewhere = Path.Combine(Path.GetDirectoryName(_root)!, "elsewhere");
        foreach (var (name, content) in outside)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(elsewhere, name))!);
            File.WriteAllText(Path.Combine(elsewhere, name), content);
        }
        if (linked != "agent.yaml")
        {
            Write("agent.yaml", "name: jean\n");
        }
        foreach (var (name, content) in inside)
        {
            Write(name, content);
        }
        Link(linked, Path.Combine(elsewhere, to));

        var failure = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));

        Assert.Contains($"{refused} links outside the agent directory", failure.Message);
    }

    [Fact]
    public void ALinkLeadingOutThroughAnotherLinkIsRefused()
    {
        Write("agent.yaml", "name: jean\n");
        var elsewhere = Path.Combine(Path.GetDirectoryName(_root)!, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllText(Path.Combine(elsewhere, "doc.md"), "Elsewhere.\n");
        // out/ is never read itself, but the document's link goes through it.
        Link("out", elsewhere);
        Link("knowledge/doc.md", "../out/doc.md");

        var failure = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));

        Assert.Contains("knowledge/doc.md links outside the agent directory", failure.Message);
    }

    [Fact]
    public void AKnowledgeDirectoryLinkedOneLevelUpIsRefused()
    {
        Write("agent.yaml", "name: jean\n");
        // Nothing else is up there, so only refusing knowledge/ itself stops a walk reading the
        // agent's own files back through it.
        Link("knowledge", Path.GetDirectoryName(_root)!);

        var failure = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));

        Assert.Contains("knowledge links outside the agent directory", failure.Message);
    }

    [Fact]
    public void ALinkThatStaysInsideTheAgentDirectoryIsRead()
    {
        Write("agent.yaml", "name: jean\n");
        Write("shared/notes.md", "Be brief.\n");
        Write("shared/think.md", Skill);
        Write("shared/pricing.md", "A penny.\n");
        Link("instructions.md", "shared/notes.md");
        Link("skills/think.md", "../shared/think.md");
        Link("knowledge/pricing.md", "../shared/pricing.md");
        // The agent directory is itself reached through a link, as a checkout often is.
        var through = Path.Combine(Path.GetDirectoryName(_root)!, "linked");
        Directory.CreateSymbolicLink(through, _root);

        var folder = Folder.Load(through);

        Assert.Equal("Be brief.", folder.Instructions);
        Assert.Equal("Reason it through.", Assert.Single(folder.Skills).Instructions);
        var document = Assert.Single(folder.Knowledge);
        Assert.Equal(("pricing.md", "A penny.\n"), (document.Source, document.Text));
    }

    [Fact]
    public void AnAgentDirectoryNamedRelativeToTheWorkingDirectoryKeepsItsLinks()
    {
        Write("agent.yaml", "name: jean\n");
        Write("shared/pricing.md", "A penny.\n");
        Link("knowledge/pricing.md", Path.Combine(_root, "shared", "pricing.md"));
        // Relative to the working directory, without changing it under the other tests.
        var relative = string.Concat(Enumerable.Repeat("../", Directory.GetCurrentDirectory().Count(c => c == '/'))) + _root.TrimStart('/');

        Assert.Equal("pricing.md", Assert.Single(Folder.Load(relative).Knowledge).Source);

        var elsewhere = Path.Combine(Path.GetDirectoryName(_root)!, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllText(Path.Combine(elsewhere, "notes.md"), "Elsewhere.\n");
        Link("instructions.md", Path.Combine(elsewhere, "notes.md"));
        var failure = Assert.Throws<ConfigurationException>(() => Folder.Load(relative));
        Assert.Contains("instructions.md links outside the agent directory", failure.Message);
    }

    [Fact]
    public void ANameThatOnlySharesAPrefixIsComparedAsAWhole()
    {
        Write("agent.yaml", "name: jean\n");
        Write("..shared/a.md", "A penny.\n");
        Link("knowledge/a.md", "../..shared/a.md");

        Assert.Equal("A penny.\n", Assert.Single(Folder.Load(_root).Knowledge).Text);

        Directory.CreateDirectory(_root + "-2");
        File.WriteAllText(Path.Combine(_root + "-2", "notes.md"), "Elsewhere.\n");
        Link("instructions.md", Path.Combine(_root + "-2", "notes.md"));
        var failure = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));
        Assert.Contains("instructions.md links outside the agent directory", failure.Message);
    }

    [Theory]
    [InlineData("instructions.md")]
    [InlineData("skills/loop.md")]
    [InlineData("knowledge/loop.md")]
    [InlineData("simulations/loop.yaml")]
    public void ALinkToItselfIsRefused(string linked)
    {
        Write("agent.yaml", "name: jean\n");
        Link(linked, Path.Combine(_root, linked));

        var failure = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));

        Assert.Contains($"{linked} links outside the agent directory", failure.Message);
    }

    [Fact]
    public void HiddenFilesAreLeftOutOfKnowledge()
    {
        Write("agent.yaml", "name: jean\n");
        Write("knowledge/pricing.md", "A penny.\n");
        Write("knowledge/.draft.md", "Not yet.\n");
        Write("knowledge/.git/notes.md", "Not a document.\n");
        Write("knowledge/__pycache__/notes.md", "Not a document.\n");
        Write("knowledge/guides/setup.md", "Plug it in.\n");
        Write("knowledge/guides/.draft.md", "Not yet.\n");
        Write("knowledge/guides/.git/notes.md", "Not a document.\n");

        Assert.Equal(["guides/setup.md", "pricing.md"], Folder.Load(_root).Knowledge.Select(document => document.Source));
    }

    [Fact]
    public void AHiddenLinkedFolderInKnowledgeIsNeverWalked()
    {
        Write("agent.yaml", "name: jean\n");
        Write("knowledge/pricing.md", "A penny.\n");
        var elsewhere = Path.Combine(Path.GetDirectoryName(_root)!, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllText(Path.Combine(elsewhere, "notes.md"), "Elsewhere.\n");
        // Walked, it would be refused as leading out, so the load shows it was left unopened.
        Link("knowledge/.cache", elsewhere);

        Assert.Equal(["pricing.md"], Folder.Load(_root).Knowledge.Select(document => document.Source));
    }

    [Fact]
    public void AnEditorsLockFileInSkillsAndSimulationsIsLeftOut()
    {
        Write("agent.yaml", "name: jean\n");
        Write("instructions.md", "Be brief.\n");
        Write("skills/think.md", Skill);
        Write("skills/.draft.md", Skill);
        Write("knowledge/pricing.md", "A penny.\n");
        Write("simulations/calls.yaml", "- name: lunch\n  scenario: Order lunch.\n  assertion: Lunch is ordered.\n");
        Write("simulations/.draft.yaml", "- name: draft\n  scenario: Order lunch.\n  assertion: Lunch is ordered.\n");
        // What Emacs leaves beside a file with unsaved edits: a link to who is editing it.
        Link("skills/.#think.md", "jean@laptop.4242:1732500000");
        Link("simulations/.#calls.yaml", "jean@laptop.4242:1732500000");

        var folder = Folder.Load(_root);

        Assert.Equal("Be brief.", folder.Instructions);
        Assert.Equal(["think"], folder.Skills.Select(skill => skill.Name));
        Assert.Equal(["pricing.md"], folder.Knowledge.Select(document => document.Source));
        Assert.Equal(["lunch"], folder.Simulations!.Select(simulation => simulation.Name));
    }

    /// <summary>Points <paramref name="name"/>, under the agent directory, at <paramref name="target"/>.</summary>
    private void Link(string name, string target)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.CreateSymbolicLink(path, target);
    }

    private void Write(string name, string content)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private void WriteBytes(string name, byte[] content)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    [Theory]
    [InlineData("connectors: {}\n", "connectors must be a list")]
    [InlineData("connectors: {a: b}\n", "connectors must be a list")]
    [InlineData("connectors: linear\n", "connectors must be a list")]
    public void ANonListConnectorsValueIsRefusedWithGoWording(string declaration, string reason)
    {
        Write("agent.yaml", "name: jean\n" + declaration);

        var refused = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));

        Assert.Equal(Path.Combine(_root, "agent.yaml") + ": " + reason, refused.Message);
    }

    [Fact]
    public void AToolsMappingIsRefusedByYamlDotNet()
    {
        Write("agent.yaml", "name: jean\nconnectors:\n  - name: github\n    tools: {}\n");

        var refused = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));

        // Go: yaml-library error "cannot unmarshal !!map into []string"; .NET keeps its own wording
        Assert.Contains("Expected 'SequenceStart', got 'MappingStart'", refused.Message);
    }

    [Fact]
    public void AQuotedNullAliasIsANameNotANullEntry()
    {
        Write("agent.yaml", "name: jean\nconnectors:\n  - \"null\"\n");

        var connectors = Folder.Load(_root).Declaration.Connectors!;

        Assert.Equal("null", Assert.Single(connectors).Name);
    }

    [Fact]
    public void AgentsAreReadWithTheKeysTheRouterTakesAnEmptyListIncluded()
    {
        Write("agent.yaml",
            "name: jean\nagents:\n  - config: billing\n    tool: ask_billing\n    description: Answers questions about invoices.\n" +
            "    timeout_ms: 60000\n    max_tool_rounds: -1\n  - {config: returns, tool: ask_returns}\n");

        var agents = Folder.Load(_root).Declaration.Agents!;
        Assert.Equal(2, agents.Count);
        Assert.Equal(("billing", "ask_billing", "Answers questions about invoices.", 60_000L, -1L),
            (agents[0].Config, agents[0].Tool, agents[0].Description, agents[0].TimeoutMs, agents[0].MaxToolRounds));
        Assert.Equal(("returns", "ask_returns", null, null, null),
            (agents[1].Config, agents[1].Tool, agents[1].Description, agents[1].TimeoutMs, agents[1].MaxToolRounds));

        Write("agent.yaml", "name: jean\nagents: [{config: billing, tool: ask_billing, max_tool_rounds: 0}]\n");
        var zeroRounds = Assert.Single(Folder.Load(_root).Declaration.Agents!);
        Assert.Equal(("billing", "ask_billing", null, null, 0L),
            (zeroRounds.Config, zeroRounds.Tool, zeroRounds.Description, zeroRounds.TimeoutMs, zeroRounds.MaxToolRounds));

        // Whether a value is in range is the router's to say, so it is sent as written.
        Write("agent.yaml", "name: jean\nagents:\n  - config: billing\n    tool: ask_billing\n    timeout_ms: 0\n");
        var zeroTimeout = Assert.Single(Folder.Load(_root).Declaration.Agents!);
        Assert.Equal(0L, zeroTimeout.TimeoutMs);

        Write("agent.yaml",
            "name: jean\nagents:\n  - config: billing\n    tool: ask_billing\n    description:\n    timeout_ms: ~\n    max_tool_rounds: null\n" +
            "  - {config: returns, tool: ask_returns, description: ''}\n");
        var omitted = Folder.Load(_root).Declaration.Agents!;
        Assert.Equal(2, omitted.Count);
        Assert.All(omitted, child => Assert.Equal((null, null, null), (child.Description, child.TimeoutMs, child.MaxToolRounds)));

        Write("agent.yaml", "name: jean\nagents: []\n");
        Assert.Empty(Folder.Load(_root).Declaration.Agents!);
    }

    [Theory]
    [InlineData("")]
    [InlineData("agents:\nllm: llm-fast\n")]
    [InlineData("agents: null\n")]
    [InlineData("agents: ~\n")]
    [InlineData("agents:\n  # later\n")]
    public void AgentsAbsentOrNullLeavesDeclarationAgentsNull(string declaration)
    {
        Write("agent.yaml", "name: jean\n" + declaration);

        Assert.Null(Folder.Load(_root).Declaration.Agents);
    }

    [Theory]
    [InlineData("agents: billing\n", "agents should be a list")]
    [InlineData("agents:\n  config: billing\n", "agents should be a list")]
    [InlineData("agents: {}\n", "agents should be a list")]
    [InlineData("agents: true\n", "agents should be a list")]
    [InlineData("agents:\n  - billing\n", "agents: each one is a mapping with a config and a tool")]
    [InlineData("agents:\n  - ~\n", "agents: each one is a mapping with a config and a tool")]
    [InlineData("agents:\n  - [billing]\n", "agents: each one is a mapping with a config and a tool")]
    [InlineData("agents:\n  - tool: ask_billing\n", "agents: each one is a mapping with a config and a tool")]
    [InlineData("agents:\n  - config: billing\n", "agents: each one is a mapping with a config and a tool")]
    [InlineData("agents:\n  - config: ''\n    tool: ask_billing\n", "agents: each one is a mapping with a config and a tool")]
    [InlineData("agents:\n  - config: billing\n    tool: ''\n", "agents: each one is a mapping with a config and a tool")]
    [InlineData("agents:\n  - config: billing\n    tool: ask_billing\n    timeout: 60000\n", "unknown agents setting: timeout")]
    [InlineData("agents:\n  - config: 123\n    tool: ask_billing\n", "agents.config must be a string")]
    [InlineData("agents:\n  - config: billing\n    tool: true\n", "agents.tool must be a string")]
    [InlineData("agents:\n  - config: billing\n    tool: ask_billing\n    description: 42\n", "agents.description must be a string")]
    [InlineData("agents:\n  - config: billing\n    tool: ask_billing\n    description: [a]\n", "agents.description must be a string")]
    [InlineData("agents:\n  - config: billing\n    tool: ask_billing\n    timeout_ms: 1m\n", "agents.timeout_ms must be an integer")]
    [InlineData("agents:\n  - config: billing\n    tool: ask_billing\n    timeout_ms: '60000'\n", "agents.timeout_ms must be an integer")]
    [InlineData("agents:\n  - config: billing\n    tool: ask_billing\n    timeout_ms: ''\n", "agents.timeout_ms must be an integer")]
    [InlineData("agents:\n  - config: billing\n    tool: ask_billing\n    timeout_ms: true\n", "agents.timeout_ms must be an integer")]
    [InlineData("agents:\n  - config: billing\n    tool: ask_billing\n    max_tool_rounds: 2.5\n", "agents.max_tool_rounds must be an integer")]
    [InlineData("agents:\n  - config: billing\n    tool: ask_billing\n    max_tool_rounds: four\n", "agents.max_tool_rounds must be an integer")]
    public void AgentsThatCannotBeReadAreRefusedWithTheirReason(string declaration, string reason)
    {
        Write("agent.yaml", "name: jean\n" + declaration);

        var refused = Assert.Throws<ConfigurationException>(() => Folder.Load(_root));

        Assert.Equal(Path.Combine(_root, "agent.yaml") + ": " + reason, refused.Message);
    }
}
