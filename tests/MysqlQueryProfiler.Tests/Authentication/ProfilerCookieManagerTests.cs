using MysqlQueryProfiler.Authentication;
using MysqlQueryProfiler.Configuration;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace MysqlQueryProfiler.Tests.Authentication;

public class ProfilerCookieManagerTests
{
    private readonly ProfilerCookieManager _manager;

    public ProfilerCookieManagerTests()
    {
        var dataProtection = DataProtectionProvider.Create("Tests");
        var options = Options.Create(new QueryProfilerOptions
        {
            Username = "admin",
            Password = "secret123"
        });
        _manager = new ProfilerCookieManager(dataProtection, options);
    }

    [Fact]
    public void ValidateCredentials_CorrectCredentials_ReturnsTrue()
    {
        Assert.True(_manager.ValidateCredentials("admin", "secret123"));
    }

    [Fact]
    public void ValidateCredentials_WrongUsername_ReturnsFalse()
    {
        Assert.False(_manager.ValidateCredentials("wrong", "secret123"));
    }

    [Fact]
    public void ValidateCredentials_WrongPassword_ReturnsFalse()
    {
        Assert.False(_manager.ValidateCredentials("admin", "wrong"));
    }

    [Fact]
    public void ValidateCredentials_CaseSensitive()
    {
        Assert.False(_manager.ValidateCredentials("Admin", "secret123"));
        Assert.False(_manager.ValidateCredentials("admin", "Secret123"));
    }
}
