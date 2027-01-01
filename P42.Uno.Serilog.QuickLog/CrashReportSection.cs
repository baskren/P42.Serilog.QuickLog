namespace P42.Uno.Serilog.QuickLog;

/// <summary>
/// Application specific information to add to a crash report.
/// See <see cref="QLogUnoOptions.AdditionalInformation"/>.
/// </summary>
/// <param name="Title">Heading of the section</param>
/// <param name="Content">Text of the section: can have multiple lines</param>
public sealed record CrashReportSection(string Title, string Content);
