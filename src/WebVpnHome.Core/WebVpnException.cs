namespace WebVpnHome.Core;

/// <summary>Base exception for all expected WebVPN Core failures (messages are readable Chinese).</summary>
public class WebVpnException : Exception
{
    public WebVpnException(string message) : base(message)
    {
    }

    public WebVpnException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>Input validation failure (nodes, groups, port rules, settings, share links).</summary>
public sealed class WebVpnValidationException : WebVpnException
{
    public WebVpnValidationException(string message) : base(message)
    {
    }
}

/// <summary>Configuration load/save/import/export failure.</summary>
public sealed class WebVpnConfigException : WebVpnException
{
    public WebVpnConfigException(string message) : base(message)
    {
    }
}

/// <summary>Login flow failure. Messages never contain passwords, credentials or tickets.</summary>
public class WebVpnLoginException : WebVpnException
{
    public WebVpnLoginException(string message) : base(message)
    {
    }
}

/// <summary>Stored credential fingerprint no longer matches the current CAS public key.</summary>
public sealed class WebVpnCredentialOutdatedException : WebVpnLoginException
{
    public WebVpnCredentialOutdatedException() : base(WebVpnConstants.CredentialOutdatedMessage)
    {
    }
}
