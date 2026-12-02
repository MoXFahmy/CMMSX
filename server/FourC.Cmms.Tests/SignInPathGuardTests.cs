using System.Text;
using System.Text.RegularExpressions;

namespace FourC.Cmms.Tests;

/// <summary>
/// Every path to a client session goes through the sign-in gate (0.30.0, design §6.4.5). This reads the API's source (comments and string
/// contents blanked) and finds every place that signs a cookie in, starts a device session or makes a session row:
/// <c>SignInAsync(</c> (Identity's and the HTTP context's), <c>SignInWithClaimsAsync(</c>, <c>PasskeySignInAsync(</c>, Identity's other
/// <c>…SignInAsync(</c> shortcuts (password, two-factor, external login), the minimal APIs' sign-in results <c>Results.SignIn(</c> and
/// <c>TypedResults.SignIn(</c>, <c>Sessions.StartAsync(</c>, <c>new UserSession</c> and <c>UserSessions.Add(</c>. <c>SignInGate.CompleteAsync</c>
/// is private to the gate, so no other feature can call it. They are allowed only in:
/// <list type="bullet">
/// <item><c>Features/SignInGate.cs</c>: the gate itself (0.30.1: also a CWorks support visit's session, which the console's Open client asks
/// it for through <c>StartSupportVisitAsync</c>);</item>
/// <item><c>Infrastructure/Sessions.cs</c>: the device session's own code, which also adopts cookies signed in before 0.4.0;</item>
/// <item><c>Features/Console/</c>: the operators' own cookie schemes only (the first argument names <c>OperatorAuth.Scheme</c> or
/// <c>OperatorAuth.PendingScheme</c>), and the console's own <c>SignInAsync</c> handler declaration.</item>
/// </list>
/// <para>R30: a passkey is a second step of its own, so <c>FirstStep.Passkey</c> (what <c>SignInGate.AfterFirstStepAsync</c> is told when a
/// passkey proved the person) may be named only in <c>Features/PasskeyEndpoints.cs</c>, after the passkey's answer has been checked, and in the
/// gate itself. Anywhere else it would let a person past the second step without one.</para>
/// <para><b>What this does NOT see.</b> A sign-in reached through a delegate, reflection or a helper named otherwise in another assembly, and
/// <c>RefreshSignInAsync</c> (it only re-issues the cookie of the person already signed in on that request, and refuses anyone else).</para>
/// </summary>
public partial class SignInPathGuardTests
{
    [GeneratedRegex(@"\b(?:SignInAsync|SignInWithClaimsAsync|PasskeySignInAsync|PasswordSignInAsync|TwoFactorSignInAsync|TwoFactorAuthenticatorSignInAsync|TwoFactorRecoveryCodeSignInAsync|ExternalLoginSignInAsync)\s*\(|\b(?:Typed)?Results\s*\.\s*SignIn\s*\(|\bSessions\s*\.\s*StartAsync\s*\(|\bnew\s+UserSession\b|\bUserSessions\s*\.\s*Add(?:Range)?\s*\(")]
    private static partial Regex Starts();

    /// <summary>R30: telling the gate a passkey proved the person.</summary>
    [GeneratedRegex(@"\bFirstStep\s*\.\s*Passkey\b")]
    private static partial Regex PasskeyStep();

    private const string PasskeyStepText = "FirstStep.Passkey";

    /// <summary>0.30.1: the gate's support-visit session, which skips every sign-in step.</summary>
    [GeneratedRegex(@"\bStartSupportVisitAsync\s*\(")] private static partial Regex SupportVisitStart();
    [GeneratedRegex(@"\bTask\s*<\s*UserSession\s*>\s+$")] private static partial Regex SupportVisitDeclaration();
    private const string OpenClientFile = "FourC.Cmms.Api/Features/Console/ConsoleClientEndpoints.cs";

    [GeneratedRegex(@"^\s*OperatorAuth\s*\.\s*(?:Scheme|PendingScheme)\s*$")] private static partial Regex OperatorScheme();
    [GeneratedRegex(@"\bTask\s*<\s*IResult\s*>\s+$")] private static partial Regex Declaration();

    /// <summary>One place: the file, the line, what it calls, whether it is a method declaration, and the call's first argument.</summary>
    public sealed record Hit(string File, int Line, string Text, bool Declaration, string FirstArgument);

    [Fact]
    public void Only_the_gate_starts_app_sessions()
    {
        var hits = Sources().SelectMany(s => Scan(s.Relative, File.ReadAllText(s.Path))).ToList();

        var outside = hits.Where(h => !Allowed(h)).Select(h => $"{h.File}:{h.Line}: {h.Text}").ToList();
        Assert.True(outside.Count == 0, "Only Features/SignInGate.cs may sign a person in or start a session:\n" + string.Join("\n", outside));
        // The scan sees what it should: the gate's own sign-in, the adoption of old cookies, and the console's.
        Assert.Contains(hits, h => h.File == "FourC.Cmms.Api/Features/SignInGate.cs" && h.Text.StartsWith("SignInWithClaimsAsync", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.File == "FourC.Cmms.Api/Infrastructure/Sessions.cs" && h.Text.StartsWith("new UserSession", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.File.StartsWith("FourC.Cmms.Api/Features/Console/", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.File == "FourC.Cmms.Api/Features/PasskeyEndpoints.cs" && h.Text == PasskeyStepText);
        // 0.30.1: a CWorks support visit's session starts in the gate (StartSupportVisitAsync), which the console calls; the console starts none.
        const string gate = "FourC.Cmms.Api/Features/SignInGate.cs";
        var (from, to) = MethodLines(File.ReadAllText(Sources().Single(s => s.Relative == gate).Path), "StartSupportVisitAsync");
        Assert.Contains(hits, h => h.File == gate && h.Text == "Sessions.StartAsync" && h.Line >= from && h.Line <= to);
        Assert.DoesNotContain(hits, h => h.File.StartsWith("FourC.Cmms.Api/Features/Console/", StringComparison.Ordinal) && h.Text == "Sessions.StartAsync");
    }

    /// <summary>
    /// 0.30.1: a support visit's session skips every sign-in step, so only the console's Open client may ask the gate for one. Every call of
    /// <c>StartSupportVisitAsync(</c> in the API (comments and strings aside) is in <see cref="OpenClientFile"/>; the gate only declares it.
    /// A call through a delegate or reflection is not seen (as for the scan above).
    /// </summary>
    [Fact]
    public void Only_open_client_starts_a_support_visit()
    {
        var places = Sources().SelectMany(s =>
        {
            var code = CodeOnly(File.ReadAllText(s.Path));
            return SupportVisitStart().Matches(code).Select(m => (File: s.Relative, Declared: SupportVisitDeclaration().IsMatch(code[Math.Max(0, m.Index - 80)..m.Index])));
        }).ToList();

        Assert.Equal(("FourC.Cmms.Api/Features/SignInGate.cs", true), Assert.Single(places, p => p.Declared));
        var calls = places.Where(p => !p.Declared).ToList();
        Assert.NotEmpty(calls);
        Assert.All(calls, p => Assert.Equal(OpenClientFile, p.File));
    }

    /// <summary>The lines a method spans, from its name to its closing brace (comments and strings blanked first).</summary>
    private static (int From, int To) MethodLines(string source, string method)
    {
        var code = CodeOnly(source);
        var declared = Regex.Match(code, $@"\b{method}\s*\(");
        Assert.True(declared.Success, $"{method} not found");
        var close = code.IndexOf('{', declared.Index);
        for (var depth = 0; close < code.Length; close++)
        {
            if (code[close] == '{') depth++;
            else if (code[close] == '}' && --depth == 0) break;
        }
        return (1 + code.AsSpan(0, declared.Index).Count('\n'), 1 + code.AsSpan(0, close).Count('\n'));
    }

    [Fact]
    public void The_scan_skips_comments_and_strings_but_not_code()
    {
        const string source = """
            // await signIn.SignInAsync(user, true);
            /* Sessions.StartAsync(db, id); */
            var text = "await http.SignInAsync(x)";
            var url = "https://cmx.example"; await signIn.SignInWithClaimsAsync(user, props, []);
            var hole = $"{(ok ? "a" : "b")}"; await http.SignInAsync(OperatorAuth.Scheme, p);
            await http.SignInAsync(IdentityConstants.ApplicationScheme, p);
            """;

        var hits = Scan("FourC.Cmms.Api/Features/Console/X.cs", source);

        Assert.Equal([4, 5, 6], hits.Select(h => h.Line));
        Assert.Equal([false, true, false], hits.Select(Allowed));
    }

    /// <summary>Every pattern the guard looks for is caught where it isn't allowed: one line each.</summary>
    [Theory]
    [InlineData("await http.SignInAsync(IdentityConstants.ApplicationScheme, principal);", "SignInAsync")]
    [InlineData("await signIn.SignInAsync(user, isPersistent: true);", "SignInAsync")]
    [InlineData("await signIn.SignInWithClaimsAsync(user, props, []);", "SignInWithClaimsAsync")]
    [InlineData("await signIn.PasskeySignInAsync(json);", "PasskeySignInAsync")]
    [InlineData("await signIn.PasswordSignInAsync(user, password, true, true);", "PasswordSignInAsync")]
    [InlineData("await signIn.TwoFactorSignInAsync(provider, code, true, false);", "TwoFactorSignInAsync")]
    [InlineData("await signIn.TwoFactorAuthenticatorSignInAsync(code, true, false);", "TwoFactorAuthenticatorSignInAsync")]
    [InlineData("await signIn.TwoFactorRecoveryCodeSignInAsync(code);", "TwoFactorRecoveryCodeSignInAsync")]
    [InlineData("await signIn.ExternalLoginSignInAsync(provider, key, true);", "ExternalLoginSignInAsync")]
    [InlineData("return Results.SignIn(principal, props, IdentityConstants.ApplicationScheme);", "Results.SignIn")]
    [InlineData("return TypedResults.SignIn(principal, props, IdentityConstants.ApplicationScheme);", "TypedResults.SignIn")]
    [InlineData("var s = await Sessions.StartAsync(db, user.Id, user.TenantId, ua, life, ct);", "Sessions.StartAsync")]
    [InlineData("var s = new UserSession { UserId = id };", "new UserSession")]
    [InlineData("db.UserSessions.Add(s);", "UserSessions.Add")]
    [InlineData("db.UserSessions.AddRange(all);", "UserSessions.AddRange")]
    public void Every_pattern_is_caught_outside_the_gate(string line, string text)
    {
        foreach (var file in new[] { "FourC.Cmms.Api/Features/AuthEndpoints.cs", "FourC.Cmms.Api/Features/Console/ConsoleOperatorEndpoints.cs" })
        {
            var hit = Assert.Single(Scan(file, line));
            Assert.Equal(text, hit.Text);
            Assert.False(Allowed(hit), $"{text} in {file}");
        }
        // The gate itself may.
        Assert.True(Allowed(Assert.Single(Scan("FourC.Cmms.Api/Features/SignInGate.cs", line))));
    }

    /// <summary>R30: a passkey sign-in is the gate's second step, so only the passkey's own endpoints and the gate may say one happened.</summary>
    [Theory]
    [InlineData("return await SignInGate.AfterFirstStepAsync(http, user, opts, FirstStep.Passkey, newPassword, ct);")]
    [InlineData("var how = FirstStep . Passkey;")]
    public void A_passkey_step_is_caught_outside_the_passkey_endpoints(string line)
    {
        foreach (var file in new[] { "FourC.Cmms.Api/Features/AuthEndpoints.cs", "FourC.Cmms.Api/Features/TwoStepEndpoints.cs", "FourC.Cmms.Api/Features/Console/ConsoleClientEndpoints.cs" })
        {
            var hit = Assert.Single(Scan(file, line));
            Assert.Equal(PasskeyStepText, hit.Text);
            Assert.False(Allowed(hit), $"{line} in {file}");
        }
        Assert.True(Allowed(Assert.Single(Scan("FourC.Cmms.Api/Features/PasskeyEndpoints.cs", line))));
        Assert.True(Allowed(Assert.Single(Scan("FourC.Cmms.Api/Features/SignInGate.cs", line))));
        // The password and the e-mailed link are other first steps; in a comment or a string it is nothing.
        Assert.Empty(Scan("FourC.Cmms.Api/Features/AuthEndpoints.cs", "await SignInGate.AfterFirstStepAsync(http, user, opts, FirstStep.Password, ct); // not FirstStep.Passkey"));
        Assert.Empty(Scan("FourC.Cmms.Api/Features/AuthEndpoints.cs", "var s = \"FirstStep.Passkey\";"));
    }

    /// <summary>The passkey's endpoints may tell the gate about a passkey, but sign nobody in themselves.</summary>
    [Fact]
    public void The_passkey_endpoints_start_no_session_themselves()
    {
        foreach (var line in new[] { "await signIn.PasskeySignInAsync(json);", "await signIn.SignInWithClaimsAsync(user, props, []);", "await http.SignInAsync(SignInGate.PendingScheme, p);" })
            Assert.False(Allowed(Assert.Single(Scan("FourC.Cmms.Api/Features/PasskeyEndpoints.cs", line))), line);
    }

    private static bool Allowed(Hit h)
    {
        if (h.Text == PasskeyStepText) return h.File is "FourC.Cmms.Api/Features/PasskeyEndpoints.cs" or "FourC.Cmms.Api/Features/SignInGate.cs";
        if (h.File is "FourC.Cmms.Api/Features/SignInGate.cs" or "FourC.Cmms.Api/Infrastructure/Sessions.cs") return true;
        if (!h.File.StartsWith("FourC.Cmms.Api/Features/Console/", StringComparison.Ordinal)) return false;
        if (!h.Text.StartsWith("SignInAsync", StringComparison.Ordinal)) return false;
        return h.Declaration || OperatorScheme().IsMatch(h.FirstArgument);
    }

    private static IEnumerable<Hit> Scan(string file, string source)
    {
        var code = CodeOnly(source);
        foreach (Match m in Starts().Matches(code).Concat(PasskeyStep().Matches(code)).OrderBy(m => m.Index))
        {
            var line = 1 + code.AsSpan(0, m.Index).Count('\n');
            var lineStart = code.LastIndexOf('\n', Math.Max(0, m.Index - 1)) + 1;
            var before = lineStart <= m.Index ? code[lineStart..m.Index] : "";
            var argument = m.Value.EndsWith('(') ? FirstArgument(code, m.Index + m.Length) : "";
            // "await http.SignInAsync(" and "signIn.SignInAsync(" both read as "SignInAsync".
            var text = PasskeyStep().IsMatch(m.Value) ? PasskeyStepText : Regex.Replace(m.Value, @"\s+", " ").TrimEnd('(').TrimEnd();
            yield return new Hit(file, line, text, Declaration().IsMatch(before), argument);
        }
    }

    /// <summary>The call's first argument (up to the first top-level comma or the closing bracket).</summary>
    private static string FirstArgument(string code, int start)
    {
        var depth = 0;
        for (var i = start; i < code.Length; i++)
        {
            var c = code[i];
            if (c is '(' or '[' or '{') depth++;
            else if (c is ')' or ']' or '}') { if (depth == 0) return code[start..i]; depth--; }
            else if (c == ',' && depth == 0) return code[start..i];
        }
        return code[start..];
    }

    /// <summary>The source with comments removed and string and character literals emptied, new lines kept (so line numbers stay right).</summary>
    internal static string CodeOnly(string s)
    {
        var o = new StringBuilder(s.Length);
        var i = 0;
        Code(s, ref i, o, inHole: false);
        return o.ToString();
    }

    private static char At(string s, int i) => i < s.Length ? s[i] : '\0';

    /// <summary>Copies code from <paramref name="i"/>; inside an interpolation hole it stops after the hole's closing brace.</summary>
    private static void Code(string s, ref int i, StringBuilder o, bool inHole)
    {
        var depth = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (c == '/' && At(s, i + 1) == '/') { while (i < s.Length && s[i] != '\n') i++; continue; }
            if (c == '/' && At(s, i + 1) == '*')
            {
                i += 2;
                while (i < s.Length && !(s[i] == '*' && At(s, i + 1) == '/')) { if (s[i] == '\n') o.Append('\n'); i++; }
                i += 2;
                continue;
            }
            if (c == '\'')
            {
                i++;
                while (i < s.Length && s[i] != '\'' && s[i] != '\n') { if (s[i] == '\\') i++; i++; }
                i++;
                o.Append("' '");
                continue;
            }
            if (c == '"')
            {
                var start = i;
                var prefix = 0;
                while (start - prefix - 1 >= 0 && s[start - prefix - 1] is '@' or '$') prefix++;
                var marks = s.Substring(start - prefix, prefix);
                String(s, ref i, o, verbatim: marks.Contains('@'), interpolated: marks.Contains('$'));
                continue;
            }
            if (inHole)
            {
                if (c == '{') depth++;
                else if (c == '}') { if (depth == 0) { i++; return; } depth--; }
            }
            o.Append(c);
            i++;
        }
    }

    /// <summary>Skips one string literal starting at its first quote, writing <c>""</c> (and its new lines) in its place.</summary>
    private static void String(string s, ref int i, StringBuilder o, bool verbatim, bool interpolated)
    {
        var quotes = 0;
        while (At(s, i + quotes) == '"') quotes++;
        if (quotes >= 3)
        {
            // A raw string: ends at the same number of quotes.
            i += quotes;
            var close = new string('"', quotes);
            var end = s.IndexOf(close, i, StringComparison.Ordinal);
            end = end < 0 ? s.Length : end;
            o.Append('"').Append('\n', s.AsSpan(i, end - i).Count('\n')).Append('"');
            i = Math.Min(s.Length, end + quotes);
            return;
        }
        i++; // the opening quote
        o.Append('"');
        while (i < s.Length)
        {
            var c = s[i];
            if (c == '\n') { o.Append('\n'); if (!verbatim) { i++; break; } }
            if (verbatim && c == '"' && At(s, i + 1) == '"') { i += 2; continue; }
            if (!verbatim && c == '\\') { i += 2; continue; }
            if (c == '"') { i++; break; }
            if (interpolated && c == '{')
            {
                if (At(s, i + 1) == '{') { i += 2; continue; }
                i++;
                Code(s, ref i, o, inHole: true);
                continue;
            }
            i++;
        }
        o.Append('"');
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VERSION"))) dir = dir.Parent;
        Assert.True(dir is not null, "VERSION not found above the test's folder");
        return dir!.FullName;
    }

    private static IEnumerable<(string Relative, string Path)> Sources()
    {
        var server = Path.Combine(Root(), "server");
        foreach (var file in Directory.EnumerateFiles(Path.Combine(server, "FourC.Cmms.Api"), "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(server, file).Replace('\\', '/');
            if (relative.Contains("/bin/") || relative.Contains("/obj/")) continue;
            yield return (relative, file);
        }
    }
}
