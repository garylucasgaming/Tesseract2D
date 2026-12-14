using System.Text.Json;
using Xunit;

namespace T2D.Cli.Tests;

/// <summary>
/// Regression tests for the shell→CLI argument mangling recovery (ISS-013)
/// and the dispatch input-source flags (ISS-024: --file / --stdin).
/// </summary>
public sealed class PayloadRecoveryTests
{
    private const string ExePath = @"D:\tools\T2D.Cli.exe";

    // --- PayloadRecovery.SliceFromCommandLine --------------------------------

    [Fact]
    public void Slice_RecoversPowerShellMangledPayload_WithSpacesAndQuotes()
    {
        // Windows PowerShell wraps the whole value in quotes without escaping
        // the embedded ones; the raw command line still shows the payload.
        var raw = ExePath + @" dispatch map.rename ""{""name"":""Untitled Map""}""";
        var slice = PayloadRecovery.SliceFromCommandLine(raw, "dispatch", "map.rename");

        Assert.Equal(@"{""name"":""Untitled Map""}", slice);

        var parsed = PayloadRecovery.TryParseJson(slice!, out var element, out _);
        Assert.True(parsed);
        Assert.Equal("Untitled Map", element.GetProperty("name").GetString());
    }

    [Fact]
    public void Slice_ThenParse_ToleratesCmdEscapedQuotes()
    {
        // cmd.exe form with \" escapes: the slice keeps them, TryParseJson
        // unescapes as a fallback and still yields the same value.
        var raw = ExePath + @" dispatch map.rename ""{\""name\"":\""Untitled Map\""}""";
        var slice = PayloadRecovery.SliceFromCommandLine(raw, "dispatch", "map.rename");

        Assert.Equal(@"{\""name\"":\""Untitled Map\""}", slice);

        var parsed = PayloadRecovery.TryParseJson(slice!, out var element, out _);
        Assert.True(parsed);
        Assert.Equal("Untitled Map", element.GetProperty("name").GetString());
    }

    [Fact]
    public void Slice_HandlesPayloadWithSpaceAfterColon_SplitShape()
    {
        // Quote-state flips can also split the payload into several argv
        // entries; the raw line still contains the whole original text.
        var raw = ExePath + @" dispatch map.rename ""{""name"": ""Untitled Map""}""";
        var slice = PayloadRecovery.SliceFromCommandLine(raw, "dispatch", "map.rename");

        Assert.Equal(@"{""name"": ""Untitled Map""}", slice);
        Assert.True(PayloadRecovery.TryParseJson(slice!, out _, out _));
    }

    [Fact]
    public void Slice_ReturnsNull_WhenTokensMissingOrNothingFollows()
    {
        Assert.Null(PayloadRecovery.SliceFromCommandLine(ExePath + " dispatch", "dispatch", "map.rename"));
        Assert.Null(PayloadRecovery.SliceFromCommandLine(ExePath + " dispatch map.rename", "dispatch", "map.rename"));
        Assert.Null(PayloadRecovery.SliceFromCommandLine(ExePath + " manifest --out x.json", "dispatch", "map.rename"));
    }

    [Fact]
    public void Slice_SkipsVerbTokensInsideOtherArguments()
    {
        // A directory named "dispatch" in the exe path must not be mistaken
        // for the verb unless the next token is the command id.
        var raw = @"D:\dispatch\T2D.Cli.exe dispatch map.rename ""{""name"":1}""";
        var slice = PayloadRecovery.SliceFromCommandLine(raw, "dispatch", "map.rename");

        Assert.Equal(@"{""name"":1}", slice);
    }

    // --- PayloadRecovery.JoinSplitArgs ---------------------------------------

    [Fact]
    public void Join_ReassemblesPayloadSplitAtSpaces()
    {
        var joined = PayloadRecovery.JoinSplitArgs(new[] { @"{""name"":""Untitled", @"Map""}" });

        Assert.Equal(@"{""name"":""Untitled Map""}", joined);
        Assert.True(PayloadRecovery.TryParseJson(joined, out var element, out _));
        Assert.Equal("Untitled Map", element.GetProperty("name").GetString());
    }

    // --- PayloadRecovery.TryParseJson ----------------------------------------

    [Fact]
    public void TryParse_AcceptsValidJsonDirectly()
    {
        Assert.True(PayloadRecovery.TryParseJson("""{"name":"Untitled Map"}""", out var element, out var error));
        Assert.Null(error);
        Assert.Equal("Untitled Map", element.GetProperty("name").GetString());
    }

    [Fact]
    public void TryParse_RejectsMangledPayloadWithoutRawLine()
    {
        // What the runtime's args array holds after PS 5.1 eats the quotes and
        // splits at the space: joining the pieces (quotes gone) is not JSON.
        var joined = PayloadRecovery.JoinSplitArgs(new[] { "{name:Untitled", @"Map""}" });
        Assert.Equal(@"{name:Untitled Map""}", joined);
        Assert.False(PayloadRecovery.TryParseJson(joined, out _, out var error));
        Assert.NotNull(error);
    }

    // --- PayloadRecovery.RepairPowerShellEatenQuotes --------------------------

    [Fact]
    public void Repair_RestoresFlatSingleKeyObject()
    {
        // The measured PS 5.1 shape: {"name":"Untitled Map"} -> {name:Untitled Map}
        var repaired = PayloadRecovery.RepairPowerShellEatenQuotes(@"{name:Untitled Map}");
        Assert.Equal(@"{""name"":""Untitled Map""}", repaired);
        Assert.True(PayloadRecovery.TryParseJson(repaired!, out var element, out _));
        Assert.Equal("Untitled Map", element.GetProperty("name").GetString());
    }

    [Fact]
    public void Repair_HandlesTrailingWrapperResidue()
    {
        // Split-at-space variant: joined pieces keep a stray wrapper quote.
        var repaired = PayloadRecovery.RepairPowerShellEatenQuotes(@"{name:Untitled Map""}");
        Assert.Equal(@"{""name"":""Untitled Map""}", repaired);
    }

    [Fact]
    public void Repair_KeepsScalarsBare()
    {
        Assert.Equal("""{"enabled":true}""", PayloadRecovery.RepairPowerShellEatenQuotes("{enabled:true}"));
        Assert.Equal("""{"index":42}""", PayloadRecovery.RepairPowerShellEatenQuotes("{index:42}"));
        Assert.Equal("""{"scale":0.5}""", PayloadRecovery.RepairPowerShellEatenQuotes("{scale:0.5}"));
        Assert.Equal("""{"maybe":null}""", PayloadRecovery.RepairPowerShellEatenQuotes("{maybe:null}"));
    }

    [Fact]
    public void Repair_RejectsAmbiguousShapes()
    {
        // Multi-key, nested, empty, and structurally ambiguous shapes must stay
        // invalid so they fail loudly instead of dispatching wrong data.
        Assert.Null(PayloadRecovery.RepairPowerShellEatenQuotes("{a:1,b:2}"));
        Assert.Null(PayloadRecovery.RepairPowerShellEatenQuotes("{a:{x:1}}"));
        Assert.Null(PayloadRecovery.RepairPowerShellEatenQuotes("{name:}"));
        Assert.Null(PayloadRecovery.RepairPowerShellEatenQuotes("{a:b:c}"));
        Assert.Null(PayloadRecovery.RepairPowerShellEatenQuotes("{a:x,y}"));
        Assert.Null(PayloadRecovery.RepairPowerShellEatenQuotes("[1,2]"));
    }

    // --- DispatchArgs.Parse ---------------------------------------------------

    [Fact]
    public void Parse_InlinePayload()
    {
        var args = DispatchArgs.Parse(new[] { "map.rename", """{"name":"X"}""" });

        Assert.Null(args.Error);
        Assert.Equal("map.rename", args.CommandId);
        Assert.Single(args.PayloadPieces);
        Assert.Null(args.FilePath);
        Assert.False(args.FromStdin);
    }

    [Fact]
    public void Parse_MangledSplitPieces_CountAsPayload()
    {
        var args = DispatchArgs.Parse(new[] { "map.rename", @"{""name"":", @"""Untitled""}" });

        Assert.Null(args.Error);
        Assert.Equal("map.rename", args.CommandId);
        Assert.Equal(2, args.PayloadPieces.Count);
    }

    [Fact]
    public void Parse_FileFlag_SpacedAndEqualsForms()
    {
        var spaced = DispatchArgs.Parse(new[] { "map.rename", "--file", "req.json" });
        Assert.Null(spaced.Error);
        Assert.Equal("map.rename", spaced.CommandId);
        Assert.Equal("req.json", spaced.FilePath);
        Assert.Empty(spaced.PayloadPieces);

        var equals = DispatchArgs.Parse(new[] { "map.rename", "--file=req.json" });
        Assert.Null(equals.Error);
        Assert.Equal("req.json", equals.FilePath);
    }

    [Fact]
    public void Parse_StdinFlag_AndDashShorthand()
    {
        var flag = DispatchArgs.Parse(new[] { "map.rename", "--stdin" });
        Assert.Null(flag.Error);
        Assert.True(flag.FromStdin);
        Assert.Null(flag.FilePath);

        var dash = DispatchArgs.Parse(new[] { "map.rename", "--file", "-" });
        Assert.Null(dash.Error);
        Assert.True(dash.FromStdin);
        Assert.Null(dash.FilePath);
    }

    [Fact]
    public void Parse_RejectsConflictingAndIncompleteSources()
    {
        Assert.NotNull(DispatchArgs.Parse(new[] { "map.rename", "--file", "a.json", "--stdin" }).Error);
        Assert.NotNull(DispatchArgs.Parse(new[] { "map.rename", "--file" }).Error);
        Assert.NotNull(DispatchArgs.Parse(new[] { "map.rename", "--file=" }).Error);
        Assert.NotNull(DispatchArgs.Parse(new[] { "map.rename", "--file=x.json", "extra" }).Error);
    }

    [Fact]
    public void Parse_MissingCommandId_IsNotAnErrorHere()
    {
        // RunAsync owns the "command id required" message; Parse just reports it.
        var args = DispatchArgs.Parse(Array.Empty<string>());
        Assert.Null(args.Error);
        Assert.Null(args.CommandId);
    }
}
