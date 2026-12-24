namespace AppUltimator.Core.Sources;

/// <summary>A source could not answer. The message is written for the user.</summary>
public sealed class SourceException(string message) : Exception(message);
