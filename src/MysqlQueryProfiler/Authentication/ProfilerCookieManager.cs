using System.Security.Cryptography;
using System.Text;
using MysqlQueryProfiler.Configuration;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace MysqlQueryProfiler.Authentication;

public class ProfilerCookieManager
{
    private readonly IDataProtector _protector;
    private readonly QueryProfilerOptions _options;

    public ProfilerCookieManager(
        IDataProtectionProvider dataProtectionProvider,
        IOptions<QueryProfilerOptions> options)
    {
        _protector = dataProtectionProvider.CreateProtector(ProfilerAuthenticationDefaults.Purpose);
        _options = options.Value;
    }

    public bool ValidateCredentials(string username, string password)
    {
        return string.Equals(username, _options.Username, StringComparison.Ordinal) &&
               string.Equals(password, _options.Password, StringComparison.Ordinal);
    }

    public void SetAuthCookie(HttpResponse response)
    {
        var payload = $"{_options.Username}|{DateTime.UtcNow.Ticks}";
        var protectedValue = _protector.Protect(payload);

        response.Cookies.Append(
            ProfilerAuthenticationDefaults.CookieName,
            protectedValue,
            new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Strict,
                MaxAge = TimeSpan.FromMinutes(_options.CookieExpirationMinutes),
                Path = _options.RoutePrefix
            });
    }

    public bool IsAuthenticated(HttpRequest request)
    {
        if (!request.Cookies.TryGetValue(ProfilerAuthenticationDefaults.CookieName, out var cookieValue))
            return false;

        try
        {
            var payload = _protector.Unprotect(cookieValue);
            var parts = payload.Split('|');
            if (parts.Length != 2) return false;

            var username = parts[0];
            if (!string.Equals(username, _options.Username, StringComparison.Ordinal))
                return false;

            var ticks = long.Parse(parts[1]);
            var issued = new DateTime(ticks, DateTimeKind.Utc);
            return DateTime.UtcNow - issued < TimeSpan.FromMinutes(_options.CookieExpirationMinutes);
        }
        catch
        {
            return false;
        }
    }

    public void ClearAuthCookie(HttpResponse response)
    {
        response.Cookies.Delete(ProfilerAuthenticationDefaults.CookieName, new CookieOptions
        {
            Path = _options.RoutePrefix
        });
    }
}
