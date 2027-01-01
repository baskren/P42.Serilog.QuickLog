using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Windows.Storage;

namespace P42.Uno.Serilog.QuickLog.Internal;

[JsonSerializable(typeof(List<string>))]
internal sealed partial class CrashReportJsonContext : JsonSerializerContext;

/// <summary>
/// Keeps reports between sessions.  Synchronous: the process may be about to terminate.
/// </summary>
internal static class CrashReportStore
{
    private const string Key = "P42.Uno.Serilog.QuickLog.CrashReports";

    public static List<string> Load()
    {
        try
        {
            string? json = null;
            if (OperatingSystem.IsBrowser())
                json = ApplicationData.Current.LocalSettings.Values[Key] as string;
            else if (File.Exists(FilePath))
                json = File.ReadAllText(FilePath);

            if (!string.IsNullOrWhiteSpace(json))
                return JsonSerializer.Deserialize(json, CrashReportJsonContext.Default.ListString) ?? [];
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
        return [];
    }

    public static void Save(List<string> reports)
    {
        try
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
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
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
