namespace Limity.Services;

public static class CredentialStore
{
    private const string Target = "Limity.Token";

    public static string? GetToken()
    {
        try
        {
            var token = Native.ReadCredential(Target);
            return string.IsNullOrWhiteSpace(token) ? null : token.Trim();
        }
        catch
        {
            return null;
        }
    }

    public static bool SetToken(string token)
    {
        try
        {
            return Native.WriteCredential(Target, "Limity access token", token.Trim());
        }
        catch
        {
            return false;
        }
    }
}
