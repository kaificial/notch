namespace Notch.Core.Activities;

/// <summary>
/// Something the user did that goes to a provider, like allowing a permission request or stopping a session. Providers
/// define their own.
/// </summary>
public abstract record ActivityCommand;
