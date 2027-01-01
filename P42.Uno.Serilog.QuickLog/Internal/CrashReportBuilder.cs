using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using Microsoft.UI.Xaml;
using P42.Serilog.QuickLog;
using Windows.Networking.Connectivity;
using Windows.Security.ExchangeActiveSyncProvisioning;
using Windows.System.Profile;

namespace P42.Uno.Serilog.QuickLog.Internal;

internal sealed record ApplicationDescription(string Name, string Version, string Build)
{
    /// <summary>
    /// Call on the UI thread: reads Application.Resources
    /// </summary>
    public static ApplicationDescription Create(QLogUnoOptions options)
    {
        var assembly = Assembly.GetEntryAssembly()?.GetName();
        return new ApplicationDescription(
            options.ApplicationName ?? Resource("P42_ApplicationTitle") ?? assembly?.Name ?? "Application",
            options.ApplicationVersion ?? Resource("P42_ApplicationDisplayVersion") ?? assembly?.Version?.ToString() ?? string.Empty,
            options.ApplicationBuild ?? Resource("P42_BuildNumber") ?? string.Empty);
    }

    private static string? Resource(string key)
        => Application.Current?.Resources is { } resources && resources.TryGetValue(key, out var value)
            ? value?.ToString()
            : null;
}

internal static class CrashReportBuilder
{
    // Active while AdditionalInformation runs: it may log, which must not call it again.  Flows to the tasks and threads
    // it starts.  An object, so that those still running after it returns see that it is no longer active.
    private static readonly AsyncLocal<Collection?> CurrentCollection = new();

    private sealed class Collection
    {
        public volatile bool IsActive = true;
    }

    /// <summary>
    /// Describe one event, without the application's AdditionalInformation.  Called on the thread that logged it.
    /// </summary>
    public static string DescribeEvent(QLogEventArgs e, ApplicationDescription application)
    {
        var text = new StringBuilder();
        AppendSection(text, "EVENT DESCRIPTION", string.Join('\n',
            $"Time: [{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}]",
            $"Application: [{application.Name} {application.Version} {application.Build}]",
            $"Severity: {e.Level.ToString().ToUpperInvariant()}",
            $"Title: [{e.Title}]",
            $"Message: [{MessageOf(e)}]",
            $"Type: [{e.Exception?.GetType()}]",
            $"Caller Class: [{e.CallerClass}]",
            $"Caller Method: [{e.CallerMethod}]",
            $"Caller Line #: [{e.CallerLineNumber}]"));

        AppendSection(text, "STACK TRACE", e.Exception is null
            ? new StackTrace().ToString()
            : e.Exception.ExceptionMessageGenerator());

        return text.ToString();
    }

    public static string MessageOf(QLogEventArgs e)
    {
        try
        {
            return e.ToString();
        }
        catch (Exception)
        {
            return e.MessageTemplate;   // a message parameter's ToString() threw
        }
    }

    /// <summary>
    /// The sections to append to <see cref="DescribeEvent"/>.  Calls the application's code: never call it under a lock.
    /// </summary>
    public static string DescribeAdditionalInformation(QLogEventArgs e, QLogUnoOptions options)
    {
        if (CurrentCollection.Value is { IsActive: true } || options.AdditionalInformation is not { } additionalInformation)
            return string.Empty;

        var text = new StringBuilder();
        var outer = CurrentCollection.Value;
        var collection = CurrentCollection.Value = new Collection();
        try
        {
            // Enumerated here: it may be an iterator that throws
            foreach (var section in additionalInformation(e) ?? [])
                AppendSection(text, section.Title, section.Content);
        }
        catch (Exception ex)
        {
            AppendSection(text, "FAILED TO GET ADDITIONAL INFORMATION", ex.ToString());
        }
        finally
        {
            collection.IsActive = false;
            CurrentCollection.Value = outer;
        }
        return text.ToString();
    }

    /// <summary>
    /// The complete document to send.  Call on the UI thread.
    /// </summary>
    public static string BuildDocument(
        IReadOnlyList<string> previous,
        IReadOnlyList<string> current,
        int omitted,
        QLogUnoOptions options,
        ApplicationDescription application)
    {
        var text = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(options.SupportEmail))
            text.Append($"PLEASE EMAIL THE FOLLOWING INFORMATION TO {options.SupportEmail}:\n\n");

        AppendContext(text, application);
        AppendReports(text, "PREVIOUS SESSION REPORTS", previous);
        AppendReports(text, "CURRENT SESSION REPORTS", current);
        if (omitted > 0)
            text.Append($"{omitted} MORE EVENTS NOT INCLUDED\n\n");
        text.Append("END OF DOCUMENT\n");
        return text.ToString();
    }

    private static void AppendReports(StringBuilder text, string title, IReadOnlyList<string> reports)
    {
        if (reports.Count == 0)
            return;
        text.Append(title).Append(":\n\n");
        for (var i = 0; i < reports.Count; i++)
        {
            text.Append($"\tERROR {i + 1} OF {reports.Count}:\n");
            text.Append(Indent(reports[i], "\t\t")).Append("\n\n");
        }
    }

    private static void AppendContext(StringBuilder text, ApplicationDescription application)
    {
        AppendSection(text, "CONTEXT", string.Join('\n',
            $"Date-Time: [{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}]",
            $"Network Connection: [{Try(() => NetworkInformation.GetInternetConnectionProfile()?.GetNetworkConnectivityLevel().ToString() ?? "None")}]"));

        AppendSection(text, "DEVICE", string.Join('\n',
            $"Platform: [{Try(() => AnalyticsInfo.VersionInfo.DeviceFamily)}]",
            $"Type: [{Try(() => AnalyticsInfo.DeviceForm)}]",
            $"Manufacturer: [{Try(() => new EasClientDeviceInformation().SystemManufacturer)}]",
            $"Model: [{Try(() => new EasClientDeviceInformation().SystemProductName)}]",
            $"OS: [{Try(() => System.Runtime.InteropServices.RuntimeInformation.OSDescription)}]",
            $"Name: [{Try(() => Environment.MachineName)}]"));

        AppendSection(text, "APP INFO", string.Join('\n',
            $"Name: [{application.Name}]",
            $"Version: [{application.Version}]",
            $"Build: [{application.Build}]"));
    }

    /// <summary>
    /// Not all of these are implemented on (or permitted by) every platform
    /// </summary>
    private static string Try(Func<string?> getter)
    {
        try
        {
            return getter() ?? string.Empty;
        }
        catch (Exception)
        {
            return "unavailable";
        }
    }

    private static void AppendSection(StringBuilder text, string title, string? content)
        => text.Append(title).Append(":\n").Append(Indent(content, "\t")).Append("\n\n");

    private static string Indent(string? content, string indent)
        => string.Join('\n', (content ?? string.Empty)
            .ReplaceLineEndings("\n")
            .Trim('\n')
            .Split('\n')
            .Select(line => line.Length == 0 ? line : indent + line));
}
