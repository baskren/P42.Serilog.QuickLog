using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using Windows.Storage;

namespace P42.Uno.Serilog.QuickLog.Internal;

[JsonSerializable(typeof(List<string>))]
internal sealed partial class CrashReportJsonContext : JsonSerializerContext;

/// <summary>
/// Keeps reports between sessions.  Synchronous: the process may be about to terminate.
/// </summary>
/// <remarks>
/// Shared by all running copies of the application (or tabs, in a browser), so each one only adds and removes its own
/// reports.
/// </remarks>
internal static class CrashReportStore
{
    private const string Key = "P42.Uno.Serilog.QuickLog.CrashReports";
    private const int OldestToKeep = 10;
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The most reports to keep: an application that crashes each time it starts must not fill memory, or the disk
    /// </summary>
    public const int MaxReports = 50;

    /// <summary>
    /// If there are more than <see cref="MaxReports"/>, keep the oldest few (most likely the cause) and the newest
    /// </summary>
    /// <returns>The number of reports removed</returns>
    public static int Trim(List<string> reports)
    {
        var excess = Math.Max(0, reports.Count - MaxReports);
        reports.RemoveRange(Math.Min(OldestToKeep, reports.Count), excess);
        return excess;
    }

    public static List<string> Load()
    {
        try
        {
            using var _ = LockFile();
            return Read();
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            return [];
        }
    }

    /// <summary>
    /// Remove and add reports, and keep those that other copies of the application have saved
    /// </summary>
    /// <returns>false if it failed</returns>
    public static bool Update(IReadOnlyCollection<string> removed, IReadOnlyCollection<string> added)
    {
        if (removed.Count == 0 && added.Count == 0)
            return true;
        try
        {
            using var _ = LockFile();
            List<string> reports;
            try
            {
                reports = Read();
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);    // damaged: replace it
                reports = [];
            }
            foreach (var report in removed)
                reports.Remove(report);
            reports.AddRange(added);
            Trim(reports);
            Write(reports);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            return false;
        }
    }

    private static List<string> Read()
    {
        string? json = null;
        if (OperatingSystem.IsBrowser())
            json = ApplicationData.Current.LocalSettings.Values[Key] as string;
        else if (File.Exists(FilePath))
            json = File.ReadAllText(FilePath);

        return string.IsNullOrWhiteSpace(json)
            ? []
            : JsonSerializer.Deserialize(json, CrashReportJsonContext.Default.ListString) ?? [];
    }

    private static void Write(List<string> reports)
    {
        // In a browser, files are persisted asynchronously: too late if the page is going away
        if (OperatingSystem.IsBrowser())
        {
            var values = ApplicationData.Current.LocalSettings.Values;
            if (reports.Count == 0)
                values.Remove(Key);
            else
                values[Key] = JsonSerializer.Serialize(reports, CrashReportJsonContext.Default.ListString);
            return;
        }

        if (reports.Count == 0)
        {
            File.Delete(FilePath);
            return;
        }
        var tempPath = FilePath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(reports, CrashReportJsonContext.Default.ListString));
        File.Move(tempPath, FilePath, true);
    }

    /// <summary>
    /// Keep other copies of the application from using the file until this is disposed
    /// </summary>
    /// <returns>null if not needed, or not possible in time: saving a report matters more</returns>
    private static FileStream? LockFile()
    {
        if (OperatingSystem.IsBrowser())
            return null;

        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                // Released by the OS if the process dies.  Never deleted: another copy may be about to lock it.
                return new FileStream(FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (stopwatch.Elapsed > LockTimeout)
                    return null;
                Thread.Sleep(5);
            }
        }
    }

    private static string FilePath => field ??= Path.Combine(FolderPath(), Key + ".json");

    private static string FolderPath()
    {
        string path;
        try
        {
            path = ApplicationData.Current.LocalFolder.Path;
        }
        catch (Exception)
        {
            // Unpackaged Windows application: it has no ApplicationData
            path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                AppDomain.CurrentDomain.FriendlyName);
        }
        Directory.CreateDirectory(path);
        return path;
    }
}
