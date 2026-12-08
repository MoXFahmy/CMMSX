using System.Security.Authentication;
using FourC.Cmms.Api.Features;
using Microsoft.Data.SqlClient;
using static FourC.Cmms.Api.Features.LegacyImportTexts;

namespace FourC.Cmms.Tests;

/// <summary>
/// How CMX opens a client's live 4CSQL link (0.45.0, D12 to D14): the connection string keeps any password whole and always reads only,
/// and a failure to open it is never shown in its own words. No database: only made-up details are used here.
/// </summary>
public class LinkConnectionTests
{
    private static LegacyLinkDetails Details(string password = "plain", string server = "10.0.0.5", string database = "FourC", string login = "ro_login") =>
        new(server, 1433, database, login, password);

    [Theory]
    [InlineData("a;b")]
    [InlineData("x=y")]
    [InlineData("it's")]
    [InlineData("say \"hi\"")]
    [InlineData("p;Password=evil")]
    public void Build_keeps_any_password(string password)
    {
        var read = new SqlConnectionStringBuilder(LinkConnection.Build(Details(password)));

        Assert.Equal(password, read.Password);
        Assert.Equal("10.0.0.5,1433", read.DataSource);
        Assert.Equal(SqlConnectionEncryptOption.Mandatory, read.Encrypt);
        Assert.Equal(ApplicationIntent.ReadOnly, read.ApplicationIntent);
        Assert.False(read.IntegratedSecurity);
        Assert.False(read.Pooling);
        // The rest of D14, and the other details came back as they went in.
        Assert.True(read.TrustServerCertificate);
        Assert.Equal("CMX shadow sync", read.ApplicationName);
        Assert.Equal(15, read.ConnectTimeout);
        Assert.Equal("FourC", read.InitialCatalog);
        Assert.Equal("ro_login", read.UserID);
    }

    [Fact]
    public void Build_never_lets_a_detail_change_another_setting()
    {
        // A server, database or login that holds connection-string syntax stays one value, and cannot turn encryption off or sign in as Windows.
        var read = new SqlConnectionStringBuilder(LinkConnection.Build(
            Details("pw", server: "10.0.0.5;Encrypt=false;Integrated Security=true", database: "db;ApplicationIntent=ReadWrite", login: "u;Pooling=true")));

        Assert.Equal("10.0.0.5;Encrypt=false;Integrated Security=true,1433", read.DataSource);
        Assert.Equal("db;ApplicationIntent=ReadWrite", read.InitialCatalog);
        Assert.Equal("u;Pooling=true", read.UserID);
        Assert.Equal(SqlConnectionEncryptOption.Mandatory, read.Encrypt);
        Assert.False(read.IntegratedSecurity);
        Assert.Equal(ApplicationIntent.ReadOnly, read.ApplicationIntent);
        Assert.False(read.Pooling);
    }

    [Fact]
    public void Refusal_texts()
    {
        // SQL error 18456 is a refused login; an encryption failure is the TLS text; anything else is "didn't answer".
        Assert.Equal(LinkLoginFailed, LinkConnection.TextOf(LinkConnection.CodeOf(18456, new Exception("x"))));
        Assert.Equal(LinkTls, LinkConnection.Refusal(new AuthenticationException("The remote certificate is invalid.")));
        Assert.Equal(LinkTls, LinkConnection.Refusal(new InvalidOperationException("outer", new AuthenticationException("inner"))));
        Assert.Equal(LinkTls, LinkConnection.Refusal(new InvalidOperationException("... (provider: SSL Provider, error: 31 - Encryption(ssl/tls) handshake failed)")));
        Assert.Equal(LinkTls, LinkConnection.Refusal(new InvalidOperationException("The TLS handshake failed.")));
        Assert.Equal(LinkUnreachable, LinkConnection.Refusal(new IOException("The network path was not found.")));
        Assert.Equal(LinkUnreachable, LinkConnection.Refusal(new TimeoutException()));
        Assert.Equal(LinkUnreachable, LinkConnection.TextOf(LinkConnection.CodeOf(4060, new Exception("x"))));
        // The login number wins over a message that only happens to mention TLS.
        Assert.Equal(LinkLoginFailed, LinkConnection.TextOf(LinkConnection.CodeOf(18456, new InvalidOperationException("TLS"))));
        Assert.Equal(new[] { "LinkUnreachable", "LinkLoginFailed", "LinkTls" }, new[]
        {
            LinkConnection.CodeName(LinkConnection.CodeOf(null, new Exception("x"))), LinkConnection.CodeName(LinkConnection.CodeOf(18456, new Exception("x"))),
            LinkConnection.CodeName(LinkConnection.CodeOf(null, new AuthenticationException())),
        });
    }

    [Fact]
    public void Refusal_never_repeats_the_errors_own_words()
    {
        // What SQL Server or the network said can name the server, the login or the database: none of it reaches a text.
        var said = new InvalidOperationException("Login failed for user 'ofoq_ro' on 10.9.8.7,1433 (database FourC). TLS.");
        var text = LinkConnection.Refusal(said);

        Assert.DoesNotContain("ofoq_ro", text);
        Assert.DoesNotContain("10.9.8.7", text);
        Assert.DoesNotContain("FourC", text);
        Assert.Contains(text, new[] { LinkUnreachable, LinkLoginFailed, LinkTls });
    }

    [Fact]
    public async Task A_real_failure_to_open_is_the_unreachable_text()
    {
        // Nothing listens on port 1 of this machine: SqlClient's own failure, with its own words, which stay out of the text.
        var cs = LinkConnection.Build(new LegacyLinkDetails("127.0.0.1", 1, "FourC", "ro_login", "pw")) + ";Connect Timeout=3";
        await using var c = new SqlConnection(cs);
        var e = await Assert.ThrowsAnyAsync<SqlException>(() => c.OpenAsync());

        Assert.NotNull(LinkConnection.SqlNumber(e));
        Assert.Equal(LinkUnreachable, LinkConnection.Refusal(e));
        Assert.DoesNotContain("127.0.0.1", LinkConnection.Refusal(e));
    }
}
