using System.Diagnostics;
using System.Reflection;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Regression coverage for the ArenaShooter room-code entry UX: the forgiving
/// normalization matrix (case, hyphens, prefix, whitespace/newlines, labels,
/// punctuation, 1/I→L confusions), actionable failure classification for
/// short/garbled/checksum-mismatch input, and the guarantee that every single
/// wrong character is still rejected by the checksum.
/// </summary>
public sealed class ArenaShooterJoinCodeTests
{
    private static string ProjectRoot()
        => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Templates", "ArenaShooter"));

    private static string GameplayAssemblyPath()
        => Path.Combine(ProjectRoot(), "Source", "ArenaShooter.Gameplay", "bin",
            "Debug", "net8.0", "ArenaShooter.Gameplay.dll");

    private static void EnsureGameplayAssemblyBuilt()
    {
        lock (TemplateBuildGate.BuildLock)
        {
            var root = ProjectRoot();
            var dll = GameplayAssemblyPath();
            var newest = DateTime.MinValue;
            var scriptsDir = Path.Combine(root, "Content", "Assets", "Scripts");
            if (Directory.Exists(scriptsDir))
                newest = Directory.GetFiles(scriptsDir, "*.cs", SearchOption.AllDirectories)
                    .Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(DateTime.MinValue).Max();
            var sourceDir = Path.Combine(root, "Source", "ArenaShooter.Gameplay");
            foreach (var file in Directory.GetFiles(sourceDir, "*.cs"))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                    file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                    continue;
                var writeTime = File.GetLastWriteTimeUtc(file);
                if (writeTime > newest)
                    newest = writeTime;
            }
            var csproj = Path.Combine(sourceDir, "ArenaShooter.Gameplay.csproj");
            var projectFile = new FileInfo(csproj);
            if (projectFile.Exists && projectFile.LastWriteTimeUtc > newest)
                newest = projectFile.LastWriteTimeUtc;
            if (File.Exists(dll) && File.GetLastWriteTimeUtc(dll) >= newest)
                return;

            var info = new ProcessStartInfo("dotnet", $"build \"{csproj}\" -v q --nologo --no-restore")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var process = Process.Start(info)!;
            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                var tail = string.Join("\n", output.Split('\n')
                    .Select(l => l.TrimEnd()).Where(l => l.Length > 0).TakeLast(15));
                throw new InvalidOperationException(
                    $"Building the template's ArenaShooter.Gameplay assembly failed (exit {process.ExitCode}). Build tail:\n{tail}");
            }
        }
    }

    private static readonly Lazy<Type> JoinCodeType = new(() =>
    {
        EnsureGameplayAssemblyBuilt();
        var dll = GameplayAssemblyPath();
        Assert.True(File.Exists(dll), $"Gameplay assembly not built at {dll}");
        return Assembly.LoadFrom(dll).GetType("JoinCode", throwOnError: true)!;
    });

    private static string Alphabet()
        => (string)JoinCodeType.Value.GetField("Alphabet", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

    private static string Encode(string address, int port, string? connectionKey = null)
    {
        var method = JoinCodeType.Value.GetMethod("Encode", BindingFlags.Public | BindingFlags.Static)!;
        return (string)method.Invoke(null, new object?[] { address, port, connectionKey })!;
    }

    private static string EncodePunch(string connectionKey)
    {
        var method = JoinCodeType.Value.GetMethod("EncodePunch", BindingFlags.Public | BindingFlags.Static)!;
        return (string)method.Invoke(null, new object?[] { connectionKey })!;
    }

    private static string GeneratePunchKey()
    {
        var method = JoinCodeType.Value.GetMethod("GeneratePunchKey", BindingFlags.Public | BindingFlags.Static)!;
        return (string)method.Invoke(null, null)!;
    }

    private static DecodedView? Decode(string? input)
    {
        var method = JoinCodeType.Value.GetMethod("Decode", BindingFlags.Public | BindingFlags.Static)!;
        var result = method.Invoke(null, new object?[] { input });
        return result == null ? null : DecodedView.From(result);
    }

    private static (bool Ok, DecodedView? Code, string Error) TryDecode(string? input)
    {
        var method = JoinCodeType.Value.GetMethod("TryDecode", BindingFlags.Public | BindingFlags.Static)!;
        var args = new object?[] { input, null, null };
        var ok = (bool)method.Invoke(null, args)!;
        var code = args[1] == null ? null : DecodedView.From(args[1]!);
        var error = args[2]?.ToString() ?? string.Empty;
        return (ok, code, error);
    }

    private sealed record DecodedView(string Address, int Port, bool HasKeyTag, bool ChecksumOk, bool IsPunch, string? ConnectionKey)
    {
        public static DecodedView From(object boxed)
        {
            var type = boxed.GetType();
            return new DecodedView(
                (string)type.GetProperty("Address")!.GetValue(boxed)!,
                (int)type.GetProperty("Port")!.GetValue(boxed)!,
                (bool)type.GetProperty("HasKeyTag")!.GetValue(boxed)!,
                (bool)type.GetProperty("ChecksumOk")!.GetValue(boxed)!,
                (bool)type.GetProperty("IsPunch")!.GetValue(boxed)!,
                (string?)type.GetProperty("ConnectionKey")!.GetValue(boxed));
        }
    }

    [Fact]
    public void EncodedCodeUsesGroupedUnambiguousAlphabet()
    {
        var alphabet = Alphabet();
        Assert.Equal(32, alphabet.Length);
        Assert.DoesNotContain('0', alphabet);
        Assert.DoesNotContain('O', alphabet);
        Assert.DoesNotContain('1', alphabet);
        Assert.DoesNotContain('I', alphabet);
        Assert.Contains('L', alphabet);

        var code = Encode("192.168.2.36", 27015);
        Assert.StartsWith("ARENA-", code);
        var parts = code.Split('-');
        Assert.Equal(4, parts.Length);
        Assert.Equal(5, parts[1].Length);
        Assert.Equal(5, parts[2].Length);
        Assert.Single(parts[3]);
        var payload = code["ARENA-".Length..].Replace("-", "");
        Assert.All(payload, c => Assert.Contains(c, alphabet));
        Assert.DoesNotContain(payload, c => c is '0' or 'O' or '1' or 'I');
    }

    [Fact]
    public void NormalizationMatrixDecodesToHostAddressAndPort()
    {
        const string address = "127.0.0.1";
        const int port = 27015;
        var code = Encode(address, port);
        var bare = code["ARENA-".Length..];
        var bareCompact = bare.Replace("-", "");
        var variants = new (string Name, string Input)[]
        {
            ("exact", code),
            ("lowercase", code.ToLowerInvariant()),
            ("lowercase no hyphens", code.Replace("-", "").ToLowerInvariant()),
            ("missing ARENA prefix", bare),
            ("missing prefix and hyphens", bareCompact),
            ("spaces instead of hyphens", code.Replace("-", " ")),
            ("extra hyphens", "ARENA--" + bare.Replace("-", "---")),
            ("leading and trailing whitespace/newlines", $" \t\r\n{code}\r\n "),
            ("internal newline wrap", code.Replace("-", "-\n")),
            ("double-quoted", $"\"{code}\""),
            ("parenthesized", $"({code})"),
            ("backtick quoted", $"`{code}`"),
            ("Code: label", $"Code: {code}"),
            ("Room code: label", $"Room code: {code}"),
            ("code = label lowercase", $"code = {code}"),
            ("quoted label lowercase spaces trailing punctuation",
                $"  \"Room code: {code.ToLowerInvariant().Replace("-", " ")}.\" \n"),
            ("unicode dashes", code.Replace("-", "\u2014")),
            ("underscores", code.Replace("-", "_")),
            ("trailing period", $"{code}."),
            ("prefixless with spaces", bare.Replace("-", "  ")),
        };

        foreach (var (name, input) in variants)
        {
            var result = TryDecode(input);
            Assert.True(result.Ok, $"{name}: expected decode success, got {result.Error} for '{input}'");
            Assert.Equal("None", result.Error);
            Assert.NotNull(result.Code);
            Assert.Equal(address, result.Code!.Address);
            Assert.Equal(port, result.Code.Port);
            Assert.False(result.Code.HasKeyTag);
            Assert.True(result.Code.ChecksumOk);

            var legacy = Decode(input);
            Assert.NotNull(legacy);
            Assert.Equal(address, legacy!.Address);
            Assert.Equal(port, legacy.Port);
            Assert.True(legacy.ChecksumOk);
        }
    }

    [Fact]
    public void ConfusableOneAndIAreNormalizedToDisplayedL()
    {
        const string address = "10.0.0.2";
        var foundPort = 0;
        var code = string.Empty;
        for (var port = 1; port <= 65535; port++)
        {
            var candidate = Encode(address, port);
            if (candidate.Contains('L'))
            {
                code = candidate;
                foundPort = port;
                break;
            }
        }
        Assert.True(foundPort > 0, "Expected an encoded code containing the letter L.");
        Assert.Contains('L', code);

        foreach (var replacement in new[] { '1', 'I', 'i' })
        {
            var variant = code.Replace('L', replacement);
            var result = TryDecode(variant);
            Assert.True(result.Ok, $"replace L with {replacement}: {result.Error} for '{variant}'");
            Assert.Equal("None", result.Error);
            Assert.Equal(address, result.Code!.Address);
            Assert.Equal(foundPort, result.Code.Port);
            Assert.True(result.Code.ChecksumOk);
        }

        var lowercase = TryDecode(code.ToLowerInvariant());
        Assert.True(lowercase.Ok);
        Assert.Equal(address, lowercase.Code!.Address);
        Assert.Equal(foundPort, lowercase.Code.Port);
    }

    [Fact]
    public void ZeroAndOAreRejectedAsInvalidCharactersNotSilentlySwapped()
    {
        var code = Encode("192.168.2.36", 27015);
        var dataStart = "ARENA-".Length;
        foreach (var bad in new[] { '0', 'O', 'o' })
        {
            var chars = code.ToCharArray();
            chars[dataStart] = bad;
            var input = new string(chars);
            var result = TryDecode(input);
            Assert.False(result.Ok, $"'{bad}' should not decode: {input}");
            Assert.Equal("InvalidCharacters", result.Error);
            Assert.Null(Decode(input));
        }
    }

    [Theory]
    [InlineData("", "Empty")]
    [InlineData("   ", "Empty")]
    [InlineData("---", "Empty")]
    [InlineData("Code:", "InvalidCharacters")]
    [InlineData("ARENA-", "TooShort")]
    [InlineData("ARENA-ABCDE", "TooShort")]
    [InlineData("ABC", "TooShort")]
    [InlineData("ARENA-82P23-4AUE9", "TooShort")]
    [InlineData("ARENA-82P23-4AUE9-YZX", "TooLong")]
    [InlineData("ARENA-82P23-4AUE9-YEXTRA", "TooLong")]
    [InlineData("ARENA-82P23:4AUE9-Y", "InvalidCharacters")]
    [InlineData("ARENA-82P23-4AUE9-0", "InvalidCharacters")]
    public void StructuralFailuresClassifyActionableVerdicts(string input, string expectedError)
    {
        var result = TryDecode(input);
        Assert.False(result.Ok);
        Assert.Equal(expectedError, result.Error);
    }

    [Fact]
    public void EverySingleCharacterSubstitutionIsRejectedByChecksum()
    {
        const string address = "192.168.2.36";
        const int port = 27015;
        var code = Encode(address, port);
        var alphabet = Alphabet();
        var payloadPositions = new List<int>();
        for (var i = "ARENA-".Length; i < code.Length; i++)
        {
            if (code[i] != '-')
                payloadPositions.Add(i);
        }
        Assert.Equal(11, payloadPositions.Count);

        foreach (var position in payloadPositions)
        {
            var original = alphabet.IndexOf(code[position]);
            Assert.True(original >= 0);
            foreach (var step in new[] { 1, 13 })
            {
                var replacement = alphabet[(original + step) % alphabet.Length];
                var chars = code.ToCharArray();
                chars[position] = replacement;
                var input = new string(chars);
                var result = TryDecode(input);
                Assert.False(result.Ok, $"pos {position} {code[position]}->{replacement} unexpectedly valid: {input}");
                Assert.Equal("ChecksumMismatch", result.Error);
                Assert.NotNull(result.Code);
                Assert.False(result.Code!.ChecksumOk);

                var legacy = Decode(input);
                Assert.NotNull(legacy);
                Assert.False(legacy!.ChecksumOk);
            }
        }
    }

    [Fact]
    public void KeyTaggedCodeDecodesAddressAndMarksKeyLocked()
    {
        var code = Encode("127.0.0.1", 27015, "secret-key");
        Assert.Equal(5, code.Split('-').Length);
        var result = TryDecode(code.ToLowerInvariant());
        Assert.True(result.Ok);
        Assert.Equal("None", result.Error);
        Assert.NotNull(result.Code);
        Assert.True(result.Code!.HasKeyTag);
        Assert.Equal("127.0.0.1", result.Code.Address);
        Assert.Equal(27015, result.Code.Port);

        var legacy = Decode(code);
        Assert.NotNull(legacy);
        Assert.True(legacy!.HasKeyTag);
    }

    // ====================================================
    // v2 NAT-punch codes
    // ====================================================

    [Fact]
    public void PunchCodeEmbedsKeyAndRoundTripsThroughNormalizer()
    {
        const string key = "ABCDEFGHJKL3"; // 12 chars, includes L for 1/I checks
        Assert.Equal(12, key.Length);
        var alphabet = Alphabet();
        var code = EncodePunch(key);
        Assert.StartsWith("ARENA-", code);
        var parts = code.Split('-');
        Assert.Equal(4, parts.Length);
        Assert.Equal(5, parts[1].Length);
        Assert.Equal(5, parts[2].Length);
        Assert.Equal(4, parts[3].Length);
        var payload = code["ARENA-".Length..].Replace("-", "");
        Assert.Equal(14, payload.Length);
        Assert.Equal('P', payload[0]);
        Assert.All(payload, c => Assert.Contains(c, alphabet));
        Assert.DoesNotContain(payload, c => c is '0' or 'O' or '1' or 'I');

        var bare = code["ARENA-".Length..];
        var variants = new (string Name, string Input)[]
        {
            ("exact", code),
            ("lowercase", code.ToLowerInvariant()),
            ("lowercase no hyphens", code.Replace("-", "").ToLowerInvariant()),
            ("missing prefix", bare),
            ("missing prefix and hyphens", bare.Replace("-", "")),
            ("spaces instead of hyphens", code.Replace("-", " ")),
            ("extra hyphens", "ARENA--" + bare.Replace("-", "---")),
            ("leading and trailing whitespace", $" \t\r\n{code}\r\n "),
            ("double-quoted", $"\"{code}\""),
            ("Room code: label", $"Room code: {code}"),
            ("quoted lowercase label", $"  \"code = {code.ToLowerInvariant().Replace("-", " ")}.\" \n"),
            ("unicode dashes", code.Replace("-", "\u2014")),
            ("underscores", code.Replace("-", "_")),
            ("trailing period", $"{code}."),
            ("1/I confusables for L", code.Replace('L', '1').Replace('1', 'I')),
        };

        foreach (var (name, input) in variants)
        {
            var result = TryDecode(input);
            Assert.True(result.Ok, $"{name}: expected decode success, got {result.Error} for '{input}'");
            Assert.Equal("None", result.Error);
            Assert.NotNull(result.Code);
            Assert.True(result.Code!.IsPunch);
            Assert.Equal(key, result.Code.ConnectionKey);
            Assert.False(result.Code.HasKeyTag);
            Assert.True(result.Code.ChecksumOk);
            Assert.Equal(string.Empty, result.Code.Address);
            Assert.Equal(0, result.Code.Port);

            var legacy = Decode(input);
            Assert.NotNull(legacy);
            Assert.True(legacy!.IsPunch);
            Assert.Equal(key, legacy.ConnectionKey);
            Assert.True(legacy.ChecksumOk);
        }
    }

    [Fact]
    public void PunchCodeSingleCharacterCorruptionIsRejected()
    {
        const string key = "ABCDEFGHJKL3";
        var code = EncodePunch(key);
        var alphabet = Alphabet();
        var payloadPositions = new List<int>();
        for (var i = "ARENA-".Length; i < code.Length; i++)
        {
            if (code[i] != '-')
                payloadPositions.Add(i);
        }
        Assert.Equal(14, payloadPositions.Count);

        foreach (var position in payloadPositions)
        {
            var original = alphabet.IndexOf(code[position]);
            Assert.True(original >= 0);
            foreach (var step in new[] { 1, 13 })
            {
                var replacement = alphabet[(original + step) % alphabet.Length];
                var chars = code.ToCharArray();
                chars[position] = replacement;
                var input = new string(chars);
                var result = TryDecode(input);
                Assert.False(result.Ok, $"pos {position} {code[position]}->{replacement} unexpectedly valid: {input}");
                if (position == "ARENA-".Length)
                {
                    // Corrupting the mode marker makes the 14-char body look
                    // like an over-long v1 code (same verdict as legacy input).
                    Assert.Equal("TooLong", result.Error);
                }
                else
                {
                    Assert.Equal("ChecksumMismatch", result.Error);
                    Assert.NotNull(result.Code);
                    Assert.True(result.Code!.IsPunch);
                    Assert.False(result.Code.ChecksumOk);
                }
            }
        }
    }

    [Fact]
    public void PunchAndIpCodesDecodeAccordingToTheirMode()
    {
        var ipCode = Encode("192.168.2.36", 27015);
        var key = GeneratePunchKey();
        Assert.Equal(12, key.Length);
        Assert.Equal(12, GeneratePunchKey().Length);
        Assert.All(key, c => Assert.Contains(c, Alphabet()));
        var punchCode = EncodePunch(key);

        var ipDecoded = TryDecode(ipCode);
        Assert.True(ipDecoded.Ok);
        Assert.False(ipDecoded.Code!.IsPunch);
        Assert.False(ipDecoded.Code.HasKeyTag);
        Assert.Null(ipDecoded.Code.ConnectionKey);
        Assert.Equal("192.168.2.36", ipDecoded.Code.Address);
        Assert.Equal(27015, ipDecoded.Code.Port);

        var punchDecoded = TryDecode(punchCode);
        Assert.True(punchDecoded.Ok);
        Assert.True(punchDecoded.Code!.IsPunch);
        Assert.Equal(key, punchDecoded.Code.ConnectionKey);
        Assert.True(punchDecoded.Code.ChecksumOk);

        // The legacy key-tagged shape stays 12 chars and key-locked.
        var keyTagged = Encode("127.0.0.1", 27015, "secret-key");
        var keyTaggedDecoded = TryDecode(keyTagged);
        Assert.True(keyTaggedDecoded.Ok);
        Assert.False(keyTaggedDecoded.Code!.IsPunch);
        Assert.True(keyTaggedDecoded.Code.HasKeyTag);
        Assert.Null(keyTaggedDecoded.Code.ConnectionKey);
    }

    [Fact]
    public void EncodePunchRejectsKeysOutsideTheAlphabet()
    {
        Assert.Throws<System.Reflection.TargetInvocationException>(() => EncodePunch("short"));
        Assert.Throws<System.Reflection.TargetInvocationException>(() => EncodePunch("ABCDEFGHJKL0"));
    }
}
