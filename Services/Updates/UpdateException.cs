namespace ACL_SIM_2.Services.Updates;

/// <summary>An update cannot go on; the message is for the user.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);
